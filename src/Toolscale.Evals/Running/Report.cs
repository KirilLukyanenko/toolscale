using System.Globalization;
using System.Text;
using Toolscale.Evals.Scoring;

namespace Toolscale.Evals.Running;

public sealed record VariantSummary(
    string Variant,
    int Runs,
    int Tasks,
    int Trials,
    double Success,
    double PassAtTrials,
    double MeanF1,
    double ToolRecall,
    double ToolPrecision,
    double MeanSteps,
    double MeanInputTokens,
    double MeanCacheReadShare,
    double MeanOutputTokens,
    double P50Seconds,
    double P95Seconds,
    decimal MeanCostUsd,
    decimal CostPerSuccessUsd,
    IReadOnlyDictionary<string, double> SuccessByTier);

/// <summary>Turns run records into the README table (ADR-0008).</summary>
public static class Report
{
    public const string StartMarker = "<!-- results:start -->";
    public const string EndMarker = "<!-- results:end -->";

    public static IReadOnlyList<VariantSummary> Summarize(IReadOnlyList<RunRecord> records) =>
        records.GroupBy(r => r.Variant).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var runs = g.ToList();
            var byTask = runs.GroupBy(r => r.TaskId).ToList();
            var trials = byTask.Min(t => t.Count());
            var input = runs.Select(r => (double)(r.UncachedInputTokens + r.CacheReadTokens + r.CacheWriteTokens)).ToList();
            var successes = runs.Count(r => r.Success);
            var cost = runs.Sum(r => r.CostUsd);
            return new VariantSummary(
                Variant: g.Key,
                Runs: runs.Count,
                Tasks: byTask.Count,
                Trials: trials,
                Success: (double)successes / runs.Count,
                PassAtTrials: byTask.Average(t => Metrics.PassHatK(t.Take(trials).Count(r => r.Success), trials, trials)),
                MeanF1: runs.Average(r => r.F1),
                ToolRecall: runs.Average(r => r.ToolRecall),
                ToolPrecision: runs.Where(r => r.ApiCalls > 0).Select(r => r.ToolPrecision).DefaultIfEmpty(0).Average(),
                MeanSteps: runs.Average(r => r.Steps),
                MeanInputTokens: input.Average(),
                MeanCacheReadShare: runs.Select(r => r.UncachedInputTokens + r.CacheReadTokens + r.CacheWriteTokens is var all and > 0 ? (double)r.CacheReadTokens / all : 0).Average(),
                MeanOutputTokens: runs.Average(r => r.OutputTokens),
                P50Seconds: Metrics.Percentile(runs.Select(r => r.Milliseconds / 1000), 0.5),
                P95Seconds: Metrics.Percentile(runs.Select(r => r.Milliseconds / 1000), 0.95),
                MeanCostUsd: cost / runs.Count,
                CostPerSuccessUsd: successes == 0 ? 0 : cost / successes,
                SuccessByTier: runs.GroupBy(r => r.Tier).ToDictionary(t => t.Key, t => (double)t.Count(r => r.Success) / t.Count()));
        }).ToList();

    public static string Markdown(IReadOnlyList<VariantSummary> summaries, string title)
    {
        var inv = CultureInfo.InvariantCulture;
        var tiers = summaries.SelectMany(s => s.SuccessByTier.Keys).Distinct().Order().ToList();
        var k = summaries.Count == 0 ? 0 : summaries.Min(s => s.Trials);
        var sb = new StringBuilder();
        sb.AppendLine(title).AppendLine();
        sb.AppendLine($"| Variant | Success | pass^{k} | F1 | {string.Join(" | ", tiers.Select(t => $"Success {t}"))} | Tool recall | Tool precision | Steps | Input tok | Cache read | Output tok | p50 s | p95 s | $/run | $/success |");
        sb.AppendLine($"|---|---:|---:|---:|{string.Concat(tiers.Select(_ => "---:|"))}---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var s in summaries)
        {
            var tierCells = string.Join(" | ", tiers.Select(t => s.SuccessByTier.TryGetValue(t, out var v) ? Pct(v) : "–"));
            sb.AppendLine(string.Create(inv,
                $"| {s.Variant} | {Pct(s.Success)} | {Pct(s.PassAtTrials)} | {s.MeanF1:F2} | {tierCells} | {Pct(s.ToolRecall)} | {Pct(s.ToolPrecision)} | " +
                $"{s.MeanSteps:F1} | {s.MeanInputTokens:N0} | {Pct(s.MeanCacheReadShare)} | {s.MeanOutputTokens:N0} | {s.P50Seconds:F1} | {s.P95Seconds:F1} | " +
                $"{s.MeanCostUsd:F4} | {s.CostPerSuccessUsd:F4} |"));
        }

        return sb.ToString();

        string Pct(double v) => (v * 100).ToString("F0", inv) + "%";
    }

    /// <summary>
    /// Every task a variant missed at least once: how often, and why in the scorer's or the run's words. Written next to
    /// the summary as failures.md, so a reader can check each miss without opening runs.jsonl.
    /// </summary>
    public static string Failures(IReadOnlyList<RunRecord> records, string title)
    {
        var sb = new StringBuilder();
        sb.AppendLine(title).AppendLine();
        foreach (var variant in records.GroupBy(r => r.Variant).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var missed = variant.GroupBy(r => r.TaskId).Where(t => t.Any(r => !r.Success)).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
            var runs = variant.Count();
            sb.AppendLine($"## {variant.Key}").AppendLine();
            if (missed.Count == 0)
            {
                sb.AppendLine($"No misses in {runs} runs.").AppendLine();
                continue;
            }

            sb.AppendLine($"{variant.Count(r => !r.Success)} of {runs} runs missed, on {missed.Count} tasks.").AppendLine();
            sb.AppendLine("| Task | Tier | Missed | Why |");
            sb.AppendLine("|---|---|---:|---|");
            foreach (var task in missed)
            {
                var why = task.Where(r => !r.Success).Select(r => Shorten(r.Failure ?? r.Reason ?? "")).Distinct().ToList();
                sb.AppendLine($"| {task.Key} | {task.First().Tier} | {task.Count(r => !r.Success)}/{task.Count()} | " +
                              $"{why[0]}{(why.Count > 1 ? $" <i>(+{why.Count - 1} other wording{(why.Count > 2 ? "s" : "")})</i>" : "")} |");
            }

            sb.AppendLine();
        }

        return sb.ToString();

        static string Shorten(string s)
        {
            // Reasons quote JSON-escaped answers; quotes read better as quotes.
            s = s.ReplaceLineEndings(" ").Replace("\\u0027", "'", StringComparison.Ordinal).Replace("\\u0022", "\"", StringComparison.Ordinal)
                .Replace("|", "\\|", StringComparison.Ordinal);
            return s.Length > 160 ? s[..157] + "..." : s;
        }
    }

    /// <summary>Replaces the text between the results markers in README.md.</summary>
    public static void UpdateReadme(string readmePath, string markdown)
    {
        var text = File.ReadAllText(readmePath);
        var start = text.IndexOf(StartMarker, StringComparison.Ordinal);
        var end = text.IndexOf(EndMarker, StringComparison.Ordinal);
        if (start < 0 || end < start) throw new InvalidOperationException("README.md has no results markers.");
        File.WriteAllText(readmePath, text[..(start + StartMarker.Length)] + "\n" + markdown.TrimEnd() + "\n" + text[end..]);
    }

    /// <summary>Appends one line to evals/budget.md for a finished run.</summary>
    public static void AppendBudget(string budgetPath, string runId, string model, IReadOnlyList<RunRecord> records, int tasks, int trials, string approved)
    {
        var inv = CultureInfo.InvariantCulture;
        var variants = string.Join(", ", records.Select(r => r.Variant).Distinct().Order());
        var line = string.Create(inv,
            $"| {runId} | {DateTime.UtcNow:yyyy-MM-dd} | {model} | {variants} | {tasks} × {trials} ({records.Count} runs) | " +
            $"{records.Sum(r => r.UncachedInputTokens + r.CacheWriteTokens):N0} | {records.Sum(r => r.CacheReadTokens):N0} | {records.Sum(r => r.OutputTokens):N0} | " +
            $"{records.Sum(r => r.CostUsd):F2} | {approved} |");
        File.AppendAllText(budgetPath, line + "\n");
    }
}
