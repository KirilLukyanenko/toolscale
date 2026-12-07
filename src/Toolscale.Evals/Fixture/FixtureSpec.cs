using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Toolscale.Evals.Fixture;

/// <summary>The declarative fixture (fixtures/fixture.yaml). Ground truth is computed from this, never from the API.</summary>
public sealed class FixtureSpec
{
    public string Org { get; set; } = "";
    public List<Variable> OrgVariables { get; set; } = [];
    public string? InteractionLimit { get; set; }
    public List<Team> Teams { get; set; } = [];
    public Dictionary<string, Author> Authors { get; set; } = [];
    public List<Repo> Repos { get; set; } = [];

    /// <summary>Directory holding the file contents that commits reference by key.</summary>
    [YamlIgnore] public string FilesDirectory { get; set; } = "";

    public Repo Repo(string name) => Repos.Single(r => r.Name == name);

    public Team Team(string slug) => Teams.Single(t => t.Slug == slug);

    public string FileContent(string key) =>
        File.ReadAllText(Path.Combine(FilesDirectory, key)).Replace("\r\n", "\n").Replace("{{org}}", Org);

    /// <summary>Loads the spec, replacing the organization name when a different fixture org is used.</summary>
    public static FixtureSpec Load(string path, string? org = null)
    {
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build();
        var spec = deserializer.Deserialize<FixtureSpec>(File.ReadAllText(path));
        if (!string.IsNullOrEmpty(org)) spec.Org = org;
        spec.FilesDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "files");
        foreach (var repo in spec.Repos)
            foreach (var v in repo.Variables) v.Value = v.Value.Replace("{{org}}", spec.Org);
        return spec;
    }
}

public sealed class Variable
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Visibility { get; set; } = "all";
}

public sealed class Team
{
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Privacy { get; set; } = "closed";
    public string? Parent { get; set; }
    public Dictionary<string, string> Repos { get; set; } = [];
}

public sealed class Author
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
}

public sealed class Repo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Homepage { get; set; }
    public List<string> Topics { get; set; } = [];
    public string License { get; set; } = "none";
    public bool HasWiki { get; set; }
    public bool Archived { get; set; }
    public ActionsSettings Actions { get; set; } = new();
    public bool VulnerabilityAlerts { get; set; }
    public bool PrivateVulnerabilityReporting { get; set; }
    public List<Autolink> Autolinks { get; set; } = [];
    public List<Variable> Variables { get; set; } = [];
    public List<Environment> Environments { get; set; } = [];
    public Dictionary<string, BranchProtection> BranchProtection { get; set; } = [];
    public List<Label> Labels { get; set; } = [];
    public List<Milestone> Milestones { get; set; } = [];
    public List<Commit> Commits { get; set; } = [];
    public List<Branch> Branches { get; set; } = [];
    public List<Release> Releases { get; set; } = [];
    public List<Issue> Issues { get; set; } = [];
    public List<Pull> Pulls { get; set; } = [];

    /// <summary>Files on the default branch after all its commits: path to content key.</summary>
    public Dictionary<string, string> Tree(IEnumerable<Commit>? commits = null)
    {
        var tree = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var commit in commits ?? Commits)
            foreach (var (path, key) in commit.Files) tree[path] = key;
        return tree;
    }

    /// <summary>The commits reachable from a branch, oldest first.</summary>
    public List<Commit> History(string branch)
    {
        if (branch == "main") return Commits;
        var b = Branches.Single(x => x.Name == branch);
        return [.. Commits.Take(b.From), .. b.Commits];
    }

    public IEnumerable<(int Number, string Title, string State, List<string> Labels, int? Milestone)> IssuesAndPulls() =>
        Issues.Select(i => (i.Number, i.Title, i.State, i.Labels, i.Milestone))
            .Concat(Pulls.Select(p => (p.Number, p.Title, p.State == "open" ? "open" : "closed", p.Labels, (int?)null)))
            .OrderBy(x => x.Number);
}

public sealed class Environment
{
    public string Name { get; set; } = "";
    public int WaitTimer { get; set; }
}

public sealed class BranchProtection
{
    public int RequiredApprovingReviewCount { get; set; }
    public bool DismissStaleReviews { get; set; }
    public bool RequireLinearHistory { get; set; }
}

public sealed class Label
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class Milestone
{
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string State { get; set; } = "open";
    public string DueOn { get; set; } = "";
}

public sealed class Commit
{
    public string Author { get; set; } = "";
    public DateTimeOffset Date { get; set; }
    public string Message { get; set; } = "";
    public Dictionary<string, string> Files { get; set; } = [];
    public string? Tag { get; set; }
}

public sealed class Branch
{
    public string Name { get; set; } = "";

    /// <summary>The 1-based number of the main-branch commit this branch starts from.</summary>
    public int From { get; set; }

    public List<Commit> Commits { get; set; } = [];
}

public sealed class Release
{
    public string Tag { get; set; } = "";
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    public bool Prerelease { get; set; }
}

public sealed class Issue
{
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public List<string> Labels { get; set; } = [];
    public int? Milestone { get; set; }
    public string State { get; set; } = "open";
    public string? StateReason { get; set; }
    public List<string> Comments { get; set; } = [];
    public List<string> Reactions { get; set; } = [];
    public bool Locked { get; set; }
    public string? LockReason { get; set; }
}

public sealed class Pull
{
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Head { get; set; } = "";
    public string Base { get; set; } = "main";
    public bool Draft { get; set; }
    public string State { get; set; } = "open";
    public List<string> Labels { get; set; } = [];
    public string? Body { get; set; }
    public int ReviewComments { get; set; }
    public List<Review> Reviews { get; set; } = [];
}

public sealed class Review
{
    public string State { get; set; } = "COMMENTED";
    public string Body { get; set; } = "";
}

public sealed class ActionsSettings
{
    public bool Enabled { get; set; } = true;
    public string? DefaultWorkflowPermissions { get; set; }
}

public sealed class Autolink
{
    public string KeyPrefix { get; set; } = "";
    public string UrlTemplate { get; set; } = "";
}
