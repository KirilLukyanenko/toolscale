using System.ComponentModel;
using Microsoft.Extensions.AI;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Variants;

/// <summary>
/// Variant 3: a router agent whose tools are eight domain subagents. Each subagent sees only its domain's GET
/// operations as tools and answers in text (ADR-0004).
/// </summary>
public sealed class RouterVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings)
    : ChatAgentVariant(model, gateway, catalog, settings)
{
    public override string Name => "3-router";

    protected override string ToolGuide => """
        You do not call the API yourself. You have one specialist per area of the GitHub API (the ask_* tools).
        Ask the right specialist a precise, self-contained question (include the organization and repository
        names; specialists do not see this conversation). Ask several specialists if the task spans areas, then
        combine their answers.
        """;

    protected override IList<AITool> BuildTools(RunContext run) =>
        Domains.Descriptions.Select(d => (AITool)Specialist(d.Key, d.Value, run)).ToList();

    /// <summary>The system prompt of one specialist; the Claude Code path (ADR-0011) runs it in a nested claude -p.</summary>
    public static string SpecialistInstructions(AgentSettings settings, string description) =>
        Prompts.Core(settings).Replace(
            "- When you have the answer, call submit_answer once.",
            "- When you have the answer, reply with it in plain text.", StringComparison.Ordinal) +
        $"\n\nYou are the specialist for this area of the GitHub API: {description}\n" +
        "Your tools are the GET operations of this area; tool names are operation ids. Answer the question you " +
        "are asked with the facts you found (exact names, numbers, ids). If the question is outside your area, say so.";

    /// <summary>The router's tool for one domain, shared with the Claude Code path.</summary>
    public static (string Name, string Description) SpecialistTool(string domain, string description) =>
        ($"ask_{domain}", $"Ask the {domain} specialist. Covers: {description}");

    /// <summary>The router's tools, each answered by <paramref name="ask"/>(domain, question).</summary>
    public static IList<AITool> SpecialistTools(Func<string, string, CancellationToken, Task<string>> ask) =>
        Domains.Descriptions.Select(d =>
        {
            var (name, description) = SpecialistTool(d.Key, d.Value);
            return (AITool)AIFunctionFactory.Create(
                ([Description("A precise, self-contained question for the specialist.")] string question, CancellationToken ct) => ask(d.Key, question, ct),
                name, description);
        }).ToList();

    private AIFunction Specialist(string domain, string description, RunContext run)
    {
        var instructions = SpecialistInstructions(Settings, description);
        var (toolName, toolDescription) = SpecialistTool(domain, description);

        return AIFunctionFactory.Create(
            async ([Description("A precise, self-contained question for the specialist.")] string question, CancellationToken ct) =>
            {
                var tools = Catalog.InDomain(domain).Select(op => (AITool)new OperationFunction(op, Gateway, run)).ToList();
                var agent = CreateAgent(domain, instructions, tools, run, Settings.MaxSubagentSteps);
                var response = await agent.RunAsync(question, cancellationToken: ct);
                return response.Text;
            },
            toolName,
            toolDescription);
    }
}
