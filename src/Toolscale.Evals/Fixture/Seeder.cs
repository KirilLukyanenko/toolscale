using System.Text;
using System.Text.Json;

namespace Toolscale.Evals.Fixture;

/// <summary>
/// Creates the fixture organization's content from the spec (<c>toolscale seed</c>). The organization itself must
/// exist: GitHub has no API to create one. Safe to re-run: existing repositories, issues, releases and teams are kept,
/// settings are re-applied, and the interaction limit is renewed.
/// </summary>
public sealed class Seeder(FixtureSpec spec, GitHubAdminClient gh, Action<string> log)
{
    private string Org => spec.Org;

    private readonly Dictionary<string, string> _licenses = [];

    /// <param name="orgSettings">False skips org variables, teams and the interaction limit: they need the admin:org scope, the repositories do not.</param>
    public async Task SeedAsync(string workDirectory, IReadOnlyCollection<string>? onlyRepos, CancellationToken ct, bool orgSettings = true)
    {
        if (!gh.DryRun && await gh.FindAsync($"/orgs/{Org}", ct) is null)
            throw new InvalidOperationException($"Organization {Org} does not exist or the token cannot see it. Create it on github.com first.");

        if (orgSettings) await OrgVariablesAsync(ct);
        foreach (var repo in spec.Repos.Where(r => onlyRepos is null || onlyRepos.Count == 0 || onlyRepos.Contains(r.Name)))
            await RepoAsync(repo, workDirectory, ct);
        if (orgSettings) await TeamsAsync(ct);
        foreach (var repo in spec.Repos.Where(r => r.Archived))
        {
            // An archived repository is read-only, archiving it again included: skip it on a re-run.
            if ((await gh.FindAsync($"/repos/{Org}/{repo.Name}", ct))?.GetProperty("archived").GetBoolean() == true) continue;
            log($"{repo.Name}: archive");
            await gh.SendAsync(HttpMethod.Patch, $"/repos/{Org}/{repo.Name}", new { archived = true }, ct);
        }

        if (orgSettings && spec.InteractionLimit is not null)
        {
            log($"interaction limit {spec.InteractionLimit} for six months");
            await gh.SendAsync(HttpMethod.Put, $"/orgs/{Org}/interaction-limits", new { limit = spec.InteractionLimit, expiry = "six_months" }, ct);
        }
    }

    /// <summary>GitHub's license text with the MIT-style placeholders filled in.</summary>
    public async Task<string> LicenseTextAsync(string key, CancellationToken ct)
    {
        if (_licenses.TryGetValue(key, out var text)) return text;
        var license = await gh.GetAsync($"/licenses/{key}", ct);
        text = license?.GetProperty("body").GetString() ?? $"License {key} (dry run)\n";
        return _licenses[key] = text.Replace("[year]", "2026").Replace("[fullname]", "Atlas Demo Shop");
    }

    private async Task OrgVariablesAsync(CancellationToken ct)
    {
        foreach (var v in spec.OrgVariables)
        {
            log($"org variable {v.Name}");
            var body = new { name = v.Name, value = v.Value, visibility = v.Visibility };
            if (await gh.FindAsync($"/orgs/{Org}/actions/variables/{v.Name}", ct) is null)
                await gh.SendAsync(HttpMethod.Post, $"/orgs/{Org}/actions/variables", body, ct);
            else
                await gh.SendAsync(HttpMethod.Patch, $"/orgs/{Org}/actions/variables/{v.Name}", body, ct);
        }
    }

    private async Task RepoAsync(Repo repo, string workDirectory, CancellationToken ct)
    {
        var path = $"/repos/{Org}/{repo.Name}";
        var existing = await gh.FindAsync(path, ct);
        if (existing?.GetProperty("archived").GetBoolean() == true)
        {
            log($"{repo.Name}: archived, skipped");
            return;
        }

        if (existing is null)
        {
            log($"{repo.Name}: create");
            await gh.SendAsync(HttpMethod.Post, $"/orgs/{Org}/repos", new
            {
                name = repo.Name, description = repo.Description, homepage = repo.Homepage, @private = false,
                has_issues = true, has_projects = false, has_wiki = repo.HasWiki, auto_init = false,
            }, ct);
        }

        // History first: pull requests, releases and the default branch need it.
        foreach (var key in repo.Commits.Concat(repo.Branches.SelectMany(b => b.Commits)).SelectMany(c => c.Files.Values).Distinct())
            if (key.StartsWith("license:", StringComparison.Ordinal)) await LicenseTextAsync(key["license:".Length..], ct);
        var history = new GitHistory(spec, k => _licenses[k]).Build(repo, Path.Combine(workDirectory, repo.Name + ".git"));
        log($"{repo.Name}: history main {history.Branches["main"][..7]}, {history.Branches.Count} branches, {history.Tags.Count} tags");
        Push(repo, history);

        await gh.SendAsync(HttpMethod.Patch, path, new
        {
            description = repo.Description, homepage = repo.Homepage ?? "", has_wiki = repo.HasWiki, default_branch = "main",
        }, ct);
        await gh.SendAsync(HttpMethod.Put, $"{path}/topics", new { names = repo.Topics }, ct);
        await SettingsAsync(repo, path, ct);
        await LabelsAsync(repo, path, ct);
        await MilestonesAsync(repo, path, ct);
        await IssuesAndPullsAsync(repo, path, history, ct);
        await ReleasesAsync(repo, path, ct);
    }

    private void Push(Repo repo, BuiltHistory history)
    {
        if (gh.DryRun)
        {
            log($"  [dry run] git push {repo.Name}: {string.Join(", ", history.Branches.Select(b => $"{b.Key}={b.Value[..7]}"))}");
            return;
        }

        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + gh.Token));
        var env = new Dictionary<string, string>
        {
            // The token goes in an environment-only git config entry: not in the remote URL, the command line or a file.
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "http.https://github.com/.extraheader",
            ["GIT_CONFIG_VALUE_0"] = "AUTHORIZATION: basic " + basic,
        };
        GitHistory.Git(history.Directory, null, env, "push", "-q", $"https://github.com/{Org}/{repo.Name}.git",
            "refs/heads/*:refs/heads/*", "refs/tags/*:refs/tags/*");
    }

    private async Task SettingsAsync(Repo repo, string path, CancellationToken ct)
    {
        await gh.SendAsync(HttpMethod.Put, $"{path}/actions/permissions", new { enabled = repo.Actions.Enabled }, ct);
        if (repo.Actions.Enabled && repo.Actions.DefaultWorkflowPermissions is { } perms)
            await gh.SendAsync(HttpMethod.Put, $"{path}/actions/permissions/workflow", new { default_workflow_permissions = perms }, ct);

        foreach (var v in repo.Variables)
        {
            if (await gh.FindAsync($"{path}/actions/variables/{v.Name}", ct) is null)
                await gh.SendAsync(HttpMethod.Post, $"{path}/actions/variables", new { name = v.Name, value = v.Value }, ct);
            else
                await gh.SendAsync(HttpMethod.Patch, $"{path}/actions/variables/{v.Name}", new { name = v.Name, value = v.Value }, ct);
        }

        foreach (var e in repo.Environments)
            await gh.SendAsync(HttpMethod.Put, $"{path}/environments/{e.Name}", new { wait_timer = e.WaitTimer }, ct);

        foreach (var (branch, p) in repo.BranchProtection)
            await gh.SendAsync(HttpMethod.Put, $"{path}/branches/{branch}/protection", new
            {
                required_status_checks = (object?)null,
                enforce_admins = false,
                required_pull_request_reviews = new { required_approving_review_count = p.RequiredApprovingReviewCount, dismiss_stale_reviews = p.DismissStaleReviews },
                restrictions = (object?)null,
                required_linear_history = p.RequireLinearHistory,
            }, ct);

        await gh.SendAsync(repo.VulnerabilityAlerts ? HttpMethod.Put : HttpMethod.Delete, $"{path}/vulnerability-alerts", null, ct);
        await gh.SendAsync(repo.PrivateVulnerabilityReporting ? HttpMethod.Put : HttpMethod.Delete, $"{path}/private-vulnerability-reporting", null, ct);

        var autolinks = await gh.ListAsync($"{path}/autolinks", ct);
        foreach (var a in repo.Autolinks.Where(a => !autolinks.Any(x => x.GetProperty("key_prefix").GetString() == a.KeyPrefix)))
            await gh.SendAsync(HttpMethod.Post, $"{path}/autolinks", new { key_prefix = a.KeyPrefix, url_template = a.UrlTemplate, is_alphanumeric = false }, ct);
    }

    private async Task LabelsAsync(Repo repo, string path, CancellationToken ct)
    {
        var existing = (await gh.ListAsync($"{path}/labels", ct)).Select(l => l.GetProperty("name").GetString()!).ToList();
        foreach (var name in existing.Where(n => repo.Labels.All(l => l.Name != n)))
            await gh.SendAsync(HttpMethod.Delete, $"{path}/labels/{Uri.EscapeDataString(name)}", null, ct);
        foreach (var l in repo.Labels)
        {
            var body = new { name = l.Name, color = l.Color, description = l.Description };
            if (existing.Contains(l.Name))
                await gh.SendAsync(HttpMethod.Patch, $"{path}/labels/{Uri.EscapeDataString(l.Name)}", body, ct);
            else
                await gh.SendAsync(HttpMethod.Post, $"{path}/labels", body, ct);
        }

        log($"{repo.Name}: {repo.Labels.Count} labels");
    }

    /// <summary>Due dates are sent at noon UTC: GitHub stores them in Pacific time, and midnight UTC would land on the previous day.</summary>
    public static string DueOn(string date) => $"{date}T12:00:00Z";

    private async Task MilestonesAsync(Repo repo, string path, CancellationToken ct)
    {
        var existing = (await gh.ListAsync($"{path}/milestones?state=all", ct)).Select(m => m.GetProperty("number").GetInt32()).ToHashSet();
        foreach (var m in repo.Milestones.OrderBy(m => m.Number))
        {
            if (existing.Contains(m.Number)) continue;
            var created = await gh.SendAsync(HttpMethod.Post, $"{path}/milestones",
                new { title = m.Title, description = m.Description, state = m.State, due_on = DueOn(m.DueOn) }, ct);
            ExpectNumber(created, m.Number, $"{repo.Name} milestone {m.Title}");
        }
    }

    private async Task IssuesAndPullsAsync(Repo repo, string path, BuiltHistory history, CancellationToken ct)
    {
        var numbers = repo.IssuesAndPulls().Select(x => x.Number).ToList();
        if (!numbers.SequenceEqual(Enumerable.Range(1, numbers.Count)))
            throw new InvalidDataException($"{repo.Name}: issue and pull request numbers must be 1..N without gaps, as GitHub assigns them.");

        var existing = (await gh.ListAsync($"{path}/issues?state=all", ct)).Select(i => i.GetProperty("number").GetInt32()).ToHashSet();
        foreach (var number in numbers.Where(n => !existing.Contains(n)))
        {
            if (repo.Issues.SingleOrDefault(i => i.Number == number) is { } issue)
                await IssueAsync(repo, path, issue, ct);
            else
                await PullAsync(repo, path, repo.Pulls.Single(p => p.Number == number), history, ct);
        }

        log($"{repo.Name}: {repo.Issues.Count} issues, {repo.Pulls.Count} pull requests");
    }

    private async Task IssueAsync(Repo repo, string path, Issue i, CancellationToken ct)
    {
        var created = await gh.SendAsync(HttpMethod.Post, $"{path}/issues", new { title = i.Title, body = i.Body, labels = i.Labels, milestone = i.Milestone }, ct);
        ExpectNumber(created, i.Number, $"{repo.Name} issue {i.Title}");
        var n = $"{path}/issues/{i.Number}";
        foreach (var c in i.Comments) await gh.SendAsync(HttpMethod.Post, $"{n}/comments", new { body = c }, ct);
        foreach (var r in i.Reactions) await gh.SendAsync(HttpMethod.Post, $"{n}/reactions", new { content = r }, ct);
        if (i.State == "closed") await gh.SendAsync(HttpMethod.Patch, n, new { state = "closed", state_reason = i.StateReason }, ct);
        if (i.Locked) await gh.SendAsync(HttpMethod.Put, $"{n}/lock", new { lock_reason = i.LockReason }, ct);
    }

    private async Task PullAsync(Repo repo, string path, Pull p, BuiltHistory history, CancellationToken ct)
    {
        var created = await gh.SendAsync(HttpMethod.Post, $"{path}/pulls", new { title = p.Title, head = p.Head, @base = p.Base, body = p.Body, draft = p.Draft }, ct);
        ExpectNumber(created, p.Number, $"{repo.Name} pull request {p.Title}");
        if (p.Labels.Count > 0) await gh.SendAsync(HttpMethod.Post, $"{path}/issues/{p.Number}/labels", new { labels = p.Labels }, ct);

        // Review comments go inside the first review, so the pull request has exactly the reviews the spec lists.
        var branch = repo.Branches.Single(b => b.Name == p.Head);
        var file = branch.Commits.Last().Files.Keys.First();
        for (var r = 0; r < p.Reviews.Count; r++)
        {
            var comments = r == 0
                ? Enumerable.Range(1, p.ReviewComments).Select(k => new { path = file, line = k, side = "RIGHT", body = $"Review note {k}: validate the SKU format here." }).ToArray()
                : [];
            await gh.SendAsync(HttpMethod.Post, $"{path}/pulls/{p.Number}/reviews", new
            {
                commit_id = history.Branches[p.Head], body = p.Reviews[r].Body, @event = "COMMENT", comments,
            }, ct);
        }

        if (p.State == "closed") await gh.SendAsync(HttpMethod.Patch, $"{path}/pulls/{p.Number}", new { state = "closed" }, ct);
    }

    private async Task ReleasesAsync(Repo repo, string path, CancellationToken ct)
    {
        foreach (var r in repo.Releases)
        {
            if (await gh.FindAsync($"{path}/releases/tags/{r.Tag}", ct) is not null) continue;
            await gh.SendAsync(HttpMethod.Post, $"{path}/releases", new { tag_name = r.Tag, name = r.Name, body = r.Body, prerelease = r.Prerelease }, ct);
        }
    }

    private async Task TeamsAsync(CancellationToken ct)
    {
        // Parents before children.
        foreach (var t in spec.Teams.OrderBy(t => t.Parent is null ? 0 : 1))
        {
            var team = await gh.FindAsync($"/orgs/{Org}/teams/{t.Slug}", ct);
            long? parentId = null;
            if (t.Parent is not null && !gh.DryRun)
                parentId = (await gh.GetAsync($"/orgs/{Org}/teams/{t.Parent}", ct))!.Value.GetProperty("id").GetInt64();
            // GitHub rejects "parent_team_id": null on create, so a root team leaves the field out.
            var body = new Dictionary<string, object?> { ["name"] = t.Name, ["description"] = t.Description, ["privacy"] = t.Privacy };
            if (parentId is not null) body["parent_team_id"] = parentId;
            if (team is null)
                await gh.SendAsync(HttpMethod.Post, $"/orgs/{Org}/teams", body, ct);
            else
                await gh.SendAsync(HttpMethod.Patch, $"/orgs/{Org}/teams/{t.Slug}", body, ct);

            foreach (var (repo, permission) in t.Repos)
                await gh.SendAsync(HttpMethod.Put, $"/orgs/{Org}/teams/{t.Slug}/repos/{Org}/{repo}", new { permission }, ct);
            log($"team {t.Slug}: {t.Repos.Count} repositories");
        }
    }

    private void ExpectNumber(JsonElement? created, int expected, string what)
    {
        if (created is null) return; // dry run
        var actual = created.Value.GetProperty("number").GetInt32();
        if (actual != expected)
            throw new InvalidOperationException($"{what} got number {actual}, the spec says {expected}. Delete the repository and seed it again.");
    }
}
