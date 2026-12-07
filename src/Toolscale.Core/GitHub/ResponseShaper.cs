using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolscale.Core.GitHub;

/// <summary>
/// Makes a GitHub response cheaper to read: drops hypermedia URLs and nested owner/user blobs down to their login,
/// then caps the length. Every variant whose results reach the model uses the same shaper (ADR-0007).
/// </summary>
public static class ResponseShaper
{
    public const int DefaultMaxChars = 16_000;

    public static string Shape(ApiCallResult result, int maxChars = DefaultMaxChars)
    {
        if (result.Error is not null) return "ERROR: " + result.Error;
        string text;
        try
        {
            var node = JsonNode.Parse(result.Body);
            text = node is null ? result.Body : Slim(node)?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            text = result.Body;
        }

        if (!result.Ok) text = $"HTTP {result.Status}: {text}";
        if (text.Length > maxChars)
            text = text[..maxChars] + $"… [truncated, {text.Length - maxChars} more characters; narrow the query or use per_page/page]";
        if (result.NextPageHint is not null) text += "\n" + result.NextPageHint;
        return text;
    }

    private static readonly HashSet<string> UserKeys = ["owner", "user", "author", "committer", "assignee", "creator", "merged_by", "closed_by", "actor", "triggering_actor", "uploader", "requested_reviewer"];

    private static JsonNode? Slim(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                var outArray = new JsonArray();
                foreach (var item in array) outArray.Add(Slim(item?.DeepClone()));
                return outArray;
            case JsonObject obj:
                var outObj = new JsonObject();
                foreach (var (key, value) in obj)
                {
                    if (key == "url" || key.EndsWith("_url", StringComparison.Ordinal) || key == "node_id" || key == "_links") continue;
                    if (UserKeys.Contains(key) && value is JsonObject user && user["login"] is { } login)
                    {
                        outObj[key] = login.DeepClone();
                        continue;
                    }

                    outObj[key] = Slim(value?.DeepClone());
                }

                return outObj;
            default:
                return node?.DeepClone();
        }
    }
}
