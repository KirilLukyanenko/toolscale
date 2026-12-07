using System.Diagnostics;
using Anthropic.Models.Messages;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Infrastructure;

/// <summary>
/// A variant built on Microsoft Agent Framework: a <see cref="ChatClientAgent"/> over the Anthropic IChatClient,
/// with function invocation capped at <see cref="AgentSettings.MaxSteps"/> and metering under it.
/// </summary>
public abstract class ChatAgentVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings) : IAgentVariant
{
    protected IGitHubGateway Gateway => gateway;

    protected OperationCatalog Catalog => catalog;

    protected AgentSettings Settings => settings;

    public abstract string Name { get; }

    /// <summary>What this variant adds to the shared system prompt: how to use its tools.</summary>
    protected abstract string ToolGuide { get; }

    protected abstract IList<AITool> BuildTools(RunContext run);

    public async Task<AgentRun> RunAsync(AgentTask task, int trial, CancellationToken ct)
    {
        var run = new RunContext();
        var started = Stopwatch.GetTimestamp();
        string? failure = null;
        string? text = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.RunTimeout);
        try
        {
            var tools = BuildTools(run);
            tools.Add(CommonTools.SubmitAnswer(run));
            var agent = CreateAgent("main", Instructions, tools, run, settings.MaxSteps);
            var response = await agent.RunAsync(task.Prompt, cancellationToken: timeout.Token);
            text = response.Text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            failure = $"timeout after {settings.RunTimeout.TotalSeconds:F0}s";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (failure is null && run.Answer is null)
            failure = run.ModelCalls.Count >= settings.MaxSteps ? "step limit reached without an answer" : "finished without submit_answer";

        return new AgentRun(Name, task.Id, trial, run.Answer, run.Notes, failure, run.ModelCalls, run.ApiCalls.Calls,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds, text);
    }

    /// <summary>The tools this variant sends to the model, built against a throwaway run (for estimates and docs).</summary>
    public IReadOnlyList<AITool> InspectTools() => ToolsFor(new RunContext());

    /// <summary>The tools of one run, submit_answer included: for hosts other than this class (the MCP bridge).</summary>
    public IReadOnlyList<AITool> ToolsFor(RunContext run)
    {
        var tools = BuildTools(run);
        tools.Add(CommonTools.SubmitAnswer(run));
        return [.. tools];
    }

    /// <summary>The system prompt this variant sends.</summary>
    public string Instructions => Prompts.Core(settings) + "\n\n" + ToolGuide;

    /// <summary>Builds an agent whose every model request is metered into <paramref name="run"/>.</summary>
    protected ChatClientAgent CreateAgent(string name, string instructions, IList<AITool> tools, RunContext run, int maxSteps)
    {
        var client = model.AsBuilder()
            .UseFunctionInvocation(configure: f =>
            {
                f.MaximumIterationsPerRequest = maxSteps;
                f.AllowConcurrentInvocation = true;
            })
            .Use(inner => new MeteredChatClient(inner, run, name))
            .Build();

        return new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = name,
            UseProvidedChatClientAsIs = true,
            ChatOptions = BuildChatOptions(instructions, tools),
        });
    }

    private ChatOptions BuildChatOptions(string instructions, IList<AITool> tools) => new()
    {
        Instructions = instructions,
        Tools = tools,
        ToolMode = ChatToolMode.Auto,
        ModelId = settings.Model,
        MaxOutputTokens = settings.MaxOutputTokens,
        Reasoning = new ReasoningOptions { Effort = settings.Effort },
        // Top-level automatic prompt caching: tools and system prompt are a stable prefix in every variant.
        RawRepresentationFactory = settings.PromptCaching
            ? _ => new MessageCreateParams
            {
                Model = settings.Model,
                MaxTokens = settings.MaxOutputTokens,
                Messages = [],
                CacheControl = new CacheControlEphemeral(),
            }
            : null,
    };
}
