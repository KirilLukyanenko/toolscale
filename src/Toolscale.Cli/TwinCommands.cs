using System.IO.Compression;
using System.Text.Json;
using Toolscale.Agents;
using Toolscale.Agents.Variants;
using Toolscale.Core.Catalog;
using Toolscale.Evals.Fixture;
using Toolscale.Evals.Running;
using Toolscale.Evals.Scoring;
using Toolscale.Evals.Tasks;

namespace Toolscale.Cli;

/// <summary>
/// The C# side of the LangGraph twin (ADR-0010): <c>export-twin</c> hands it the same operation texts, system prompt
/// and tasks as variant 2a; <c>import</c> scores its runs with the same scorer, prices and budget log.
/// </summary>
public static class TwinCommands
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static int Export(Args a)
    {
        var dir = RepoPaths.Resolve(a.Get("out") ?? "python/langgraph-twin/data");
        Directory.CreateDirectory(dir);
        var catalog = OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile));

        var operations = catalog.ReadOnly.Select(op => new
        {
            id = op.Id,
            method = op.Method,
            path = op.PathTemplate,
            summary = op.Summary,
            index = OperationText.ForIndex(op),
            describe = OperationText.Describe(op),
            @params = op.Parameters.Where(p => p.In is "path" or "query").Select(p => new { name = p.Name, @in = p.In, required = p.Required }),
        }).ToList();
        using (var file = File.Create(Path.Combine(dir, "operations.json.gz")))
        using (var gz = new GZipStream(file, CompressionLevel.SmallestSize))
            JsonSerializer.Serialize(gz, operations);

        // The organization stays a placeholder: the twin fills it in, like the C# runner does.
        var settings = new AgentSettings { FixtureOrg = "{org}" };
        var variant = new ToolSearchVariant(new EvalCommands.OfflineChatClient(), new EvalCommands.OfflineGateway(), catalog, settings);
        File.WriteAllText(Path.Combine(dir, "prompt.md"), variant.Instructions.ReplaceLineEndings("\n") + "\n");

        var tasks = EvalTask.Load(RepoPaths.Resolve("evals/tasks/tasks.yaml"), "{org}")
            .Select(t => new { id = t.Id, tier = t.Tier, prompt = t.Prompt });
        File.WriteAllText(Path.Combine(dir, "tasks.json"), JsonSerializer.Serialize(tasks, Indented) + "\n");
        Console.WriteLine($"Exported {operations.Count} operations, the 2a prompt and the tasks to {dir}");
        return 0;
    }

    public static int Import(Args a, IReadOnlyList<string> positional)
    {
        if (positional.Count < 2 || a.Get("model") is not { } model || a.Get("approved") is not { } approved)
        {
            Console.Error.WriteLine("toolscale import <run-id> <agent-runs.jsonl> --model <model> --approved \"<who, when, budget>\"");
            return 1;
        }

        var (runId, source) = (positional[0], positional[1]);
        var spec = FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"), a.Get("org"));
        var tasks = EvalTask.Load(RepoPaths.Resolve("evals/tasks/tasks.yaml"), spec.Org).ToDictionary(t => t.Id);
        var runsDir = RepoPaths.Resolve("evals/runs");
        var runner = new EvalRunner(Pricing.Load(RepoPaths.Resolve("evals/prices.json")), Oracles.Compute(spec), runsDir);

        var runs = File.ReadLines(source).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<AgentRun>(l)!).ToList();
        var records = runs.Select(r => runner.Record(runId, model, tasks[r.TaskId], r)).ToList();
        Directory.CreateDirectory(Path.Combine(runsDir, runId));
        File.AppendAllLines(Path.Combine(runsDir, runId, "runs.jsonl"), records.Select(r => JsonSerializer.Serialize(r)));
        Toolscale.Evals.Running.Report.AppendBudget(RepoPaths.Resolve("evals/budget.md"), runId, model, records,
            records.Select(r => r.TaskId).Distinct().Count(), records.Max(r => r.Trial), approved);
        Console.WriteLine($"Imported {records.Count} runs into evals/runs/{runId}: {records.Count(r => r.Success)} succeeded, ${records.Sum(r => r.CostUsd):F2}.");
        return 0;
    }
}
