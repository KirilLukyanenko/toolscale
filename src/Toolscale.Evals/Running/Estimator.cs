using System.Globalization;
using System.Text;
using Toolscale.Evals.Scoring;

namespace Toolscale.Evals.Running;

/// <summary>What one variant puts in front of the model on every request, and how many requests a run takes.</summary>
/// <param name="PrefixTokens">System prompt plus loaded tool definitions (deferred tools excluded).</param>
/// <param name="StepsPerRun">Assumed model requests per run, subagents included.</param>
public sealed record VariantProfile(string Variant, int PrefixTokens, double StepsPerRun);

public sealed record VariantEstimate(string Variant, int PrefixTokens, double StepsPerRun, long CacheWrite, long CacheRead, long Output, decimal UsdPerRun);

/// <summary>
/// Offline cost estimate before a paid run (ADR-0009). Deliberately simple and on the high side: the first request of
/// every run writes the prefix to the cache, later requests read the prefix and the conversation so far, and every
/// step adds one tool result and one model turn. A pilot run replaces these assumptions with measured numbers.
/// </summary>
public static class Estimator
{
    /// <summary>Average shaped tool result, tokens (ResponseShaper caps at 16K characters).</summary>
    public const int ToolResultTokens = 1_500;

    /// <summary>Average model turn including adaptive thinking at medium effort, tokens.</summary>
    public const int OutputTokensPerStep = 400;

    /// <summary>Rough characters per token for JSON schemas and English prose.</summary>
    public const double CharsPerToken = 3.5;

    public static int Tokens(int chars) => (int)Math.Ceiling(chars / CharsPerToken);

    public static VariantEstimate Estimate(VariantProfile v, Pricing pricing, string model)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(v.StepsPerRun));
        long write = v.PrefixTokens, read = 0, output = 0, conversation = 200;
        for (var i = 1; i <= steps; i++)
        {
            if (i > 1) read += v.PrefixTokens + conversation;
            var added = ToolResultTokens + OutputTokensPerStep;
            write += added;
            conversation += added;
            output += OutputTokensPerStep;
        }

        var usd = pricing.Cost(model, 0, write, read, output);
        return new VariantEstimate(v.Variant, v.PrefixTokens, v.StepsPerRun, write, read, output, usd);
    }

    public static string Markdown(IReadOnlyList<VariantEstimate> estimates, string model, int tasks, int trials)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(string.Create(inv, $"Estimate for {model}, {tasks} tasks × {trials} trials (assumes {ToolResultTokens} tokens per tool result, {OutputTokensPerStep} output tokens per step):"));
        sb.AppendLine("| Variant | Prefix tok | Steps/run | Cache write/run | Cache read/run | Output/run | $/run | $ total |");
        sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var e in estimates)
            sb.AppendLine(string.Create(inv,
                $"| {e.Variant} | {e.PrefixTokens:N0} | {e.StepsPerRun:F0} | {e.CacheWrite:N0} | {e.CacheRead:N0} | {e.Output:N0} | {e.UsdPerRun:F3} | {e.UsdPerRun * tasks * trials:F2} |"));
        sb.AppendLine(string.Create(inv, $"Total: ${estimates.Sum(e => e.UsdPerRun) * tasks * trials:F2} for {estimates.Count * tasks * trials} runs."));
        return sb.ToString();
    }
}
