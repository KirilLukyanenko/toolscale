using Toolscale.Core.GitHub;
using Toolscale.Evals.Tasks;

namespace Toolscale.Evals.Scoring;

public sealed record ToolSelection(double Recall, double Precision, int Calls);

public static class Metrics
{
    /// <summary>
    /// Recall: share of required operation groups the run called at least one member of.
    /// Precision: share of the run's API calls that hit an operation listed anywhere in the task's requirements.
    /// Both come from the gateway log, so code mode is measured the same way as tool calling.
    /// </summary>
    public static ToolSelection Selection(EvalTask task, IReadOnlyList<CallRecord> calls)
    {
        var called = calls.Where(c => c.Error is null).Select(c => c.OperationId).ToHashSet(StringComparer.Ordinal);
        var recall = task.Required.Count == 0 ? 1 : (double)task.Required.Count(group => group.Any(called.Contains)) / task.Required.Count;
        var relevant = task.Required.SelectMany(g => g).ToHashSet(StringComparer.Ordinal);
        var precision = calls.Count == 0 ? 0 : (double)calls.Count(c => relevant.Contains(c.OperationId)) / calls.Count;
        return new(recall, precision, calls.Count);
    }

    /// <summary>τ-bench pass^k for one task: the chance that k trials drawn from n all succeed, C(c,k)/C(n,k).</summary>
    public static double PassHatK(int successes, int trials, int k)
    {
        if (k > trials) throw new ArgumentOutOfRangeException(nameof(k), "k must not exceed the number of trials.");
        if (successes < k) return 0;
        double result = 1;
        for (var i = 0; i < k; i++) result *= (double)(successes - i) / (trials - i);
        return result;
    }

    public static double Percentile(IEnumerable<double> values, double p)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return 0;
        var rank = p * (sorted.Length - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }
}
