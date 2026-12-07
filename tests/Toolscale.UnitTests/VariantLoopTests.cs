using System.Text.Json;
using Microsoft.Extensions.AI;
using Toolscale.Agents;
using Toolscale.Agents.Variants;

namespace Toolscale.UnitTests;

public class VariantLoopTests
{
    private static readonly AgentSettings Settings = new() { FixtureOrg = "acme" };
    private static readonly AgentTask Task1 = new("t1", "Which labels does acme/web have?");
    private static readonly FakeGateway Gateway = new(new()
    {
        ["issues/list-labels-for-repo"] = """[{"name":"bug","url":"x"},{"name":"docs","url":"y"}]""",
    });

    [Fact]
    public async Task Search_variant_searches_calls_and_submits()
    {
        var seen = new List<string?>();
        var model = new ScriptedChatClient(
            _ => ScriptedChatClient.Call("search_operations", new { query = "labels for a repository" }),
            msgs =>
            {
                seen.Add(msgs.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString());
                return ScriptedChatClient.Call("call_operation", new { operation_id = "issues/list-labels-for-repo", arguments = new { owner = "acme", repo = "web" } });
            },
            msgs =>
            {
                seen.Add(msgs.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString());
                return ScriptedChatClient.Call("submit_answer", new { answer = new[] { "bug", "docs" }, notes = "from labels" });
            },
            _ => ScriptedChatClient.Text("should not be reached: submit_answer ends the loop"));

        var run = await new ToolSearchVariant(model, Gateway, CatalogFixture.Catalog, Settings).RunAsync(Task1, 1, CancellationToken.None);

        Assert.Contains("issues/list-labels-for-repo", seen[0]);
        Assert.Equal("""[{"name":"bug"},{"name":"docs"}]""", seen[1]);
        Assert.Null(run.Failure);
        Assert.Equal("""["bug","docs"]""", run.Answer!.Value.GetRawText());
        Assert.Equal(3, run.Steps);
        Assert.Equal(["issues/list-labels-for-repo"], run.ApiCalls.Select(c => c.OperationId));
        Assert.Equal(3 * 300, run.UncachedInputTokens);
        Assert.Equal(3 * 600, run.CacheReadTokens);
        Assert.Equal(3 * 100, run.CacheWriteTokens);
        Assert.Equal(150, run.OutputTokens);

        var options = model.Options[0]!;
        Assert.Equal("claude-opus-5-5", options.ModelId);
        Assert.Equal(ReasoningEffort.Medium, options.Reasoning?.Effort);
        Assert.Contains("acme", options.Instructions);
        Assert.Equal(["search_operations", "describe_operation", "call_operation", "submit_answer"], options.Tools!.Select(t => t.Name));
    }

    [Fact]
    public async Task A_run_without_submit_answer_fails()
    {
        var model = new ScriptedChatClient(_ => ScriptedChatClient.Text("The labels are bug and docs."));
        var run = await new ToolSearchVariant(model, Gateway, CatalogFixture.Catalog, Settings).RunAsync(Task1, 1, CancellationToken.None);
        Assert.Equal("finished without submit_answer", run.Failure);
        Assert.Null(run.Answer);
    }

    [Fact]
    public async Task All_tools_variant_offers_every_get_operation_and_native_search_defers_them()
    {
        var model = new ScriptedChatClient(_ => ScriptedChatClient.Call("submit_answer", new { answer = 1 }));
        await new AllToolsVariant(model, Gateway, CatalogFixture.Catalog, Settings).RunAsync(Task1, 1, CancellationToken.None);
        Assert.Equal(669 + 1, model.Options[0]!.Tools!.Count);

        var native = new ScriptedChatClient(_ => ScriptedChatClient.Call("submit_answer", new { answer = 1 }));
        await new NativeToolSearchVariant(native, Gateway, CatalogFixture.Catalog, Settings).RunAsync(Task1, 1, CancellationToken.None);
        var tools = native.Options[0]!.Tools!;
        Assert.Equal(669 + 2, tools.Count);
        Assert.Equal(669, tools.Count(t => t.AdditionalProperties.TryGetValue("DeferLoading", out var d) && d is true));
    }

    [Fact]
    public async Task Router_asks_a_specialist_that_only_has_its_domain_tools()
    {
        var model = new ScriptedChatClient(
            _ => ScriptedChatClient.Call("ask_issues", new { question = "Which labels does acme/web have?" }),
            _ => ScriptedChatClient.Call("issues_list-labels-for-repo", new { owner = "acme", repo = "web" }),
            _ => ScriptedChatClient.Text("bug, docs"),
            msgs =>
            {
                Assert.Equal("bug, docs", msgs.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString());
                return ScriptedChatClient.Call("submit_answer", new { answer = new[] { "bug", "docs" } });
            });

        var run = await new RouterVariant(model, Gateway, CatalogFixture.Catalog, Settings).RunAsync(Task1, 1, CancellationToken.None);

        Assert.Null(run.Failure);
        Assert.Equal(8 + 1, model.Options[0]!.Tools!.Count);
        Assert.Equal(49, model.Options[1]!.Tools!.Count);
        Assert.Equal(["main", "issues", "issues", "main"], run.ModelCalls.Select(c => c.Agent));
        Assert.Equal(["issues/list-labels-for-repo"], run.ApiCalls.Select(c => c.OperationId));
    }

    [Fact]
    public async Task Curated_tools_point_at_real_operations()
    {
        var model = new ScriptedChatClient(
            _ => ScriptedChatClient.Call("list_labels", new { owner = "acme", repo = "web" }),
            _ => ScriptedChatClient.Call("submit_answer", new { answer = new[] { "bug", "docs" } }));
        var variant = new CuratedToolsVariant(model, Gateway, CatalogFixture.Catalog, Settings);
        var run = await variant.RunAsync(Task1, 1, CancellationToken.None);
        Assert.Null(run.Failure);
        Assert.Equal(["issues/list-labels-for-repo"], run.ApiCalls.Select(c => c.OperationId));
        Assert.InRange(model.Options[0]!.Tools!.Count, 30, 36);
    }
}
