using Toolscale.Core.Catalog;
using Toolscale.Evals.Fixture;

namespace Toolscale.UnitTests;

public class FixtureSeedTests
{
    private static FixtureSpec Spec() => FixtureSpec.Load(Path.Combine(RepoPaths.Root(), "fixtures", "fixture.yaml"));

    private static BuiltHistory Build(FixtureSpec spec, string repo) =>
        new GitHistory(spec, key => $"license text {key}\n").Build(spec.Repo(repo), Directory.CreateTempSubdirectory("toolscale-git-").FullName);

    [Fact]
    public void History_is_deterministic_and_matches_the_spec()
    {
        var spec = Spec();
        var a = Build(spec, "atlas-api");
        var b = Build(spec, "atlas-api");

        Assert.Equal(a.Branches, b.Branches);
        Assert.Equal(a.Tags, b.Tags);
        Assert.Equal(["experiment/grpc", "feature/bulk-import", "main"], a.Branches.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["v1.0.0", "v1.1.0-rc.1"], a.Tags.Keys.Order(StringComparer.Ordinal));

        var repo = spec.Repo("atlas-api");
        var log = GitHistory.Git(a.Directory, null, null, "log", "--format=%an|%aI|%s", "main").Split('\n');
        Assert.Equal(repo.Commits.Count, log.Length);
        var first = repo.Commits[0];
        Assert.Equal($"{spec.Authors[first.Author].Name}|{first.Date.UtcDateTime:yyyy-MM-ddTHH:mm:ss}Z|{first.Message}", log[^1]);

        // Tag v1.0.0 points at the commit the spec tags, and the tree holds every file of the default branch.
        var tagged = repo.Commits.Single(c => c.Tag == "v1.0.0");
        Assert.Equal(tagged.Message, GitHistory.Git(a.Directory, null, null, "log", "-1", "--format=%s", "v1.0.0"));
        var files = GitHistory.Git(a.Directory, null, null, "ls-tree", "-r", "--name-only", "main").Split('\n');
        Assert.Equal(repo.Tree().Keys.Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));

        // A branch starts at the main commit the spec names.
        var grpc = repo.Branches.Single(x => x.Name == "experiment/grpc");
        var baseCommit = GitHistory.Git(a.Directory, null, null, "merge-base", "main", "experiment/grpc");
        Assert.Equal(repo.Commits[grpc.From - 1].Message, GitHistory.Git(a.Directory, null, null, "log", "-1", "--format=%s", baseCommit));
    }

    [Fact]
    public void File_bytes_are_exact()
    {
        var spec = Spec();
        var built = Build(spec, "atlas-api");
        var readme = GitHistory.Git(built.Directory, null, null, "show", "main:README.md");
        Assert.Equal(spec.FileContent(spec.Repo("atlas-api").Tree()["README.md"]).Trim(), readme);
        Assert.DoesNotContain("\r", readme);
    }

    [Fact]
    public async Task Dry_run_seeds_in_a_safe_order_and_sends_nothing()
    {
        var spec = Spec();
        var lines = new List<string>();
        var gh = new GitHubAdminClient(new HttpClient(new NoNetwork()), null, dryRun: true, log: lines.Add);
        await new Seeder(spec, gh, lines.Add).SeedAsync(Directory.CreateTempSubdirectory("toolscale-seed-").FullName, null, CancellationToken.None);

        int Index(string fragment) => lines.FindIndex(l => l.Contains(fragment, StringComparison.Ordinal));
        Assert.True(Index("POST /orgs/toolscale-fixtures/repos") < Index("git push atlas-api"));
        Assert.True(Index("git push atlas-api") < Index("POST /repos/toolscale-fixtures/atlas-api/pulls"));
        Assert.True(Index("POST /repos/toolscale-fixtures/atlas-api/pulls") < Index("POST /repos/toolscale-fixtures/atlas-api/releases"));
        Assert.True(Index("POST /orgs/toolscale-fixtures/teams {\"name\":\"Platform\"") < Index("POST /orgs/toolscale-fixtures/teams {\"name\":\"SRE\""));
        Assert.True(lines.FindLastIndex(l => l.Contains("POST /repos/toolscale-fixtures/legacy-billing", StringComparison.Ordinal)) <
                    Index("PATCH /repos/toolscale-fixtures/legacy-billing {\"archived\":true}"));
        Assert.Contains(lines, l => l.Contains("\"event\":\"COMMENT\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("interaction-limits", StringComparison.Ordinal));
        Assert.Equal("2026-09-30T12:00:00Z", Seeder.DueOn("2026-09-30"));
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A dry run must not send requests.");
    }
}
