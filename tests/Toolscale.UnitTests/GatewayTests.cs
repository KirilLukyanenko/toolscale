using System.Text.Json;
using Toolscale.Core.GitHub;

namespace Toolscale.UnitTests;

public class GatewayTests
{
    private static readonly GitHubOptions Options = new() { AllowedOwners = ["toolscale-fixtures"] };

    private static Dictionary<string, JsonElement> Args(object args) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args))!;

    [Fact]
    public void Builds_path_and_query()
    {
        var op = CatalogFixture.Catalog.FindById("issues/list-for-repo")!;
        var (url, error) = HttpGitHubGateway.BuildUrl(op, Args(new { owner = "toolscale-fixtures", repo = "a b", state = "closed", per_page = 50 }), Options);
        Assert.Null(error);
        Assert.Equal("/repos/toolscale-fixtures/a%20b/issues?state=closed&per_page=50", url);
    }

    [Fact]
    public void Refuses_writes()
    {
        var op = CatalogFixture.Catalog.FindById("issues/create")!;
        var (_, error) = HttpGitHubGateway.BuildUrl(op, Args(new { owner = "toolscale-fixtures", repo = "x" }), Options);
        Assert.Contains("only read", error);
    }

    [Fact]
    public void Refuses_owners_outside_the_fixture_and_unknown_parameters()
    {
        var op = CatalogFixture.Catalog.FindById("issues/list-for-repo")!;
        Assert.Contains("outside the fixture", HttpGitHubGateway.BuildUrl(op, Args(new { owner = "microsoft", repo = "x" }), Options).Error);
        Assert.Contains("Unknown parameter", HttpGitHubGateway.BuildUrl(op, Args(new { owner = "toolscale-fixtures", repo = "x", foo = 1 }), Options).Error);
    }

    [Fact]
    public void Path_parameters_cannot_escape_their_segment()
    {
        var op = CatalogFixture.Catalog.FindById("repos/get")!;
        var (url, _) = HttpGitHubGateway.BuildUrl(op, Args(new { owner = "toolscale-fixtures", repo = "../../user" }), Options);
        Assert.Equal("/repos/toolscale-fixtures/..%2F..%2Fuser", url);
    }

    [Fact]
    public void Shaper_drops_hypermedia_and_flattens_users()
    {
        var body = """[{"number":1,"url":"x","html_url":"y","node_id":"n","user":{"login":"kirill","id":5},"labels":[{"name":"bug","url":"z"}]}]""";
        var shaped = ResponseShaper.Shape(new ApiCallResult(200, body, null, null));
        Assert.Equal("""[{"number":1,"user":"kirill","labels":[{"name":"bug"}]}]""", shaped);
    }
}
