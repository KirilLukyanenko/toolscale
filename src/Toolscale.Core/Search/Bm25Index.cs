using System.Text.RegularExpressions;

namespace Toolscale.Core.Search;

/// <summary>
/// A small in-memory BM25 index. It is the client-side search behind the tool-search variant and the code-mode
/// SDK lookup, so both variants find operations the same way and differ only in how they call them.
/// </summary>
public sealed partial class Bm25Index<T>
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    private readonly List<(T Item, Dictionary<string, int> Terms, int Length)> _docs = [];
    private readonly Dictionary<string, int> _documentFrequency = new(StringComparer.Ordinal);
    private double _averageLength;

    public Bm25Index(IEnumerable<T> items, Func<T, string> text)
    {
        foreach (var item in items)
        {
            var tokens = Tokenize(text(item));
            var terms = tokens.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            foreach (var term in terms.Keys)
                _documentFrequency[term] = _documentFrequency.GetValueOrDefault(term) + 1;
            _docs.Add((item, terms, tokens.Count));
        }

        _averageLength = _docs.Count == 0 ? 0 : _docs.Average(d => (double)d.Length);
    }

    public int Count => _docs.Count;

    public IReadOnlyList<(T Item, double Score)> Search(string query, int limit)
    {
        var terms = Tokenize(query).Distinct().ToList();
        if (terms.Count == 0) return [];
        var n = _docs.Count;
        var results = new List<(T, double)>();
        foreach (var (item, docTerms, length) in _docs)
        {
            double score = 0;
            foreach (var term in terms)
            {
                if (!docTerms.TryGetValue(term, out var tf)) continue;
                var df = _documentFrequency[term];
                var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5));
                score += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * length / _averageLength));
            }

            if (score > 0) results.Add((item, score));
        }

        return results.OrderByDescending(r => r.Item2).Take(limit).ToList();
    }

    /// <summary>Lowercases, splits on non-letters and camel/kebab/snake boundaries, drops stop words, stems plurals.</summary>
    public static List<string> Tokenize(string text)
    {
        var spaced = CamelBoundary().Replace(text, "$1 $2");
        var tokens = new List<string>();
        foreach (Match m in Word().Matches(spaced.ToLowerInvariant()))
        {
            var token = Stem(m.Value);
            if (token.Length < 2 || StopWords.Contains(token)) continue;
            tokens.Add(token);
        }

        return tokens;
    }

    private static string Stem(string word)
    {
        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal)) return word[..^3] + "y";
        if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal)) return word[..^1];
        return word;
    }

    private static readonly HashSet<string> StopWords =
    [
        "the", "a", "an", "of", "to", "for", "in", "on", "and", "or", "is", "are", "be", "by", "with", "this", "that",
        "it", "as", "at", "from", "can", "you", "your", "if", "will", "use", "using", "which", "when", "all", "any",
        "only", "not", "more", "about", "see", "information", "endpoint", "api", "github", "returns", "return",
        "get", "list", "token", "oauth", "scope", "need", "personal", "access", "classic", "how", "many", "much",
        "doe", "does", "do", "did", "have", "ha", "has", "what", "who", "there", "their", "its", "me", "tell", "show", "give",
    ];

    [GeneratedRegex("([a-z])([A-Z])")]
    private static partial Regex CamelBoundary();

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex Word();
}
