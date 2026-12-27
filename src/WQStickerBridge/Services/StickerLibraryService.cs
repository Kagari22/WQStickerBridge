using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed class ImportResult
{
    public StickerItem? Item { get; init; }
    public bool IsNew { get; init; }
    public bool Success => Item != null;
}

public sealed class PreparedStickerImport
{
    public ConvertedStickerData Converted { get; init; } = null!;
    public StickerVisualFingerprint? Fingerprint { get; init; }
    public StickerSource Source { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string OriginalPath { get; init; } = string.Empty;
    public SimilarStickerMatch? SimilarMatch { get; init; }
}

public sealed class StickerLibraryService
{
    private readonly string _rootDir;
    private readonly string _stickersDir;
    private readonly string _thumbsDir;
    private readonly string _indexPath;
    private readonly string _deletedPath;
    private readonly string _readdedPath;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Dictionary<string, StickerItem> _itemsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _deletedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _readdedIds = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string RootDirectory => _rootDir;
    public string StickersDirectory => _stickersDir;

    /// <summary>
    /// Raised whenever the local sticker library index is saved after any mutation (import, favorite, rename, reorder, delete).
    /// Used by WebDavAutoSyncCoordinator to trigger 3-second debounced cloud push automatically.
    /// </summary>
    public event Action? LibraryMutated;

    public StickerLibraryService(string? customRootDir = null)
    {
        _rootDir = string.IsNullOrWhiteSpace(customRootDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WQStickerBridge")
            : customRootDir;
        _stickersDir = Path.Combine(_rootDir, "stickers");
        _thumbsDir = Path.Combine(_rootDir, "thumbs");
        _indexPath = Path.Combine(_rootDir, "library.json");
        _deletedPath = Path.Combine(_rootDir, "deleted.json");
        _readdedPath = Path.Combine(_rootDir, "readded.json");

        Directory.CreateDirectory(_stickersDir);
        Directory.CreateDirectory(_thumbsDir);
        LoadDeletedUnsafe();
        LoadReaddedUnsafe();
    }

    public List<StickerItem> LoadAll()
    {
        _lock.Wait();
        try
        {
            _itemsById.Clear();
            LoadDeletedUnsafe();
            LoadReaddedUnsafe();
            if (File.Exists(_indexPath))
            {
                try
                {
                    var json = File.ReadAllText(_indexPath);
                    var list = JsonSerializer.Deserialize<List<StickerItem>>(json, JsonOptions);
                    if (list != null)
                    {
                        foreach (var item in list)
                        {
                            if (!string.IsNullOrWhiteSpace(item.Id) && File.Exists(item.FilePath))
                            {
                                _itemsById[item.Id] = item;
                            }
                        }
                    }
                }
                catch
                {
                    // Corrupted index fallback: rebuild from stickers directory
                }
            }

            bool needsOrderInit = _itemsById.Values.Any(x => x.SortOrder < 0);
            List<StickerItem> ordered;
            if (needsOrderInit)
            {
                ordered = _itemsById.Values
                    .OrderByDescending(x => x.IsFavorite)
                    .ThenByDescending(x => x.AddedAt)
                    .ToList();
                NormalizeSortOrdersUnsafe(ordered);
                SaveIndexUnsafe();
            }
            else
            {
                ordered = _itemsById.Values
                    .OrderBy(x => x.SortOrder)
                    .ThenByDescending(x => x.AddedAt)
                    .ToList();
            }

            return ordered;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<ImportResult> ImportFileAsync(string filePath, StickerSource source, string? preferredName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return new ImportResult();

            // Ignore tiny WeChat "_t" thumbnail duplicates if full version exists
            string fileName = Path.GetFileName(filePath);
            if (fileName.EndsWith("_t", StringComparison.OrdinalIgnoreCase))
            {
                string fullCandidate = filePath[..^2];
                if (File.Exists(fullCandidate))
                    return new ImportResult();
            }

            var info = new FileInfo(filePath);
            if (info.Length < 64 || info.Length > 25 * 1024 * 1024)
                return new ImportResult();

            byte[] bytes = await ReadFileWithRetryAsync(filePath);
            if (bytes.Length == 0)
                return new ImportResult();

            string name = preferredName ?? Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(name) || name.Length >= 32)
            {
                name = $"表情_{DateTime.Now:MMdd_HHmmss}";
            }

            return await ImportBytesAsync(bytes, source, name, filePath);
        }
        catch
        {
            return new ImportResult();
        }
    }

    public async Task<ImportResult> ImportBytesAsync(
        byte[] rawBytes,
        StickerSource source,
        string? displayName = null,
        string? originalPath = null,
        DateTime? addedAtUtc = null)
    {
        var converted = await Task.Run(() => StickerConverter.ConvertForQQ(rawBytes));
        if (converted == null)
            return new ImportResult();

        bool shouldNotifySync = source != StickerSource.CloudSync;
        DateTime effectiveAddedAt = addedAtUtc.HasValue && addedAtUtc.Value > DateTime.MinValue.AddYears(1)
            ? addedAtUtc.Value.ToLocalTime()
            : DateTime.Now;

        await _lock.WaitAsync();
        try
        {
            string key = converted.Id.Trim().ToLowerInvariant();

            // Never resurrect a sticker the user already explicitly deleted during passive WeChat folder rescan!
            if (source == StickerSource.WeChatAutoSync && _deletedIds.ContainsKey(key))
            {
                return new ImportResult();
            }

            // Explicit user re-import / re-capture clears any prior tombstone AND records a causal readd timestamp
            // strictly greater than the old deletion timestamp (immune to clock skew across devices!)
            if (source != StickerSource.WeChatAutoSync &&
                source != StickerSource.CloudSync &&
                source != StickerSource.MobileSync &&
                _deletedIds.TryGetValue(key, out long prevDelTs))
            {
                _deletedIds.Remove(key);
                long readdTs = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), prevDelTs + 1);
                _readdedIds[key] = readdTs;
                SaveDeletedUnsafe();
                SaveReaddedUnsafe();
            }

            if (_itemsById.TryGetValue(converted.Id, out var existing))
            {
                // Make sure files still exist
                if (!File.Exists(existing.FilePath))
                {
                    await File.WriteAllBytesAsync(existing.FilePath, converted.QQReadyBytes);
                }
                if (!File.Exists(existing.ThumbnailPath))
                {
                    await File.WriteAllBytesAsync(existing.ThumbnailPath, converted.ThumbnailPngBytes);
                }

                // Bump timestamp on fresh capture/drop so user sees it right away
                if (source == StickerSource.ClipboardCapture || source == StickerSource.DragDropImport)
                {
                    existing.AddedAt = DateTime.Now;
                    SaveIndexUnsafe(raiseMutated: shouldNotifySync);
                }

                return new ImportResult { Item = existing, IsNew = false };
            }

            string targetFile = Path.Combine(_stickersDir, converted.Id + converted.Extension);
            string thumbFile = Path.Combine(_thumbsDir, converted.Id + ".png");

            await File.WriteAllBytesAsync(targetFile, converted.QQReadyBytes);
            await File.WriteAllBytesAsync(thumbFile, converted.ThumbnailPngBytes);

            string cleanName = string.IsNullOrWhiteSpace(displayName)
                ? $"表情_{DateTime.Now:MMdd_HHmmss}"
                : displayName.Trim();

            var item = new StickerItem
            {
                Id = converted.Id,
                FilePath = targetFile,
                ThumbnailPath = thumbFile,
                OriginalPath = originalPath ?? string.Empty,
                DisplayName = cleanName,
                Format = converted.FormatLabel,
                IsAnimated = converted.IsAnimated,
                Width = converted.Width,
                Height = converted.Height,
                FileSize = converted.QQReadyBytes.Length,
                Source = source,
                AddedAt = effectiveAddedAt,
                LastUsedAt = DateTime.MinValue,
                SortOrder = 0
            };

            var fp = await Task.Run(() => StickerSimilarityService.ComputeFromBytes(converted.QQReadyBytes));
            if (fp != null)
                StickerSimilarityService.ApplyToStickerItem(item, fp);

            ShiftAllSortOrdersDownUnsafe();
            _itemsById[item.Id] = item;
            NormalizeSortOrdersUnsafe();
            SaveIndexUnsafe(raiseMutated: shouldNotifySync);

            return new ImportResult { Item = item, IsNew = true };
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Backfills perceptual visual fingerprints for existing stickers saved before smart dedup existed.
    /// </summary>
    public async Task<int> EnsureVisualFingerprintsAsync()
    {
        List<StickerItem> missing;
        await _lock.WaitAsync();
        try
        {
            missing = _itemsById.Values
                .Where(x => !x.HasVisualFingerprint && File.Exists(x.FilePath))
                .ToList();
        }
        finally
        {
            _lock.Release();
        }

        if (missing.Count == 0)
            return 0;

        int updated = 0;
        var computed = new List<(StickerItem Item, StickerVisualFingerprint Fp)>();
        await Task.Run(() =>
        {
            foreach (var item in missing)
            {
                var fp = StickerSimilarityService.ComputeFromFile(item.FilePath);
                if (fp != null)
                    computed.Add((item, fp));
            }
        });

        if (computed.Count == 0)
            return 0;

        await _lock.WaitAsync();
        try
        {
            foreach (var (item, fp) in computed)
            {
                StickerSimilarityService.ApplyToStickerItem(item, fp);
                updated++;
            }
            SaveIndexUnsafe();
        }
        finally
        {
            _lock.Release();
        }

        return updated;
    }

    /// <summary>
    /// Prepares an interactive import by converting bytes and checking visual similarity against the library
    /// BEFORE writing to disk, so the UI can prompt the user when a near-duplicate is detected.
    /// </summary>
    public async Task<PreparedStickerImport?> PrepareImportFromBytesAsync(
        byte[] rawBytes,
        StickerSource source,
        string? displayName,
        string? originalPath,
        bool checkSimilarity,
        double thresholdPercent)
    {
        var converted = await Task.Run(() => StickerConverter.ConvertForQQ(rawBytes));
        if (converted == null)
            return null;

        var fp = await Task.Run(() => StickerSimilarityService.ComputeFromBytes(converted.QQReadyBytes));
        SimilarStickerMatch? match = null;

        if (checkSimilarity)
        {
            await EnsureVisualFingerprintsAsync();
            await _lock.WaitAsync();
            try
            {
                if (_itemsById.TryGetValue(converted.Id, out var exact))
                {
                    match = new SimilarStickerMatch
                    {
                        ExistingItem = exact,
                        SimilarityPercent = 100.0,
                        IsExactHash = true
                    };
                }
                else if (fp != null)
                {
                    match = StickerSimilarityService.FindMostSimilar(fp, converted.Id, _itemsById.Values, thresholdPercent);
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        string cleanName = string.IsNullOrWhiteSpace(displayName)
            ? $"表情_{DateTime.Now:MMdd_HHmmss}"
            : displayName.Trim();

        return new PreparedStickerImport
        {
            Converted = converted,
            Fingerprint = fp,
            Source = source,
            DisplayName = cleanName,
            OriginalPath = originalPath ?? string.Empty,
            SimilarMatch = match
        };
    }

    public async Task<PreparedStickerImport?> PrepareImportFromFileAsync(
        string filePath,
        StickerSource source,
        bool checkSimilarity,
        double thresholdPercent)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        byte[] bytes = await ReadFileWithRetryAsync(filePath);
        if (bytes.Length == 0)
            return null;

        string name = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(name) || name.Length >= 32)
            name = $"表情_{DateTime.Now:MMdd_HHmmss}";

        return await PrepareImportFromBytesAsync(bytes, source, name, filePath, checkSimilarity, thresholdPercent);
    }

    public async Task<ImportResult> CommitPreparedImportAsync(PreparedStickerImport prepared)
    {
        var converted = prepared.Converted;
        var src = prepared.Source;
        await _lock.WaitAsync();
        try
        {
            string key = converted.Id.Trim().ToLowerInvariant();
            // Never resurrect a sticker the user already explicitly deleted during passive WeChat folder rescan!
            if (src == StickerSource.WeChatAutoSync && _deletedIds.ContainsKey(key))
            {
                return new ImportResult();
            }

            // Explicit user re-import / re-capture clears any prior tombstone AND records causal re-add timestamp
            if (src != StickerSource.WeChatAutoSync &&
                src != StickerSource.CloudSync &&
                src != StickerSource.MobileSync &&
                _deletedIds.TryGetValue(key, out long prevDelTs))
            {
                _deletedIds.Remove(key);
                _readdedIds[key] = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), prevDelTs + 1);
                SaveDeletedUnsafe();
                SaveReaddedUnsafe();
            }

            if (_itemsById.TryGetValue(converted.Id, out var existing))
            {
                if (!File.Exists(existing.FilePath))
                    await File.WriteAllBytesAsync(existing.FilePath, converted.QQReadyBytes);
                if (!File.Exists(existing.ThumbnailPath))
                    await File.WriteAllBytesAsync(existing.ThumbnailPath, converted.ThumbnailPngBytes);

                existing.AddedAt = DateTime.Now;
                SaveIndexUnsafe();
                return new ImportResult { Item = existing, IsNew = false };
            }

            string targetFile = Path.Combine(_stickersDir, converted.Id + converted.Extension);
            string thumbFile = Path.Combine(_thumbsDir, converted.Id + ".png");

            await File.WriteAllBytesAsync(targetFile, converted.QQReadyBytes);
            await File.WriteAllBytesAsync(thumbFile, converted.ThumbnailPngBytes);

            var item = new StickerItem
            {
                Id = converted.Id,
                FilePath = targetFile,
                ThumbnailPath = thumbFile,
                OriginalPath = prepared.OriginalPath,
                DisplayName = prepared.DisplayName,
                Format = converted.FormatLabel,
                IsAnimated = converted.IsAnimated,
                Width = converted.Width,
                Height = converted.Height,
                FileSize = converted.QQReadyBytes.Length,
                Source = prepared.Source,
                AddedAt = DateTime.Now,
                LastUsedAt = DateTime.MinValue,
                SortOrder = 0
            };

            if (prepared.Fingerprint != null)
                StickerSimilarityService.ApplyToStickerItem(item, prepared.Fingerprint);

            ShiftAllSortOrdersDownUnsafe();
            _itemsById[item.Id] = item;
            NormalizeSortOrdersUnsafe();
            SaveIndexUnsafe();
            return new ImportResult { Item = item, IsNew = true };
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Replaces an existing similar sticker's image bytes with the newly prepared one
    /// while preserving its display name, tags, favorite state, and usage count.
    /// </summary>
    public async Task<StickerItem> ReplaceExistingStickerAsync(StickerItem existing, PreparedStickerImport prepared)
    {
        var converted = prepared.Converted;
        await _lock.WaitAsync();
        try
        {
            string oldId = existing.Id;
            string oldFile = existing.FilePath;
            string oldThumb = existing.ThumbnailPath;

            string newFile = Path.Combine(_stickersDir, converted.Id + converted.Extension);
            string newThumb = Path.Combine(_thumbsDir, converted.Id + ".png");

            await File.WriteAllBytesAsync(newFile, converted.QQReadyBytes);
            await File.WriteAllBytesAsync(newThumb, converted.ThumbnailPngBytes);

            _itemsById.Remove(oldId);
            string oldKey = oldId.Trim().ToLowerInvariant();
            string newKey = converted.Id.Trim().ToLowerInvariant();
            if (!string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
            {
                long prevReadd = _readdedIds.TryGetValue(oldKey, out long r) ? r : 0L;
                _deletedIds[oldKey] = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), prevReadd + 1);
                _readdedIds.Remove(oldKey);
            }
            if (_deletedIds.TryGetValue(newKey, out long prevNewDel))
            {
                _deletedIds.Remove(newKey);
                _readdedIds[newKey] = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), prevNewDel + 1);
            }
            SaveDeletedUnsafe();
            SaveReaddedUnsafe();

            var replacement = new StickerItem
            {
                Id = converted.Id,
                FilePath = newFile,
                ThumbnailPath = newThumb,
                OriginalPath = prepared.OriginalPath,
                DisplayName = existing.DisplayName,
                Format = converted.FormatLabel,
                IsAnimated = converted.IsAnimated,
                Width = converted.Width,
                Height = converted.Height,
                FileSize = converted.QQReadyBytes.Length,
                Source = prepared.Source,
                AddedAt = DateTime.Now,
                LastUsedAt = existing.LastUsedAt,
                UseCount = existing.UseCount,
                IsFavorite = existing.IsFavorite,
                SortOrder = existing.SortOrder,
                Tags = existing.Tags
            };

            if (prepared.Fingerprint != null)
                StickerSimilarityService.ApplyToStickerItem(replacement, prepared.Fingerprint);

            _itemsById[replacement.Id] = replacement;
            SaveIndexUnsafe();

            if (!string.Equals(oldFile, newFile, StringComparison.OrdinalIgnoreCase))
                TryDeleteFile(oldFile);
            if (!string.Equals(oldThumb, newThumb, StringComparison.OrdinalIgnoreCase))
                TryDeleteFile(oldThumb);

            return replacement;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<List<(StickerItem Older, StickerItem Newer, double SimilarityPercent)>> FindSimilarPairsInLibraryAsync(double thresholdPercent)
    {
        await EnsureVisualFingerprintsAsync();
        List<StickerItem> snapshot;
        await _lock.WaitAsync();
        try
        {
            snapshot = _itemsById.Values.ToList();
        }
        finally
        {
            _lock.Release();
        }

        return await Task.Run(() => StickerSimilarityService.FindAllSimilarPairs(snapshot, thresholdPercent));
    }

    public async Task<(int Added, int Skipped, int EncryptedSkipped)> ImportFolderAsync(
        string folderPath,
        StickerSource source,
        Action<StickerItem>? onNewSticker = null,
        CancellationToken ct = default)
    {
        int added = 0, skipped = 0, encrypted = 0;
        if (!Directory.Exists(folderPath))
            return (0, 0, 0);

        var files = await Task.Run(() =>
        {
            try
            {
                return Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories)
                    .Take(5000)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }, ct);

        foreach (var file in files)
        {
            if (ct.IsCancellationRequested) break;

            // Quick extension skip for obvious non-image files
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".db" or ".db-wal" or ".db-shm" or ".ini" or ".json" or ".xml" or ".txt" or ".log" or ".mp4" or ".silk" or ".amr" or ".exe" or ".dll")
                continue;

            try
            {
                // Peek first 12 bytes to quickly distinguish encrypted WeChat files
                byte[] head = new byte[12];
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 64 || fs.Length > 25 * 1024 * 1024)
                        continue;
                    int read = fs.Read(head, 0, head.Length);
                    if (read < 12) continue;
                }

                var rawFmt = ImageFormatDetector.DetectRaw(head);
                if (rawFmt == DetectedImageFormat.EncryptedWeChat)
                {
                    encrypted++;
                    continue;
                }

                var res = await ImportFileAsync(file, source);
                if (res.Success)
                {
                    if (res.IsNew)
                    {
                        added++;
                        onNewSticker?.Invoke(res.Item!);
                    }
                    else
                    {
                        skipped++;
                    }
                }
                else if (ext == "" || ext == ".dat")
                {
                    encrypted++;
                }
            }
            catch
            {
                // Skip locked or unreadable files gracefully
            }
        }

        return (added, skipped, encrypted);
    }

    public void ToggleFavorite(StickerItem item)
    {
        _lock.Wait();
        try
        {
            item.IsFavorite = !item.IsFavorite;
            SaveIndexUnsafe();
        }
        finally
        {
            _lock.Release();
        }
    }

    public void RecordUse(StickerItem item)
    {
        _lock.Wait();
        try
        {
            item.UseCount++;
            item.LastUsedAt = DateTime.Now;
            // Local usage counter should NOT trigger a WebDAV cloud upload every time the user sends a sticker!
            SaveIndexUnsafe(raiseMutated: false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public List<StickerItem> GetSnapshotOrdered()
    {
        _lock.Wait();
        try
        {
            return GetOrderedUnsafe();
        }
        finally
        {
            _lock.Release();
        }
    }

    public StickerItem? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        _lock.Wait();
        try
        {
            return _itemsById.TryGetValue(id.Trim(), out var item) ? item : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void SetFavorite(StickerItem item, bool isFavorite, bool raiseMutated = true)
    {
        _lock.Wait();
        try
        {
            if (item.IsFavorite != isFavorite)
            {
                item.IsFavorite = isFavorite;
                SaveIndexUnsafe(raiseMutated);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public void UpdateMetadata(StickerItem item, string newName, string newTags, bool raiseMutated = true)
    {
        _lock.Wait();
        try
        {
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(newName) && !string.Equals(item.DisplayName, newName.Trim(), StringComparison.Ordinal))
            {
                item.DisplayName = newName.Trim();
                changed = true;
            }
            string cleanTags = newTags?.Trim() ?? string.Empty;
            if (!string.Equals(item.Tags, cleanTags, StringComparison.Ordinal))
            {
                item.Tags = cleanTags;
                changed = true;
            }
            if (changed)
                SaveIndexUnsafe(raiseMutated);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Dictionary<string, long> GetDeletedIdsSnapshot()
    {
        _lock.Wait();
        try
        {
            return new Dictionary<string, long>(_deletedIds, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Dictionary<string, long> GetReaddedIdsSnapshot()
    {
        _lock.Wait();
        try
        {
            return new Dictionary<string, long>(_readdedIds, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void MergeDeletedIds(IReadOnlyDictionary<string, long> incoming)
    {
        if (incoming == null || incoming.Count == 0) return;
        _lock.Wait();
        try
        {
            bool delChanged = false;
            bool readdChanged = false;
            foreach (var (id, ts) in incoming)
            {
                if (string.IsNullOrWhiteSpace(id) || ts <= 0) continue;
                string key = id.Trim().ToLowerInvariant();
                if (_readdedIds.TryGetValue(key, out long readdTs) && readdTs > ts)
                    continue;
                if (!_deletedIds.TryGetValue(key, out long cur) || ts > cur)
                {
                    _deletedIds[key] = ts;
                    delChanged = true;
                }
                if (_readdedIds.Remove(key))
                    readdChanged = true;
            }
            if (delChanged) SaveDeletedUnsafe();
            if (readdChanged) SaveReaddedUnsafe();
        }
        finally
        {
            _lock.Release();
        }
    }

    public void MergeReaddedIds(IReadOnlyDictionary<string, long> incoming)
    {
        if (incoming == null || incoming.Count == 0) return;
        _lock.Wait();
        try
        {
            bool readdChanged = false;
            bool delChanged = false;
            foreach (var (id, ts) in incoming)
            {
                if (string.IsNullOrWhiteSpace(id) || ts <= 0) continue;
                string key = id.Trim().ToLowerInvariant();
                if (_deletedIds.TryGetValue(key, out long delTs) && delTs >= ts)
                    continue;
                if (!_readdedIds.TryGetValue(key, out long cur) || ts > cur)
                {
                    _readdedIds[key] = ts;
                    readdChanged = true;
                }
                if (_deletedIds.Remove(key))
                    delChanged = true;
            }
            if (readdChanged) SaveReaddedUnsafe();
            if (delChanged) SaveDeletedUnsafe();
        }
        finally
        {
            _lock.Release();
        }
    }

    public void ClearDeletedTombstone(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _lock.Wait();
        try
        {
            if (_deletedIds.Remove(id.Trim().ToLowerInvariant()))
                SaveDeletedUnsafe();
        }
        finally
        {
            _lock.Release();
        }
    }

    public bool DeleteByIdFromRemoteSync(string id, long deletedAtUtcMs)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        _lock.Wait();
        try
        {
            string key = id.Trim().ToLowerInvariant();
            if (!_deletedIds.TryGetValue(key, out long cur) || deletedAtUtcMs > cur)
            {
                _deletedIds[key] = deletedAtUtcMs;
                SaveDeletedUnsafe();
            }
            if (_readdedIds.Remove(key))
                SaveReaddedUnsafe();

            if (!_itemsById.TryGetValue(key, out var item))
                return false;

            _itemsById.Remove(key);
            NormalizeSortOrdersUnsafe();
            SaveIndexUnsafe(raiseMutated: false);
            TryDeleteFile(item.FilePath);
            TryDeleteFile(item.ThumbnailPath);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Delete(StickerItem item)
    {
        _lock.Wait();
        try
        {
            string key = item.Id.Trim().ToLowerInvariant();
            long prevReadd = _readdedIds.TryGetValue(key, out long r) ? r : 0L;
            _deletedIds[key] = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), prevReadd + 1);
            SaveDeletedUnsafe();
            if (_readdedIds.Remove(key))
                SaveReaddedUnsafe();

            _itemsById.Remove(item.Id);
            NormalizeSortOrdersUnsafe();
            SaveIndexUnsafe();
            TryDeleteFile(item.FilePath);
            TryDeleteFile(item.ThumbnailPath);
        }
        finally
        {
            _lock.Release();
        }
    }

    public List<StickerItem> MoveToFront(string itemId)
    {
        _lock.Wait();
        try
        {
            var ordered = GetOrderedUnsafe();
            int idx = ordered.FindIndex(x => x.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
            if (idx > 0)
            {
                var item = ordered[idx];
                ordered.RemoveAt(idx);
                ordered.Insert(0, item);
                NormalizeSortOrdersUnsafe(ordered);
                SaveIndexUnsafe();
            }
            return ordered;
        }
        finally
        {
            _lock.Release();
        }
    }

    public List<StickerItem> MoveStep(string itemId, int delta)
    {
        _lock.Wait();
        try
        {
            var ordered = GetOrderedUnsafe();
            int idx = ordered.FindIndex(x => x.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                int targetIdx = Math.Clamp(idx + delta, 0, ordered.Count - 1);
                if (targetIdx != idx)
                {
                    var item = ordered[idx];
                    ordered.RemoveAt(idx);
                    ordered.Insert(targetIdx, item);
                    NormalizeSortOrdersUnsafe(ordered);
                    SaveIndexUnsafe();
                }
            }
            return ordered;
        }
        finally
        {
            _lock.Release();
        }
    }

    public List<StickerItem> MoveRelativeTo(string draggedId, string targetId, bool placeAfter)
    {
        _lock.Wait();
        try
        {
            var ordered = GetOrderedUnsafe();
            int fromIdx = ordered.FindIndex(x => x.Id.Equals(draggedId, StringComparison.OrdinalIgnoreCase));
            int toIdx = ordered.FindIndex(x => x.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase));
            if (fromIdx < 0 || toIdx < 0 || fromIdx == toIdx)
                return ordered;

            var item = ordered[fromIdx];
            ordered.RemoveAt(fromIdx);

            // Recalculate target index after removal
            int targetIdx = ordered.FindIndex(x => x.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase));
            int insertIdx = placeAfter ? targetIdx + 1 : targetIdx;
            insertIdx = Math.Clamp(insertIdx, 0, ordered.Count);

            ordered.Insert(insertIdx, item);
            NormalizeSortOrdersUnsafe(ordered);
            SaveIndexUnsafe();
            return ordered;
        }
        finally
        {
            _lock.Release();
        }
    }

    private List<StickerItem> GetOrderedUnsafe() =>
        _itemsById.Values
            .OrderBy(x => x.SortOrder < 0 ? int.MaxValue : x.SortOrder)
            .ThenByDescending(x => x.AddedAt)
            .ToList();

    private void ShiftAllSortOrdersDownUnsafe()
    {
        foreach (var existing in _itemsById.Values)
        {
            if (existing.SortOrder >= 0)
                existing.SortOrder++;
        }
    }

    private void NormalizeSortOrdersUnsafe(List<StickerItem>? preOrdered = null)
    {
        var list = preOrdered ?? GetOrderedUnsafe();
        for (int i = 0; i < list.Count; i++)
            list[i].SortOrder = i;
    }

    private void SaveIndexUnsafe(bool raiseMutated = true)
    {
        try
        {
            string tmp = _indexPath + ".tmp";
            var json = JsonSerializer.Serialize(_itemsById.Values.ToList(), JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _indexPath, overwrite: true);
            if (raiseMutated)
                LibraryMutated?.Invoke();
        }
        catch
        {
            // Ignore transient IO failures
        }
    }

    private void LoadDeletedUnsafe()
    {
        _deletedIds.Clear();
        if (!File.Exists(_deletedPath)) return;
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(_deletedPath), JsonOptions);
            if (dict == null) return;
            long cutoff = DateTimeOffset.UtcNow.AddDays(-180).ToUnixTimeMilliseconds();
            foreach (var (k, v) in dict)
            {
                if (!string.IsNullOrWhiteSpace(k) && v >= cutoff)
                    _deletedIds[k.Trim().ToLowerInvariant()] = v;
            }
        }
        catch { }
    }

    private void SaveDeletedUnsafe()
    {
        try
        {
            // Keep tombstones bounded to last 180 days / 5000 entries
            long cutoff = DateTimeOffset.UtcNow.AddDays(-180).ToUnixTimeMilliseconds();
            var pruned = _deletedIds
                .Where(kv => kv.Value >= cutoff)
                .OrderByDescending(kv => kv.Value)
                .Take(5000)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

            string tmp = _deletedPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(pruned, JsonOptions));
            File.Move(tmp, _deletedPath, overwrite: true);
        }
        catch { }
    }

    private void LoadReaddedUnsafe()
    {
        _readdedIds.Clear();
        if (!File.Exists(_readdedPath)) return;
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(_readdedPath), JsonOptions);
            if (dict == null) return;
            long cutoff = DateTimeOffset.UtcNow.AddDays(-180).ToUnixTimeMilliseconds();
            foreach (var (k, v) in dict)
            {
                if (!string.IsNullOrWhiteSpace(k) && v >= cutoff)
                    _readdedIds[k.Trim().ToLowerInvariant()] = v;
            }
        }
        catch { }
    }

    private void SaveReaddedUnsafe()
    {
        try
        {
            long cutoff = DateTimeOffset.UtcNow.AddDays(-180).ToUnixTimeMilliseconds();
            var pruned = _readdedIds
                .Where(kv => kv.Value >= cutoff)
                .OrderByDescending(kv => kv.Value)
                .Take(5000)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

            string tmp = _readdedPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(pruned, JsonOptions));
            File.Move(tmp, _readdedPath, overwrite: true);
        }
        catch { }
    }

    private static async Task<byte[]> ReadFileWithRetryAsync(string path)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var ms = new MemoryStream();
                await fs.CopyToAsync(ms);
                return ms.ToArray();
            }
            catch (IOException) when (attempt < 3)
            {
                await Task.Delay(120);
            }
        }
        return Array.Empty<byte>();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // File may be briefly held by explorer/QQ
        }
    }
}
