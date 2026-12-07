using Microsoft.Extensions.AI;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Variants;

/// <summary>Variant 0: every GET operation is a tool. The baseline the other variants claim to fix.</summary>
public sealed class AllToolsVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings)
    : ChatAgentVariant(model, gateway, catalog, settings)
{
    public override string Name => "0-all-tools";

    protected override string ToolGuide =>
        "Each tool is one GitHub REST API GET operation; its name is the operation id. Call the one that fits.";

    protected override IList<AITool> BuildTools(RunContext run) =>
        Catalog.ReadOnly.Select(op => (AITool)new OperationFunction(op, Gateway, run)).ToList();
}
