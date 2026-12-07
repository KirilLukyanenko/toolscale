using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Toolscale.Evals.Fixture;

public sealed class GitHubAdminException(HttpMethod method, string path, HttpStatusCode status, string body)
    : Exception($"{method} {path} -> {(int)status}: {body}")
{
    public HttpStatusCode Status => status;
}

/// <summary>
/// The REST client the seeder and the verifier use. Unlike the agents' gateway it can write, so only the
/// <c>seed</c> command gets a write token. Mutating requests are spaced a second apart, as GitHub asks for
/// content-creating requests, and secondary rate limits are waited out. In dry-run mode nothing is sent.
/// </summary>
public sealed class GitHubAdminClient(HttpClient http, string? token, string apiVersion = "2026-03-10", bool dryRun = false, Action<string>? log = null)
{
    private DateTime _lastWrite = DateTime.MinValue;

    public bool DryRun => dryRun;

    public string? Token => token;

    public Task<JsonElement?> GetAsync(string path, CancellationToken ct = default) => SendAsync(HttpMethod.Get, path, null, ct);

    /// <summary>GET that maps 404 to null (the thing does not exist).</summary>
    public async Task<JsonElement?> FindAsync(string path, CancellationToken ct = default)
    {
        try { return await SendAsync(HttpMethod.Get, path, null, ct); }
        catch (GitHubAdminException e) when (e.Status == HttpStatusCode.NotFound) { return null; }
    }

    /// <summary>GET of every page of a list endpoint.</summary>
    public async Task<List<JsonElement>> ListAsync(string path, CancellationToken ct = default)
    {
        var items = new List<JsonElement>();
        for (var page = 1; ; page++)
        {
            var sep = path.Contains('?') ? '&' : '?';
            var result = await SendAsync(HttpMethod.Get, $"{path}{sep}per_page=100&page={page}", null, ct);
            if (result is not { ValueKind: JsonValueKind.Array } array) return items;
            items.AddRange(array.EnumerateArray());
            if (array.GetArrayLength() < 100) return items;
        }
    }

    public async Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct = default)
    {
        var write = method != HttpMethod.Get;
        if (dryRun)
        {
            log?.Invoke($"  [dry run] {method} {path} {(body is null ? "" : JsonSerializer.Serialize(body))}");
            return null;
        }

        for (var attempt = 1; ; attempt++)
        {
            if (write)
            {
                var wait = _lastWrite.AddSeconds(1) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                _lastWrite = DateTime.UtcNow;
            }

            using var request = new HttpRequestMessage(method, "https://api.github.com" + path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("toolscale-seed", "1.0"));
            request.Headers.Add("X-GitHub-Api-Version", apiVersion);
            if (!string.IsNullOrEmpty(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = JsonContent.Create(body);

            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
                return text.Length == 0 ? null : JsonDocument.Parse(text).RootElement.Clone();

            var limited = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests &&
                          (response.Headers.RetryAfter is not null || text.Contains("rate limit", StringComparison.OrdinalIgnoreCase));
            if (limited && attempt <= 4)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60 * attempt);
                log?.Invoke($"  rate limited on {method} {path}; waiting {delay.TotalSeconds:F0}s");
                await Task.Delay(delay, ct);
                continue;
            }

            throw new GitHubAdminException(method, path, response.StatusCode, text.Length > 500 ? text[..500] : text);
        }
    }
}
