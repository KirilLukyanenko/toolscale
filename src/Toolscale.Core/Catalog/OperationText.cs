using System.Text;
using System.Text.Json;
using Toolscale.Core.Search;

namespace Toolscale.Core.Catalog;

/// <summary>How operations are shown to the model and indexed for search.</summary>
public static class OperationText
{
    /// <summary>The text the BM25 index sees: id, summary, path words, parameter names and the start of the description.</summary>
    public static string ForIndex(ApiOperation op) =>
        $"{op.Id} {op.Summary} {op.Summary} {op.PathTemplate} {op.Category} {op.Subcategory} " +
        $"{string.Join(' ', op.Parameters.Select(p => p.Name))} {Truncate(op.Description, 300)}";

    public static Bm25Index<ApiOperation> BuildIndex(IEnumerable<ApiOperation> operations) =>
        new(operations, ForIndex);

    /// <summary>A compact description of one operation: the signature, its parameters and the response fields.</summary>
    public static string Describe(ApiOperation op, int maxDescription = 400)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"operation_id: {op.Id}");
        sb.AppendLine($"{op.Method} {op.PathTemplate}");
        sb.AppendLine($"summary: {op.Summary}");
        if (op.Description.Length > 0) sb.AppendLine($"description: {Truncate(op.Description, maxDescription)}");
        if (op.Parameters.Count > 0)
        {
            sb.AppendLine("parameters:");
            foreach (var p in op.Parameters)
            {
                var flags = p.Required ? "required" : "optional";
                var values = p.Enum is { Count: > 0 } ? $" one of [{string.Join(", ", p.Enum)}]" : "";
                var def = p.Default is null ? "" : $" default {p.Default}";
                sb.AppendLine($"  - {p.Name} ({p.In}, {p.Type}, {flags}{values}{def}): {Truncate(p.Description, 160)}");
            }
        }

        if (op.ResponseFields.Count > 0)
            sb.AppendLine($"response fields: {string.Join(", ", op.ResponseFields.Take(30))}");
        return sb.ToString();
    }

    /// <summary>The tool description used when an operation is exposed as its own tool.</summary>
    public static string ToolDescription(ApiOperation op) =>
        Truncate($"{op.Summary}. {op.Method} {op.PathTemplate}. {op.Description}", 600);

    /// <summary>JSON schema for the tool input: one property per path or query parameter.</summary>
    public static JsonElement InputSchema(ApiOperation op)
    {
        var properties = new Dictionary<string, object>();
        foreach (var p in op.Parameters)
        {
            var prop = new Dictionary<string, object> { ["type"] = JsonType(p.Type), ["description"] = Truncate(p.Description, 200) };
            if (p.Enum is { Count: > 0 } && p.Type == "string") prop["enum"] = p.Enum;
            if (p.Type == "array") prop["items"] = new Dictionary<string, object> { ["type"] = "string" };
            properties[p.Name] = prop;
        }

        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = op.Parameters.Where(p => p.Required).Select(p => p.Name).ToArray(),
        };
        return JsonSerializer.SerializeToElement(schema);
    }

    private static string JsonType(string type) => type switch
    {
        "integer" or "number" or "boolean" or "string" or "array" => type,
        _ => "string",
    };

    public static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";
}
