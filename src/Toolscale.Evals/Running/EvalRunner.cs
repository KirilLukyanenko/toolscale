using System.Text.Json;
using Toolscale.Agents;
using Toolscale.Evals.Scoring;
using Toolscale.Evals.Tasks;

namespace Toolscale.Evals.Running;

public sealed record RunPlan(
    string RunId,
    string Model,
    IReadOnlyList<IAgentVariant> Variants,
    IReadOnlyList<EvalTask> Tasks,
    int Trials,
    int Parallelism,
    decimal MaxUsd);

/// <summary>
/// Runs every variant on every task, <see cref="RunPlan.Trials"/> times, scores each run and writes one JSON line per
/// run. Stops starting new runs once the spend passes <see cref="RunPlan.MaxUsd"/> (ADR-0009).
/// </summary>
public sealed class EvalRunner(Pricing pricing, IReadOnlyDictionary<string, Expected> truth, string runsDirectory, Action<string>? log = null)
{
    private static readonly JsonSerializerOptions JsonLines = new() { WriteIndented = false };

    public async Task<IReadOnlyList<RunRecord>> RunAsync(RunPlan plan, CancellationToken ct)
    {
        var dir = Path.Combine(runsDirectory, plan.RunId);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "runs.jsonl");
        var records = new List<RunRecord>();
        var gate = new Lock();
        decimal spent = 0;
        var stopped = false;

        // Trial-major order, variants interleaved: a slow API hour or a rate limit hits every variant alike.
        var jobs = (from trial in Enumerable.Range(1, plan.Trials)
                    from task in plan.Tasks
                    from variant in plan.Variants
                    select (trial, task, variant)).ToList();

        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = plan.Parallelism, CancellationToken = ct }, async (job, token) =>
        {
            lock (gate)
                if (spent >= plan.MaxUsd)
                {
                    stopped = true;
                    return;
                }

            var (trial, task, variant) = job;
            var run = await variant.RunAsync(new AgentTask(task.Id, task.Prompt), trial, token);
            var record = Record(plan.RunId, plan.Model, task, run);
            lock (gate)
            {
                spent += record.CostUsd;
                records.Add(record);
                File.AppendAllText(file, JsonSerializer.Serialize(record, JsonLines) + "\n");

                // Inside the lock: one line at a time, and the logger need not be thread-safe.
                log?.Invoke($"{record.Variant,-17} {record.TaskId} t{record.Trial} {(record.Success ? "ok  " : "FAIL")} " +
                            $"steps {record.Steps,2} ${record.CostUsd:F4} {record.Milliseconds / 1000:F1}s total ${spent:F2}" +
                            (record.Success ? "" : $"  {record.Failure ?? record.Reason}"));
            }
        });

        if (stopped) log?.Invoke($"Stopped: spend ${spent:F2} reached the cap of ${plan.MaxUsd:F2}. {jobs.Count - records.Count} runs not started.");
        return records;
    }

    /// <summary>Scores one finished run. Also used for runs made outside this process (the LangGraph twin).</summary>
    public RunRecord Record(string runId, string model, EvalTask task, AgentRun run)
    {
        var score = Scorer.Score(task, truth[task.Id], run.Answer);
        var selection = Metrics.Selection(task, run.ApiCalls);
        return new RunRecord(
            RunId: runId,
            Model: model,
            Variant: run.Variant,
            TaskId: task.Id,
            Tier: task.Tier,
            Trial: run.Trial,
            Success: run.Failure is null && score.Success,
            F1: run.Failure is null ? score.F1 : 0,
            Reason: score.Reason,
            Failure: run.Failure,
            Answer: run.Answer,
            Steps: run.Steps,
            UncachedInputTokens: run.UncachedInputTokens,
            CacheReadTokens: run.CacheReadTokens,
            CacheWriteTokens: run.CacheWriteTokens,
            OutputTokens: run.OutputTokens,
            CostUsd: pricing.Cost(model, run),
            Milliseconds: run.Milliseconds,
            ApiCalls: run.ApiCalls.Count,
            Operations: run.ApiCalls.Select(c => c.OperationId).Distinct().ToList(),
            ToolRecall: selection.Recall,
            ToolPrecision: selection.Precision,
            Agents: run.ModelCalls.Select(c => c.Agent).Distinct().ToList());
    }

    public static IReadOnlyList<RunRecord> Read(string runsJsonl) =>
        File.ReadLines(runsJsonl).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<RunRecord>(l)!).ToList();
}
