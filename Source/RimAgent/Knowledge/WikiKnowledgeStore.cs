using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;

namespace RimAgent.Knowledge;

public sealed class WikiKnowledgeStore
{
    public const string DefaultRelativePath = "Knowledge/wiki_knowledge.json.gz";

    private readonly Func<string?> _pathProvider;
    private readonly Action<string>? _warn;
    private readonly Lock _gate = new();
    private bool _loaded;
    private WikiBm25Index? _index;
    private string _version = string.Empty;

    public WikiKnowledgeStore(Func<string?> pathProvider, Action<string>? warn = null)
    {
        _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));
        _warn = warn;
    }

    public WikiKnowledgeStore(string filePath, Action<string>? warn = null)
        : this(() => filePath, warn)
    {
    }

    public string Version
    {
        get
        {
            _ = GetIndex();
            return _version;
        }
    }

    public WikiBm25Index? GetIndex()
    {
        if (_loaded) return _index;
        lock (_gate)
        {
            if (_loaded) return _index;
            _index = LoadCore();
            _loaded = true;
            return _index;
        }
    }

    private WikiBm25Index? LoadCore()
    {
        string? path = _pathProvider();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            using FileStream file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            WikiKnowledgeBundle? bundle = JsonSerializer.Deserialize<WikiKnowledgeBundle>(gzip);
            if (bundle == null || bundle.Docs.Count == 0)
                return null;

            _version = bundle.Version;
            return new WikiBm25Index(bundle.Docs);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            _warn?.Invoke("Failed to load wiki knowledge bundle: " + ex.Message);
            return null;
        }
    }
}
