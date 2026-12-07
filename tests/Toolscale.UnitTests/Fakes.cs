using System.Text.Json;
using Microsoft.Extensions.AI;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.UnitTests;

/// <summary>A model that plays a fixed script: each request returns the next scripted turn.</summary>
public sealed class ScriptedChatClient(params Func<IReadOnlyList<ChatMessage>, ChatResponse>[] turns) : IChatClient
{
    private int _next;

    public List<ChatOptions?> Options { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Options.Add(options);
        var turn = _next < turns.Length ? turns[_next++] : _ => Text("out of script");
        return Task.FromResult(turn(messages.ToList()));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }

    public static ChatResponse Call(string name, object args) => new(new ChatMessage(ChatRole.Assistant,
        [new FunctionCallContent(Guid.NewGuid().ToString("N"), name, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args)))]))
    {
        Usage = new UsageDetails { InputTokenCount = 1000, CachedInputTokenCount = 600, OutputTokenCount = 50, AdditionalCounts = new() { ["CacheCreationInputTokens"] = 100 } },
        FinishReason = ChatFinishReason.ToolCalls,
    };

    public static ChatResponse Text(string text) => new(new ChatMessage(ChatRole.Assistant, text))
    {
        Usage = new UsageDetails { InputTokenCount = 500, OutputTokenCount = 20 },
        FinishReason = ChatFinishReason.Stop,
    };
}

/// <summary>A gateway that answers from a dictionary of operation id to JSON body.</summary>
public sealed class FakeGateway(Dictionary<string, string> bodies) : IGitHubGateway
{
    public Task<ApiCallResult> CallAsync(ApiOperation operation, IReadOnlyDictionary<string, JsonElement> arguments, CallLog log, CancellationToken ct)
    {
        var (url, error) = HttpGitHubGateway.BuildUrl(operation, arguments, new GitHubOptions());
        var result = error is not null ? ApiCallResult.Rejected(error)
            : bodies.TryGetValue(operation.Id, out var body) ? new ApiCallResult(200, body, null, null)
            : new ApiCallResult(404, """{"message":"Not Found"}""", null, null);
        log.Add(new CallRecord(operation.Id, url ?? "", result.Status, result.Body.Length, 1, false, error));
        return Task.FromResult(result);
    }
}
