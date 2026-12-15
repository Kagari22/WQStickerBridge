using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed class WeChatFolderSyncService : IDisposable
{
    private readonly StickerLibraryService _library;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, DateTime> _recentEvents = new(StringComparer.OrdinalIgnoreCase);

    public event Action<StickerItem>? StickerSynced;

    public WeChatFolderSyncService(StickerLibraryService library)
    {
        _library = library;
    }

    public void StartWatching(IEnumerable<string> folders)
    {
        StopWatching();

        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                continue;

            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };

                watcher.Created += OnFileChanged;
                watcher.Changed += OnFileChanged;
                watcher.Renamed += (s, e) => QueueImport(e.FullPath);

                _watchers.Add(watcher);
            }
            catch
            {
                // Skip folders without permission
            }
        }
    }

    public void StopWatching()
    {
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }

    public async Task<(int Added, int Skipped, int Encrypted)> SyncFoldersOnceAsync(
        IEnumerable<string> folders,
        CancellationToken ct = default)
    {
        int totalAdded = 0, totalSkipped = 0, totalEncrypted = 0;

        foreach (var folder in folders)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                continue;

            var (added, skipped, enc) = await _library.ImportFolderAsync(
                folder,
                StickerSource.WeChatAutoSync,
                item => StickerSynced?.Invoke(item),
                ct);

            totalAdded += added;
            totalSkipped += skipped;
            totalEncrypted += enc;
        }

        return (totalAdded, totalSkipped, totalEncrypted);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        QueueImport(e.FullPath);
    }

    private void QueueImport(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;

        var now = DateTime.UtcNow;
        if (_recentEvents.TryGetValue(fullPath, out var last) && (now - last).TotalSeconds < 2.0)
            return;

        _recentEvents[fullPath] = now;

        _ = Task.Run(async () =>
        {
            // Small delay to allow WeChat to finish flushing the file
            await Task.Delay(350);
            var res = await _library.ImportFileAsync(fullPath, StickerSource.WeChatAutoSync);
            if (res.Success && res.IsNew && res.Item != null)
            {
                StickerSynced?.Invoke(res.Item);
            }
        });
    }

    public void Dispose()
    {
        StopWatching();
    }
}
