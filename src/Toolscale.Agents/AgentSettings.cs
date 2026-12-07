using Microsoft.Extensions.AI;

namespace Toolscale.Agents;

/// <summary>Model settings shared by every variant, router and subagents included (ADR-0009).</summary>
public sealed record AgentSettings
{
    public string Model { get; init; } = "claude-opus-5-5";

    public ReasoningEffort Effort { get; init; } = ReasoningEffort.Medium;

    public int MaxOutputTokens { get; init; } = 16_000;

    /// <summary>Model requests one agent loop may make before the run counts as failed.</summary>
    public int MaxSteps { get; init; } = 25;

    /// <summary>Model requests one subagent call may make (variant 3).</summary>
    public int MaxSubagentSteps { get; init; } = 15;

    public bool PromptCaching { get; init; } = true;

    public TimeSpan RunTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The fixture organization named in every task.</summary>
    public string FixtureOrg { get; init; } = "toolscale-fixtures";
}
