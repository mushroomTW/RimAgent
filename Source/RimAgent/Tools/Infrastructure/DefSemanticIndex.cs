using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics.Tensors;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace RimAgent.Tools;

/// <summary>
/// 名稱比對找不到時，用嵌入向量找意思相近的定義。遊戲只載入目前語言，defName 是英文、標籤是在地語言；
/// 模型常用英文俗名或其他寫法（peg leg、木材），字串比對只能靠 defName 剛好有相同字根。
/// 目錄有幾千個定義：第一次查不到時在背景建立、這次先不附候選，免得整步卡住；
/// 只留最新一份目錄（記憶體與磁碟各一份，半精度：餘弦排序用不到單精度），換語言、mod 清單或嵌入模型才重算。
/// </summary>
public sealed class DefSemanticIndex
{
    private const string CachePrefix = "def-embeddings-";
    // RimLLM RimLLMEmbeddingService.ComputeEmbeddingsCoreAsync：沒選嵌入供應商時丟的訊息；這是玩家的選擇，不必警告。
    private const string NotConfiguredMessage = "No embedding provider is configured";

    private readonly Func<IEmbeddingGenerator<string, Embedding<float>>> _createGenerator;
    private readonly Func<string?> _cacheFolder;
    private readonly Action<string>? _warn;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private IEmbeddingGenerator<string, Embedding<float>>? _generator;
    private string? _readyKey;
    private Half[][]? _ready;
    private string? _buildingKey;
    private Task? _building;

    public DefSemanticIndex(Func<IEmbeddingGenerator<string, Embedding<float>>> createGenerator, Func<string?> cacheFolder, Action<string>? warn = null)
    {
        _createGenerator = createGenerator ?? throw new ArgumentNullException(nameof(createGenerator));
        _cacheFolder = cacheFolder ?? throw new ArgumentNullException(nameof(cacheFolder));
        _warn = warn;
    }

    /// <summary>目前的背景建立；測試用來等它跑完。</summary>
    internal Task Building
    {
        get
        {
            lock (_gate) return _building ?? Task.CompletedTask;
        }
    }

    /// <summary>
    /// 意思最接近的 <paramref name="count"/> 個候選索引，由近到遠。目錄還沒建好、嵌入服務沒設定或失敗時回空，
    /// 失敗原因（沒設定除外）各警告一次。
    /// </summary>
    public async Task<IReadOnlyList<int>> FindAsync(string query, IReadOnlyList<string> texts, int count, CancellationToken cancellationToken)
    {
        if (texts.Count == 0 || string.IsNullOrWhiteSpace(query)) return [];
        try
        {
            IEmbeddingGenerator<string, Embedding<float>> generator = _generator ??= _createGenerator();
            Embedding<float> wanted = (await generator.GenerateAsync([query.Trim()], cancellationToken: cancellationToken).ConfigureAwait(false))[0];
            float[] q = wanted.Vector.ToArray();
            if (q.Length == 0) return [];
            Half[][]? vectors = CatalogVectors(generator, Key(wanted.ModelId ?? string.Empty, texts), texts);
            if (vectors == null) return [];
            float[] buffer = new float[q.Length];
            return [.. Enumerable.Range(0, texts.Count)
                .Where(i => vectors[i].Length == q.Length)
                .OrderByDescending(i =>
                {
                    TensorPrimitives.ConvertToSingle(vectors[i], buffer);
                    // 零向量時 TensorPrimitives 回 NaN（0/0），OrderByDescending 會把它排到最後；視為不相關的 0。
                    float similarity = TensorPrimitives.CosineSimilarity(q, buffer);
                    return float.IsNaN(similarity) ? 0f : similarity;
                })
                .Take(count)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 逾時也是 TaskCanceledException，但這次的取消權杖沒被取消：算服務失敗，不能讓查詢整個失敗。
            Warn(ex);
            return [];
        }
    }

    private Half[][]? CatalogVectors(IEmbeddingGenerator<string, Embedding<float>> generator, string key, IReadOnlyList<string> texts)
    {
        lock (_gate)
        {
            if (_readyKey == key) return _ready;
            if (CacheFile(key) is { } file && TryRead(file, texts.Count) is { } cached)
            {
                (_readyKey, _ready) = (key, cached);
                return cached;
            }
            if (_buildingKey != key || _building is not { IsCompleted: false })
            {
                _buildingKey = key;
                string[] snapshot = [.. texts];
                _building = Task.Run(() => BuildAsync(generator, key, snapshot));
            }
            return null;
        }
    }

    private async Task BuildAsync(IEmbeddingGenerator<string, Embedding<float>> generator, string key, string[] texts)
    {
        try
        {
            GeneratedEmbeddings<Embedding<float>> generated = await generator.GenerateAsync(texts).ConfigureAwait(false);
            Half[][] vectors = [.. generated.Select(e => Array.ConvertAll(e.Vector.ToArray(), v => (Half)v))];
            if (vectors.Length != texts.Length) throw new InvalidOperationException($"embedding service returned {vectors.Length} vectors for {texts.Length} texts");
            if (CacheFile(key) is { } file) TryWrite(file, vectors);
            lock (_gate) (_readyKey, _ready) = (key, vectors);
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    private void Warn(Exception ex)
    {
        if (_warn == null || ex.Message.Contains(NotConfiguredMessage, StringComparison.Ordinal)) return;
        string message = ex.GetType().Name + ": " + ex.Message;
        lock (_gate)
        {
            if (!_warned.Add(message)) return;
        }
        _warn("lookup_def semantic fallback unavailable: " + message);
    }

    private static string Key(string model, IReadOnlyList<string> texts)
    {
        var sb = new StringBuilder(model).Append('\n');
        foreach (string text in texts) sb.Append(text).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    private string? CacheFile(string key)
    {
        string? folder = _cacheFolder();
        return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, CachePrefix + key + ".bin");
    }

    private static Half[][]? TryRead(string file, int count)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var reader = new BinaryReader(File.OpenRead(file));
            if (reader.ReadInt32() != count) return null;
            int dimensions = reader.ReadInt32();
            var vectors = new Half[count][];
            for (int i = 0; i < count; i++)
            {
                vectors[i] = new Half[dimensions];
                for (int d = 0; d < dimensions; d++) vectors[i][d] = reader.ReadHalf();
            }
            return vectors;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 快取壞了就重算，不能因此查不到。
            return null;
        }
    }

    /// <summary>刪掉舊目錄的檔案：一份目錄有幾千個向量，半精度也有二十多 MB。</summary>
    private static void TryWrite(string file, Half[][] vectors)
    {
        try
        {
            string folder = Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(folder);
            foreach (string old in Directory.EnumerateFiles(folder, CachePrefix + "*.bin").Where(f => !string.Equals(f, file, StringComparison.OrdinalIgnoreCase)))
            {
                File.Delete(old);
            }
            using var writer = new BinaryWriter(File.Create(file));
            writer.Write(vectors.Length);
            writer.Write(vectors.Length == 0 ? 0 : vectors[0].Length);
            foreach (Half[] vector in vectors)
            {
                foreach (Half value in vector) writer.Write(value);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 寫不進快取只是下次重算。
        }
    }
}
