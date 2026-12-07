using System.Text.Json;
using Microsoft.Extensions.AI;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Infrastructure;

/// <summary>One GitHub GET operation exposed as a tool with its own schema (variants 0, 2b and 3).</summary>
public sealed class OperationFunction(ApiOperation operation, IGitHubGateway gateway, RunContext run, bool deferLoading = false) : AIFunction
{
    private readonly JsonElement _schema = OperationText.InputSchema(operation);
    private readonly IReadOnlyDictionary<string, object?> _properties =
        deferLoading ? new Dictionary<string, object?> { ["DeferLoading"] = true } : new Dictionary<string, object?>();

    public ApiOperation Operation => operation;

    public override string Name => operation.ToolName;

    public override string Description => OperationText.ToolDescription(operation);

    public override JsonElement JsonSchema => _schema;

    public override IReadOnlyDictionary<string, object?> AdditionalProperties => _properties;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var args = ToJson(arguments);
        var result = await gateway.CallAsync(operation, args, run.ApiCalls, cancellationToken);
        return ResponseShaper.Shape(result);
    }

    public static Dictionary<string, JsonElement> ToJson(IEnumerable<KeyValuePair<string, object?>> arguments) =>
        arguments.Where(a => a.Value is not null)
            .ToDictionary(a => a.Key, a => a.Value is JsonElement e ? e : JsonSerializer.SerializeToElement(a.Value));
}
