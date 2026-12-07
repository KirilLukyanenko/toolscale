using System.Globalization;
using System.Text.Json;
using Toolscale.Evals.Tasks;

namespace Toolscale.Evals.Scoring;

public sealed record AnswerScore(bool Success, double F1, double Precision, double Recall, string? Reason);

/// <summary>Deterministic answer scoring; no LLM judge (ADR-0008).</summary>
public static class Scorer
{
    public static AnswerScore Score(EvalTask task, Expected expected, JsonElement? answer)
    {
        if (answer is null) return new(false, 0, 0, 0, "no answer");
        var a = answer.Value;
        return task.Answer switch
        {
            AnswerKind.Set => ScoreSet(expected, a),
            AnswerKind.Number => Single(TryNumber(a) is { } n && expected.Value is IConvertible v && n == Convert.ToDecimal(v, CultureInfo.InvariantCulture), a),
            AnswerKind.Boolean => Single(TryBool(a) is { } b && expected.Value is bool e && b == e, a),
            _ => Single(Accepted(expected).Contains(Normalize(Text(a))), a),
        };
    }

    private static AnswerScore Single(bool ok, JsonElement answer) =>
        new(ok, ok ? 1 : 0, ok ? 1 : 0, ok ? 1 : 0, ok ? null : $"got {Shorten(answer.GetRawText())}");

    private static AnswerScore ScoreSet(Expected expected, JsonElement answer)
    {
        var want = ((IEnumerable<object>)expected.Value).Select(v => Normalize(Convert.ToString(v, CultureInfo.InvariantCulture)!)).ToHashSet();
        var got = Items(answer).Select(Normalize).Where(x => x.Length > 0).ToHashSet();
        if (want.Count == 0 && got.Count == 0) return new(true, 1, 1, 1, null);
        var hit = got.Count(want.Contains);
        var precision = got.Count == 0 ? 0 : (double)hit / got.Count;
        var recall = want.Count == 0 ? 0 : (double)hit / want.Count;
        var f1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall);
        var ok = got.SetEquals(want);
        string? reason = null;
        if (!ok)
        {
            var missing = want.Except(got).ToList();
            var extra = got.Except(want).ToList();
            reason = $"missing [{string.Join(", ", missing)}] extra [{string.Join(", ", extra)}]";
        }

        return new(ok, f1, precision, recall, reason);
    }

    private static IEnumerable<string> Items(JsonElement answer) => answer.ValueKind switch
    {
        JsonValueKind.Array => answer.EnumerateArray().Select(Text),
        JsonValueKind.String => (answer.GetString() ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries),
        _ => [Text(answer)],
    };

    private static IEnumerable<string> Accepted(Expected expected) =>
        new[] { expected.Value }.Concat(expected.Alternatives ?? []).Select(v => Normalize(Convert.ToString(v, CultureInfo.InvariantCulture)!));

    private static string Text(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Object when e.TryGetProperty("name", out var n) => Text(n),
        _ => e.GetRawText(),
    };

    /// <summary>Trim, case-fold, drop surrounding quotes and backticks, a leading '#', and a trailing full stop.</summary>
    public static string Normalize(string s)
    {
        s = s.Trim().Trim('"', '\'', '`').Trim();
        if (s.StartsWith('#') && s.Length > 1 && char.IsDigit(s[1])) s = s[1..];
        if (s.EndsWith('.') && !s.EndsWith("..", StringComparison.Ordinal)) s = s[..^1];
        return s.ToLowerInvariant();
    }

    private static decimal? TryNumber(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDecimal(),
        JsonValueKind.String when decimal.TryParse(Normalize(e.GetString() ?? ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    private static bool? TryBool(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => Normalize(e.GetString() ?? "") switch { "true" or "yes" => true, "false" or "no" => false, _ => null },
        _ => null,
    };

    private static string Shorten(string s) => s.Length <= 120 ? s : s[..117] + "...";
}
