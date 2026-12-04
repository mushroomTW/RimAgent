using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using DevTools.Testing;
using HarmonyLib;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>
/// run_test_cycle 傳不了 DevTools 的 --test／--where 參數；隔離環境 Config 有 <see cref="MarkerFileName"/> 時，
/// 啟動後照根節點的 tests 屬性（分號分隔，比對測試全名的子字串）叫 DevTools 跑那幾個測試。
/// </summary>
[StaticConstructorOnStartup]
internal static class InGameTestMarker
{
    public const string MarkerFileName = "RimAgentInGameTest.xml";
    private const string PackageId = "GreenMushroom.RimAgent.InGameTests";
    private const string LogPrefix = TestHelpers.LogPrefix + "InGameTest ";

    static InGameTestMarker()
    {
        string path = Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName);
        if (!File.Exists(path)) return;
        try
        {
            Start(path);
        }
        catch (Exception ex)
        {
            Log.Warning(LogPrefix + "DONE: FAIL " + ex);
        }
    }

    private static void Start(string path)
    {
        string[] wanted = [.. ((string)XDocument.Load(path).Root?.Attribute("tests") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        // DevTools 只在讀命令列時取用自己的管理器（DevHarmony 是 internal），標記檔觸發只能用反射拿同一個實例。
        var manager = AccessTools.Method("DevTools.DevHarmony:GetDevTool")?.MakeGenericMethod(typeof(TestFixtureManager))
            .Invoke(null, [TestHelpers.ModByPackageId(PackageId)]) as TestFixtureManager;
        if (wanted.Length == 0 || manager == null)
        {
            Log.Warning(LogPrefix + $"DONE: FAIL not started: tests=\"{string.Join(';', wanted)}\", manager={manager != null}");
            return;
        }

        if (TestRunner.Active)
        {
            Log.Warning(LogPrefix + "DONE: FAIL another DevTools test run is already active");
            return;
        }
        List<ITestFunction> selected = [];
        TestRunner.OnTestRunnerStateChange += Finished;
        new TestRunner(manager, m => Select(m, wanted, selected)).Run();

        void Finished(bool running)
        {
            if (running) return;
            TestRunner.OnTestRunnerStateChange -= Finished;
            Report(selected);
        }
    }

    private static IEnumerable<(ITestFixture, List<ITestFunction>)> Select(ITestManager manager, string[] wanted, List<ITestFunction> selected)
    {
        foreach (ITestFixture fixture in manager.TestFixtures)
        {
            List<ITestFunction> functions = [.. fixture.TestFunctions.Where(f => wanted.Any(w => f.FullName.Contains(w, StringComparison.Ordinal)))];
            if (functions.Count == 0) continue;
            selected.AddRange(functions);
            yield return (fixture, functions);
        }
    }

    // DevTools 會把篩選結果列舉不只一次，同一個測試可能被加進來多次。
    private static void Report(List<ITestFunction> found)
    {
        List<ITestFunction> selected = [.. found.Distinct()];
        if (selected.Count == 0)
        {
            Log.Warning(LogPrefix + "DONE: FAIL no test matched");
            return;
        }
        string counts = string.Join(", ", selected.GroupBy(f => f.Status).Select(g => $"{g.Count()} {g.Key}"));
        Log.Warning(LogPrefix + "DONE: " + counts + " | " + string.Join(" | ", selected.Select(f => f.FullName + ": " + f.Status)));
    }
}
