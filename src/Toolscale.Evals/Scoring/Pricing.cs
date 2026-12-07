using System.Text.Json;
using Toolscale.Agents;

namespace Toolscale.Evals.Scoring;

/// <summary>USD per million tokens for one model (evals/prices.json).</summary>
public sealed record ModelPrice(decimal Input, decimal CacheWrite, decimal CacheRead, decimal Output);

public sealed class Pricing(IReadOnlyDictionary<string, ModelPrice> prices)
{
    public static Pricing Load(string path) =>
        new(JsonSerializer.Deserialize<Dictionary<string, ModelPrice>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!
            .Where(p => !p.Key.StartsWith('_'))
            .ToDictionary());

    public ModelPrice For(string model) =>
        prices.TryGetValue(model, out var p) ? p : throw new InvalidOperationException($"No price for model {model} in evals/prices.json.");

    public decimal Cost(string model, AgentRun run)
    {
        var p = For(model);
        return (run.UncachedInputTokens * p.Input + run.CacheWriteTokens * p.CacheWrite + run.CacheReadTokens * p.CacheRead + run.OutputTokens * p.Output) / 1_000_000m;
    }
}
