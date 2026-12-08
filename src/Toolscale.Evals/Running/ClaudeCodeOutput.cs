using System.Text.Json;
using Toolscale.Agents;
using Toolscale.Core.GitHub;

namespace Toolscale.Evals.Running;

/// <summary>
/// What the MCP bridge records during one Claude Code run: the submitted answer, every GitHub call, and for the
/// router (variant 3) the model calls of the nested specialist runs, which the outer claude -p does not report.
/// </summary>
public sealed record ClaudeCodeLog(JsonElement? Answer, string? Notes, IReadOnlyList<CallRecord> ApiCalls,
    IReadOnlyList<ModelCall>? SubagentCalls = null);

/// <summary>One finished <c>claude -p --output-format json</c>: its model calls, final text and error, if any.</summary>
public sealed record ClaudeCodeResult(IReadOnlyList<ModelCall> Calls, string? Text, string? Error, decimal ReportedCostUsd);

/// <summary>Turns the JSON that <c>claude -p --output-format json</c> prints, plus the bridge's log, into an <see cref="AgentRun"/>.</summary>
public static class ClaudeCodeOutput
{
    /// <summary>
    /// True when the run failed before the model did anything: no tokens and no GitHub call. That is a usage limit, a
    /// login problem or a crash, not an answer, so the eval does not score it.
    /// </summary>
    public static bool ModelNeverRan(AgentRun run) =>
        run.Failure is not null && run.ApiCalls.Count == 0 && run.ModelCalls.Sum(c => c.InputTokens + c.OutputTokens) == 0;

    /// <summary>Reads one claude -p result. Usage is reported per run, so it lands on the first call; other turns count as steps.</summary>
    /// <param name="agent">Who made the calls: <c>main</c>, or a specialist's domain.</param>
    public static ClaudeCodeResult Read(string? stdout, string? stderr, string agent, double milliseconds)
    {
        var calls = new List<ModelCall>();
        try
        {
            var json = JsonDocument.Parse(stdout ?? "").RootElement;
            var turns = json.TryGetProperty("num_turns", out var nt) && nt.ValueKind == JsonValueKind.Number ? Math.Max(1, nt.GetInt32()) : 1;
            if (json.TryGetProperty("usage", out var u))
            {
                long L(string n) => u.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                calls.Add(new ModelCall(agent, L("input_tokens") + L("cache_read_input_tokens") + L("cache_creation_input_tokens"),
                    L("cache_read_input_tokens"), L("cache_creation_input_tokens"), L("output_tokens"), milliseconds, 0, null));
                for (var i = 1; i < turns; i++) calls.Add(new ModelCall(agent, 0, 0, 0, 0, 0, 0, null));
            }

            var cost = json.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : 0;
            var text = json.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            var error = json.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True
                ? "claude: " + (json.TryGetProperty("subtype", out var st) ? st.GetString() : text)
                : null;
            return new ClaudeCodeResult(calls, text, error, cost);
        }
        catch (JsonException)
        {
            var detail = (stderr ?? "").Trim();
            return new ClaudeCodeResult(calls, null,
                "claude output unreadable" + (detail.Length == 0 ? "" : ": " + (detail.Length > 300 ? detail[..300] : detail)), 0);
        }
    }

    /// <param name="stdout">Claude Code's stdout; null or unreadable when it crashed or timed out.</param>
    /// <param name="failure">A failure the host already knows about (a timeout).</param>
    /// <param name="reportedCostUsd">Claude Code's own API-equivalent figure, kept for comparison with ours.</param>
    public static AgentRun ToRun(string variant, string taskId, int trial, string? stdout, string? stderr, ClaudeCodeLog? log,
        double milliseconds, string? failure, out decimal reportedCostUsd)
    {
        var result = Read(stdout, stderr, "main", milliseconds);
        reportedCostUsd = result.ReportedCostUsd;
        failure ??= result.Error;
        if (failure is null && log?.Answer is null) failure = "finished without submit_answer";
        var calls = result.Calls.Concat(log?.SubagentCalls ?? []).ToList();
        return new AgentRun(variant + "@cc", taskId, trial, log?.Answer, log?.Notes, failure, calls, log?.ApiCalls ?? [], milliseconds, result.Text);
    }
}
