using Toolscale.Core.Catalog;

namespace Toolscale.Cli;

public static class Commands
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0) return Usage();
        var rest = args[1..];
        switch (args[0])
        {
            case "catalog": return Catalog();
            case "search": return Search(string.Join(' ', rest));
            case "tasks": return Tasks();
            default: return await Task.FromResult(Usage());
        }
    }

    private static OperationCatalog LoadCatalog() => OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile));

    private static int Catalog()
    {
        var catalog = LoadCatalog();
        Console.WriteLine($"GitHub REST API {catalog.ApiVersion}: {catalog.All.Count} operations, {catalog.ReadOnly.Count()} GET");
        Console.WriteLine("| Domain | GET operations | Tool definitions (chars) |");
        Console.WriteLine("|---|---:|---:|");
        foreach (var group in catalog.ReadOnly.GroupBy(o => o.Domain).OrderByDescending(g => g.Count()))
        {
            var chars = group.Sum(o => OperationText.ToolDescription(o).Length + OperationText.InputSchema(o).GetRawText().Length + o.ToolName.Length);
            Console.WriteLine($"| {group.Key} | {group.Count()} | {chars:N0} |");
        }

        var all = catalog.ReadOnly.Sum(o => OperationText.ToolDescription(o).Length + OperationText.InputSchema(o).GetRawText().Length + o.ToolName.Length);
        Console.WriteLine($"| all | {catalog.ReadOnly.Count()} | {all:N0} |");
        return 0;
    }

    private static int Search(string query)
    {
        var index = OperationText.BuildIndex(LoadCatalog().ReadOnly);
        foreach (var (op, score) in index.Search(query, 10))
            Console.WriteLine($"{score,6:F2}  {op.Id,-55} {op.Signature}");
        return 0;
    }

    private static int Tasks()
    {
        var spec = Toolscale.Evals.Fixture.FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"));
        var tasks = Toolscale.Evals.Tasks.EvalTask.Load(RepoPaths.Resolve("evals/tasks/tasks.yaml"), spec.Org);
        var truth = Toolscale.Evals.Tasks.Oracles.Compute(spec);
        foreach (var t in tasks)
            Console.WriteLine($"{t.Id} {t.Tier,-12} {t.Answer,-7} {System.Text.Json.JsonSerializer.Serialize(truth[t.Id].Value)}  <- {t.Prompt}");
        Console.WriteLine($"{tasks.Count} tasks: {string.Join(", ", tasks.GroupBy(t => t.Tier).Select(g => $"{g.Count()} {g.Key}"))}");
        return 0;
    }

    private static int Usage()
    {
        Console.WriteLine("""
            toolscale <command>
              catalog                 operation counts and tool-definition sizes per domain
              search <words>          BM25 search over the GET operations
              tasks                   every task with its expected answer, computed from the fixture
            """);
        return 1;
    }
}
