using Microsoft.Extensions.AI;
using Toolscale.Agents;
using Toolscale.Agents.CodeMode;
using Toolscale.Agents.Infrastructure;
using Toolscale.Agents.Variants;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Cli;

public static class Variants
{
    public static readonly string[] All = ["0-all-tools", "1-curated", "2a-search", "2b-native-search", "3-router", "4-code-mode"];

    public static IReadOnlyList<string> Resolve(IReadOnlyList<string> requested) =>
        requested.Count == 0 ? All
        : requested.Select(r => All.FirstOrDefault(a => a == r || a.StartsWith(r + "-", StringComparison.Ordinal))
            ?? throw new ArgumentException($"Unknown variant '{r}'. Known: {string.Join(", ", All)}")).ToList();

    public static ChatAgentVariant Create(string name, IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings) => name switch
    {
        "0-all-tools" => new AllToolsVariant(model, gateway, catalog, settings),
        "1-curated" => new CuratedToolsVariant(model, gateway, catalog, settings),
        "2a-search" => new ToolSearchVariant(model, gateway, catalog, settings),
        "2b-native-search" => new NativeToolSearchVariant(model, gateway, catalog, settings),
        "3-router" => new RouterVariant(model, gateway, catalog, settings),
        "4-code-mode" => new CodeModeVariant(model, gateway, catalog, settings, new DockerSandbox()),
        _ => throw new ArgumentException($"Unknown variant '{name}'."),
    };
}
