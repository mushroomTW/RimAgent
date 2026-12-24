using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace RimAgent.Knowledge;

public sealed class WikiKnowledgeStore : IDisposable
{
    public const string DefaultRelativePath = "Knowledge/wiki_knowledge.json";
    public const string DefaultFolderName = "Knowledge";
    private const string GeneratedSourceKey = "__generated__";

    private readonly Func<IReadOnlyList<string>> _sourcesProvider;
    private readonly bool _enableWatch;
    private readonly Action<string>? _warn;
    private readonly GeneratedKnowledge? _generated;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _indexedFiles = new(StringComparer.OrdinalIgnoreCase);

    private bool _loaded;
    private bool _disposed;
    private WikiBm25Index? _index;
    private KnowledgeDirectoryWatcher? _watcher;
    private string _version = string.Empty;
    private string? _generatedStamp;

    public WikiKnowledgeStore(Func<string?> pathProvider, Action<string>? warn = null)
        : this(() =>
        {
            string? path = pathProvider();
            return string.IsNullOrWhiteSpace(path) ? [] : [path];
        }, enableWatch: false, warn: warn)
    {
        ArgumentNullException.ThrowIfNull(pathProvider);
    }

    public WikiKnowledgeStore(string filePath, Action<string>? warn = null)
        : this(() => filePath, warn)
    {
    }

    public WikiKnowledgeStore(
        Func<IReadOnlyList<string>> sourcesProvider,
        bool enableWatch = true,
        Action<string>? warn = null,
        GeneratedKnowledge? generated = null)
    {
        _sourcesProvider = sourcesProvider ?? throw new ArgumentNullException(nameof(sourcesProvider));
        _enableWatch = enableWatch;
        _warn = warn;
        _generated = generated;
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
        EnsureLoaded();
        RefreshGenerated();
        return _index;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_gate)
        {
            if (_loaded) return;
            _index = LoadCore();
            _loaded = true;
        }
    }

    private void RefreshGenerated()
    {
        if (_generated == null) return;
        string stamp = _generated.Stamp();
        lock (_gate)
        {
            if (string.Equals(stamp, _generatedStamp, StringComparison.Ordinal)) return;
            _index ??= new WikiBm25Index(includeBilingualFields: true);
            _index.UpsertSource(GeneratedSourceKey, BuildGenerated(_generated));
            _generatedStamp = stamp;
        }
    }

    private IReadOnlyList<WikiDocument> BuildGenerated(GeneratedKnowledge generated)
    {
        try
        {
            return generated.Build();
        }
        catch (Exception ex)
        {
            _warn?.Invoke($"Mod content could not be indexed: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    private WikiBm25Index? LoadCore()
    {
        IReadOnlyList<string> rawSources = _sourcesProvider();
        if (rawSources == null || rawSources.Count == 0)
            return null;

        (List<string> filesToIndex, List<string> directoriesToWatch) = CollectSources(rawSources);

        if (filesToIndex.Count == 0 && directoriesToWatch.Count == 0)
            return null;

        var index = new WikiBm25Index(includeBilingualFields: true);
        foreach (string file in filesToIndex.Distinct(StringComparer.OrdinalIgnoreCase))
            IndexFileWithRetry(index, file);

        if (_enableWatch && directoriesToWatch.Count > 0 && !_disposed)
        {
            _watcher = new KnowledgeDirectoryWatcher(
                directoriesToWatch,
                path => IndexFileWithRetry(index, path),
                path => RemoveFile(index, path),
                dir => RescanDirectory(index, dir),
                _warn);
        }

        return index.DocumentCount > 0 || directoriesToWatch.Count > 0 ? index : null;
    }

    private static (List<string> Files, List<string> Directories) CollectSources(IReadOnlyList<string> rawSources)
    {
        var directoriesToWatch = new List<string>();
        var filesToIndex = new List<string>();

        foreach (string source in rawSources)
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            if (File.Exists(source))
            {
                filesToIndex.Add(Path.GetFullPath(source));
            }
            else if (Directory.Exists(source))
            {
                string fullDir = Path.GetFullPath(source);
                directoriesToWatch.Add(fullDir);
                foreach (string file in Directory.EnumerateFiles(fullDir, "*", SearchOption.AllDirectories)
                    .Where(f => KnowledgeParsers.IsSupportedFile(f) || KnowledgeParsers.IsPdfFile(f)))
                {
                    filesToIndex.Add(Path.GetFullPath(file));
                }
            }
        }

        return (filesToIndex, directoriesToWatch);
    }

    private void IndexFileWithRetry(WikiBm25Index index, string path)
    {
        string fullPath = Path.GetFullPath(path);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(fullPath))
                {
                    RemoveFile(index, fullPath);
                    return;
                }

                ParsedKnowledgeFile parsed = KnowledgeParsers.ParseFile(fullPath, _warn);
                if (!string.IsNullOrWhiteSpace(parsed.Version))
                    _version = parsed.Version;

                if (parsed.Documents.Count == 0)
                {
                    RemoveFile(index, fullPath);
                    return;
                }
                index.UpsertSource(fullPath, parsed.Documents);
                lock (_gate) _indexedFiles.Add(fullPath);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(120);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                _warn?.Invoke($"Failed to index knowledge file '{Path.GetFileName(fullPath)}': {ex.Message}");
                return;
            }
        }
    }

    private void RemoveFile(WikiBm25Index index, string path)
    {
        string fullPath = Path.GetFullPath(path);
        index.RemoveSource(fullPath);
        lock (_gate) _indexedFiles.Remove(fullPath);
    }

    private void RescanDirectory(WikiBm25Index index, string dir)
    {
        if (!Directory.Exists(dir)) return;
        string fullDir = Path.GetFullPath(dir);
        var currentFiles = new HashSet<string>(
            Directory.EnumerateFiles(fullDir, "*", SearchOption.AllDirectories)
                .Where(KnowledgeParsers.IsSupportedFile)
                .Select(Path.GetFullPath),
            StringComparer.OrdinalIgnoreCase);

        List<string> removed;
        lock (_gate)
        {
            removed = [.. _indexedFiles.Where(f =>
                f.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase) && !currentFiles.Contains(f))];
        }

        foreach (string stale in removed) RemoveFile(index, stale);
        foreach (string file in currentFiles) IndexFileWithRetry(index, file);
    }
}
