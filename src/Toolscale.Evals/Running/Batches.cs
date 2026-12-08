using Toolscale.Evals.Tasks;

namespace Toolscale.Evals.Running;

/// <summary>One run id filled in several batches: which jobs a batch still has to run.</summary>
public static class Batches
{
    public sealed record Job(int Trial, EvalTask Task, string Variant);

    /// <summary>
    /// Every (trial, task, variant) up to <paramref name="trials"/>, trial-major with variants interleaved like
    /// <see cref="EvalRunner"/>, minus the ones already recorded in <paramref name="done"/>.
    /// </summary>
    /// <param name="label">Suffix the records carry after the variant name, such as <c>@cc</c>.</param>
    public static IReadOnlyList<Job> Pending(IReadOnlyList<string> variants, IReadOnlyList<EvalTask> tasks, int trials,
        IEnumerable<RunRecord> done, string label = "")
    {
        var have = done.Select(r => (r.Variant, r.TaskId, r.Trial)).ToHashSet();
        return (from trial in Enumerable.Range(1, trials)
                from task in tasks
                from variant in variants
                where !have.Contains((variant + label, task.Id, trial))
                select new Job(trial, task, variant)).ToList();
    }
}
