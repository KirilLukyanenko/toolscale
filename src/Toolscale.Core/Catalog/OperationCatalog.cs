using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolscale.Core.Catalog;

/// <summary>All operations of the GitHub REST API, loaded from the official OpenAPI description.</summary>
public sealed partial class OperationCatalog
{
    private static readonly string[] Methods = ["get", "post", "put", "patch", "delete"];
    private const int MaxToolNameLength = 64;

    private readonly Dictionary<string, ApiOperation> _byId;
    private readonly Dictionary<string, ApiOperation> _byToolName;

    public OperationCatalog(IReadOnlyList<ApiOperation> operations, string apiVersion)
    {
        All = operations;
        ApiVersion = apiVersion;
        _byId = operations.ToDictionary(o => o.Id, StringComparer.Ordinal);
        _byToolName = operations.ToDictionary(o => o.ToolName, StringComparer.Ordinal);
    }

    public IReadOnlyList<ApiOperation> All { get; }

    public string ApiVersion { get; }

    /// <summary>The operations an agent in this project may call: GET only (ADR-0006).</summary>
    public IEnumerable<ApiOperation> ReadOnly => All.Where(o => o.IsReadOnly);

    public ApiOperation? FindById(string id) => _byId.GetValueOrDefault(id);

    public ApiOperation? FindByToolName(string toolName) => _byToolName.GetValueOrDefault(toolName);

    public IEnumerable<ApiOperation> InDomain(string domain) => ReadOnly.Where(o => o.Domain == domain);

    public static OperationCatalog Load(string path)
    {
        using var file = File.OpenRead(path);
        using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress)
            : file;
        using var doc = JsonDocument.Parse(stream);
        return Parse(doc.RootElement);
    }

    public static OperationCatalog Parse(JsonElement root)
    {
        var resolver = new RefResolver(root);
        var operations = new List<ApiOperation>();
        foreach (var path in root.GetProperty("paths").EnumerateObject())
        {
            var shared = path.Value.TryGetProperty("parameters", out var sp) ? sp : default;
            foreach (var method in Methods)
            {
                if (!path.Value.TryGetProperty(method, out var op)) continue;
                operations.Add(ParseOperation(path.Name, method.ToUpperInvariant(), op, shared, resolver));
            }
        }

        var version = root.GetProperty("info").TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
        return new OperationCatalog(operations, version);
    }

    private static ApiOperation ParseOperation(string path, string method, JsonElement op, JsonElement shared, RefResolver resolver)
    {
        var id = op.GetProperty("operationId").GetString()!;
        var tag = op.TryGetProperty("tags", out var tags) && tags.GetArrayLength() > 0 ? tags[0].GetString()! : "misc";
        var category = tag;
        var subcategory = "";
        if (op.TryGetProperty("x-github", out var xg))
        {
            category = Str(xg, "category") ?? tag;
            subcategory = Str(xg, "subcategory") ?? "";
        }

        var parameters = new List<ApiParameter>();
        foreach (var source in new[] { shared, op.TryGetProperty("parameters", out var p) ? p : default })
        {
            if (source.ValueKind != JsonValueKind.Array) continue;
            foreach (var raw in source.EnumerateArray())
            {
                var param = resolver.Resolve(raw);
                var where = Str(param, "in") ?? "query";
                if (where is not ("path" or "query")) continue;
                parameters.Add(ParseParameter(param, where, resolver));
            }
        }

        string? docs = op.TryGetProperty("externalDocs", out var ed) ? Str(ed, "url") : null;
        return new ApiOperation(
            Id: id,
            ToolName: ToToolName(id),
            Method: method,
            PathTemplate: path,
            Tag: tag,
            Category: category,
            Subcategory: subcategory,
            Domain: Domains.For(tag, category),
            Summary: Str(op, "summary") ?? id,
            Description: Clean(Str(op, "description") ?? ""),
            Parameters: parameters,
            ResponseFields: ResponseFields(op, resolver),
            DocsUrl: docs);
    }

    private static ApiParameter ParseParameter(JsonElement param, string where, RefResolver resolver)
    {
        var schema = param.TryGetProperty("schema", out var s) ? resolver.Resolve(s) : default;
        var type = schema.ValueKind == JsonValueKind.Object ? Str(schema, "type") ?? "string" : "string";
        List<string>? values = null;
        if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("enum", out var e))
            values = e.EnumerateArray().Select(x => x.ToString()).ToList();
        string? def = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("default", out var d) ? d.ToString() : null;
        return new ApiParameter(
            Name: Str(param, "name")!,
            In: where,
            Required: where == "path" || (param.TryGetProperty("required", out var r) && r.GetBoolean()),
            Type: type,
            Description: Clean(Str(param, "description") ?? ""),
            Enum: values,
            Default: def);
    }

    /// <summary>Top-level field names of the success response, to describe it without the full schema.</summary>
    private static IReadOnlyList<string> ResponseFields(JsonElement op, RefResolver resolver)
    {
        if (!op.TryGetProperty("responses", out var responses)) return [];
        foreach (var code in new[] { "200", "201" })
        {
            if (!responses.TryGetProperty(code, out var resp)) continue;
            resp = resolver.Resolve(resp);
            if (!resp.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("application/json", out var json) ||
                !json.TryGetProperty("schema", out var schema)) return [];
            schema = resolver.Resolve(schema);
            var prefix = "";
            if (Str(schema, "type") == "array" && schema.TryGetProperty("items", out var items))
            {
                schema = resolver.Resolve(items);
                prefix = "[]";
            }

            foreach (var combinator in new[] { "allOf", "oneOf", "anyOf" })
                if (schema.TryGetProperty(combinator, out var parts) && parts.GetArrayLength() > 0)
                    schema = resolver.Resolve(parts[0]);

            if (!schema.TryGetProperty("properties", out var props)) return prefix.Length > 0 ? ["[]"] : [];
            return props.EnumerateObject().Select(x => prefix + x.Name).ToList();
        }

        return [];
    }

    public static string ToToolName(string operationId)
    {
        var name = NonToolChars().Replace(operationId, "_");
        if (name.Length <= MaxToolNameLength) return name;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(operationId)))[..8];
        return name[..(MaxToolNameLength - 9)] + "_" + hash;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    /// <summary>Drops markdown links and collapses whitespace so descriptions are cheap to put in a prompt.</summary>
    private static string Clean(string text)
    {
        text = MarkdownLink().Replace(text, "$1");
        return Whitespace().Replace(text, " ").Trim();
    }

    [GeneratedRegex("[^A-Za-z0-9_-]+")]
    private static partial Regex NonToolChars();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private sealed class RefResolver(JsonElement root)
    {
        public JsonElement Resolve(JsonElement element)
        {
            for (var depth = 0; depth < 10; depth++)
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("$ref", out var r)) return element;
                var pointer = r.GetString()!;
                if (!pointer.StartsWith("#/", StringComparison.Ordinal)) return element;
                var current = root;
                foreach (var segment in pointer[2..].Split('/'))
                    current = current.GetProperty(segment.Replace("~1", "/").Replace("~0", "~"));
                element = current;
            }

            return element;
        }
    }
}
