using Toolscale.Core.Catalog;
using Toolscale.Core.Search;

namespace Toolscale.UnitTests;

public class SearchTests
{
    private static readonly Bm25Index<ApiOperation> Index = OperationText.BuildIndex(CatalogFixture.Catalog.ReadOnly);

    [Theory]
    [InlineData("list issues in a repository", "issues/list-for-repo")]
    [InlineData("labels of a repository", "issues/list-labels-for-repo")]
    [InlineData("reviews on a pull request", "pulls/list-reviews")]
    [InlineData("latest release", "repos/get-latest-release")]
    [InlineData("repository variables for actions", "actions/list-repo-variables")]
    [InlineData("branch protection", "repos/get-branch-protection")]
    public void Finds_the_obvious_operation_in_the_top_five(string query, string expected)
    {
        var hits = Index.Search(query, 5).Select(h => h.Item.Id).ToList();
        Assert.Contains(expected, hits);
    }

    [Fact]
    public void Tokenizer_splits_ids_and_stems_plurals()
    {
        Assert.Equal(["issue", "label", "repo"], Bm25Index<string>.Tokenize("issues/list-labels-for-repo"));
    }
}
