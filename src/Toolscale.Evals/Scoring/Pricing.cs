using System.Text.Json;
using Toolscale.Agents;

namespace Toolscale.Evals.Scoring;

/// <summary>USD per million tokens for one model (evals/prices.json).</summary>
public sealed record ModelPrice(decimal Input, decimal CacheWrite, decimal CacheRead, decimal Output);

public sealed class Pricing(IReadOnlyDictionary<string, ModelPrice> prices)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Loads the price table; keys starting with "_" are notes, not models.</summary>
    public static Pricing Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return new(doc.RootElement.EnumerateObject()
            .Where(p => !p.Name.StartsWith('_'))
            .ToDictionary(p => p.Name, p => p.Value.Deserialize<ModelPrice>(Options)!));
    }

    public IEnumerable<string> Models => prices.Keys;

    public ModelPrice For(string model) =>
        prices.TryGetValue(model, out var p) ? p : throw new InvalidOperationException($"No price for model {model} in evals/prices.json.");

    public decimal Cost(string model, AgentRun run) =>
        Cost(model, run.UncachedInputTokens, run.CacheWriteTokens, run.CacheReadTokens, run.OutputTokens);

    public decimal Cost(string model, long input, long cacheWrite, long cacheRead, long output)
    {
        var p = For(model);
        return (input * p.Input + cacheWrite * p.CacheWrite + cacheRead * p.CacheRead + output * p.Output) / 1_000_000m;
    }
}
