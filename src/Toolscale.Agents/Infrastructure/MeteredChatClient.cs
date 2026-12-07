using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Toolscale.Agents.Infrastructure;

/// <summary>Sits under function invocation, so it sees every single request to the model (ADR-0002).</summary>
public sealed class MeteredChatClient(IChatClient inner, RunContext run, string agent) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        var toolCalls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Count();
        Record(response.Usage, started, toolCalls, response.FinishReason?.Value);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        UsageDetails? usage = null;
        var toolCalls = 0;
        string? finish = null;
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            foreach (var content in update.Contents)
            {
                if (content is UsageContent u) (usage ??= new()).Add(u.Details);
                if (content is FunctionCallContent) toolCalls++;
            }

            finish = update.FinishReason?.Value ?? finish;
            yield return update;
        }

        Record(usage, started, toolCalls, finish);
    }

    private void Record(UsageDetails? usage, long started, int toolCalls, string? finish)
    {
        long write = 0;
        if (usage?.AdditionalCounts is { } extra && extra.TryGetValue("CacheCreationInputTokens", out var w)) write = w;
        run.Record(new ModelCall(
            Agent: agent,
            InputTokens: usage?.InputTokenCount ?? 0,
            CacheReadTokens: usage?.CachedInputTokenCount ?? 0,
            CacheWriteTokens: write,
            OutputTokens: usage?.OutputTokenCount ?? 0,
            Milliseconds: Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            ToolCalls: toolCalls,
            FinishReason: finish));
    }
}
