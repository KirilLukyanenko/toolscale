using Toolscale.Core.Catalog;

namespace Toolscale.UnitTests;

public class CatalogTests
{
    private static OperationCatalog Catalog => CatalogFixture.Catalog;

    [Fact]
    public void Loads_every_operation_of_the_pinned_description()
    {
        Assert.Equal(1288, Catalog.All.Count);
        Assert.Equal(669, Catalog.ReadOnly.Count());
    }

    [Fact]
    public void Tool_names_are_unique_and_valid_for_the_messages_api()
    {
        var names = Catalog.All.Select(o => o.ToolName).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, n => Assert.Matches("^[A-Za-z0-9_-]{1,64}$", n));
    }

    [Fact]
    public void Resolves_shared_parameters_and_response_fields()
    {
        var op = Catalog.FindById("issues/list-for-repo")!;
        Assert.Equal("GET", op.Method);
        Assert.Equal("/repos/{owner}/{repo}/issues", op.PathTemplate);
        Assert.Contains(op.Parameters, p => p is { Name: "owner", In: "path", Required: true });
        var state = op.Parameters.Single(p => p.Name == "state");
        Assert.Equal(["open", "closed", "all"], state.Enum!);
        Assert.Contains("[]number", op.ResponseFields);
        Assert.Equal(Domains.Issues, op.Domain);
    }

    [Fact]
    public void Every_read_operation_lands_in_a_domain()
    {
        var byDomain = Catalog.ReadOnly.GroupBy(o => o.Domain).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(Domains.Descriptions.Keys.Order(), byDomain.Keys.Order());
        Assert.Equal(669, byDomain.Values.Sum());
    }

    [Fact]
    public void Releases_and_deployments_are_split_out_of_the_repos_tag()
    {
        Assert.Equal(Domains.Releases, Catalog.FindById("repos/list-releases")!.Domain);
        Assert.Equal(Domains.Actions, Catalog.FindById("repos/list-deployments")!.Domain);
        Assert.Equal(Domains.Code, Catalog.FindById("repos/get-content")!.Domain);
    }
}
