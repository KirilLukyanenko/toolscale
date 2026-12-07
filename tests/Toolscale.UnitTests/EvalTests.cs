using System.Text.Json;
using Toolscale.Core.Catalog;
using Toolscale.Evals.Fixture;
using Toolscale.Evals.Scoring;
using Toolscale.Evals.Tasks;

namespace Toolscale.UnitTests;

public class EvalTests(ITestOutputHelper output)
{
    private static readonly FixtureSpec Spec = FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"));
    private static readonly IReadOnlyList<EvalTask> Tasks = EvalTask.Load(RepoPaths.Resolve("evals/tasks/tasks.yaml"), Spec.Org);
    private static readonly IReadOnlyDictionary<string, Expected> Truth = Oracles.Compute(Spec);

    [Fact]
    public void Every_task_has_an_oracle_and_every_oracle_a_task()
    {
        Assert.True(Tasks.Count >= 50, $"only {Tasks.Count} tasks");
        Assert.Equal(Tasks.Select(t => t.Id).Order(), Truth.Keys.Order());
        foreach (var t in Tasks)
            output.WriteLine($"{t.Id} {t.Tier,-12} {JsonSerializer.Serialize(Truth[t.Id].Value)}");
    }

    [Fact]
    public void Required_operations_exist_and_are_reads()
    {
        foreach (var op in Tasks.SelectMany(t => t.Required).SelectMany(g => g))
            Assert.True(CatalogFixture.Catalog.FindById(op) is { IsReadOnly: true }, $"{op} is not a GET operation in the catalog");
    }

    [Fact]
    public void Answer_kinds_match_the_expected_values()
    {
        foreach (var t in Tasks)
        {
            var v = Truth[t.Id].Value;
            var ok = t.Answer switch
            {
                AnswerKind.Set => v is IEnumerable<object> list && list.Any(),
                AnswerKind.Number => v is int,
                AnswerKind.Boolean => v is bool,
                _ => v is string { Length: > 0 },
            };
            Assert.True(ok, $"{t.Id}: {t.Answer} vs {v}");
        }
    }

    [Theory]
    [InlineData("c06", "[2,3,4,5,7,8,9]", true)]
    [InlineData("c06", "[\"#2\",\"#3\",\"#4\",\"#5\",\"#7\",\"#8\",\"#9\"]", true)]
    [InlineData("c06", "[2,3,4]", false)]
    [InlineData("c07", "3", true)]
    [InlineData("c07", "\"3\"", true)]
    [InlineData("c07", "0", false)]
    [InlineData("c15", "true", true)]
    [InlineData("c15", "\"yes\"", true)]
    [InlineData("c05", "\"apache-2.0\"", true)]
    [InlineData("l06", "\"admin\"", true)]
    [InlineData("c03", "\"dotnet, rest-api, inventory\"", true)]
    public void Scores_answers(string id, string json, bool success)
    {
        var task = Tasks.Single(t => t.Id == id);
        var score = Scorer.Score(task, Truth[id], JsonDocument.Parse(json).RootElement);
        Assert.Equal(success, score.Success);
    }

    [Fact]
    public void Set_scores_give_partial_credit()
    {
        var task = Tasks.Single(t => t.Id == "c06");
        var score = Scorer.Score(task, Truth["c06"], JsonDocument.Parse("[2,3,4,5,7,8,9,11]").RootElement);
        Assert.False(score.Success);
        Assert.Equal(1, score.Recall);
        Assert.Equal(7.0 / 8, score.Precision, 3);
    }

    [Theory]
    [InlineData(5, 5, 5, 1.0)]
    [InlineData(4, 5, 5, 0.0)]
    [InlineData(4, 5, 1, 0.8)]
    [InlineData(4, 5, 2, 0.6)]
    [InlineData(3, 5, 2, 0.3)]
    public void Pass_hat_k_matches_tau_bench(int c, int n, int k, double expected) =>
        Assert.Equal(expected, Metrics.PassHatK(c, n, k), 6);

    [Fact]
    public void Tool_selection_reads_the_gateway_log()
    {
        var task = Tasks.Single(t => t.Id == "m01");
        var calls = new[]
        {
            new Toolscale.Core.GitHub.CallRecord("pulls/list", "/x", 200, 10, 1, false, null),
            new Toolscale.Core.GitHub.CallRecord("repos/get", "/y", 200, 10, 1, false, null),
        };
        var s = Metrics.Selection(task, calls);
        Assert.Equal(0.5, s.Recall);
        Assert.Equal(0.5, s.Precision);
    }
}
