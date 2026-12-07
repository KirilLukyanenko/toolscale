using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Toolscale.Agents.CodeMode;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Variants;

/// <summary>
/// Variant 4: code mode (ADR-0005). The model searches a typed TypeScript SDK and writes a script; the script runs in a
/// network-less sandbox and its API calls come back to the host gateway. Intermediate data stays in the sandbox: only
/// what the script prints or returns reaches the model.
/// </summary>
public sealed class CodeModeVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings, ISandbox sandbox)
    : ChatAgentVariant(model, gateway, catalog, settings)
{
    public const int MaxOutputChars = 12_000;

    private readonly TypeScriptSdk _sdk = new(catalog);

    public override string Name => "4-code-mode";

    protected override string ToolGuide => """
        You reach the GitHub REST API (669 GET operations) by writing TypeScript:
        1. search_sdk: find SDK methods by describing what you need in a few words. Results are TypeScript signatures,
           e.g. github.issues.listForRepo(params: { owner: string; repo: string; state?: "open" | "closed" | "all" }).
        2. run_script: run a script. The script is the body of an async function; `github` is in scope. Await SDK calls,
           filter and combine data in code, and `return` only what you need (it is returned as JSON). console.log works.
           List methods return one page; `await github.paginate(github.issues.listForRepo, { owner, repo, state: "all" })`
           fetches every page. A failed call throws an error with `status` and `message`.
        The script has no network and no file system: the github object is the only way to reach the API.
        """;

    protected override IList<AITool> BuildTools(RunContext run) =>
    [
        AIFunctionFactory.Create(
            ([Description("What the SDK method should do, in a few words, e.g. 'list pull request reviews'.")] string query,
             [Description("How many results to return (default 6, max 15).")] int? limit = null) => _sdk.Search(query, limit ?? 6),
            "search_sdk",
            "Search the typed GitHub SDK. Returns TypeScript signatures with doc comments."),
        AIFunctionFactory.Create(
            async ([Description("TypeScript: the body of an async function with `github` in scope. Return the data you need.")] string code,
                   CancellationToken ct) => Format(await sandbox.RunAsync(code, (call, token) => Answer(run, call, token), ct)),
            "run_script",
            "Run a TypeScript script against the GitHub SDK in a sandbox. Returns its console output and return value."),
    ];

    private async Task<SandboxAnswer> Answer(RunContext run, SandboxCall call, CancellationToken ct)
    {
        if (_sdk.Find(call.Namespace, call.Method) is not { } op)
            return new SandboxAnswer(0, null, $"github.{call.Namespace}.{call.Method} does not exist. Use search_sdk to find methods.");

        var args = call.Arguments.ValueKind == JsonValueKind.Object
            ? call.Arguments.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).ToDictionary(p => p.Name, p => p.Value)
            : [];
        var result = await Gateway.CallAsync(op, args, run.ApiCalls, ct);
        if (result.Error is not null) return new SandboxAnswer(result.Status, null, result.Error);
        if (!result.Ok) return new SandboxAnswer(result.Status, null, $"HTTP {result.Status}: {OperationText.Truncate(result.Body, 300)}");
        return new SandboxAnswer(result.Status, result.Body.Length == 0 ? null : JsonDocument.Parse(result.Body).RootElement.Clone(), null);
    }

    public static string Format(SandboxResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"API calls: {r.Calls}");
        if (r.Logs.Count > 0) sb.AppendLine("Console:").AppendLine(string.Join('\n', r.Logs));
        if (r.Error is not null) sb.AppendLine("Error: " + r.Error);
        else sb.AppendLine("Returned:").AppendLine(r.ResultJson);
        var text = sb.ToString();
        return text.Length <= MaxOutputChars ? text
            : text[..MaxOutputChars] + $"\n… output truncated at {MaxOutputChars} characters; return less data.";
    }
}
