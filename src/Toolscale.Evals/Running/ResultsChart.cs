using System.Globalization;
using System.Net;
using System.Text;

namespace Toolscale.Evals.Running;

/// <summary>
/// The README picture: two bar panels side by side, one bar per variant, same row order: long-tail tasks solved, and
/// cost per run. Drawn from the same summaries as the table, as a light and a dark SVG for GitHub's
/// <c>&lt;picture&gt;</c>. One series per panel, so one hue and no legend; every bar carries its value.
/// </summary>
public static class ResultsChart
{
    private sealed record Theme(string Surface, string Text, string Muted, string Rule, string Bar);

    // Reference palette slot 1, validated against each surface (white, and GitHub's dark #0d1117).
    private static readonly Theme Light = new("#ffffff", "#191919", "#666666", "#d9d9d9", "#257de0");
    private static readonly Theme Dark = new("#0d1117", "#efefef", "#9c9c9c", "#3a3f47", "#338ced");

    private const int Width = 760, LabelWidth = 130, PanelGap = 40, Top = 64, Row = 34, BarHeight = 18;

    public static string Svg(IReadOnlyList<VariantSummary> summaries, string caption, bool dark)
    {
        var t = dark ? Dark : Light;
        var inv = CultureInfo.InvariantCulture;
        var rows = summaries.OrderBy(s => s.Variant, StringComparer.Ordinal).ToList();
        var height = Top + rows.Count * Row + 44;
        var panel = (Width - LabelWidth - PanelGap - 20) / 2.0;
        var left = LabelWidth;
        var right = LabelWidth + panel + PanelGap;
        var maxCost = (double)rows.Max(s => s.MeanCostUsd);

        var sb = new StringBuilder();
        sb.Append(inv, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Width}\" height=\"{height}\" viewBox=\"0 0 {Width} {height}\" ")
          .Append("font-family=\"-apple-system, BlinkMacSystemFont, 'Segoe UI', Helvetica, Arial, sans-serif\" role=\"img\" ")
          .Append("aria-label=\"Long-tail tasks solved and cost per run, by variant\">\n");
        sb.Append(inv, $"<rect width=\"{Width}\" height=\"{height}\" fill=\"{t.Surface}\"/>\n");
        Title(left, "Long-tail tasks solved", "share of runs, 17 rare-endpoint tasks");
        Title(right, "Cost per run", "USD at API prices");

        for (var i = 0; i < rows.Count; i++)
        {
            var s = rows[i];
            var y = Top + i * Row;
            var mid = y + BarHeight / 2.0;
            sb.Append(inv, $"<text x=\"{LabelWidth - 12}\" y=\"{mid}\" dy=\"0.35em\" text-anchor=\"end\" font-size=\"13\" fill=\"{t.Text}\">{Esc(Name(s.Variant))}</text>\n");
            var tail = s.SuccessByTier.TryGetValue("long-tail", out var v) ? v : 0;
            Bar(left, y, panel * 0.82 * tail, (tail * 100).ToString("F0", inv) + "%");
            Bar(right, y, panel * 0.82 * (double)s.MeanCostUsd / maxCost, "$" + s.MeanCostUsd.ToString(s.MeanCostUsd < 0.1m ? "F3" : "F2", inv));
        }

        // Baselines: the bars grow from them.
        var bottom = Top + rows.Count * Row - (Row - BarHeight);
        foreach (var x in new[] { left, right })
            sb.Append(inv, $"<line x1=\"{x}\" y1=\"{Top - 6}\" x2=\"{x}\" y2=\"{bottom + 6}\" stroke=\"{t.Rule}\" stroke-width=\"1\"/>\n");
        sb.Append(inv, $"<text x=\"{left}\" y=\"{height - 16}\" font-size=\"12\" fill=\"{t.Muted}\">{Esc(caption)}</text>\n");
        sb.Append("</svg>\n");
        return sb.ToString();

        void Title(double x, string title, string sub)
        {
            sb.Append(inv, $"<text x=\"{x}\" y=\"24\" font-size=\"15\" font-weight=\"600\" fill=\"{t.Text}\">{Esc(title)}</text>\n");
            sb.Append(inv, $"<text x=\"{x}\" y=\"42\" font-size=\"12\" fill=\"{t.Muted}\">{Esc(sub)}</text>\n");
        }

        void Bar(double x, double y, double w, string label)
        {
            // Rounded at the data end only: a square-cornered rect under the left half anchors it to the baseline.
            if (w >= 1)
            {
                sb.Append(inv, $"<rect x=\"{x:F1}\" y=\"{y}\" width=\"{w:F1}\" height=\"{BarHeight}\" rx=\"4\" fill=\"{t.Bar}\"/>\n");
                sb.Append(inv, $"<rect x=\"{x:F1}\" y=\"{y}\" width=\"{Math.Min(w, 4):F1}\" height=\"{BarHeight}\" fill=\"{t.Bar}\"/>\n");
            }

            sb.Append(inv, $"<text x=\"{x + w + 6:F1}\" y=\"{y + BarHeight / 2.0}\" dy=\"0.35em\" font-size=\"12\" fill=\"{t.Text}\">{Esc(label)}</text>\n");
        }
    }

    /// <summary>"0-all-tools@cc" → "0 · all tools".</summary>
    private static string Name(string variant)
    {
        var bare = variant.Split('@')[0];
        var dash = bare.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? bare : bare[..dash] + " · " + bare[(dash + 1)..].Replace('-', ' ');
    }

    private static string Esc(string s) => WebUtility.HtmlEncode(s);
}
