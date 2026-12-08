using System.Text.Json;
using Anthropic;
using Microsoft.Extensions.AI;
using Toolscale.Agents;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;
using Toolscale.Evals.Fixture;
using Toolscale.Evals.Running;
using Toolscale.Evals.Scoring;
using Toolscale.Evals.Tasks;

namespace Toolscale.Cli;

/// <summary><c>estimate</c>, <c>eval</c> and <c>report</c>: the only commands that can spend money are guarded here.</summary>
public static class EvalCommands
{
    /// <summary>Assumed model requests per run, until a pilot measures them.</summary>
    private static readonly Dictionary<string, double> AssumedSteps = new()
    {
        ["0-all-tools"] = 4,
        ["1-curated"] = 4,
        ["2a-search"] = 7,
        ["2b-native-search"] = 6,
        ["3-router"] = 9,
        ["4-code-mode"] = 5,
    };

    private sealed record Setup(AgentSettings Settings, OperationCatalog Catalog, FixtureSpec Spec, IReadOnlyList<EvalTask> Tasks,
        IReadOnlyDictionary<string, Expected> Truth, IReadOnlyList<string> Variants, int Trials, Pricing Pricing);

    private static Setup Prepare(Args a)
    {
        var spec = FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"), a.Get("org"));
        var settings = new AgentSettings
        {
            Model = a.Get("model") ?? new AgentSettings().Model,
            Effort = a.Get("effort") is { } e ? Enum.Parse<ReasoningEffort>(e, ignoreCase: true) : new AgentSettings().Effort,
            FixtureOrg = spec.Org,
        };
        var all = EvalTask.Load(RepoPaths.Resolve("evals/tasks/tasks.yaml"), spec.Org);
        var ids = a.List("tasks");
        var tier = a.Get("tier");
        IEnumerable<EvalTask> tasks = all;
        if (ids.Count > 0) tasks = tasks.Where(t => ids.Contains(t.Id));
        if (tier is not null) tasks = tasks.Where(t => t.Tier == tier);
        if (a.Get("limit") is { } limit) tasks = tasks.Take(int.Parse(limit));
        var list = tasks.ToList();
        if (list.Count == 0) throw new ArgumentException("No tasks match --tasks/--tier/--limit.");
        var unknown = ids.Except(all.Select(t => t.Id)).ToList();
        if (unknown.Count > 0) throw new ArgumentException($"Unknown task ids: {string.Join(", ", unknown)}");

        return new Setup(settings, OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile)), spec, list,
            Oracles.Compute(spec), Variants.Resolve(a.List("variants")), int.Parse(a.Get("trials") ?? "5"),
            Pricing.Load(RepoPaths.Resolve("evals/prices.json")));
    }

    public static int Estimate(Args a)
    {
        var s = Prepare(a);
        Console.WriteLine(Estimator.Markdown(Estimates(s), s.Settings.Model, s.Tasks.Count, s.Trials));
        return 0;
    }

    private static List<VariantEstimate> Estimates(Setup s)
    {
        var offline = new OfflineChatClient();
        var gateway = new OfflineGateway();
        return s.Variants.Select(name =>
        {
            var variant = Variants.Create(name, offline, gateway, s.Catalog, s.Settings);
            var prefix = name == "3-router"
                ? DomainPrefixChars(s.Catalog) + variant.Instructions.Length
                : variant.Instructions.Length + variant.InspectTools().Sum(ToolChars);
            return Estimator.Estimate(new VariantProfile(name, Estimator.Tokens(prefix), AssumedSteps[name]), s.Pricing, s.Settings.Model);
        }).ToList();
    }

    /// <summary>The router's subagents dominate its cost: average domain tool set.</summary>
    private static int DomainPrefixChars(OperationCatalog catalog) =>
        (int)catalog.ReadOnly.GroupBy(o => o.Domain).Average(g => g.Sum(o =>
            o.ToolName.Length + OperationText.ToolDescription(o).Length + OperationText.InputSchema(o).GetRawText().Length));

    private static int ToolChars(AITool tool) => tool switch
    {
        AIFunction f when f.AdditionalProperties.TryGetValue("DeferLoading", out var d) && d is true => 0,
        AIFunction f => f.Name.Length + (f.Description?.Length ?? 0) + f.JsonSchema.GetRawText().Length,
        _ => 400,
    };

    public static async Task<int> EvalAsync(Args a)
    {
        var s = Prepare(a);
        var estimates = Estimates(s);
        Console.WriteLine(Estimator.Markdown(estimates, s.Settings.Model, s.Tasks.Count, s.Trials));

        // ADR-0009: no paid run without a cap and the owner's recorded approval.
        if (a.Get("max-usd") is not { } maxText || a.Get("approved") is not { } approved)
        {
            Console.Error.WriteLine("Not running: a paid run needs --max-usd <cap> and --approved \"<who, when, budget>\" (the owner's yes).");
            return 2;
        }

        var maxUsd = decimal.Parse(maxText, System.Globalization.CultureInfo.InvariantCulture);
        var token = System.Environment.GetEnvironmentVariable("TOOLSCALE_GITHUB_TOKEN") ?? System.Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (string.IsNullOrEmpty(token))
        {
            Console.Error.WriteLine("Set TOOLSCALE_GITHUB_TOKEN to a read-only fine-grained token for the fixture organization.");
            return 2;
        }

        if (!a.Has("skip-verify") && !await FixtureCommands.VerifyAsync(s.Spec, token))
        {
            Console.Error.WriteLine("Not running: fix the fixture first (toolscale seed), or pass --skip-verify.");
            return 3;
        }

        var runId = a.Get("run-id") ?? $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{s.Settings.Model.Replace("claude-", "", StringComparison.Ordinal)}";
        var runs = RepoPaths.Resolve("evals/runs");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gateway = new HttpGitHubGateway(http, new GitHubOptions
        {
            Token = token,
            AllowedOwners = [s.Spec.Org],
            CacheDirectory = Path.Combine(RepoPaths.Root(), "evals", "cache", "github"),
        });

        // Zero-argument client: ANTHROPIC_API_KEY, or the sign-in from `ant auth login`.
        var anthropic = new AnthropicClient();
        var model = anthropic.AsIChatClient(s.Settings.Model);
        var variants = s.Variants.Select(v => (IAgentVariant)Variants.Create(v, model, gateway, s.Catalog, s.Settings)).ToList();

        Directory.CreateDirectory(Path.Combine(runs, runId));
        await File.WriteAllTextAsync(Path.Combine(runs, runId, "plan.json"), JsonSerializer.Serialize(new
        {
            runId,
            s.Settings.Model,
            Effort = s.Settings.Effort.ToString(),
            s.Settings.MaxSteps,
            s.Settings.MaxSubagentSteps,
            s.Settings.PromptCaching,
            Variants = s.Variants,
            Tasks = s.Tasks.Select(t => t.Id),
            s.Trials,
            MaxUsd = maxUsd,
            Approved = approved,
            Estimate = estimates.Sum(e => e.UsdPerRun) * s.Tasks.Count * s.Trials,
            Started = DateTime.UtcNow,
        }, new JsonSerializerOptions { WriteIndented = true }));

        var runner = new EvalRunner(s.Pricing, s.Truth, runs, Console.WriteLine);
        var records = await runner.RunAsync(new RunPlan(runId, s.Settings.Model, variants, s.Tasks, s.Trials,
            int.Parse(a.Get("parallel") ?? "4"), maxUsd), CancellationToken.None);

        Toolscale.Evals.Running.Report.AppendBudget(RepoPaths.Resolve("evals/budget.md"), runId, s.Settings.Model, records, s.Tasks.Count, s.Trials, approved);
        WriteSummary(runs, runId, records);
        Console.WriteLine($"Run {runId}: {records.Count} runs, ${records.Sum(r => r.CostUsd):F2}. Budget line added to evals/budget.md.");
        return 0;
    }

    public static int Report(Args a, IReadOnlyList<string> positional)
    {
        if (positional.Count == 0)
        {
            Console.Error.WriteLine("toolscale report <run-id> [<run-id> …] [--readme]");
            return 1;
        }

        var runs = RepoPaths.Resolve("evals/runs");
        var records = positional.SelectMany(id => EvalRunner.Read(Path.Combine(runs, id, "runs.jsonl"))).ToList();
        var markdown = WriteSummary(runs, positional[0], records);
        Console.WriteLine(markdown);
        if (a.Has("readme"))
        {
            // The picture above the table: light and dark SVGs from the same summaries, GitHub picks by theme.
            var summaries = Toolscale.Evals.Running.Report.Summarize(records);
            var common = summaries.Select(s => s.SuccessByTier.GetValueOrDefault("common")).ToList();
            var caption = $"{string.Join(", ", records.Select(r => r.Model).Distinct())}, {records.Select(r => r.TaskId).Distinct().Count()} tasks × " +
                          $"{summaries.Min(s => s.Trials)} trials, run {positional[0]}. Common tasks: {common.Min() * 100:F0}–{common.Max() * 100:F0}% for every variant.";
            var img = RepoPaths.Resolve("docs/img");
            Directory.CreateDirectory(img);
            File.WriteAllText(Path.Combine(img, "results-light.svg"), ResultsChart.Svg(summaries, caption, dark: false));
            File.WriteAllText(Path.Combine(img, "results-dark.svg"), ResultsChart.Svg(summaries, caption, dark: true));
            const string picture = """
                <picture>
                  <source media="(prefers-color-scheme: dark)" srcset="docs/img/results-dark.svg">
                  <img alt="Long-tail tasks solved and cost per run, by variant (the same numbers are in the table below)" src="docs/img/results-light.svg">
                </picture>
                """;
            Toolscale.Evals.Running.Report.UpdateReadme(RepoPaths.Resolve("README.md"),
                picture + "\n\n" + markdown + $"\nSource: `evals/runs/{string.Join("`, `evals/runs/", positional)}`.\n");
            Console.WriteLine("README.md updated.");
        }

        return 0;
    }

    internal static string WriteSummary(string runs, string runId, IReadOnlyList<RunRecord> records)
    {
        var summaries = Toolscale.Evals.Running.Report.Summarize(records);
        var model = string.Join(", ", records.Select(r => r.Model).Distinct());
        var markdown = Toolscale.Evals.Running.Report.Markdown(summaries, $"**{model}**, {records.Select(r => r.TaskId).Distinct().Count()} tasks, run `{runId}`");
        File.WriteAllText(Path.Combine(runs, runId, "summary.md"), markdown);
        File.WriteAllText(Path.Combine(runs, runId, "summary.json"), JsonSerializer.Serialize(summaries, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(runs, runId, "failures.md"), Toolscale.Evals.Running.Report.Failures(records,
            $"# Misses in run `{runId}`\n\nEvery task a variant missed at least once, with the scorer's reason. Generated by `toolscale report`."));
        return markdown;
    }

    /// <summary>Stand-ins used only to build tool lists for the estimate; never called.</summary>
    internal sealed class OfflineChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Offline client.");

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Offline client.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    internal sealed class OfflineGateway : IGitHubGateway
    {
        public Task<ApiCallResult> CallAsync(ApiOperation operation, IReadOnlyDictionary<string, JsonElement> arguments, CallLog log, CancellationToken ct) =>
            throw new InvalidOperationException("Offline gateway.");
    }
}
