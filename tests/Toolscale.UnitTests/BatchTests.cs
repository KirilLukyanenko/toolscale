using Toolscale.Evals.Running;
using Toolscale.Evals.Tasks;

namespace Toolscale.UnitTests;

public class BatchTests
{
    private static readonly EvalTask[] Tasks =
    [
        new("c01", "common", ["repos"], AnswerKind.String, "q1", []),
        new("l01", "long-tail", ["repos"], AnswerKind.String, "q2", []),
    ];

    private static RunRecord Done(string variant, string task, int trial) =>
        new("run", "m", variant, task, "common", trial, true, 1, null, null, null, 1, 0, 0, 0, 0, 0, 0, 0, [], 1, 1, []);

    [Fact]
    public void A_fresh_run_id_gets_every_job_in_trial_major_order()
    {
        var jobs = Batches.Pending(["1-curated", "2a-search"], Tasks, 2, [], v => v + "@cc");

        Assert.Equal(8, jobs.Count);
        Assert.Equal(new Batches.Job(1, Tasks[0], "1-curated"), jobs[0]);
        Assert.Equal(new Batches.Job(1, Tasks[0], "2a-search"), jobs[1]);
        Assert.All(jobs.Take(4), j => Assert.Equal(1, j.Trial));
    }

    [Fact]
    public void Recorded_jobs_are_skipped_and_raising_the_trials_adds_only_the_new_ones()
    {
        // Trial 1 done for both tasks, plus one job of trial 2: asking for 3 trials leaves the rest of 2 and all of 3.
        var done = new[] { Done("2a-search@cc", "c01", 1), Done("2a-search@cc", "l01", 1), Done("2a-search@cc", "c01", 2) };

        var jobs = Batches.Pending(["2a-search"], Tasks, 3, done, v => v + "@cc");

        Assert.Equal([(2, "l01"), (3, "c01"), (3, "l01")], jobs.Select(j => (j.Trial, j.Task.Id)));
    }

    [Fact]
    public void Failures_lists_each_missed_task_once_with_its_reasons()
    {
        var runs = new[]
        {
            Done("1-curated@cc", "c01", 1),
            Done("1-curated@cc", "l01", 1) with { Success = false, Reason = "missing [jira-] extra [cannot | be determined]" },
            Done("1-curated@cc", "l01", 2) with { Success = false, Reason = "missing [jira-] extra [cannot | be determined]" },
            Done("2a-search@cc", "l01", 1),
        };

        var md = Report.Failures(runs, "# Misses");

        Assert.Contains("2 of 3 runs missed, on 1 tasks.", md);
        Assert.Contains("| l01 | common | 2/2 | missing [jira-] extra [cannot \\| be determined] |", md);
        Assert.Contains("## 2a-search@cc\n\nNo misses in 1 runs.", md.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_results_chart_is_valid_svg_with_a_value_on_every_bar()
    {
        var runs = new[]
        {
            Done("1-curated@cc", "c01", 1) with { CostUsd = 0.03m },
            Done("1-curated@cc", "l01", 1) with { Tier = "long-tail", Success = false, CostUsd = 0.03m },
            Done("0-all-tools@cc", "c01", 1) with { CostUsd = 0.19m },
            Done("0-all-tools@cc", "l01", 1) with { Tier = "long-tail", CostUsd = 0.19m },
        };
        var summaries = Report.Summarize(runs);

        foreach (var dark in new[] { false, true })
        {
            var svg = System.Xml.Linq.XDocument.Parse(ResultsChart.Svg(summaries, "caption & more", dark));
            var texts = svg.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value).ToList();
            Assert.Contains("0 · all tools", texts);
            Assert.Contains("1 · curated", texts);
            Assert.Contains("100%", texts);
            Assert.Contains("0%", texts);
            Assert.Contains("$0.19", texts);
            Assert.Contains("$0.030", texts);
            Assert.Contains("caption & more", texts);
        }
    }

    [Fact]
    public void The_label_must_match_so_api_and_claude_code_runs_do_not_cover_each_other()
    {
        var jobs = Batches.Pending(["2a-search"], Tasks, 1, [Done("2a-search", "c01", 1)], v => v + "@cc");

        Assert.Equal(2, jobs.Count);
    }
}
