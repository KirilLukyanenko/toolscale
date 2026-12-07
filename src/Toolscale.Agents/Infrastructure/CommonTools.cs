using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Toolscale.Agents.Infrastructure;

public static class CommonTools
{
    public const string SubmitAnswerName = "submit_answer";

    /// <summary>Every variant ends with this tool; calling it ends the agent loop (ADR-0008).</summary>
    public static AIFunction SubmitAnswer(RunContext run) => AIFunctionFactory.Create(
        ([Description("The final answer, in the shape the task asks for: a JSON array for lists, a number, a string or a boolean.")] JsonElement answer,
         [Description("One short sentence on how the answer was found.")] string? notes = null) =>
        {
            run.Submit(answer, notes);
            if (FunctionInvokingChatClient.CurrentContext is { } context) context.Terminate = true;
            return "Answer recorded.";
        },
        SubmitAnswerName,
        "Submit the final answer to the task. Call it exactly once, when you are done.");
}
