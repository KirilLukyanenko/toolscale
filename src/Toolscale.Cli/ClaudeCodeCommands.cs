using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Toolscale.Agents;
using Toolscale.Agents.Infrastructure;
using Toolscale.Agents.Variants;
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
    /// <summary>
    /// Variants that run in Claude Code. 2b and 3 run as their Claude Code counterparts: 2b serves every operation and
    /// lets Claude Code's own tool search defer them (not the API's server-side tool search), and 3 runs each
    /// specialist as a nested <c>claude -p</c> that sees only its domain's operations.
    /// </summary>
    public static readonly string[] Supported = ["0-all-tools", "1-curated", "2a-search", "2b-native-search", "3-router", "4-code-mode"];

    /// <summary>The name a variant's rows carry, before <c>@cc</c>: 2b says whose tool search it is.</summary>
    public static string Label(string variant) => variant == "2b-native-search" ? "2b-cc-tool-search" : variant;

    private static GitHubOptions GitHub(string org) => new()
    {
        Token = System.Environment.GetEnvironmentVariable("TOOLSCALE_GITHUB_TOKEN"),
        AllowedOwners = [org],
        CacheDirectory = Path.Combine(RepoPaths.Root(), "evals", "cache", "github"),
    };

    // ---- toolscale mcp: one variant's tools over stdio, for one run ----

    public static async Task<int> ServeAsync(Args a)
    {
        var org = a.Get("org") ?? "toolscale-fixtures";
        var logFile = a.Require("log");
        var catalog = OperationCatalog.Load(RepoPaths.Resolve(RepoPaths.OpenApiFile));
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gateway = new HttpGitHubGateway(http, GitHub(org));
        var settings = new AgentSettings { FixtureOrg = org };
        var run = new RunContext();
        var subagentCalls = new List<ModelCall>();
        var gate = new Lock();
        void Save()
        {
            lock (gate)
                File.WriteAllText(logFile, JsonSerializer.Serialize(new ClaudeCodeLog(run.Answer, run.Notes, run.ApiCalls.Calls, [.. subagentCalls])));
        }

        IEnumerable<AIFunction> functions;
        if (a.Get("domain") is { } domain)
        {
            // A specialist of variant 3: only its domain's operations, no submit_answer (it answers in text).
            functions = catalog.InDomain(domain).Select(op => (AIFunction)new OperationFunction(op, gateway, run));
        }
        else
        {
            var name = Variants.Resolve([a.Require("variant")])[0];
            if (name == "3-router")
            {
                var model = a.Get("model") ?? "claude-opus-5-5";
                var effort = a.Get("effort") ?? "medium";
                functions = RouterVariant.SpecialistTools((d, question, ct) => AskSpecialistAsync(d, question, org, model, effort, settings, run, subagentCalls, gate, ct))
                    .Append(CommonTools.SubmitAnswer(run)).OfType<AIFunction>();
            }
            else
            {
                functions = Variants.Create(name, new EvalCommands.OfflineChatClient(), gateway, catalog, settings).ToolsFor(run).OfType<AIFunction>();
            }
        }

        var tools = functions.Select(f => McpServerTool.Create(new SavingFunction(f, Save))).ToList();
        Save();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders(); // stdout belongs to the protocol
        builder.Services.AddMcpServer().WithStdioServerTransport().WithTools(tools);
        await builder.Build().RunAsync();
        return 0;
    }

    /// <summary>
    /// One question to a variant-3 specialist: a nested <c>claude -p</c> whose MCP server has only the domain's
    /// operations. Its GitHub calls and model usage are folded into the router's run, so the row counts them.
    /// </summary>
    private static async Task<string> AskSpecialistAsync(string domain, string question, string org, string model, string effort,
        AgentSettings settings, RunContext run, List<ModelCall> subagentCalls, Lock gate, CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("toolscale-cc-" + domain + "-").FullName;
        try
        {
            var log = Path.Combine(dir, "run.json");
            var mcp = Path.Combine(dir, "mcp.json");
            WriteMcpConfig(mcp, ["mcp", "--domain", domain, "--org", org, "--log", log]);
            var (stdout, stderr, failure, ms) = await RunClaudeAsync(question,
                RouterVariant.SpecialistInstructions(settings, Domains.Descriptions[domain]), mcp, model, effort,
                maxTurns: settings.MaxSubagentSteps, searchTool: "", toolSearch: "false", TimeSpan.FromMinutes(5), ct);

            var result = ClaudeCodeOutput.Read(stdout, stderr, domain, ms);
            var subLog = File.Exists(log) ? JsonSerializer.Deserialize<ClaudeCodeLog>(File.ReadAllText(log)) : null;
            lock (gate)
            {
                subagentCalls.AddRange(result.Calls);
                foreach (var call in subLog?.ApiCalls ?? []) run.ApiCalls.Add(call);
            }

            return failure ?? result.Error ?? result.Text ?? "(the specialist gave no answer)";
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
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
        var done = File.Exists(file) ? EvalRunner.Read(file) : [];
        var jobs = Batches.Pending(requested, tasks, trials, done, v => Label(v) + "@cc");
        Console.WriteLine($"Claude Code on the subscription: {jobs.Count} runs ({requested.Count} variants × {tasks.Count} tasks × {trials}" +
                          (done.Count > 0 ? $", {done.Count} already in {runId}" : "") + $"), model {model}, effort {effort}.");
        var unscored = 0;
        using var stop = new CancellationTokenSource();
        try
        {
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(a.Get("parallel") ?? "2"), CancellationToken = stop.Token }, async (job, ct) =>
        {
            var r = await RunOneAsync(job.Variant, job.Task.Prompt, spec.Org, model, effort, a.Get("tool-search"), catalog, job.Task.Id, job.Trial);
            if (ClaudeCodeOutput.ModelNeverRan(r.Run))
            {
                // A usage limit, an auth problem or a crash before the first request: not the model's answer, so not scored.
                lock (gate)
                {
                    Console.WriteLine($"{Label(job.Variant) + "@cc",-17} {job.Task.Id} t{job.Trial} SKIP not scored: {r.Run.Failure}");
                    if (++unscored >= 3)
                    {
                        Console.WriteLine("Three runs in a row never reached the model: stopping. Rerun with the same --run-id to continue.");
                        stop.Cancel();
                    }
                }

                return;
            }

            var record = runner.Record(runId, model, job.Task, r.Run);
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
        WriteMcpConfig(mcp, ["mcp", "--variant", variantName, "--org", org, "--log", log, "--model", model, "--effort", effort]);
        var instructions = Variants.Create(variantName, new EvalCommands.OfflineChatClient(), new EvalCommands.OfflineGateway(), catalog,
            new AgentSettings { FixtureOrg = org }).Instructions;

        // 2b keeps one built-in tool: Claude Code's tool search, which loads the deferred MCP tools it finds.
        var is2b = variantName == "2b-native-search";
        var (stdout, stderr, failure, ms) = await RunClaudeAsync(prompt, instructions, mcp, model, effort, maxTurns: 25,
            searchTool: is2b ? "ToolSearch" : "", toolSearch: is2b ? "true" : toolSearch ?? "false", TimeSpan.FromMinutes(8), CancellationToken.None);

        var runLog = File.Exists(log) ? JsonSerializer.Deserialize<ClaudeCodeLog>(File.ReadAllText(log)) : null;
        var run = ClaudeCodeOutput.ToRun(Label(variantName), taskId, trial, stdout, stderr, runLog, ms, failure, out var ccCost);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        return new CcResult(run, ccCost);
    }

    private static void WriteMcpConfig(string path, string[] args)
    {
        var (command, all) = SelfCommand(System.Environment.ProcessPath!, System.Reflection.Assembly.GetEntryAssembly()?.Location, args);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            mcpServers = new { toolscale = new { command, args = all } },
        }));
    }

    /// <summary>
    /// How to start this CLI again. Started as <c>dotnet toolscale.dll</c>, the process is the dotnet host, so the dll
    /// must come first; without it the MCP server never starts and Claude Code runs with no tools.
    /// </summary>
    public static (string Command, string[] Args) SelfCommand(string processPath, string? entryAssembly, string[] args) =>
        Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entryAssembly)
            ? (processPath, [entryAssembly, .. args])
            : (processPath, args);

    /// <summary>
    /// One <c>claude -p</c> with no built-in tools except <paramref name="searchTool"/>, only the toolscale MCP server, and
    /// no API key in its environment: the subscription pays.
    /// </summary>
    /// <param name="toolSearch">ENABLE_TOOL_SEARCH: off unless asked, so the variant decides what the model sees.</param>
    private static async Task<(string? Stdout, string? Stderr, string? Failure, double Ms)> RunClaudeAsync(string prompt, string systemPrompt,
        string mcpConfig, string model, string effort, int maxTurns, string searchTool, string toolSearch, TimeSpan limit, CancellationToken ct)
    {
        // stdin closed: inside the MCP server, an inherited stdin would be the protocol pipe, and claude -p reads piped input.
        var psi = new ProcessStartInfo("claude") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[]
                 {
                     "-p", prompt, "--model", model, "--effort", effort, "--system-prompt", systemPrompt,
                     "--restricted", "--tools", searchTool, "--strict-mcp-config", "--mcp-config", mcpConfig,
                     "--allowedTools", "mcp__toolscale" + (searchTool.Length > 0 ? "," + searchTool : ""),
                     "--output-format", "json", "--max-turns", maxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture),
                 })
            psi.ArgumentList.Add(arg);
        psi.Environment.Remove("ANTHROPIC_API_KEY");
        psi.Environment.Remove("ANTHROPIC_AUTH_TOKEN");
        psi.Environment["ENABLE_TOOL_SEARCH"] = toolSearch;

        var started = Stopwatch.GetTimestamp();
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        string? failure = null;
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            failure = ct.IsCancellationRequested ? "cancelled" : $"timeout after {limit.TotalMinutes:F0} min";
        }

        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return (failure is null ? await stdout : null, await stderr, failure, ms);
    }
}
