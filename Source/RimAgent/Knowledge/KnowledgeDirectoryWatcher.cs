using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace RimAgent.Knowledge;

internal sealed class KnowledgeDirectoryWatcher : IDisposable
{
    private const int DebounceMs = 300;

    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, Timer> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> _onFileChanged;
    private readonly Action<string> _onFileDeleted;
    private readonly Action<string> _onDirectoryRescan;
    private readonly Action<string>? _warn;
    private int _disposed;

    public KnowledgeDirectoryWatcher(
        IEnumerable<string> directories,
        Action<string> onFileChanged,
        Action<string> onFileDeleted,
        Action<string> onDirectoryRescan,
        Action<string>? warn = null)
    {
        _onFileChanged = onFileChanged ?? throw new ArgumentNullException(nameof(onFileChanged));
        _onFileDeleted = onFileDeleted ?? throw new ArgumentNullException(nameof(onFileDeleted));
        _onDirectoryRescan = onDirectoryRescan ?? throw new ArgumentNullException(nameof(onDirectoryRescan));
        _warn = warn;

        foreach (string dir in directories)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                watcher.Created += (_, e) => ScheduleChange(e.FullPath);
                watcher.Changed += (_, e) => ScheduleChange(e.FullPath);
                watcher.Deleted += (_, e) => ScheduleDelete(e.FullPath);
                watcher.Renamed += (_, e) =>
                {
                    ScheduleDelete(e.OldFullPath);
                    ScheduleChange(e.FullPath);
                };
                watcher.Error += (_, _) => _onDirectoryRescan(dir);
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _warn?.Invoke($"Could not watch knowledge directory '{dir}': {ex.Message}");
            }
        }
    }

    private void ScheduleChange(string path)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!KnowledgeParsers.IsSupportedFile(path) && !KnowledgeParsers.IsPdfFile(path)) return;
        Schedule(path, () => _onFileChanged(path));
    }

    private void ScheduleDelete(string path)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (!KnowledgeParsers.IsSupportedFile(path)) return;
        Schedule(path, () => _onFileDeleted(path));
    }

    private void Schedule(string path, Action work)
    {
        Timer? oldTimer = null;
        var nextTimer = new Timer(_ =>
        {
            if (_pending.TryRemove(path, out Timer? active))
                active.Dispose();
            if (Volatile.Read(ref _disposed) != 0) return;
            work();
        }, state: null, dueTime: DebounceMs, period: Timeout.Infinite);

        _pending.AddOrUpdate(
            path,
            nextTimer,
            (_, existing) =>
            {
                oldTimer = existing;
                return nextTimer;
            });
        oldTimer?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _watchers.Clear();

        foreach (KeyValuePair<string, Timer> kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out Timer? timer))
                timer.Dispose();
        }
    }
}
