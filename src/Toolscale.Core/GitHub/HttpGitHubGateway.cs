using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toolscale.Core.Catalog;

namespace Toolscale.Core.GitHub;

public sealed record GitHubOptions
{
    public const string Host = "api.github.com";

    /// <summary>A read-only fine-grained token for the fixture organization. Never reaches the model or the sandbox.</summary>
    public string? Token { get; init; }

    public string ApiVersion { get; init; } = "2026-03-10";

    /// <summary>Owners (users or organizations) the agent may read. Empty means any.</summary>
    public IReadOnlyList<string> AllowedOwners { get; init; } = [];

    /// <summary>A read-through response cache. The fixture does not change during a run, so repeats are free.</summary>
    public string? CacheDirectory { get; init; }
}

public sealed partial class HttpGitHubGateway(HttpClient http, GitHubOptions options) : IGitHubGateway
{
    public async Task<ApiCallResult> CallAsync(ApiOperation operation, IReadOnlyDictionary<string, JsonElement> arguments, CallLog log, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var (url, error) = BuildUrl(operation, arguments, options);
        if (error is not null)
        {
            log.Add(new CallRecord(operation.Id, url ?? operation.PathTemplate, 0, 0, 0, false, error));
            return ApiCallResult.Rejected(error);
        }

        var cached = ReadCache(url!);
        if (cached is not null)
        {
            log.Add(new CallRecord(operation.Id, url!, cached.Status, cached.Body.Length, Elapsed(started), true, null));
            return cached;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + GitHubOptions.Host + url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("toolscale", "0.1"));
        request.Headers.Add("X-GitHub-Api-Version", options.ApiVersion);
        if (!string.IsNullOrEmpty(options.Token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);

        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        var next = response.Headers.TryGetValues("Link", out var links) ? NextPage(string.Join(",", links)) : null;
        var result = new ApiCallResult((int)response.StatusCode, body, next, null);
        if (result.Ok || result.Status == 404) WriteCache(url!, result);
        log.Add(new CallRecord(operation.Id, url!, result.Status, body.Length, Elapsed(started), false, null));
        return result;
    }

    /// <summary>Expands the path template and query string. Only parameters the operation declares are accepted.</summary>
    public static (string? Url, string? Error) BuildUrl(ApiOperation operation, IReadOnlyDictionary<string, JsonElement> arguments, GitHubOptions options)
    {
        if (!operation.IsReadOnly) return (null, $"{operation.Id} is {operation.Method}; this agent may only read (GET).");
        var known = operation.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var unknown = arguments.Keys.Where(k => !known.ContainsKey(k)).ToList();
        if (unknown.Count > 0)
            return (null, $"Unknown parameter(s) for {operation.Id}: {string.Join(", ", unknown)}. Allowed: {string.Join(", ", known.Keys)}.");

        var path = operation.PathTemplate;
        foreach (var p in operation.PathParameters)
        {
            if (!arguments.TryGetValue(p.Name, out var value) || AsText(value) is not { Length: > 0 } text)
                return (null, $"Missing required path parameter '{p.Name}' for {operation.Id}.");
            path = path.Replace("{" + p.Name + "}", Uri.EscapeDataString(text), StringComparison.Ordinal);
        }

        if (options.AllowedOwners.Count > 0 && arguments.TryGetValue("owner", out var owner) &&
            !options.AllowedOwners.Contains(AsText(owner) ?? "", StringComparer.OrdinalIgnoreCase))
            return (null, $"Owner '{AsText(owner)}' is outside the fixture. Allowed: {string.Join(", ", options.AllowedOwners)}.");
        if (options.AllowedOwners.Count > 0 && arguments.TryGetValue("org", out var org) &&
            !options.AllowedOwners.Contains(AsText(org) ?? "", StringComparer.OrdinalIgnoreCase))
            return (null, $"Organization '{AsText(org)}' is outside the fixture. Allowed: {string.Join(", ", options.AllowedOwners)}.");

        var query = new List<string>();
        foreach (var p in operation.QueryParameters)
        {
            if (!arguments.TryGetValue(p.Name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            var text = value.ValueKind == JsonValueKind.Array
                ? string.Join(",", value.EnumerateArray().Select(AsText))
                : AsText(value);
            if (string.IsNullOrEmpty(text)) continue;
            query.Add($"{Uri.EscapeDataString(p.Name)}={Uri.EscapeDataString(text)}");
        }

        foreach (var p in operation.QueryParameters.Where(p => p.Required))
            if (!arguments.ContainsKey(p.Name)) return (null, $"Missing required query parameter '{p.Name}' for {operation.Id}.");

        return (query.Count == 0 ? path : path + "?" + string.Join("&", query), null);
    }

    private static string? AsText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText().ToLowerInvariant(),
        _ => null,
    };

    private static string? NextPage(string link)
    {
        var m = NextLink().Match(link);
        if (!m.Success) return null;
        var page = PageParam().Match(m.Groups[1].Value);
        return page.Success ? $"More results exist: call again with page={page.Groups[1].Value}." : "More results exist on the next page.";
    }

    private ApiCallResult? ReadCache(string url)
    {
        if (options.CacheDirectory is null) return null;
        var file = CacheFile(url);
        if (!File.Exists(file)) return null;
        return JsonSerializer.Deserialize<ApiCallResult>(File.ReadAllText(file));
    }

    private void WriteCache(string url, ApiCallResult result)
    {
        if (options.CacheDirectory is null) return;
        Directory.CreateDirectory(options.CacheDirectory);
        File.WriteAllText(CacheFile(url), JsonSerializer.Serialize(result));
    }

    private string CacheFile(string url) =>
        Path.Combine(options.CacheDirectory!, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(options.ApiVersion + " " + url))) + ".json");

    private static double Elapsed(long started) => Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    [GeneratedRegex("<([^>]+)>;\\s*rel=\"next\"")]
    private static partial Regex NextLink();

    [GeneratedRegex("[?&]page=(\\d+)")]
    private static partial Regex PageParam();
}
