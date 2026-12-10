using System;
using System.IO;

namespace RimAgent.Agent;

/// <summary>玩家的 AGENTS.md；每句指令都會讀，只在檔案時間變了才重讀，玩家用外部編輯器改也會生效。</summary>
public sealed class PlayerNotesFile(string path)
{
    private readonly System.Threading.Lock _gate = new();
    private DateTime _stamp;
    private string _text = string.Empty;

    public string FilePath { get; } = path;

    public string Read()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    _stamp = default;
                    _text = string.Empty;
                    return _text;
                }
                DateTime stamp = File.GetLastWriteTimeUtc(FilePath);
                if (stamp != _stamp)
                {
                    _text = File.ReadAllText(FilePath);
                    _stamp = stamp;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 檔案被外部編輯器鎖住：沿用上次讀到的內容。
            }
            return _text;
        }
    }

    public void EnsureExists()
    {
        lock (_gate)
        {
            if (File.Exists(FilePath)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                using FileStream _ = new(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 併發建檔或資料夾唯讀：略過，不影響啟動與設定視窗開啟。
            }
        }
    }

    public void Write(string text)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, text);
            _text = text;
            _stamp = File.GetLastWriteTimeUtc(FilePath);
        }
    }
}
