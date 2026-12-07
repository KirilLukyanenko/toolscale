using System.Text.Json;

namespace Toolscale.Evals.Fixture;

/// <summary>
/// Checks the live organization against the spec (<c>toolscale verify-fixture</c>), so a paid run never scores
/// agents against data that drifted. Read-only: any token that can read the fixture will do.
/// </summary>
public sealed class Verifier(FixtureSpec spec, GitHubAdminClient gh, Action<string> log)
{
    private readonly List<string> _problems = [];
    private string Org => spec.Org;

    public async Task<IReadOnlyList<string>> VerifyAsync(string workDirectory, CancellationToken ct)
    {
        await OrgAsync(ct);
        var seeder = new Seeder(spec, gh, _ => { });
        foreach (var repo in spec.Repos) await RepoAsync(repo, seeder, workDirectory, ct);
        return _problems;
    }

    private void Check(string what, object? expected, object? actual)
    {
        var e = Normalize(expected);
        var a = Normalize(actual);
        if (e != a) _problems.Add($"{what}: expected {e}, found {a}");
    }

    private static string Normalize(object? v) => v switch
    {
        null => "(none)",
        string s => s.Length == 0 ? "(none)" : s,
        IEnumerable<string> list => "[" + string.Join(", ", list.Order(StringComparer.Ordinal)) + "]",
        bool b => b ? "true" : "false",
        _ => v.ToString() ?? "(none)",
    };

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private async Task OrgAsync(CancellationToken ct)
    {
        foreach (var v in spec.OrgVariables)
            Check($"org variable {v.Name}", v.Value, (await gh.FindAsync($"/orgs/{Org}/actions/variables/{v.Name}", ct)) is { } x ? Str(x, "value") : null);

        if (spec.InteractionLimit is not null)
        {
            var limit = await gh.FindAsync($"/orgs/{Org}/interaction-limits", ct);
            Check("org interaction limit", spec.InteractionLimit, limit is { ValueKind: JsonValueKind.Object } l ? Str(l, "limit") : null);
            if (limit is { ValueKind: JsonValueKind.Object } lim && Str(lim, "expires_at") is { } expires &&
                DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture) < DateTimeOffset.UtcNow.AddDays(14))
                log($"warning: the interaction limit expires {expires}; run `toolscale seed` to renew it");
        }

        var teams = await gh.ListAsync($"/orgs/{Org}/teams", ct);
        Check("teams", spec.Teams.Select(t => t.Slug), teams.Select(t => Str(t, "slug")!));
        foreach (var t in spec.Teams)
        {
            var team = teams.FirstOrDefault(x => Str(x, "slug") == t.Slug);
            if (team.ValueKind != JsonValueKind.Object) continue;
            Check($"team {t.Slug} parent", t.Parent, team.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.Object ? Str(p, "slug") : null);
            var repos = await gh.ListAsync($"/orgs/{Org}/teams/{t.Slug}/repos", ct);
            Check($"team {t.Slug} repositories",
                EffectiveRepos(t).Select(r => $"{r.Key}:{Role(r.Value)}"),
                repos.Select(r => $"{Str(r, "name")}:{Str(r, "role_name")}"));
        }
    }

    private static readonly string[] Levels = ["pull", "triage", "push", "maintain", "admin"];

    /// <summary>
    /// What GitHub lists under a team's repositories: its own grants plus every ancestor's, at the higher level of the two
    /// (a child team inherits its parent's access). Checked on GitHub 2026-12-07: sre, a child of platform, lists
    /// atlas-api:triage and atlas-infra:admin. The repository's own team list (repos/{repo}/teams) shows only direct grants.
    /// </summary>
    private Dictionary<string, string> EffectiveRepos(Team team)
    {
        var result = new Dictionary<string, string>(team.Repos);
        for (var parent = team.Parent; parent is not null; parent = spec.Team(parent).Parent)
            foreach (var (repo, permission) in spec.Team(parent).Repos)
                if (!result.TryGetValue(repo, out var own) || Array.IndexOf(Levels, permission) > Array.IndexOf(Levels, own))
                    result[repo] = permission;
        return result;
    }

    /// <summary>REST permission names to the role names GitHub reports.</summary>
    private static string Role(string permission) => permission switch
    {
        "pull" => "read",
        "push" => "write",
        _ => permission,
    };

    private async Task RepoAsync(Repo repo, Seeder seeder, string workDirectory, CancellationToken ct)
    {
        var path = $"/repos/{Org}/{repo.Name}";
        if (await gh.FindAsync(path, ct) is not { } r)
        {
            _problems.Add($"{repo.Name}: repository missing");
            return;
        }

        log($"{repo.Name}");
        Check($"{repo.Name} description", repo.Description, Str(r, "description"));
        Check($"{repo.Name} homepage", repo.Homepage, Str(r, "homepage"));
        Check($"{repo.Name} default branch", "main", Str(r, "default_branch"));
        Check($"{repo.Name} archived", repo.Archived, r.GetProperty("archived").GetBoolean());
        Check($"{repo.Name} has wiki", repo.HasWiki, r.GetProperty("has_wiki").GetBoolean());
        Check($"{repo.Name} visibility", "public", Str(r, "visibility"));
        Check($"{repo.Name} topics", repo.Topics, r.GetProperty("topics").EnumerateArray().Select(t => t.GetString()!));
        Check($"{repo.Name} license", Spdx(repo.License), r.TryGetProperty("license", out var lic) && lic.ValueKind == JsonValueKind.Object ? Str(lic, "spdx_id") : null);

        // Commit ids: rebuild the history locally and compare every branch and tag.
        foreach (var key in repo.Commits.Concat(repo.Branches.SelectMany(b => b.Commits)).SelectMany(c => c.Files.Values).Distinct())
            if (key.StartsWith("license:", StringComparison.Ordinal)) await seeder.LicenseTextAsync(key["license:".Length..], ct);
        var built = new GitHistory(spec, k => seeder.LicenseTextAsync(k, ct).Result).Build(repo, Path.Combine(workDirectory, repo.Name + ".git"));
        var branches = await gh.ListAsync($"{path}/branches", ct);
        Check($"{repo.Name} branches", built.Branches.Select(b => $"{b.Key}@{b.Value[..7]}"),
            branches.Select(b => $"{Str(b, "name")}@{Str(b.GetProperty("commit"), "sha")![..7]}"));
        var tags = await gh.ListAsync($"{path}/tags", ct);
        Check($"{repo.Name} tags", built.Tags.Select(t => $"{t.Key}@{t.Value[..7]}"),
            tags.Select(t => $"{Str(t, "name")}@{Str(t.GetProperty("commit"), "sha")![..7]}"));

        var labels = await gh.ListAsync($"{path}/labels", ct);
        Check($"{repo.Name} labels", repo.Labels.Select(l => $"{l.Name}|{l.Color}|{l.Description}"),
            labels.Select(l => $"{Str(l, "name")}|{Str(l, "color")}|{Str(l, "description")}"));

        var milestones = await gh.ListAsync($"{path}/milestones?state=all", ct);
        Check($"{repo.Name} milestones", repo.Milestones.Select(m => $"{m.Number}|{m.Title}|{m.State}|{m.DueOn}"),
            milestones.Select(m => $"{m.GetProperty("number").GetInt32()}|{Str(m, "title")}|{Str(m, "state")}|{Str(m, "due_on")?[..10]}"));

        var issues = await gh.ListAsync($"{path}/issues?state=all", ct);
        foreach (var i in repo.Issues)
        {
            var live = issues.FirstOrDefault(x => x.GetProperty("number").GetInt32() == i.Number);
            if (live.ValueKind != JsonValueKind.Object) { _problems.Add($"{repo.Name}#{i.Number}: missing"); continue; }
            var w = $"{repo.Name}#{i.Number}";
            Check($"{w} is an issue", true, !live.TryGetProperty("pull_request", out _));
            Check($"{w} title", i.Title, Str(live, "title"));
            Check($"{w} state", i.State, Str(live, "state"));
            if (i.State == "closed") Check($"{w} state reason", i.StateReason, Str(live, "state_reason"));
            Check($"{w} labels", i.Labels, live.GetProperty("labels").EnumerateArray().Select(l => Str(l, "name")!));
            Check($"{w} milestone", i.Milestone, live.TryGetProperty("milestone", out var ms) && ms.ValueKind == JsonValueKind.Object ? ms.GetProperty("number").GetInt32() : null);
            Check($"{w} comments", i.Comments.Count, live.GetProperty("comments").GetInt32());
            Check($"{w} locked", i.Locked, live.GetProperty("locked").GetBoolean());
            if (i.Locked) Check($"{w} lock reason", i.LockReason, Str(live, "active_lock_reason"));
            if (i.Reactions.Count > 0)
            {
                var reactions = await gh.ListAsync($"{path}/issues/{i.Number}/reactions", ct);
                Check($"{w} reactions", i.Reactions, reactions.Select(x => Str(x, "content")!));
            }
        }

        foreach (var p in repo.Pulls)
        {
            var w = $"{repo.Name}#{p.Number}";
            if (await gh.FindAsync($"{path}/pulls/{p.Number}", ct) is not { } live) { _problems.Add($"{w}: pull request missing"); continue; }
            Check($"{w} title", p.Title, Str(live, "title"));
            Check($"{w} state", p.State, Str(live, "state"));
            Check($"{w} draft", p.Draft, live.GetProperty("draft").GetBoolean());
            Check($"{w} head", p.Head, Str(live.GetProperty("head"), "ref"));
            Check($"{w} base", p.Base, Str(live.GetProperty("base"), "ref"));
            Check($"{w} labels", p.Labels, live.GetProperty("labels").EnumerateArray().Select(l => Str(l, "name")!));
            Check($"{w} review comments", p.ReviewComments, live.GetProperty("review_comments").GetInt32());
            var reviews = await gh.ListAsync($"{path}/pulls/{p.Number}/reviews", ct);
            Check($"{w} reviews", p.Reviews.Select(x => x.State), reviews.Select(x => Str(x, "state")!));
        }

        var releases = await gh.ListAsync($"{path}/releases", ct);
        Check($"{repo.Name} releases", repo.Releases.Select(x => $"{x.Tag}|{x.Name}|{x.Prerelease}"),
            releases.Select(x => $"{Str(x, "tag_name")}|{Str(x, "name")}|{x.GetProperty("prerelease").GetBoolean()}"));

        var variables = await gh.FindAsync($"{path}/actions/variables?per_page=30", ct);
        Check($"{repo.Name} variables", repo.Variables.Select(v => $"{v.Name}={v.Value}"),
            variables is { } vs ? vs.GetProperty("variables").EnumerateArray().Select(v => $"{Str(v, "name")}={Str(v, "value")}") : []);

        var envs = await gh.FindAsync($"{path}/environments", ct);
        Check($"{repo.Name} environments", repo.Environments.Select(e => $"{e.Name}:{e.WaitTimer}"),
            envs is { } es ? es.GetProperty("environments").EnumerateArray().Select(e => $"{Str(e, "name")}:{WaitTimer(e)}") : []);

        foreach (var (branch, p) in repo.BranchProtection)
        {
            var prot = await gh.FindAsync($"{path}/branches/{branch}/protection", ct);
            var reviews = prot is { } pr && pr.TryGetProperty("required_pull_request_reviews", out var rr) ? rr : default;
            Check($"{repo.Name} {branch} required approvals", p.RequiredApprovingReviewCount,
                reviews.ValueKind == JsonValueKind.Object ? reviews.GetProperty("required_approving_review_count").GetInt32() : null);
            Check($"{repo.Name} {branch} linear history", p.RequireLinearHistory,
                prot is { } pl && pl.GetProperty("required_linear_history").GetProperty("enabled").GetBoolean());
        }

        var actions = await gh.FindAsync($"{path}/actions/permissions", ct);
        Check($"{repo.Name} actions enabled", repo.Actions.Enabled, actions is { } ac && ac.GetProperty("enabled").GetBoolean());
        Check($"{repo.Name} vulnerability alerts", repo.VulnerabilityAlerts, await ExistsAsync($"{path}/vulnerability-alerts", ct));
        // GitHub answers 422 for an archived repository: there is nothing to check.
        if (!repo.Archived)
        {
            var pvr = await gh.FindAsync($"{path}/private-vulnerability-reporting", ct);
            Check($"{repo.Name} private vulnerability reporting", repo.PrivateVulnerabilityReporting, pvr is { } pv && pv.GetProperty("enabled").GetBoolean());
        }
        var autolinks = await gh.ListAsync($"{path}/autolinks", ct);
        Check($"{repo.Name} autolinks", repo.Autolinks.Select(a => a.KeyPrefix), autolinks.Select(a => Str(a, "key_prefix")!));
    }

    private async Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        try { await gh.GetAsync(path, ct); return true; }
        catch (GitHubAdminException e) when (e.Status == System.Net.HttpStatusCode.NotFound) { return false; }
    }

    private static int WaitTimer(JsonElement environment) =>
        environment.TryGetProperty("protection_rules", out var rules)
            ? rules.EnumerateArray().Where(r => Str(r, "type") == "wait_timer").Select(r => r.GetProperty("wait_timer").GetInt32()).FirstOrDefault()
            : 0;

    public static string? Spdx(string license) => license switch
    {
        "none" => null,
        "mit" => "MIT",
        "apache-2.0" => "Apache-2.0",
        _ => license.ToUpperInvariant(),
    };
}
