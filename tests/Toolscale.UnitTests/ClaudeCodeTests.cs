using System.Text.Json;
using Toolscale.Core.GitHub;
using Toolscale.Evals.Running;

namespace Toolscale.UnitTests;

public class ClaudeCodeTests
{
    private static readonly ClaudeCodeLog Answered = new(JsonDocument.Parse("""["main"]""").RootElement, null,
        [new CallRecord("repos/get", "https://api.github.com/repos/acme/web", 200, 100, 5, false, null)]);

    [Fact]
    public void Usage_totals_land_on_the_first_turn_and_turns_count_as_steps()
    {
        const string stdout = """
            {"type":"result","subtype":"success","is_error":false,"num_turns":3,"result":"Done.","total_cost_usd":0.16,
             "usage":{"input_tokens":12,"cache_creation_input_tokens":1000,"cache_read_input_tokens":50000,"output_tokens":300}}
            """;
        var run = ClaudeCodeOutput.ToRun("2a-search", "t1", 1, stdout, "", Answered, 900, null, out var reported);

        Assert.Null(run.Failure);
        Assert.Equal("2a-search@cc", run.Variant);
        Assert.Equal(3, run.Steps);
        Assert.Equal(12, run.UncachedInputTokens);
        Assert.Equal(50000, run.CacheReadTokens);
        Assert.Equal(1000, run.CacheWriteTokens);
        Assert.Equal(300, run.OutputTokens);
        Assert.Equal(0.16m, reported);
        Assert.Single(run.ApiCalls);
        Assert.Equal("Done.", run.FinalText);
    }

    [Fact]
    public void No_submitted_answer_is_a_failure()
    {
        const string stdout = """{"is_error":false,"num_turns":1,"result":"I think main.","usage":{"input_tokens":5,"output_tokens":5}}""";
        var run = ClaudeCodeOutput.ToRun("1-curated", "t1", 1, stdout, "", new ClaudeCodeLog(null, null, []), 10, null, out _);
        Assert.Equal("finished without submit_answer", run.Failure);
    }

    [Fact]
    public void Claude_errors_and_unreadable_output_are_failures()
    {
        var limit = ClaudeCodeOutput.ToRun("1-curated", "t1", 1, """{"is_error":true,"subtype":"error_max_turns","num_turns":25}""", "",
            Answered, 10, null, out _);
        Assert.Equal("claude: error_max_turns", limit.Failure);

        var crash = ClaudeCodeOutput.ToRun("1-curated", "t1", 1, "", "not logged in", null, 10, null, out _);
        Assert.Equal("claude output unreadable: not logged in", crash.Failure);

        var timeout = ClaudeCodeOutput.ToRun("1-curated", "t1", 1, null, "", Answered, 10, "timeout after 8 min", out _);
        Assert.Equal("timeout after 8 min", timeout.Failure);
    }

    [Fact]
    public void Specialist_calls_from_the_log_count_toward_the_router_run()
    {
        const string router = """{"num_turns":2,"usage":{"input_tokens":10,"cache_read_input_tokens":900,"output_tokens":50}}""";
        const string specialist = """{"num_turns":3,"result":"atlas-api","usage":{"input_tokens":5,"cache_creation_input_tokens":2000,"output_tokens":80}}""";
        var spec = ClaudeCodeOutput.Read(specialist, "", "org", 700);
        var log = Answered with { SubagentCalls = spec.Calls };

        var run = ClaudeCodeOutput.ToRun("3-router", "t1", 1, router, "", log, 1000, null, out _);

        Assert.Equal("atlas-api", spec.Text);
        Assert.Null(spec.Error);
        Assert.Equal(5, run.Steps); // 2 router turns + 3 specialist turns
        Assert.Equal(["main", "org"], run.ModelCalls.Select(c => c.Agent).Distinct());
        Assert.Equal(910 + 2005, run.ModelCalls.Sum(c => c.InputTokens));
        Assert.Equal(130, run.OutputTokens);
    }

    [Fact]
    public void The_mcp_server_command_keeps_the_dll_when_started_through_dotnet()
    {
        var host = Path.Combine("dotnet-root", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var dll = Path.Combine("cli", "toolscale.dll");
        var (command, args) = Toolscale.Cli.ClaudeCodeCommands.SelfCommand(host, dll, ["mcp", "--variant", "2a"]);
        Assert.Equal(host, command);
        Assert.Equal([dll, "mcp", "--variant", "2a"], args);

        var apphost = Path.Combine("cli", OperatingSystem.IsWindows() ? "toolscale.exe" : "toolscale");
        var (exe, exeArgs) = Toolscale.Cli.ClaudeCodeCommands.SelfCommand(apphost, dll, ["mcp"]);
        Assert.Equal(apphost, exe);
        Assert.Equal(["mcp"], exeArgs);
    }

    [Fact]
    public void A_run_that_never_reached_the_model_is_not_scored()
    {
        var crash = ClaudeCodeOutput.ToRun("1-curated", "t1", 1, "", "usage limit reached", null, 10, null, out _);
        Assert.True(ClaudeCodeOutput.ModelNeverRan(crash));

        var gaveUp = ClaudeCodeOutput.ToRun("1-curated", "t1", 1,
            """{"is_error":true,"subtype":"error_max_turns","num_turns":25,"usage":{"input_tokens":900,"output_tokens":40}}""", "",
            new ClaudeCodeLog(null, null, []), 10, null, out _);
        Assert.False(ClaudeCodeOutput.ModelNeverRan(gaveUp));
    }
}
