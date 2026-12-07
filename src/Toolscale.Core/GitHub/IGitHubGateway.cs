using System.Text.Json;
using Toolscale.Core.Catalog;

namespace Toolscale.Core.GitHub;

/// <summary>The only way any variant reaches GitHub. It allows GET on api.github.com and nothing else (ADR-0006).</summary>
public interface IGitHubGateway
{
    Task<ApiCallResult> CallAsync(ApiOperation operation, IReadOnlyDictionary<string, JsonElement> arguments, CallLog log, CancellationToken ct);
}

public sealed record ApiCallResult(int Status, string Body, string? NextPageHint, string? Error)
{
    public bool Ok => Error is null && Status is >= 200 and < 300;

    public static ApiCallResult Rejected(string error) => new(0, "", null, error);
}

/// <summary>Every GitHub call one agent run made, so the evaluation can score which operations it chose.</summary>
public sealed class CallLog
{
    private readonly List<CallRecord> _calls = [];
    private readonly Lock _lock = new();

    public IReadOnlyList<CallRecord> Calls
    {
        get { lock (_lock) return [.. _calls]; }
    }

    public void Add(CallRecord record)
    {
        lock (_lock) _calls.Add(record);
    }
}

public sealed record CallRecord(string OperationId, string Url, int Status, int Bytes, double Milliseconds, bool FromCache, string? Error);
