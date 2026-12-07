using System.Text.RegularExpressions;
using Toolscale.Evals.Fixture;

namespace Toolscale.Evals.Tasks;

/// <summary>
/// Computes every expected answer from the fixture spec (ADR-0008). Each oracle reads the spec the way the task
/// reads the API, so a change to fixtures/fixture.yaml changes the expected answers with it.
/// </summary>
public static partial class Oracles
{
    public static IReadOnlyDictionary<string, Expected> Compute(FixtureSpec s)
    {
        var api = s.Repo("atlas-api");
        var web = s.Repo("atlas-web");
        var infra = s.Repo("atlas-infra");

        static IEnumerable<Issue> Open(Repo r) => r.Issues.Where(i => i.State == "open");
        static int MilestoneNumber(Repo r, string title) => r.Milestones.Single(m => m.Title == title).Number;
        string Content(Repo r, string path, string branch = "main") => s.FileContent(r.Tree(r.History(branch))[path]);
        Commit CommitByMessage(Repo r, string message) => r.Commits.Single(c => c.Message == message);
        static string Spdx(string license) => license switch { "mit" => "MIT", "apache-2.0" => "Apache-2.0", _ => license };

        var oracles = new Dictionary<string, Expected>
        {
            ["c01"] = Expected.Set(s.Repos.Select(r => r.Name)),
            ["c02"] = new(s.Repos.Single(r => r.Archived).Name),
            ["c03"] = Expected.Set(api.Topics),
            ["c04"] = new("main"),
            ["c05"] = new(Spdx(web.License)),
            ["c06"] = Expected.Set(Open(api).Select(i => i.Number)),
            ["c07"] = new(Open(api).Count(i => i.Labels.Contains("bug"))),
            ["c08"] = Expected.Set(Open(api).Where(i => i.Milestone == MilestoneNumber(api, "v1.1")).Select(i => i.Number)),
            ["c09"] = new(api.Issues.Single(i => i.Number == 5).Comments.Count),
            ["c10"] = new(api.Issues.Single(i => i.StateReason == "not_planned").Number),
            ["c11"] = Expected.Set(web.Labels.Select(l => l.Name)),
            ["c12"] = new(api.Milestones.Single(m => m.Title == "v1.2").DueOn),
            ["c13"] = new(api.Milestones.Single(m => m.State == "closed").Title),
            ["c14"] = Expected.Set(api.Pulls.Where(p => p.State == "open").Select(p => p.Number)),
            ["c15"] = new(api.Pulls.Single(p => p.Number == 12).Draft),
            ["c16"] = Expected.Set(PullFiles(api, api.Pulls.Single(p => p.Number == 11))),
            ["c17"] = new(api.Branches.Single(b => b.Name == api.Pulls.Single(p => p.Number == 11).Head).Commits.Count),
            ["c18"] = new(api.Pulls.Single(p => p.Number == 11).ReviewComments),
            ["c19"] = Expected.Set(api.Releases.Select(r => r.Tag)),
            ["c20"] = new(web.Releases.Last(r => !r.Prerelease).Tag),
            ["c21"] = new(api.Releases.Single(r => r.Prerelease).Name),
            ["c22"] = Expected.Set(["main", .. api.Branches.Select(b => b.Name)]),
            ["c23"] = new(api.BranchProtection.Keys.Single()),
            ["c24"] = new(api.Commits.Count),
            ["c25"] = new(s.Authors[CommitByMessage(api, "Add Dockerfile").Author].Name),
            ["c26"] = Expected.Set(CommitByMessage(api, "Add order history endpoint").Files.Keys),
            ["c27"] = new(int.Parse(ExposeLine().Match(Content(api, "Dockerfile")).Groups[1].Value)),
            ["c28"] = new(MemoryLine().Match(Content(infra, "charts/atlas-api/values.yaml")).Groups[1].Value),
            ["c29"] = new(ReactVersion().Match(Content(web, "package.json")).Groups[1].Value),
            ["c30"] = new(WorkflowFiles(api).Count()),
            ["c31"] = Expected.Set(WorkflowFiles(api).Concat(WorkflowFiles(web)).Select(p => WorkflowName(s, p.Repo, p.Path))),
            ["c32"] = new(api.Variables.Single(v => v.Name == "DOTNET_VERSION").Value),
            ["c33"] = Expected.Set(web.Environments.Select(e => e.Name)),
            ["c34"] = Expected.Set(s.Teams.Select(t => t.Slug)),
            ["c35"] = new(s.Team("sre").Parent!),
            ["c36"] = new(s.Repos.Sum(r => Open(r).Count())),
            ["c37"] = Expected.Set(Open(web).Where(i => i.Labels.Contains("accessibility")).Select(i => i.Number)),
            ["c38"] = new(api.HasWiki),
            ["c39"] = new(web.Homepage!),
            ["c40"] = new(infra.Environments.Single(e => e.Name == "production").WaitTimer),
            ["c41"] = Expected.Set(api.Commits.Where(c => c.Files.ContainsKey("src/Atlas.Api/Inventory/StockLevel.cs")).Select(c => c.Message)),
            ["c42"] = new(api.Commits.Count - api.Branches.Single(b => b.Name == "experiment/grpc").From),
            ["c43"] = new(SkuPattern().Match(Content(api, "src/Atlas.Api/Inventory/BulkImport.cs", "feature/bulk-import")).Groups[1].Value),
            ["c44"] = Expected.Set(api.Commits.Select(c => s.Authors[c.Author].Name)),
            ["c45"] = new(api.Pulls.Single(p => p.Number == 11).Reviews.Single().State),
            ["c46"] = new(web.Issues.Single(i => i.Locked).LockReason!),
            ["c47"] = new(api.Labels.Single(l => l.Name == "priority:high").Description),
            ["c48"] = new(Email().Match(Content(api, "SECURITY.md")).Value),

            ["l01"] = new(api.BranchProtection["main"].RequiredApprovingReviewCount),
            ["l02"] = new(api.BranchProtection["main"].RequireLinearHistory),
            ["l03"] = Expected.Set(s.OrgVariables.Select(v => v.Name)),
            ["l04"] = new(s.OrgVariables.Single(v => v.Name == "COMPANY_NAME").Value),
            ["l05"] = Expected.Set(s.Team("backend").Repos.Keys),
            ["l06"] = PermissionAnswer(s.Team("platform").Repos["atlas-infra"]),
            ["l07"] = Expected.Set(s.Teams.Where(t => t.Repos.ContainsKey("atlas-api")).Select(t => t.Slug)),
            ["l08"] = new(api.Tree().Count),
            ["l09"] = new(api.Actions.DefaultWorkflowPermissions!),
            ["l10"] = new(infra.Actions.Enabled),
            ["l11"] = new(api.VulnerabilityAlerts),
            ["l12"] = new(web.PrivateVulnerabilityReporting),
            ["l13"] = Expected.Set(api.Autolinks.Select(a => a.KeyPrefix)),
            ["l14"] = Expected.Set(api.Issues.Single(i => i.Number == 3).Reactions),
            ["l15"] = new("lightweight"),
            ["l16"] = new(0),
            ["l17"] = new(s.InteractionLimit!),

            ["m01"] = Expected.Set(api.Issues.Single(i => i.Number == ClosedIssue(api.Pulls.Single(p => p.State == "open"))).Labels),
            ["m02"] = Expected.Set(s.Repos.Where(r => Open(r).Any(i => i.Labels.Contains("bug"))).Select(r => r.Name)),
            ["m03"] = Expected.Set(MilestoneOfLatestRelease(api)),
            ["m04"] = Expected.Set(s.Team(CodeOwnerTeam(Content(api, ".github/CODEOWNERS"))).Repos.Keys),
            ["m05"] = new(api.Environments.Single(e => e.Name == WorkflowEnvironment(Content(api, ".github/workflows/release.yml"))).WaitTimer),
            ["m06"] = new(web.Variables.Single(v => v.Name == "NODE_VERSION").Value),
            ["m07"] = new(s.Repos.Sum(r => r.Commits.Count(c => s.Authors[c.Author].Name == "Sam Novak"))),
            ["m08"] = Expected.Set(Open(api).Where(i => api.Milestones.SingleOrDefault(m => m.Number == i.Milestone) is { } m && m.DueOn.StartsWith("2026-09", StringComparison.Ordinal)).Select(i => i.Number)),
            ["m09"] = Expected.Set(s.Repos.Where(r => r.Archived || r.License == "none").Select(r => r.Name)),
            ["m10"] = new(FirstTagContaining(api, "Round stock levels down instead of to nearest")),
            ["m11"] = new(s.Repos.Where(r => r.Environments.Any(e => e.Name == "production"))
                .OrderByDescending(r => r.Environments.Single(e => e.Name == "production").WaitTimer).First().Name),
        };
        return oracles;

        IEnumerable<(Repo Repo, string Path)> WorkflowFiles(Repo r) =>
            r.Tree().Keys.Where(p => p.StartsWith(".github/workflows/", StringComparison.Ordinal)).Select(p => (r, p));

        IEnumerable<int> MilestoneOfLatestRelease(Repo r)
        {
            var tag = r.Releases.Last(x => !x.Prerelease).Tag;
            var version = tag.TrimStart('v').Split('.');
            var title = $"v{version[0]}.{version[1]}";
            var number = MilestoneNumber(r, title);
            return r.Issues.Where(i => i.Milestone == number && i.State == "closed").Select(i => i.Number);
        }
    }

    private static IEnumerable<string> PullFiles(Repo repo, Pull pull)
    {
        var branch = repo.Branches.Single(b => b.Name == pull.Head);
        return branch.Commits.SelectMany(c => c.Files.Keys).Distinct();
    }

    private static string WorkflowName(FixtureSpec s, Repo repo, string path) =>
        WorkflowNameLine().Match(s.FileContent(repo.Tree()[path])).Groups[1].Value.Trim();

    private static string WorkflowEnvironment(string workflow) => EnvironmentLine().Match(workflow).Groups[1].Value.Trim();

    private static string CodeOwnerTeam(string codeowners) => CatchAllOwner().Match(codeowners).Groups[1].Value;

    private static int ClosedIssue(Pull pull) => int.Parse(ClosesRef().Match(pull.Body ?? "").Groups[1].Value);

    private static string FirstTagContaining(Repo repo, string message)
    {
        var index = repo.Commits.FindIndex(c => c.Message == message);
        return repo.Commits.Skip(index).First(c => c.Tag is not null).Tag!;
    }

    /// <summary>The REST API shows team access as a permission (push) and a role name (write); both are right.</summary>
    private static Expected PermissionAnswer(string permission) => permission switch
    {
        "push" => new("push", ["write"]),
        "pull" => new("pull", ["read"]),
        _ => new(permission),
    };

    [GeneratedRegex(@"EXPOSE (\d+)")]
    private static partial Regex ExposeLine();

    [GeneratedRegex(@"memory: (\S+)")]
    private static partial Regex MemoryLine();

    [GeneratedRegex("\"react\": \"([^\"]+)\"")]
    private static partial Regex ReactVersion();

    [GeneratedRegex("SkuPattern = \"([^\"]+)\"")]
    private static partial Regex SkuPattern();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")]
    private static partial Regex Email();

    [GeneratedRegex(@"^name: (.+)$", RegexOptions.Multiline)]
    private static partial Regex WorkflowNameLine();

    [GeneratedRegex(@"environment: (.+)$", RegexOptions.Multiline)]
    private static partial Regex EnvironmentLine();

    [GeneratedRegex(@"^\* @[^/\s]+/(\S+)", RegexOptions.Multiline)]
    private static partial Regex CatchAllOwner();

    [GeneratedRegex(@"[Cc]loses #(\d+)")]
    private static partial Regex ClosesRef();
}
