namespace Toolscale.Core.Catalog;

public static class RepoPaths
{
    public const string OpenApiFile = "data/github-openapi/api.github.com.2026-03-10.json.gz";

    /// <summary>Walks up from the working directory to the folder that holds Toolscale.slnx.</summary>
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Toolscale.slnx"))) return d.FullName;
        for (; dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Toolscale.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Run from inside the toolscale repository (Toolscale.slnx not found).");
    }

    public static string Resolve(string relative) => Path.Combine(Root(), relative);
}
