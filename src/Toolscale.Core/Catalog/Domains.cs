namespace Toolscale.Core.Catalog;

/// <summary>
/// Groups the ~45 OpenAPI tags into a handful of domains for the router variant. The grouping follows how a
/// person would split the API between teams, not the size of each group (see docs/adr/0004).
/// </summary>
public static class Domains
{
    public const string Code = "code";
    public const string Issues = "issues";
    public const string Pulls = "pulls";
    public const string Actions = "actions";
    public const string Org = "org";
    public const string Security = "security";
    public const string Releases = "releases";
    public const string Platform = "platform";

    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        [Code] = "Repositories, branches, commits, file contents, git objects, collaborators, topics, settings, rulesets, webhooks, pages, traffic.",
        [Issues] = "Issues, labels, milestones, issue comments, reactions, projects.",
        [Pulls] = "Pull requests, reviews, review comments, requested reviewers, check runs and statuses on commits.",
        [Actions] = "GitHub Actions: workflows, runs, jobs, artifacts, caches, variables, secrets metadata, runners, environments, deployments.",
        [Org] = "Organizations, members, teams, users, activity (stars, watchers, events, notifications), gists, interactions.",
        [Security] = "Code scanning, secret scanning, Dependabot, dependency graph, security advisories, code security configurations.",
        [Releases] = "Releases and release assets, tags, packages, licenses, codes of conduct, gitignore templates.",
        [Platform] = "Codespaces, Copilot, agents, GitHub Apps, billing, OIDC, search, meta, rate limit, markdown, migrations, and anything not covered by another domain.",
    };

    private static readonly Dictionary<string, string> ByTag = new(StringComparer.OrdinalIgnoreCase)
    {
        ["repos"] = Code, ["git"] = Code, ["pages"] = Code,
        ["issues"] = Issues, ["reactions"] = Issues, ["projects"] = Issues,
        ["pulls"] = Pulls, ["checks"] = Pulls,
        ["actions"] = Actions,
        ["orgs"] = Org, ["teams"] = Org, ["users"] = Org, ["activity"] = Org, ["gists"] = Org, ["interactions"] = Org,
        ["campaigns"] = Security,
        ["code-scanning"] = Security, ["secret-scanning"] = Security, ["dependabot"] = Security,
        ["dependency-graph"] = Security, ["security-advisories"] = Security, ["code-security"] = Security,
        ["code-quality"] = Security,
        ["packages"] = Releases, ["licenses"] = Releases, ["codes-of-conduct"] = Releases, ["gitignore"] = Releases,
    };

    // The "repos" tag is huge (200+ operations); its x-github category tells releases and deployments apart.
    private static readonly Dictionary<string, string> ByCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        ["releases"] = Releases,
        ["deployments"] = Actions,
        ["metrics"] = Code,
    };

    public static string For(string tag, string category) =>
        ByCategory.TryGetValue(category, out var byCategory) ? byCategory
        : ByTag.TryGetValue(tag, out var byTag) ? byTag
        : Platform;
}
