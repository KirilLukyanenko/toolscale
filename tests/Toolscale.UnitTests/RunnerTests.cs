using Toolscale.Agents;
using Toolscale.Agents.Variants;
using Toolscale.Evals.Running;
using Toolscale.Evals.Scoring;
using Toolscale.Evals.Tasks;

namespace Toolscale.UnitTests;

public class RunnerTests
{
    private static readonly AgentSettings Settings = new() { FixtureOrg = "acme" };

    private static readonly EvalTask Labels = new("t1", "common", ["issues"], AnswerKind.Set, "Which labels does acme/web have?",
        [["issues/list-labels-for-repo"]]);

    private static readonly Dictionary<string, Expected> Truth = new() { ["t1"] = Expected.Set(["bug", "docs"]) };

    private static readonly Pricing Prices = new(new Dictionary<string, ModelPrice>
    {
        ["claude-opus-5-5"] = new(4m, 5m, 0.2m, 20m),
    });

    private static readonly FakeGateway Gateway = new(new() { ["issues/list-labels-for-repo"] = """[{"name":"bug"},{"name":"docs"}]""" });

    /// <summary>A model that solves the task on odd trials and answers wrong on even ones.</summary>
    private static ScriptedChatClient Model(bool right) => new(
        _ => ScriptedChatClient.Call("call_operation", new { operation_id = "issues/list-labels-for-repo", arguments = new { owner = "acme", repo = "web" } }),
        _ => ScriptedChatClient.Call("submit_answer", new { answer = right ? new[] { "bug", "docs" } : ["bug"] }));

    private sealed class AlternatingVariant : IAgentVariant
    {
        public string Name => "2a-search";

        public Task<AgentRun> RunAsync(AgentTask task, int trial, CancellationToken ct) =>
            new ToolSearchVariant(Model(trial % 2 == 1), Gateway, CatalogFixture.Catalog, Settings).RunAsync(task, trial, ct);
    }

    [Fact]
    public async Task Runner_scores_writes_jsonl_and_summarizes()
    {
        var dir = Directory.CreateTempSubdirectory("toolscale-runs-").FullName;
        var lines = new List<string>();
        var runner = new EvalRunner(Prices, Truth, dir, lines.Add);

        var records = await runner.RunAsync(new RunPlan("r1", "claude-opus-5-5", [new AlternatingVariant()], [Labels], 4, 2, 10m), CancellationToken.None);

        Assert.Equal(4, records.Count);
        Assert.Equal(2, records.Count(r => r.Success));
        Assert.All(records, r => Assert.Equal(1.0, r.ToolRecall));
        Assert.All(records, r => Assert.Equal(["issues/list-labels-for-repo"], r.Operations));
        Assert.All(records.Where(r => !r.Success), r => Assert.Equal(2.0 / 3, r.F1, 3));
        // 2 requests × (300 uncached × $4 + 100 write × $5 + 600 read × $0.2 + 50 out × $20) per million.
        Assert.All(records, r => Assert.Equal(2 * (300 * 4m + 100 * 5m + 600 * 0.2m + 50 * 20m) / 1_000_000m, r.CostUsd));

        var read = EvalRunner.Read(Path.Combine(dir, "r1", "runs.jsonl"));
        Assert.Equal(4, read.Count);
        Assert.Equal(4, lines.Count);

        var summary = Assert.Single(Report.Summarize(read));
        Assert.Equal(0.5, summary.Success);
        Assert.Equal(0, summary.PassAtTrials);          // pass^4 with 2 of 4 successes
        Assert.Equal(4, summary.Trials);
        Assert.Equal(2, summary.MeanSteps);
        Assert.Equal(0.5, summary.SuccessByTier["common"]);
        Assert.Contains("| 2a-search | 50% | 0% |", Report.Markdown([summary], "title"));
    }

    [Fact]
    public async Task Runner_stops_starting_runs_at_the_cap()
    {
        var dir = Directory.CreateTempSubdirectory("toolscale-runs-").FullName;
        var runner = new EvalRunner(Prices, Truth, dir);

        var records = await runner.RunAsync(new RunPlan("r2", "claude-opus-5-5", [new AlternatingVariant()], [Labels], 10, 1, 0.001m), CancellationToken.None);

        Assert.True(records.Count < 10);
        Assert.True(records.Count >= 1);
    }

    [Fact]
    public void Readme_results_are_replaced_between_markers()
    {
        var file = Path.GetTempFileName();
        File.WriteAllText(file, $"# x\n{Report.StartMarker}\nold\n{Report.EndMarker}\ntail\n");
        Report.UpdateReadme(file, "| new |\n");
        Assert.Equal($"# x\n{Report.StartMarker}\n| new |\n{Report.EndMarker}\ntail\n", File.ReadAllText(file));
    }

    [Fact]
    public void Price_table_skips_notes_and_knows_every_default_model()
    {
        var prices = Pricing.Load(Path.Combine(Toolscale.Core.Catalog.RepoPaths.Root(), "evals", "prices.json"));
        Assert.Contains(Settings.Model, prices.Models);
        Assert.DoesNotContain(prices.Models, m => m.StartsWith('_'));
        Assert.Equal(20m, prices.For("claude-opus-5-5").Output);
    }

    [Fact]
    public void Estimate_grows_with_prefix_and_steps()
    {
        var small = Estimator.Estimate(new VariantProfile("a", 1_000, 4), Prices, "claude-opus-5-5");
        var big = Estimator.Estimate(new VariantProfile("b", 100_000, 4), Prices, "claude-opus-5-5");
        var longer = Estimator.Estimate(new VariantProfile("c", 1_000, 8), Prices, "claude-opus-5-5");
        Assert.True(big.UsdPerRun > small.UsdPerRun * 5);
        Assert.True(longer.UsdPerRun > small.UsdPerRun);
        Assert.Equal(4 * Estimator.OutputTokensPerStep, small.Output);
    }
}
