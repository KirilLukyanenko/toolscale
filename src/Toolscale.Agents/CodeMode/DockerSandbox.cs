using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolscale.Agents.CodeMode;

public sealed record SandboxOptions
{
    /// <summary>Pinned Deno image (official, Alpine).</summary>
    public string Image { get; init; } = "denoland/deno:alpine-2.9.8";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    public int MemoryMb { get; init; } = 256;

    /// <summary>API calls one script may make.</summary>
    public int MaxCalls { get; init; } = 200;

    /// <summary>Console lines kept per script.</summary>
    public int MaxLogLines { get; init; } = 200;
}

/// <summary>
/// One Docker container per script (ADR-0005): no network, read-only root filesystem, non-root user, no capabilities,
/// memory, CPU and process limits, a wall-clock timeout, and Deno with no permissions at all. The only way out is the
/// JSON-line protocol on stdin/stdout, which the host answers through the read-only gateway.
/// </summary>
public sealed class DockerSandbox(SandboxOptions? options = null) : ISandbox
{
    private readonly SandboxOptions _options = options ?? new SandboxOptions();
    private static readonly Lazy<string> RuntimeDirectory = new(WriteRuntime);

    public static string RuntimeSource()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("toolscale.runtime.ts")!;
        return new StreamReader(stream).ReadToEnd();
    }

    /// <summary>Writes the runtime to a content-addressed temp folder, mounted read-only into every container.</summary>
    private static string WriteRuntime()
    {
        var source = RuntimeSource();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..12];
        var dir = Path.Combine(Path.GetTempPath(), "toolscale-sandbox", hash);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "runtime.ts");
        if (!File.Exists(file)) File.WriteAllText(file, source);
        return dir;
    }

    public static bool IsAvailable()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("docker", "version --format {{.Server.Version}}")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            })!;
            p.WaitForExit(15_000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public IReadOnlyList<string> DockerArguments(string name) =>
    [
        "run", "-i", "--rm", "--name", name,
        "--network", "none",
        "--read-only", "--tmpfs", "/tmp:rw,size=64m",
        "--memory", $"{_options.MemoryMb}m", "--memory-swap", $"{_options.MemoryMb}m", "--cpus", "1", "--pids-limit", "64",
        "--user", "1000:1000", "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
        "-e", "DENO_DIR=/tmp/deno", "-e", "NO_COLOR=1",
        "-v", $"{RuntimeDirectory.Value}:/sandbox:ro",
        _options.Image,
        "run", "--no-prompt", "--no-remote", "--no-npm", "--no-config", "/sandbox/runtime.ts",
    ];

    public async Task<SandboxResult> RunAsync(string code, Func<SandboxCall, CancellationToken, Task<SandboxAnswer>> onCall, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var name = "toolscale-sbx-" + Guid.NewGuid().ToString("N")[..12];
        var psi = new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in DockerArguments(name)) psi.ArgumentList.Add(a);

        var logs = new List<string>();
        var calls = 0;
        string? result = null, error = null;
        using var process = Process.Start(psi)!;
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.Timeout);
        try
        {
            await Send(new { code });
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                JsonElement msg;
                try { msg = JsonDocument.Parse(line).RootElement; }
                catch (JsonException) { Log(line); continue; }

                switch (msg.TryGetProperty("type", out var t) ? t.GetString() : null)
                {
                    case "call":
                        var id = msg.GetProperty("id").GetInt32();
                        SandboxAnswer answer;
                        if (++calls > _options.MaxCalls)
                            answer = new SandboxAnswer(0, null, $"call limit of {_options.MaxCalls} per script reached");
                        else
                            answer = await onCall(new SandboxCall(msg.GetProperty("ns").GetString() ?? "", msg.GetProperty("method").GetString() ?? "",
                                msg.TryGetProperty("args", out var args) ? args.Clone() : default), timeout.Token);
                        await Send(new { id, status = answer.Status, data = answer.Data, error = answer.Error });
                        break;
                    case "log":
                        Log(msg.GetProperty("text").GetString() ?? "");
                        break;
                    case "done":
                        result = msg.GetProperty("result").GetRawText();
                        break;
                    case "error":
                        error = msg.GetProperty("message").GetString();
                        break;
                    default:
                        Log(line);
                        break;
                }

                if (result is not null || error is not null) break;
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            error = $"script timed out after {_options.Timeout.TotalSeconds:F0}s";
            Kill(name);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            Kill(name);
            throw;
        }

        if (result is null && error is null)
        {
            var err = (await stderr).Trim();
            error = process.HasExited && process.ExitCode == 137 ? "script was killed (memory limit)" :
                $"sandbox exited without a result{(err.Length > 0 ? ": " + err[..Math.Min(err.Length, 500)] : "")}";
        }

        return new SandboxResult(result, logs, error, calls, Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        Task Send(object message) => process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message)).ContinueWith(_ => process.StandardInput.FlushAsync()).Unwrap();

        void Log(string text)
        {
            if (logs.Count < _options.MaxLogLines) logs.Add(text);
            else if (logs.Count == _options.MaxLogLines) logs.Add("… further output dropped");
        }
    }

    private static void Kill(string name)
    {
        try { Process.Start(new ProcessStartInfo("docker", $"kill {name}") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })?.WaitForExit(10_000); }
        catch (Exception) { /* already gone */ }
    }
}
