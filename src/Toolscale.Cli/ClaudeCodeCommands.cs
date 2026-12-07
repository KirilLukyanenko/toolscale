using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Toolscale.Agents;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;
using Toolscale.Evals.Fixture;
using Toolscale.Evals.Running;
using Toolscale.Evals.Scoring;
using Toolscale.Evals.Tasks;

namespace Toolscale.Cli;

/// <summary>
/// Runs the variants inside Claude Code (<c>claude -p</c>) on the owner's subscription instead of the Messages API
/// (ADR-0011). The variant's tools are served to Claude Code by <c>toolscale mcp</c>; the same gateway logs every
/// GitHub call and the same scorer grades the answer. Results are labelled <c>@cc</c>.
/// </summary>
public static class ClaudeCodeCommands
{
    /// <summary>Variants whose tools are plain functions. 2b needs the API's own tool search and 3 calls a model inside its tools.</summary>
    public static readonly string[] Supported = ["0-all-tools", "1-curated", "2a-search", "4-code-mode"];

    private static GitHubOptions GitHub(string org) => new()
    {
        Token = System.Environment.GetEnvironmentVariable("TOOLSCALE_GITHUB_TOKEN"),
        AllowedOwners = [org],
        CacheDirectory = Path.Combine(RepoPaths.Root(), "evals", "cache", "github"),
    };

    // ---- toolscale mcp: one variant's tools over stdio, for one run ----

    public static async Task<int> ServeAsync(Args a)
    {
        var name = Variants.Resolve([a.Require("variant")])[0];
        var org = a.Get("org") ?? "toolscale-fixtures";
        var logFile = a.Require("log");
        var catalog = OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var variant = Variants.Create(name, new EvalCommands.OfflineChatClient(), new HttpGitHubGateway(http, GitHub(org)), catalog,
            new AgentSettings { FixtureOrg = org });
        var run = new RunContext();
        var gate = new Lock();
        void Save()
        {
            lock (gate)
                File.WriteAllText(logFile, JsonSerializer.Serialize(new ClaudeCodeLog(run.Answer, run.Notes, run.ApiCalls.Calls)));
        }

        var tools = variant.ToolsFor(run).OfType<AIFunction>().Select(f => McpServerTool.Create(new SavingFunction(f, Save))).ToList();
        Save();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders(); // stdout belongs to the protocol
        builder.Services.AddMcpServer().WithStdioServerTransport().WithTools(tools);
        await builder.Build().RunAsync();
        return 0;
    }

    private sealed class SavingFunction(AIFunction inner, Action save) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            try { return await base.InvokeCoreAsync(arguments, cancellationToken); }
            finally { save(); }
        }
    }

    // ---- toolscale eval-cc: claude -p per task, scored like any run ----

    public static async Task<int> EvalAsync(Args a)
    {
        if (a.Get("approved") is not { } approved)
        {
            Console.Error.WriteLine("Not running: pass --approved \"<who, when>\" (the owner's yes to spend subscription usage).");
            return 2;
        }

        var requested = Variants.Resolve(a.List("variants").Count == 0 ? ["1", "2a", "4"] : a.List("variants"));
        var bad = requested.Except(Supported).ToList();
        if (bad.Count > 0)
        {
            Console.Error.WriteLine($"Not supported in Claude Code: {string.Join(", ", bad)}. Supported: {string.Join(", ", Supported)}.");
            return 2;
        }

        var model = a.Get("model") ?? "claude-opus-5-5";
        var effort = a.Get("effort") ?? "medium";
        var catalog = OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile));

        if (a.Get("ask") is { } question)
        {
            var org = a.Require("org");
            var r = await RunOneAsync(requested[0], question, org, model, effort, a.Get("tool-search"), catalog, "adhoc", 1);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                r.Run.Answer, r.Run.Failure, r.Run.Steps, ApiCalls = r.Run.ApiCalls.Select(c => $"{c.Status} {c.OperationId}"),
                Input = r.Run.ModelCalls.Sum(c => c.InputTokens), CacheRead = r.Run.CacheReadTokens, Output = r.Run.OutputTokens,
                ApiEquivalentUsd = r.ClaudeCodeCostUsd, Seconds = r.Run.Milliseconds / 1000,
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var spec = FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"), a.Get("org"));
        if (!a.Has("skip-verify") && !await FixtureCommands.VerifyAsync(spec, System.Environment.GetEnvironmentVariable("TOOLSCALE_GITHUB_TOKEN")))
            return 3;

        var all = EvalTask.Load(RepoPaths.Resolve("evals/tasks/tasks.yaml"), spec.Org);
        var ids = a.List("tasks");
        IEnumerable<EvalTask> selected = all.Where(t => (ids.Count == 0 || ids.Contains(t.Id)) && (a.Get("tier") is not { } tier || t.Tier == tier));
        if (a.Get("limit") is { } limit) selected = selected.Take(int.Parse(limit));
        var tasks = selected.ToList();
        var trials = int.Parse(a.Get("trials") ?? "1");
        var runId = a.Get("run-id") ?? $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-cc-{model.Replace("claude-", "", StringComparison.Ordinal)}";
        var runsDir = RepoPaths.Resolve("evals/runs");
        Directory.CreateDirectory(Path.Combine(runsDir, runId));
        var runner = new EvalRunner(Pricing.Load(RepoPaths.Resolve("evals/prices.json")), Oracles.Compute(spec), runsDir);
        var records = new List<RunRecord>();
        var gate = new Lock();

        // A run id can be filled in batches: jobs already in its runs.jsonl are skipped.
        var file = Path.Combine(runsDir, runId, "runs.jsonl");
        var done = File.Exists(file) ? EvalRunner.Read(file).Select(r => (r.Variant, r.TaskId, r.Trial)).ToHashSet() : [];
        var jobs = (from trial in Enumerable.Range(1, trials) from task in tasks from v in requested select (trial, task, v))
            .Where(j => !done.Contains((j.v + "@cc", j.task.Id, j.trial))).ToList();
        Console.WriteLine($"Claude Code on the subscription: {jobs.Count} runs ({requested.Count} variants × {tasks.Count} tasks × {trials}" +
                          (done.Count > 0 ? $", {done.Count} already in {runId}" : "") + $"), model {model}, effort {effort}.");
        var unscored = 0;
        using var stop = new CancellationTokenSource();
        try
        {
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(a.Get("parallel") ?? "2"), CancellationToken = stop.Token }, async (job, ct) =>
        {
            var r = await RunOneAsync(job.v, job.task.Prompt, spec.Org, model, effort, a.Get("tool-search"), catalog, job.task.Id, job.trial);
            if (ClaudeCodeOutput.ModelNeverRan(r.Run))
            {
                // A usage limit, an auth problem or a crash before the first request: not the model's answer, so not scored.
                lock (gate)
                {
                    Console.WriteLine($"{job.v + "@cc",-17} {job.task.Id} t{job.trial} SKIP not scored: {r.Run.Failure}");
                    if (++unscored >= 3)
                    {
                        Console.WriteLine("Three runs in a row never reached the model: stopping. Rerun with the same --run-id to continue.");
                        stop.Cancel();
                    }
                }

                return;
            }

            var record = runner.Record(runId, model, job.task, r.Run);
            lock (gate)
            {
                unscored = 0;
                records.Add(record);
                File.AppendAllText(Path.Combine(runsDir, runId, "runs.jsonl"), JsonSerializer.Serialize(record) + "\n");
                Console.WriteLine($"{record.Variant,-17} {record.TaskId} t{record.Trial} {(record.Success ? "ok  " : "FAIL")} turns {record.Steps,2} " +
                                  $"~${record.CostUsd:F4} {record.Milliseconds / 1000:F0}s" + (record.Success ? "" : $"  {record.Failure ?? record.Reason}"));
            }
        });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        if (records.Count > 0)
            Toolscale.Evals.Running.Report.AppendBudget(RepoPaths.Resolve("evals/budget.md"), runId, model + " via Claude Code (subscription)", records, tasks.Count, trials, approved);
        // The summary covers the whole run id, earlier batches included.
        var whole = File.Exists(file) ? EvalRunner.Read(file) : records;
        Console.WriteLine(EvalCommands.WriteSummary(runsDir, runId, whole));
        Console.WriteLine($"Batch: {records.Count} runs, API-equivalent ${records.Sum(r => r.CostUsd):F2}, paid by the subscription. " +
                          $"Run {runId} now has {whole.Count} runs.");
        return stop.IsCancellationRequested ? 4 : 0;
    }

    private sealed record CcResult(AgentRun Run, decimal ClaudeCodeCostUsd);

    private static async Task<CcResult> RunOneAsync(string variantName, string prompt, string org, string model, string effort, string? toolSearch,
        OperationCatalog catalog, string taskId, int trial)
    {
        var dir = Directory.CreateTempSubdirectory("toolscale-cc-").FullName;
        var log = Path.Combine(dir, "run.json");
        var mcp = Path.Combine(dir, "mcp.json");
        File.WriteAllText(mcp, JsonSerializer.Serialize(new
        {
            mcpServers = new { toolscale = new { command = System.Environment.ProcessPath, args = new[] { "mcp", "--variant", variantName, "--org", org, "--log", log } } },
        }));
        var instructions = Variants.Create(variantName, new EvalCommands.OfflineChatClient(), new EvalCommands.OfflineGateway(), catalog,
            new AgentSettings { FixtureOrg = org }).Instructions;

        var psi = new ProcessStartInfo("claude") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     "-p", prompt, "--model", model, "--effort", effort, "--system-prompt", instructions,
                     "--restricted", "--tools", "", "--strict-mcp-config", "--mcp-config", mcp, "--allowedTools", "mcp__toolscale",
                     "--output-format", "json", "--max-turns", "25",
                 })
            psi.ArgumentList.Add(arg);
        // The subscription pays, never an API key that happens to be in the environment.
        psi.Environment.Remove("ANTHROPIC_API_KEY");
        psi.Environment.Remove("ANTHROPIC_AUTH_TOKEN");
        // Off unless asked: the variant decides what the model sees, not Claude Code's own deferral of MCP tools.
        psi.Environment["ENABLE_TOOL_SEARCH"] = toolSearch ?? "false";

        var started = Stopwatch.GetTimestamp();
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        string? failure = null;
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { p.Kill(entireProcessTree: true); failure = "timeout after 8 min"; }
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        var runLog = File.Exists(log) ? JsonSerializer.Deserialize<ClaudeCodeLog>(File.ReadAllText(log)) : null;
        var run = ClaudeCodeOutput.ToRun(variantName, taskId, trial, failure is null ? await stdout : null, await stderr, runLog, ms, failure,
            out var ccCost);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        return new CcResult(run, ccCost);
    }
}
