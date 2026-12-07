namespace Toolscale.Agents;

public sealed record AgentTask(string Id, string Prompt);

/// <summary>One way of giving the agent the GitHub API. Every variant is measured through this interface.</summary>
public interface IAgentVariant
{
    /// <summary>Short id used in results, e.g. "1-curated".</summary>
    string Name { get; }

    Task<AgentRun> RunAsync(AgentTask task, int trial, CancellationToken ct);
}
