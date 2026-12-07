using System.Text.Json;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents;

/// <summary>One model request: what it cost and how long it took.</summary>
public sealed record ModelCall(
    string Agent,
    long InputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long OutputTokens,
    double Milliseconds,
    int ToolCalls,
    string? FinishReason);

/// <summary>The outcome of one agent run on one task.</summary>
public sealed record AgentRun(
    string Variant,
    string TaskId,
    int Trial,
    JsonElement? Answer,
    string? Notes,
    string? Failure,
    IReadOnlyList<ModelCall> ModelCalls,
    IReadOnlyList<CallRecord> ApiCalls,
    double Milliseconds,
    string? FinalText)
{
    public int Steps => ModelCalls.Count;

    /// <summary>Input tokens billed at the full rate: total input minus cache reads and cache writes.</summary>
    public long UncachedInputTokens => ModelCalls.Sum(c => c.InputTokens - c.CacheReadTokens - c.CacheWriteTokens);

    public long CacheReadTokens => ModelCalls.Sum(c => c.CacheReadTokens);

    public long CacheWriteTokens => ModelCalls.Sum(c => c.CacheWriteTokens);

    public long OutputTokens => ModelCalls.Sum(c => c.OutputTokens);
}

/// <summary>Everything one run collects while it runs: model calls, API calls, the submitted answer.</summary>
public sealed class RunContext
{
    private readonly List<ModelCall> _modelCalls = [];
    private readonly Lock _lock = new();

    public CallLog ApiCalls { get; } = new();

    public JsonElement? Answer { get; private set; }

    public string? Notes { get; private set; }

    public IReadOnlyList<ModelCall> ModelCalls
    {
        get { lock (_lock) return [.. _modelCalls]; }
    }

    public void Record(ModelCall call)
    {
        lock (_lock) _modelCalls.Add(call);
    }

    public void Submit(JsonElement answer, string? notes)
    {
        Answer = answer.Clone();
        Notes = notes;
    }
}
