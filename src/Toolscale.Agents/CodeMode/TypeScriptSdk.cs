using System.Text;
using System.Text.RegularExpressions;
using Toolscale.Core.Catalog;
using Toolscale.Core.Search;

namespace Toolscale.Agents.CodeMode;

/// <summary>
/// The typed SDK the code-mode model programs against: one method per GET operation, named after the operation id
/// (<c>issues/list-labels-for-repo</c> becomes <c>github.issues.listLabelsForRepo</c>). Only signatures are shown to
/// the model, on demand through search; the sandbox resolves calls by name back to operations on the host.
/// </summary>
public sealed partial class TypeScriptSdk
{
    private readonly Dictionary<string, ApiOperation> _byName = new(StringComparer.Ordinal);
    private readonly Bm25Index<ApiOperation> _index;

    public TypeScriptSdk(OperationCatalog catalog)
    {
        foreach (var op in catalog.ReadOnly) _byName[MethodName(op)] = op;
        _index = OperationText.BuildIndex(catalog.ReadOnly);
    }

    public int Count => _byName.Count;

    /// <summary>"issues.listLabelsForRepo" for "issues/list-labels-for-repo".</summary>
    public static string MethodName(ApiOperation op)
    {
        var slash = op.Id.IndexOf('/');
        return Camel(op.Id[..slash]) + "." + Camel(op.Id[(slash + 1)..]);
    }

    public ApiOperation? Find(string ns, string method) => _byName.GetValueOrDefault(ns + "." + method);

    public string Search(string query, int limit)
    {
        var hits = _index.Search(query, Math.Clamp(limit, 1, 15));
        if (hits.Count == 0) return "No SDK methods matched. Try other words.";
        var sb = new StringBuilder();
        foreach (var (op, _) in hits) sb.AppendLine(Signature(op)).AppendLine();
        return sb.ToString().TrimEnd();
    }

    /// <summary>A TypeScript declaration with a doc comment: summary, HTTP route, response fields.</summary>
    public static string Signature(ApiOperation op)
    {
        var sb = new StringBuilder();
        sb.Append("/** ").Append(op.Summary.TrimEnd('.')).Append(". ").Append(op.Method).Append(' ').Append(op.PathTemplate);
        if (op.ResponseFields.Count > 0)
        {
            var array = op.ResponseFields.All(f => f.StartsWith("[]", StringComparison.Ordinal));
            var fields = op.ResponseFields.Select(f => f.TrimStart('[', ']')).Take(14);
            sb.Append("\n *  Returns ").Append(array ? "an array of { " : "{ ").Append(string.Join(", ", fields))
              .Append(op.ResponseFields.Count > 14 ? ", … }" : " }");
        }

        sb.Append(" */\ngithub.").Append(MethodName(op)).Append("(params: { ");
        sb.Append(string.Join("; ", op.Parameters.Where(p => p.In is "path" or "query").Select(p =>
            $"{Key(p.Name)}{(p.Required ? "" : "?")}: {TsType(p)}")));
        sb.Append(" }): Promise<any>");
        return sb.ToString();
    }

    private static string TsType(ApiParameter p) => p.Enum is { Count: > 0 } e && e.Count <= 8
        ? string.Join(" | ", e.Select(v => $"\"{v}\""))
        : p.Type switch
        {
            "integer" or "number" => "number",
            "boolean" => "boolean",
            "array" => "string[]",
            _ => "string",
        };

    private static string Key(string name) => IdentifierRegex().IsMatch(name) ? name : $"\"{name}\"";

    private static string Camel(string kebab)
    {
        var parts = kebab.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts[0] + string.Concat(parts.Skip(1).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    [GeneratedRegex("^[A-Za-z_$][A-Za-z0-9_$]*$")]
    private static partial Regex IdentifierRegex();
}
