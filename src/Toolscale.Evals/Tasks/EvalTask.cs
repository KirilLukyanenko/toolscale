using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Toolscale.Evals.Tasks;

public enum AnswerKind { Set, Number, String, Boolean }

/// <summary>One task from evals/tasks/tasks.yaml, with the organization filled in.</summary>
public sealed record EvalTask(
    string Id,
    string Tier,
    IReadOnlyList<string> Domains,
    AnswerKind Answer,
    string Prompt,
    IReadOnlyList<IReadOnlyList<string>> Required)
{
    public static IReadOnlyList<EvalTask> Load(string path, string org)
    {
        var raw = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build()
            .Deserialize<List<RawTask>>(File.ReadAllText(path));

        var tasks = raw.Select(r => new EvalTask(
            r.Id,
            r.Tier,
            r.Domains,
            Enum.Parse<AnswerKind>(r.Answer, ignoreCase: true),
            r.Prompt.Replace("{org}", org, StringComparison.Ordinal),
            r.Required.Select(alt => (IReadOnlyList<string>)alt.Split('|')).ToList())).ToList();

        var duplicates = tasks.GroupBy(t => t.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0) throw new InvalidDataException($"Duplicate task ids: {string.Join(", ", duplicates)}");
        return tasks;
    }

    private sealed class RawTask
    {
        public string Id { get; set; } = "";
        public string Tier { get; set; } = "";
        public List<string> Domains { get; set; } = [];
        public string Answer { get; set; } = "";
        public string Prompt { get; set; } = "";
        public List<string> Required { get; set; } = [];
    }
}

/// <summary>The ground truth of one task. Alternatives are other spellings of the same answer.</summary>
public sealed record Expected(object Value, IReadOnlyList<object>? Alternatives = null)
{
    public static Expected Set(IEnumerable<object> values) => new(values.Distinct().ToList());

    public static Expected Set(IEnumerable<string> values) => Set(values.Cast<object>());

    public static Expected Set(IEnumerable<int> values) => Set(values.Cast<object>());
}
