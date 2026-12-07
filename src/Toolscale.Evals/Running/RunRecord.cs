using System.Text.Json;

namespace Toolscale.Evals.Running;

/// <summary>One line of evals/runs/&lt;run-id&gt;/runs.jsonl: one variant on one task, one trial.</summary>
public sealed record RunRecord(
    string RunId,
    string Model,
    string Variant,
    string TaskId,
    string Tier,
    int Trial,
    bool Success,
    double F1,
    string? Reason,
    string? Failure,
    JsonElement? Answer,
    int Steps,
    long UncachedInputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long OutputTokens,
    decimal CostUsd,
    double Milliseconds,
    int ApiCalls,
    IReadOnlyList<string> Operations,
    double ToolRecall,
    double ToolPrecision,
    IReadOnlyList<string> Agents);
