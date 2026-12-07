using Anthropic;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Variants;

/// <summary>
/// Variant 2b: all GET operations are sent with defer_loading, plus Anthropic's server-side BM25 tool search.
/// The API loads the definitions the model finds (ADR-0003).
/// </summary>
public sealed class NativeToolSearchVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings)
    : ChatAgentVariant(model, gateway, catalog, settings)
{
    public override string Name => "2b-native-search";

    protected override string ToolGuide =>
        "The GitHub REST API GET operations are available as tools, but they are not loaded yet. Use the tool " +
        "search tool with a short natural-language query (for example \"list repository issues\") to find and load " +
        "the operations you need, then call them. Tool names are operation ids.";

    protected override IList<AITool> BuildTools(RunContext run)
    {
        var tools = Catalog.ReadOnly.Select(op => (AITool)new OperationFunction(op, Gateway, run, deferLoading: true)).ToList();
        tools.Add(new ToolUnion(new ToolSearchToolBm25_20251119 { Type = ToolSearchToolBm25_20251119Type.ToolSearchToolBm25_20251119 }).AsAITool());
        return tools;
    }
}
