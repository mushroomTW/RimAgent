using NUnit.Framework;
using RimAgent.InGameTests;

namespace RimAgent.Tests;

/// <summary>運行紀錄統計（開發模式按鈕「Run log stats」用的報表）。</summary>
[TestFixture]
public class RunLogStatsTests
{
    private const string RunA =
        """{"t":"end","ts":"2026-11-20T07:30:46Z","file":"a","ver":"2026.11.20.11","outcome":"finished","models":["m1"],"in":1000,"calls":3,"fail":1,"cancel":1}""";

    private const string RunB =
        """{"t":"end","ts":"2026-11-21T00:00:00Z","file":"b","ver":"2026.11.21.1","outcome":"cancelled","models":["m2"],"in":500,"calls":1,"fail":1,"cancel":0}""";

    private const string Note =
        """{"t":"note","ts":"2026-11-21T00:00:01Z","src":"system_one","ver":"2026.11.21.1","outcome":"no action"}""";

    private static string[] ReadRun(string file) => file == "a"
        ?
        [
            """{"t":"run","text":"x"}""",
            """{"t":"tool","call":1,"tool":"place_blueprint","ok":false,"result":"Error: cell (12,34) is blocked","ms":20}""",
            """{"t":"tool","call":2,"tool":"place_blueprint","ok":true,"ms":40}""",
            """{"t":"tool","call":3,"tool":"wait_for_time","ok":false,"cancelled":true,"result":"TaskCanceledException: A task was canceled."}""",
            """{"t":"tool","trunc"""
        ]
        : ["""{"t":"tool","call":1,"tool":"place_blueprint","ok":false,"result":"Error: cell (1,2) is blocked"}"""];

    [Test]
    public void ReportCountsToolsAndExcludesCancellations()
    {
        string report = RunLogStats.Format([RunA, RunB, Note], ReadRun);

        Assert.That(report, Does.StartWith("2 runs, 2026-11-20T07:30 ~ 2026-11-21T00:00"), "note 不是一次執行");
        Assert.That(report, Does.Contain("tool calls 4, failed 2 (50.0%), cancelled 1"));
        Assert.That(report, Does.Contain("place_blueprint (2/3)"), "取消的 wait_for_time 不算進工具明細");
        Assert.That(report, Does.Contain("2  Error: cell (N,N) is blocked"), "數字換成 N 才能歸在同一類");
        Assert.That(report, Does.Not.Contain("wait_for_time ("));
        Assert.That(report, Does.Contain("== by model").And.Contain("m1").And.Contain("m2"));
        Assert.That(report, Does.Contain("== by mod version").And.Contain("2026.11.21.1"));
    }

    [Test]
    public void VersionFilterAndBrokenLinesAreHandled()
    {
        string report = RunLogStats.Format([RunA, "{\"truncated", string.Empty, RunB], ReadRun, "2026.11.20");

        Assert.That(report, Does.StartWith("1 runs,"));
        Assert.That(RunLogStats.Format([RunB], ReadRun, "nope"), Is.EqualTo("No matching runs."));
    }

    [Test]
    public void ReportIncludesCacheHitStepEfficiencyAndLlmLatency()
    {
        const string run =
            """{"t":"end","ts":"2026-12-05T10:00:00Z","file":"c","ver":"2026.12.5.1","outcome":"finished","models":["m1"],"steps":3,"in":3000,"cached":1500,"calls":5,"fail":0,"cancel":0}""";
        static string[] ReadC(string _) =>
        [
            """{"t":"model","n":1,"in":1000,"cached":900,"ms":400,"calls":["run_script"]}""",
            """{"t":"tool","n":1,"call":1,"tool":"add_zone","ok":true}""",
            """{"t":"tool","n":1,"call":2,"tool":"add_zone","ok":true}""",
            """{"t":"tool","n":1,"call":3,"tool":"add_zone","ok":true}""",
            """{"t":"model","n":2,"in":1000,"cached":100,"ms":600}""",
            """{"t":"model","n":3,"in":1000,"cached":500,"ms":500}"""
        ];

        string report = RunLogStats.Format([run], ReadC);

        Assert.That(report, Does.Contain("llm steps 3 (6.0 steps / 10 calls)"));
        Assert.That(report, Does.Contain("cache hit 50.0% (1500/3000 in tok)"));
        Assert.That(report, Does.Contain("llm latency avg 500 ms (n=3), cache breaks 1, run_script calls 1 (avg 3.0x)"));
    }
}
