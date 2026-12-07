using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;
using Toolscale.Core.Search;

namespace Toolscale.Agents.Variants;

/// <summary>
/// Variant 2a: three meta-tools over our own BM25 index. Portable to any model and framework; the LangGraph twin
/// copies it (ADR-0003, ADR-0010).
/// </summary>
public sealed class ToolSearchVariant : ChatAgentVariant
{
    private readonly Bm25Index<ApiOperation> _index;

    public ToolSearchVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings)
        : base(model, gateway, catalog, settings) => _index = OperationText.BuildIndex(catalog.ReadOnly);

    public override string Name => "2a-search";

    protected override string ToolGuide => """
        You reach the GitHub REST API (669 GET operations) through three tools:
        1. search_operations: find operations by describing what you need in a few words.
        2. describe_operation: read the parameters and response fields of one operation.
        3. call_operation: call it with its path and query parameters as a JSON object.
        Search with different words if the first results do not fit.
        """;

    protected override IList<AITool> BuildTools(RunContext run) =>
    [
        AIFunctionFactory.Create(
            ([Description("What the operation should do, in a few words, e.g. 'list pull request reviews'.")] string query,
             [Description("How many results to return (default 8, max 20).")] int? limit = null) => Search(query, limit ?? 8),
            "search_operations",
            "Search the GitHub REST API GET operations. Returns operation ids with method, path and summary."),
        AIFunctionFactory.Create(
            ([Description("An operation id from search_operations, e.g. 'issues/list-for-repo'.")] string operation_id) =>
                Catalog.FindById(operation_id) is { IsReadOnly: true } op ? OperationText.Describe(op) : $"Unknown operation id '{operation_id}'. Use search_operations.",
            "describe_operation",
            "Describe one operation: its parameters (path and query) and response fields."),
        AIFunctionFactory.Create(
            async ([Description("The operation id.")] string operation_id,
                   [Description("Path and query parameters as a JSON object, e.g. {\"owner\":\"o\",\"repo\":\"r\",\"state\":\"all\"}.")] JsonElement arguments,
                   CancellationToken ct) => await Call(run, operation_id, arguments, ct),
            "call_operation",
            "Call one GitHub REST API GET operation and return its (shortened) JSON response."),
    ];

    private string Search(string query, int limit)
    {
        var hits = _index.Search(query, Math.Clamp(limit, 1, 20));
        if (hits.Count == 0) return "No operations matched. Try other words.";
        var sb = new StringBuilder();
        foreach (var (op, _) in hits) sb.AppendLine($"{op.Id} — {op.Method} {op.PathTemplate} — {op.Summary}");
        return sb.ToString();
    }

    private async Task<string> Call(RunContext run, string operationId, JsonElement arguments, CancellationToken ct)
    {
        if (Catalog.FindById(operationId) is not { IsReadOnly: true } op)
            return $"Unknown operation id '{operationId}'. Use search_operations.";
        if (arguments.ValueKind != JsonValueKind.Object)
            return "arguments must be a JSON object of parameter names to values.";
        var args = arguments.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        return ResponseShaper.Shape(await Gateway.CallAsync(op, args, run.ApiCalls, ct));
    }
}
