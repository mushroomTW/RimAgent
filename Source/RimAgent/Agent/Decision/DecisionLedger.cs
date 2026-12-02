using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace RimAgent.Agent;

public sealed class CalibrationRow
{
    public string Site { get; init; } = string.Empty;
    public string Question { get; init; } = string.Empty;
    public int Count { get; init; }
    public int Labeled { get; init; }
    public double? Brier { get; init; }
    public double? MeanProbability { get; init; }
    public double? PositiveRate { get; init; }
}

/// <summary>決策模型每次判斷的機率與門檻一行一筆附加寫入；事後的結果標籤另起一行、以最後一行為準，用來算 Brier 分數調門檻。</summary>
public sealed class DecisionLedger : IDisposable
{
    public const string FileName = "decisions.jsonl";
    public const string RotatedFileName = "decisions.old.jsonl";
    public const long MaxBytes = 4L * 1024 * 1024;

    private readonly Lazy<string> _folder;
    private readonly Func<bool> _enabled;
    private readonly Lock _gate = new();
    /// <summary>整支程序共用一支寫入串流：戰鬥每拍都寫，逐行開關檔在主線程上太貴。</summary>
    private StreamWriter? _writer;

    /// <param name="folder">第一次讀寫時才取：遊戲的存檔路徑一取就會初始化 Unity，元件建構時不能碰。</param>
    public DecisionLedger(Func<string> folder, Func<bool>? enabled = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        _folder = new Lazy<string>(folder, LazyThreadSafetyMode.ExecutionAndPublication);
        _enabled = enabled ?? (() => true);
    }

    private string LedgerPath => Path.Combine(_folder.Value, FileName);
    private string RotatedPath => Path.Combine(_folder.Value, RotatedFileName);

    /// <returns>這筆判斷的 id，之後用 <see cref="Label"/> 補結果；沒開紀錄時為 null。</returns>
    public string? Record(string site, string question, double probability, double threshold, bool acted)
    {
        if (!_enabled()) return null;
        string id = Guid.NewGuid().ToString("N")[..12];
        Append(new
        {
            t = "decision",
            id,
            site,
            q = question,
            p = Math.Clamp(probability, 0d, 1d),
            th = threshold,
            acted,
            utc = DateTime.UtcNow
        });
        return id;
    }

    /// <param name="outcome">判斷的「肯定」事後是否成立。</param>
    /// <param name="source">標籤來源：player（玩家行為）、model（主模型行為，較弱）或 game（遊戲結果，例如有沒有倒地）。</param>
    public void Label(string? id, bool outcome, string source)
    {
        if (string.IsNullOrEmpty(id)) return;
        Append(new { t = "label", id, y = outcome ? 1 : 0, src = source, utc = DateTime.UtcNow });
    }

    public IReadOnlyList<CalibrationRow> Summarize()
    {
        var lines = new List<string>();
        lock (_gate)
        {
            foreach (string path in new[] { RotatedPath, LedgerPath })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream, RunLogWriter.Utf8);
                    while (reader.ReadLine() is { } line) lines.Add(line);
                }
                catch (IOException ex)
                {
                    DecisionDiagnostics.WarnLedger(ex);
                }
            }
        }
        return Summarize(lines);
    }

    public static IReadOnlyList<CalibrationRow> Summarize(IEnumerable<string> lines)
    {
        var decisions = new Dictionary<string, (string Site, string Question, double P)>(StringComparer.Ordinal);
        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string line in (lines ?? []).Where(static l => !string.IsNullOrWhiteSpace(l)))
        {
            ParseLine(line, decisions, labels);
        }

        return [.. decisions
            .GroupBy(d => (d.Value.Site, d.Value.Question))
            .OrderBy(g => g.Key.Site, StringComparer.Ordinal).ThenBy(g => g.Key.Question, StringComparer.Ordinal)
            .Select(g =>
            {
                var labeled = g.Where(d => labels.ContainsKey(d.Key)).Select(d => (d.Value.P, Y: labels[d.Key])).ToList();
                return new CalibrationRow
                {
                    Site = g.Key.Site,
                    Question = g.Key.Question,
                    Count = g.Count(),
                    Labeled = labeled.Count,
                    Brier = labeled.Count == 0 ? null : labeled.Average(x => (x.P - x.Y) * (x.P - x.Y)),
                    MeanProbability = labeled.Count == 0 ? null : labeled.Average(x => x.P),
                    PositiveRate = labeled.Count == 0 ? null : labeled.Average(x => (double)x.Y)
                };
            })];
    }

    private static void ParseLine(
        string line,
        Dictionary<string, (string Site, string Question, double P)> decisions,
        Dictionary<string, int> labels)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            string? id = root.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() : null;
            string? kind = root.TryGetProperty("t", out JsonElement tEl) ? tEl.GetString() : null;
            if (string.IsNullOrEmpty(id)) return;
            if (kind == "decision")
            {
                decisions[id] = (root.GetProperty("site").GetString() ?? string.Empty,
                    root.GetProperty("q").GetString() ?? string.Empty,
                    root.GetProperty("p").GetDouble());
            }
            else if (kind == "label")
            {
                labels[id] = root.GetProperty("y").GetInt32();
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // 當機時寫到一半的行：略過，不影響其他筆。
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private StreamWriter OpenWriter()
    {
        string? folder = Path.GetDirectoryName(LedgerPath);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        var stream = new FileStream(LedgerPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        return new StreamWriter(stream, RunLogWriter.Utf8) { AutoFlush = true };
    }

    private void Append(object entry)
    {
        string line = JsonSerializer.Serialize(entry, RunLogWriter.Json);
        lock (_gate)
        {
            try
            {
                if (_writer != null && _writer.BaseStream.Length > MaxBytes)
                {
                    _writer.Dispose();
                    _writer = null;
                    File.Move(LedgerPath, RotatedPath, overwrite: true);
                }
                _writer ??= OpenWriter();
                _writer.Write(line);
                _writer.Write('\n');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _writer?.Dispose();
                _writer = null;
                DecisionDiagnostics.WarnLedger(ex);
            }
        }
    }
}
