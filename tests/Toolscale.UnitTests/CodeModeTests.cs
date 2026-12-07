using System.Text.Json;
using Toolscale.Agents;
using Toolscale.Agents.CodeMode;
using Toolscale.Agents.Infrastructure;
using Toolscale.Agents.Variants;
using Toolscale.Core.GitHub;

namespace Toolscale.UnitTests;

public class CodeModeTests
{
    private static readonly AgentSettings Settings = new() { FixtureOrg = "acme" };

    private static readonly FakeGateway Gateway = new(new()
    {
        ["issues/list-labels-for-repo"] = """[{"name":"bug","url":"x"},{"name":"docs","url":"y"}]""",
    });

    [Fact]
    public void Sdk_names_every_operation_uniquely_and_finds_them_back()
    {
        var sdk = new TypeScriptSdk(CatalogFixture.Catalog);
        Assert.Equal(CatalogFixture.Catalog.ReadOnly.Count(), sdk.Count);
        Assert.Equal("issues/list-labels-for-repo", sdk.Find("issues", "listLabelsForRepo")!.Id);
        Assert.Equal("codeScanning.listAlertsForRepo", TypeScriptSdk.MethodName(CatalogFixture.Catalog.FindById("code-scanning/list-alerts-for-repo")!));

        var signature = TypeScriptSdk.Signature(CatalogFixture.Catalog.FindById("issues/list-for-repo")!);
        Assert.Contains("github.issues.listForRepo(params: { owner: string; repo: string;", signature);
        Assert.Contains("state?: \"open\" | \"closed\" | \"all\"", signature);
        Assert.Contains("GET /repos/{owner}/{repo}/issues", signature);
        Assert.Contains("listLabelsForRepo", sdk.Search("labels of a repository", 5));
    }

    /// <summary>Plays a script's calls without Docker: lets the variant's host side be tested anywhere.</summary>
    private sealed class ScriptedSandbox(params SandboxCall[] calls) : ISandbox
    {
        public List<SandboxAnswer> Answers { get; } = [];

        public async Task<SandboxResult> RunAsync(string code, Func<SandboxCall, CancellationToken, Task<SandboxAnswer>> onCall, CancellationToken ct)
        {
            foreach (var c in calls) Answers.Add(await onCall(c, ct));
            return new SandboxResult("[\"bug\",\"docs\"]", ["2 labels"], null, calls.Length, 5);
        }
    }

    private static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public async Task Code_mode_runs_a_script_and_submits()
    {
        var sandbox = new ScriptedSandbox(
            new SandboxCall("issues", "listLabelsForRepo", Json(new { owner = "acme", repo = "web" })),
            new SandboxCall("issues", "noSuchMethod", Json(new { })),
            new SandboxCall("repos", "get", Json(new { owner = "acme", repo = "web" })));
        string? output = null;
        var model = new ScriptedChatClient(
            _ => ScriptedChatClient.Call("search_sdk", new { query = "labels for a repository" }),
            _ => ScriptedChatClient.Call("run_script", new { code = "return (await github.issues.listLabelsForRepo({owner:'acme',repo:'web'})).map(l => l.name);" }),
            msgs =>
            {
                output = msgs.SelectMany(m => m.Contents).OfType<Microsoft.Extensions.AI.FunctionResultContent>().Last().Result?.ToString();
                return ScriptedChatClient.Call("submit_answer", new { answer = new[] { "bug", "docs" } });
            });

        var variant = new CodeModeVariant(model, Gateway, CatalogFixture.Catalog, Settings, sandbox);
        var run = await variant.RunAsync(new AgentTask("t1", "Which labels does acme/web have?"), 1, CancellationToken.None);

        Assert.Null(run.Failure);
        Assert.Equal(3, run.Steps);
        Assert.Contains("Returned:", output);
        Assert.Contains("2 labels", output);
        Assert.Equal("bug", sandbox.Answers[0].Data!.Value[0].GetProperty("name").GetString());   // raw data, not shaped
        Assert.Contains("does not exist", sandbox.Answers[1].Error);
        Assert.Equal((404, "HTTP 404"), (sandbox.Answers[2].Status, sandbox.Answers[2].Error![..8]));
        Assert.Equal(["issues/list-labels-for-repo", "repos/get"], run.ApiCalls.Select(c => c.OperationId));
        Assert.Equal(["search_sdk", "run_script", "submit_answer"], variant.InspectTools().Select(t => t.Name));
    }

    [Fact]
    public void Output_is_capped()
    {
        var text = CodeModeVariant.Format(new SandboxResult(new string('x', 50_000), [], null, 1, 1));
        Assert.True(text.Length < CodeModeVariant.MaxOutputChars + 200);
        Assert.Contains("return less data", text);
    }

    [Fact]
    public void Container_is_locked_down()
    {
        var args = string.Join(' ', new DockerSandbox().DockerArguments("x"));
        foreach (var flag in new[] { "--network none", "--read-only", "--cap-drop ALL", "--user 1000:1000", "no-new-privileges", "--pids-limit", ":/sandbox:ro" })
            Assert.Contains(flag, args);
        Assert.DoesNotContain("--allow", args);
    }

    private static async Task<SandboxResult> RunInDocker(string code)
    {
        if (!DockerSandbox.IsAvailable()) Assert.Skip("Docker is not available.");
        var sdk = new TypeScriptSdk(CatalogFixture.Catalog);
        var log = new CallLog();
        return await new DockerSandbox(new SandboxOptions { Timeout = TimeSpan.FromSeconds(90) }).RunAsync(code, async (call, ct) =>
        {
            var op = sdk.Find(call.Namespace, call.Method);
            if (op is null) return new SandboxAnswer(0, null, "unknown method");
            var args = call.Arguments.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            var r = await Gateway.CallAsync(op, args, log, ct);
            return r.Ok ? new SandboxAnswer(r.Status, JsonDocument.Parse(r.Body).RootElement.Clone(), null) : new SandboxAnswer(r.Status, null, r.Error ?? $"HTTP {r.Status}");
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Docker_sandbox_runs_typescript_and_calls_back_to_the_host()
    {
        var r = await RunInDocker("""
            const labels: { name: string }[] = await github.issues.listLabelsForRepo({ owner: "acme", repo: "web" });
            console.log("labels:", labels.length);
            try { await github.repos.get({ owner: "acme", repo: "web" }); } catch (e) { console.log("caught", e.status); }
            const all = await github.paginate(github.issues.listLabelsForRepo, { owner: "acme", repo: "web" });
            return { names: labels.map(l => l.name), pages: all.length };
            """);

        Assert.Null(r.Error);
        Assert.Equal("""{"names":["bug","docs"],"pages":2}""", r.ResultJson);
        Assert.Equal(["labels: 2", "caught 404"], r.Logs);
        Assert.Equal(3, r.Calls);
    }

    [Fact]
    public async Task Docker_sandbox_has_no_network_and_no_files()
    {
        var r = await RunInDocker("""
            const out: string[] = [];
            try { await fetch("https://api.github.com/zen"); out.push("network: open"); } catch (e) { out.push("network: " + (e as Error).name); }
            try { await Deno.readTextFile("/etc/passwd"); out.push("files: open"); } catch (e) { out.push("files: " + (e as Error).name); }
            try { Deno.env.get("HOME"); out.push("env: open"); } catch (e) { out.push("env: " + (e as Error).name); }
            return out;
            """);

        Assert.Null(r.Error);
        Assert.DoesNotContain("open", r.ResultJson);
        Assert.Contains("NotCapable", r.ResultJson);
    }

    [Fact]
    public async Task Docker_sandbox_reports_script_errors()
    {
        var r = await RunInDocker("""throw new Error("boom");""");
        Assert.Equal("Error: boom", r.Error);
    }
}
