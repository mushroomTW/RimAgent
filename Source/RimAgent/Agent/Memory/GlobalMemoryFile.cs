using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RimAgent.Agent;

/// <summary>全域記憶的磁碟檔：跨所有存檔共用，玩家可直接檢視、備份或手動編輯。讀檔一律不丟例外：內容損毀的檔案改名保留，再從空白的全域記憶開始；暫時讀不到或保留不成時原檔不動，並拒絕寫回。</summary>
public static class GlobalMemoryFile
{
    public const string FileName = "global-memory.json";
    public const string PreservedSuffix = ".invalid.txt";
    private const int ReadAttempts = 3;
    private const int ReadRetryDelayMs = 100;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>讀取全域記憶；<paramref name="warning"/> 非 null 代表檔案讀不了，內容說明原檔的去向。</summary>
    public static AgentMemoryStore Load(string? path, out string? warning)
    {
        warning = null;
        if (string.IsNullOrEmpty(path)) return new AgentMemoryStore();
        lock (Gate)
        {
            _unreadablePath = null;
            if (!File.Exists(path)) return new AgentMemoryStore();
            try
            {
                var document = JsonSerializer.Deserialize<MemoryDocumentDto>(ReadWithRetry(path), Options);
                return new AgentMemoryStore(ToEntries(document));
            }
            catch (JsonException ex) when (TryPreserve(path, path + PreservedSuffix))
            {
                warning = "global memory " + path + " could not be read (" + ex.Message + "); starting from an empty global memory and keeping the file as " + path + PreservedSuffix;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                _unreadablePath = path;
                warning = "global memory " + path + " could not be read (" + ex.Message + "); the file is left untouched and global memory cannot be saved until a game is loaded again";
            }
            return new AgentMemoryStore();
        }
    }

    /// <summary>防毒或編輯器常只鎖住檔案一瞬間。</summary>
    private static string ReadWithRetry(string path)
    {
        for (int attempt = 1; attempt < ReadAttempts; attempt++)
        {
            try
            {
                return File.ReadAllText(path, Utf8);
            }
            catch (IOException)
            {
                System.Threading.Thread.Sleep(ReadRetryDelayMs);
            }
        }
        return File.ReadAllText(path, Utf8);
    }

    /// <summary>最近一次讀不到、原檔仍在原位的路徑：此時記憶體裡的內容不完整，寫回會蓋掉原檔。由 <see cref="Gate"/> 保護。</summary>
    private static string? _unreadablePath;

    /// <summary>全域記憶寫入鎖；呼叫端需要讓「取快照＋寫檔」不可分割時也用這把（可重入）。</summary>
    internal static readonly System.Threading.Lock Gate = new();

    /// <summary>寫回全域記憶；先寫暫存檔再原子換檔，任何時間點中斷都至少留著完整的舊檔或新檔。</summary>
    public static void Save(string? path, IReadOnlyList<AgentMemoryEntry>? entries)
    {
        if (string.IsNullOrEmpty(path)) return;
        var document = new MemoryDocumentDto();
        foreach (AgentMemoryEntry entry in entries ?? [])
        {
            if (entry == null || string.IsNullOrEmpty(entry.name) || entry.content == null) continue;
            document.Files.Add(new MemoryFileDto { Name = entry.name, Content = entry.content });
        }
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        // 序列化存檔：多條寫入同時進來時，共用暫存檔會互相覆蓋或搶不到檔案。
        lock (Gate)
        {
            if (string.Equals(path, _unreadablePath, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                throw new IOException(path + " could not be read earlier, so it is not overwritten; load a game to read it again");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(document, Options), Utf8);
                if (File.Exists(path)) File.Replace(temp, path, destinationBackupFileName: null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    private static List<AgentMemoryEntry> ToEntries(MemoryDocumentDto? document)
    {
        var entries = new List<AgentMemoryEntry>();
        if (document?.Files == null) return entries;
        foreach (MemoryFileDto file in document.Files)
        {
            if (file == null || string.IsNullOrEmpty(file.Name)) continue;
            entries.Add(new AgentMemoryEntry { name = file.Name, content = file.Content ?? string.Empty });
        }
        return entries;
    }

    private static bool TryPreserve(string path, string preserved)
    {
        try
        {
            if (File.Exists(preserved)) File.Delete(preserved);
            File.Move(path, preserved);
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed class MemoryDocumentDto
    {
        public List<MemoryFileDto> Files { get; set; } = [];
    }

    private sealed class MemoryFileDto
    {
        public string? Name { get; set; }
        public string? Content { get; set; }
    }
}
