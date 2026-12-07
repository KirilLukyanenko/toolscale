using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Toolscale.Agents.Infrastructure;
using Toolscale.Core.Catalog;
using Toolscale.Core.GitHub;

namespace Toolscale.Agents.Variants;

/// <summary>
/// Variant 1: ~30 hand-written, task-level tools, the way a team would design an agent for "the common GitHub
/// questions". They were written from the API's main areas before the task set, and long-tail tasks are expected
/// to fall outside them (ADR-0008).
/// </summary>
public sealed class CuratedToolsVariant(IChatClient model, IGitHubGateway gateway, OperationCatalog catalog, AgentSettings settings)
    : ChatAgentVariant(model, gateway, catalog, settings)
{
    public override string Name => "1-curated";

    protected override string ToolGuide =>
        "Your tools cover the common GitHub questions. If no tool can answer the task, say so in submit_answer " +
        "instead of guessing.";

    private const string Owner = "Repository owner (organization or user login).";
    private const string Repo = "Repository name.";
    private const string Page = "Page number, from 1. Responses say when more pages exist.";

    protected override IList<AITool> BuildTools(RunContext run)
    {
        Task<string> Call(string operationId, object args, CancellationToken ct = default) => CallAsync(run, operationId, args, ct);

        return
        [
            Tool("list_repositories", "List the repositories of an organization with name, description, visibility, topics, language, archived flag and counts.",
                ([Description("Organization login.")] string org, [Description("all, public, private, forks, sources or member.")] string? type = null, [Description(Page)] int? page = null, CancellationToken ct = default) =>
                    Call("repos/list-for-org", new { org, type, per_page = 100, page }, ct)),
            Tool("get_repository", "Get one repository: description, default branch, visibility, topics, license, homepage, archived, stars, forks, open issue count, created and pushed dates.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/get", new { owner, repo }, ct)),
            Tool("get_repository_languages", "Bytes of code per language in a repository.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/list-languages", new { owner, repo }, ct)),
            Tool("get_readme", "Get the README of a repository (base64 content).",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Branch, tag or commit; default branch if empty.")] string? @ref = null, CancellationToken ct = default) =>
                    Call("repos/get-readme", new { owner, repo, @ref }, ct)),
            Tool("get_file", "Get a file or list a directory at a path. Files come back base64-encoded with their size and sha.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Path in the repository; empty for the root.")] string path, [Description("Branch, tag or commit; default branch if empty.")] string? @ref = null, CancellationToken ct = default) =>
                    Call("repos/get-content", new { owner, repo, path, @ref }, ct)),
            Tool("list_branches", "List branches with their head commit and protected flag.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Only protected (true) or unprotected (false) branches.")] bool? @protected = null, [Description(Page)] int? page = null, CancellationToken ct = default) =>
                    Call("repos/list-branches", new { owner, repo, @protected, per_page = 100, page }, ct)),
            Tool("list_commits", "List commits, newest first, optionally on a branch, touching a path, by an author or in a date range.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Branch, tag or commit to start from.")] string? sha = null, [Description("Only commits touching this path.")] string? path = null, [Description("Author login or email.")] string? author = null, [Description("ISO 8601 start.")] string? since = null, [Description("ISO 8601 end.")] string? until = null, [Description(Page)] int? page = null, CancellationToken ct = default) =>
                    Call("repos/list-commits", new { owner, repo, sha, path, author, since, until, per_page = 100, page }, ct)),
            Tool("get_commit", "Get one commit with its message, author, stats and changed files.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Commit sha, branch or tag.")] string @ref, CancellationToken ct = default) =>
                    Call("repos/get-commit", new { owner, repo, @ref }, ct)),
            Tool("compare_refs", "Compare two branches, tags or commits: ahead/behind counts, commits and changed files.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Base ref.")] string @base, [Description("Head ref.")] string head, CancellationToken ct = default) =>
                    Call("repos/compare-commits", new { owner, repo, basehead = $"{@base}...{head}" }, ct)),
            Tool("list_contributors", "List contributors with their commit counts.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/list-contributors", new { owner, repo, per_page = 100 }, ct)),
            Tool("list_issues", "List issues (not pull requests) with labels, assignees, milestone and state. Filter by state, labels, assignee, creator or milestone.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("open, closed or all (default open).")] string? state = null, [Description("Comma-separated label names; all must match.")] string? labels = null, [Description("Assignee login, 'none' or '*'.")] string? assignee = null, [Description("Creator login.")] string? creator = null, [Description("Milestone number, '*' or 'none'.")] string? milestone = null, [Description(Page)] int? page = null, CancellationToken ct = default) =>
                    IssuesOnly(Call("issues/list-for-repo", new { owner, repo, state, labels, assignee, creator, milestone, per_page = 100, page }, ct))),
            Tool("get_issue", "Get one issue or pull request by number: title, body, state, state reason, labels, assignees, milestone, dates.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Issue number.")] int issue_number, CancellationToken ct = default) =>
                    Call("issues/get", new { owner, repo, issue_number }, ct)),
            Tool("list_issue_comments", "List the comments on an issue or pull request.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Issue number.")] int issue_number, CancellationToken ct = default) =>
                    Call("issues/list-comments", new { owner, repo, issue_number, per_page = 100 }, ct)),
            Tool("list_labels", "List the labels of a repository with colour and description.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("issues/list-labels-for-repo", new { owner, repo, per_page = 100 }, ct)),
            Tool("list_milestones", "List milestones with due dates and open/closed issue counts.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("open, closed or all (default open).")] string? state = null, CancellationToken ct = default) =>
                    Call("issues/list-milestones", new { owner, repo, state, per_page = 100 }, ct)),
            Tool("list_pull_requests", "List pull requests with state, draft flag, base and head branches, author and labels.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("open, closed or all (default open).")] string? state = null, [Description("Base branch.")] string? @base = null, [Description(Page)] int? page = null, CancellationToken ct = default) =>
                    Call("pulls/list", new { owner, repo, state, @base, per_page = 100, page }, ct)),
            Tool("get_pull_request", "Get one pull request: merged flag and merge commit, additions, deletions, changed files, requested reviewers, draft.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Pull request number.")] int pull_number, CancellationToken ct = default) =>
                    Call("pulls/get", new { owner, repo, pull_number }, ct)),
            Tool("list_pull_request_files", "List the files a pull request changes, with additions and deletions per file.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Pull request number.")] int pull_number, CancellationToken ct = default) =>
                    Call("pulls/list-files", new { owner, repo, pull_number, per_page = 100 }, ct)),
            Tool("list_pull_request_commits", "List the commits of a pull request.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Pull request number.")] int pull_number, CancellationToken ct = default) =>
                    Call("pulls/list-commits", new { owner, repo, pull_number, per_page = 100 }, ct)),
            Tool("list_pull_request_reviews", "List the reviews of a pull request with reviewer, state (APPROVED, CHANGES_REQUESTED, COMMENTED) and body.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Pull request number.")] int pull_number, CancellationToken ct = default) =>
                    Call("pulls/list-reviews", new { owner, repo, pull_number, per_page = 100 }, ct)),
            Tool("list_pull_request_review_comments", "List the line comments of a pull request review.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Pull request number.")] int pull_number, CancellationToken ct = default) =>
                    Call("pulls/list-review-comments", new { owner, repo, pull_number, per_page = 100 }, ct)),
            Tool("list_releases", "List releases with tag, name, draft and prerelease flags, dates and assets.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/list-releases", new { owner, repo, per_page = 100 }, ct)),
            Tool("get_latest_release", "Get the latest published, non-prerelease release.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/get-latest-release", new { owner, repo }, ct)),
            Tool("list_tags", "List tags with their commit.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/list-tags", new { owner, repo, per_page = 100 }, ct)),
            Tool("list_workflows", "List the GitHub Actions workflows of a repository with path and state.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("actions/list-repo-workflows", new { owner, repo, per_page = 100 }, ct)),
            Tool("list_workflow_runs", "List GitHub Actions workflow runs, optionally by branch, event or status.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, [Description("Branch name.")] string? branch = null, [Description("Event, e.g. push.")] string? @event = null, [Description("Status or conclusion, e.g. success, failure, completed.")] string? status = null, CancellationToken ct = default) =>
                    Call("actions/list-workflow-runs-for-repo", new { owner, repo, branch, @event, status, per_page = 50 }, ct)),
            Tool("list_repository_variables", "List GitHub Actions variables defined on a repository (names and values).",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("actions/list-repo-variables", new { owner, repo, per_page = 30 }, ct)),
            Tool("list_environments", "List the deployment environments of a repository with their protection rules.",
                ([Description(Owner)] string owner, [Description(Repo)] string repo, CancellationToken ct = default) =>
                    Call("repos/get-all-environments", new { owner, repo, per_page = 100 }, ct)),
            Tool("list_org_members", "List the public and private members of an organization.",
                ([Description("Organization login.")] string org, [Description("all, admin or member.")] string? role = null, CancellationToken ct = default) =>
                    Call("orgs/list-members", new { org, role, per_page = 100 }, ct)),
            Tool("list_teams", "List the teams of an organization with slug, description and privacy.",
                ([Description("Organization login.")] string org, CancellationToken ct = default) =>
                    Call("teams/list", new { org, per_page = 100 }, ct)),
            Tool("list_team_members", "List the members of a team.",
                ([Description("Organization login.")] string org, [Description("Team slug.")] string team_slug, CancellationToken ct = default) =>
                    Call("teams/list-members-in-org", new { org, team_slug, per_page = 100 }, ct)),
            Tool("search_issues", "Search issues and pull requests with GitHub search syntax, e.g. 'org:acme is:issue is:open label:bug'. Returns total_count and items.",
                ([Description("GitHub search query. Include org: or repo: to stay inside the fixture.")] string q, [Description(Page)] int? page = null, CancellationToken ct = default) =>
                    Call("search/issues-and-pull-requests", new { q, per_page = 100, page }, ct)),
        ];
    }

    private static AIFunction Tool(string name, string description, Delegate body) =>
        AIFunctionFactory.Create(body, name, description);

    private async Task<string> CallAsync(RunContext run, string operationId, object args, CancellationToken ct)
    {
        var op = Catalog.FindById(operationId) ?? throw new InvalidOperationException($"Curated tool points at unknown operation {operationId}.");
        var json = JsonSerializer.SerializeToElement(args);
        var dict = json.EnumerateObject()
            .Where(p => p.Value.ValueKind != JsonValueKind.Null)
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        return ResponseShaper.Shape(await Gateway.CallAsync(op, dict, run.ApiCalls, ct));
    }

    /// <summary>The issues endpoint also returns pull requests; a task-level "list issues" tool hides them.</summary>
    private static async Task<string> IssuesOnly(Task<string> response)
    {
        var text = await response;
        var newline = text.IndexOf('\n');
        var (json, tail) = newline > 0 && text.StartsWith('[') ? (text[..newline], text[newline..]) : (text, "");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return text;
            var sb = new StringBuilder("[");
            var first = true;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("pull_request", out _)) continue;
                if (!first) sb.Append(',');
                sb.Append(item.GetRawText());
                first = false;
            }

            return sb.Append(']') + tail;
        }
        catch (JsonException)
        {
            return text;
        }
    }
}
