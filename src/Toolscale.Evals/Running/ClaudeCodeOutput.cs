using System.Text.Json;
using Toolscale.Agents;
using Toolscale.Core.GitHub;

namespace Toolscale.Evals.Running;

/// <summary>What the MCP bridge records during one Claude Code run: the submitted answer and every GitHub call.</summary>
public sealed record ClaudeCodeLog(JsonElement? Answer, string? Notes, IReadOnlyList<CallRecord> ApiCalls);

/// <summary>Turns the JSON that <c>claude -p --output-format json</c> prints, plus the bridge's log, into an <see cref="AgentRun"/>.</summary>
public static class ClaudeCodeOutput
{
    /// <summary>
    /// True when the run failed before the model did anything: no tokens and no GitHub call. That is a usage limit, a
    /// login problem or a crash, not an answer, so the eval does not score it.
    /// </summary>
    public static bool ModelNeverRan(AgentRun run) =>
        run.Failure is not null && run.ApiCalls.Count == 0 && run.ModelCalls.Sum(c => c.InputTokens + c.OutputTokens) == 0;

    /// <param name="stdout">Claude Code's stdout; null or unreadable when it crashed or timed out.</param>
    /// <param name="failure">A failure the host already knows about (a timeout).</param>
    /// <param name="reportedCostUsd">Claude Code's own API-equivalent figure, kept for comparison with ours.</param>
    public static AgentRun ToRun(string variant, string taskId, int trial, string? stdout, string? stderr, ClaudeCodeLog? log,
        double milliseconds, string? failure, out decimal reportedCostUsd)
    {
        reportedCostUsd = 0;
        var calls = new List<ModelCall>();
        string? text = null;
        try
        {
            var json = JsonDocument.Parse(stdout ?? "").RootElement;
            var turns = json.TryGetProperty("num_turns", out var nt) && nt.ValueKind == JsonValueKind.Number ? Math.Max(1, nt.GetInt32()) : 1;
            if (json.TryGetProperty("usage", out var u))
            {
                long L(string n) => u.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                // Claude Code reports usage per run, not per request: the totals go on the first turn, the others only count as steps.
                calls.Add(new ModelCall("main", L("input_tokens") + L("cache_read_input_tokens") + L("cache_creation_input_tokens"),
                    L("cache_read_input_tokens"), L("cache_creation_input_tokens"), L("output_tokens"), milliseconds, 0, null));
                for (var i = 1; i < turns; i++) calls.Add(new ModelCall("main", 0, 0, 0, 0, 0, 0, null));
            }

            if (json.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number) reportedCostUsd = c.GetDecimal();
            text = json.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            if (json.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                failure ??= "claude: " + (json.TryGetProperty("subtype", out var st) ? st.GetString() : text);
        }
        catch (JsonException)
        {
            var detail = (stderr ?? "").Trim();
            failure ??= "claude output unreadable" + (detail.Length == 0 ? "" : ": " + (detail.Length > 300 ? detail[..300] : detail));
        }

        if (failure is null && log?.Answer is null) failure = "finished without submit_answer";
        return new AgentRun(variant + "@cc", taskId, trial, log?.Answer, log?.Notes, failure, calls, log?.ApiCalls ?? [], milliseconds, text);
    }
}
