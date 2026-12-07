using System.Diagnostics;
using System.Text;

namespace Toolscale.Evals.Fixture;

/// <summary>Commit and tag ids of one repository's history, built locally.</summary>
public sealed record BuiltHistory(string Directory, IReadOnlyDictionary<string, string> Branches, IReadOnlyDictionary<string, string> Tags);

/// <summary>
/// Builds a repository's history from the spec with git plumbing (hash-object, mktree, commit-tree). Author and
/// committer are the spec author with the spec date, so the same spec always gives the same commit ids, and
/// <c>verify-fixture</c> can compare them with the live repository.
/// </summary>
public sealed class GitHistory(FixtureSpec spec, Func<string, string> licenseText)
{
    public BuiltHistory Build(Repo repo, string directory)
    {
        Directory.CreateDirectory(directory);
        Git(directory, null, null, "init", "--bare", "-q", "--initial-branch=main", ".");
        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        var commitIds = new Dictionary<Commit, string>(ReferenceEqualityComparer.Instance);
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);

        string Blob(string key) => blobs.TryGetValue(key, out var id) ? id
            : blobs[key] = Git(directory, Content(key), null, "hash-object", "-w", "--no-filters", "--stdin");

        string? CommitChain(IEnumerable<Commit> commits, string? parent)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in commits)
            {
                if (commitIds.TryGetValue(c, out var known))
                {
                    parent = known;
                    foreach (var (path, key) in c.Files) files[path] = key;
                    continue;
                }

                foreach (var (path, key) in c.Files) files[path] = key;
                var tree = Tree(directory, files.ToDictionary(f => f.Key, f => Blob(f.Value)));
                var author = spec.Authors[c.Author];
                var date = $"{c.Date.ToUnixTimeSeconds()} +0000";
                var env = new Dictionary<string, string>
                {
                    ["GIT_AUTHOR_NAME"] = author.Name, ["GIT_AUTHOR_EMAIL"] = author.Email, ["GIT_AUTHOR_DATE"] = date,
                    ["GIT_COMMITTER_NAME"] = author.Name, ["GIT_COMMITTER_EMAIL"] = author.Email, ["GIT_COMMITTER_DATE"] = date,
                };
                var args = parent is null ? new[] { "commit-tree", tree, "-F", "-" } : ["commit-tree", tree, "-p", parent, "-F", "-"];
                parent = commitIds[c] = Git(directory, c.Message + "\n", env, args);
                if (c.Tag is not null) tags[c.Tag] = parent;
            }

            return parent;
        }

        var branches = new Dictionary<string, string>(StringComparer.Ordinal) { ["main"] = CommitChain(repo.Commits, null)! };
        foreach (var b in repo.Branches)
            branches[b.Name] = CommitChain(repo.History(b.Name), null)!;

        foreach (var (name, id) in branches) Git(directory, null, null, "update-ref", "refs/heads/" + name, id);
        foreach (var (name, id) in tags) Git(directory, null, null, "update-ref", "refs/tags/" + name, id);
        return new BuiltHistory(directory, branches, tags);
    }

    /// <summary>File bytes for a content key: a fixture file, or "license:&lt;key&gt;" for GitHub's license text.</summary>
    public string Content(string key) =>
        key.StartsWith("license:", StringComparison.Ordinal) ? licenseText(key["license:".Length..]) : spec.FileContent(key);

    /// <summary>Writes nested trees bottom-up; returns the root tree id.</summary>
    private static string Tree(string dir, Dictionary<string, string> files)
    {
        var entries = new StringBuilder();
        foreach (var group in files.GroupBy(f => f.Key.Split('/')[0]).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var leaf = group.FirstOrDefault(f => !f.Key.Contains('/'));
            if (leaf.Key is not null)
                entries.Append($"100644 blob {leaf.Value}\t{leaf.Key}\n");
            else
                entries.Append($"040000 tree {Tree(dir, group.ToDictionary(f => f.Key[(group.Key.Length + 1)..], f => f.Value))}\t{group.Key}\n");
        }

        return Git(dir, entries.ToString(), null, "mktree");
    }

    public static string Git(string dir, string? stdin, IReadOnlyDictionary<string, string>? env, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;

        using var p = Process.Start(psi)!;
        if (stdin is not null) p.StandardInput.Write(stdin);
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args.Take(2))} failed: {stderr.Result.Trim()}");
        return stdout.Result.Trim();
    }
}
