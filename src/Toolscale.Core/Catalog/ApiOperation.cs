namespace Toolscale.Core.Catalog;

/// <summary>One operation from the GitHub REST OpenAPI description, reduced to what an agent needs.</summary>
public sealed record ApiOperation(
    string Id,
    string ToolName,
    string Method,
    string PathTemplate,
    string Tag,
    string Category,
    string Subcategory,
    string Domain,
    string Summary,
    string Description,
    IReadOnlyList<ApiParameter> Parameters,
    IReadOnlyList<string> ResponseFields,
    string? DocsUrl)
{
    public bool IsReadOnly => Method == "GET";

    public IEnumerable<ApiParameter> PathParameters => Parameters.Where(p => p.In == "path");

    public IEnumerable<ApiParameter> QueryParameters => Parameters.Where(p => p.In == "query");

    /// <summary>A one-line signature, e.g. <c>GET /repos/{owner}/{repo}/issues — List repository issues</c>.</summary>
    public string Signature => $"{Method} {PathTemplate} — {Summary}";
}

public sealed record ApiParameter(
    string Name,
    string In,
    bool Required,
    string Type,
    string Description,
    IReadOnlyList<string>? Enum,
    string? Default);
