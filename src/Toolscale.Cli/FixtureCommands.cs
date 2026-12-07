using Toolscale.Core.Catalog;
using Toolscale.Evals.Fixture;

namespace Toolscale.Cli;

/// <summary><c>seed</c> and <c>verify-fixture</c>.</summary>
public static class FixtureCommands
{
    public static async Task<int> SeedAsync(Args a)
    {
        var spec = FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"), a.Get("org"));
        var dryRun = a.Has("dry-run");
        var token = System.Environment.GetEnvironmentVariable("TOOLSCALE_SEED_TOKEN");
        if (!dryRun && string.IsNullOrEmpty(token))
        {
            Console.Error.WriteLine("Set TOOLSCALE_SEED_TOKEN to a token that can administer the fixture organization (see docs/fixture.md), or pass --dry-run.");
            return 2;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gh = new GitHubAdminClient(http, token, dryRun: dryRun, log: Console.WriteLine);
        var work = Directory.CreateTempSubdirectory("toolscale-seed-").FullName;
        Console.WriteLine($"Seeding {spec.Org}{(dryRun ? " (dry run: nothing is sent)" : "")}");
        await new Seeder(spec, gh, Console.WriteLine).SeedAsync(work, a.List("repos"), CancellationToken.None, orgSettings: !a.Has("skip-org"));
        Console.WriteLine("Done. Next: toolscale verify-fixture");
        return 0;
    }

    public static async Task<int> VerifyAsync(Args a) =>
        await VerifyAsync(FixtureSpec.Load(RepoPaths.Resolve("fixtures/fixture.yaml"), a.Get("org")),
            System.Environment.GetEnvironmentVariable("TOOLSCALE_GITHUB_TOKEN")) ? 0 : 3;

    public static async Task<bool> VerifyAsync(FixtureSpec spec, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            Console.Error.WriteLine("Set TOOLSCALE_GITHUB_TOKEN to a read-only token for the fixture organization.");
            return false;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var gh = new GitHubAdminClient(http, token, log: Console.WriteLine);
        var work = Directory.CreateTempSubdirectory("toolscale-verify-").FullName;
        Console.WriteLine($"Verifying {spec.Org} against fixtures/fixture.yaml");
        var problems = await new Verifier(spec, gh, m => Console.WriteLine("  " + m)).VerifyAsync(work, CancellationToken.None);
        foreach (var p in problems) Console.WriteLine("  DRIFT " + p);
        Console.WriteLine(problems.Count == 0 ? "Fixture matches the spec." : $"{problems.Count} differences: the fixture does not match the spec.");
        return problems.Count == 0;
    }
}
