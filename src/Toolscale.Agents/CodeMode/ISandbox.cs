using System.Text.Json;

namespace Toolscale.Agents.CodeMode;

/// <summary>An SDK call made by a script: <c>github.{Namespace}.{Method}(Arguments)</c>.</summary>
public sealed record SandboxCall(string Namespace, string Method, JsonElement Arguments);

/// <summary>The host's answer to one call: data on success, an error message otherwise.</summary>
public sealed record SandboxAnswer(int Status, JsonElement? Data, string? Error);

/// <summary>What a script produced: its return value as JSON, its console output, or the error that stopped it.</summary>
public sealed record SandboxResult(string? ResultJson, IReadOnlyList<string> Logs, string? Error, int Calls, double Milliseconds);

/// <summary>Runs model-written TypeScript in isolation; every API call comes back to the host through <c>onCall</c>.</summary>
public interface ISandbox
{
    Task<SandboxResult> RunAsync(string code, Func<SandboxCall, CancellationToken, Task<SandboxAnswer>> onCall, CancellationToken ct);
}
