using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed record WebDavConfig(
    string BaseUrl,
    string RemoteFolder,
    string Username,
    string Password)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(Username) &&
        !string.IsNullOrWhiteSpace(Password);

    public string BuildRootUrl()
    {
        string cleanBase = BaseUrl.Trim().TrimEnd('/');
        string cleanFolder = RemoteFolder.Trim().Trim('/');
        if (string.IsNullOrEmpty(cleanFolder))
            return cleanBase;
        if (cleanBase.EndsWith("/" + cleanFolder, StringComparison.OrdinalIgnoreCase))
            return cleanBase;
        return $"{cleanBase}/{Uri.EscapeDataString(cleanFolder)}";
    }
}

public sealed record WebDavTestResult(bool Success, string Message);

public sealed record WebDavSyncResult(
    bool Success,
    int Downloaded,
    int Uploaded,
    int Skipped,
    string Message,
    int Deleted = 0,
    bool QuotaOrRateLimited = false);

/// <summary>
/// Cross-network bidirectional WebDAV cloud sync engine (compatible with Jianguoyun, Alist, Nextcloud, NAS).
/// Uses a clean manifest.json + incremental GET/PUT layout under {WebDavUrl}/{RemoteFolder}/stickers/
/// so Desktop (Windows) and Android (5G/Wi-Fi) stay seamlessly synchronized without any LAN requirement.
/// </summary>
public sealed class WebDavSyncService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private static readonly HttpMethod MkColMethod = new("MKCOL");
    private static readonly HttpMethod PropFindMethod = new("PROPFIND");

    private readonly StickerLibraryService _libraryService;
    private readonly SettingsService _settingsService;
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    public string? LastKnownRemoteTag { get; private set; }
    public bool IsSyncing => _syncGate.CurrentCount == 0;

    public event Action? LibraryUpdated;

    public WebDavSyncService(StickerLibraryService libraryService, SettingsService settingsService)
    {
        _libraryService = libraryService;
        _settingsService = settingsService;
    }

    public static string BuildConfigQrPayload(WebDavConfig cfg)
    {
        var payload = new
        {
            v = 1,
            type = "webdav",
            url = cfg.BaseUrl.Trim(),
            folder = cfg.RemoteFolder.Trim().Trim('/'),
            user = cfg.Username.Trim(),
            pass = cfg.Password
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    public async Task<WebDavTestResult> TestConnectionAsync(WebDavConfig config, CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new WebDavTestResult(false, "请填写完整的 WebDAV 地址、账号和应用密码");

        if (!Uri.TryCreate(config.BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new WebDavTestResult(false, "WebDAV 地址格式无效，需以 https:// 或 http:// 开头");
        }

        using var client = CreateClient(config);
        try
        {
            // Verify auth & connectivity using PROPFIND Depth:0 on base URL (standard WebDAV, Jianguoyun-safe)
            using var req = new HttpRequestMessage(PropFindMethod, config.BaseUrl.Trim().TrimEnd('/') + "/");
            req.Headers.Add("Depth", "0");
            using var resp = await client.SendAsync(req, ct);

            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                return new WebDavTestResult(false, "认证失败（401/403）：请检查账号与应用密码（坚果云需使用「应用密码」，不能用登录密码）");

            if ((int)resp.StatusCode is >= 200 and < 300 || resp.StatusCode == HttpStatusCode.MultiStatus)
            {
                // Ensure target folder can be created/accessed
                string root = config.BuildRootUrl();
                var mk = await EnsureDirectoryAsync(client, root, ct);
                if (!mk.Ok)
                    return new WebDavTestResult(false, $"连接成功但创建目录失败：{mk.Error}");

                return new WebDavTestResult(true, $"连接成功！云端目录已就绪：{root}");
            }

            return new WebDavTestResult(false, $"服务器返回 HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})");
        }
        catch (Exception ex)
        {
            return new WebDavTestResult(false, $"连接失败：{ex.Message}");
        }
    }

    public sealed record RemoteManifestProbe(bool Exists, string? ChangeTag, bool RateLimited, bool Reachable);

    /// <summary>
    /// Ultra-lightweight HEAD request on manifest.json (0 body bytes) to detect remote changes
    /// without wasting traffic or tripping Jianguoyun free-tier rate limits.
    /// </summary>
    public async Task<RemoteManifestProbe> ProbeRemoteManifestAsync(WebDavConfig config, CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new RemoteManifestProbe(false, null, false, false);

        using var client = CreateClient(config);
        try
        {
            string manifestUrl = $"{config.BuildRootUrl()}/manifest.json";
            using var req = new HttpRequestMessage(HttpMethod.Head, manifestUrl);
            using var resp = await client.SendAsync(req, ct);

            if ((int)resp.StatusCode == 429)
                return new RemoteManifestProbe(false, null, RateLimited: true, Reachable: true);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new RemoteManifestProbe(false, null, false, Reachable: true);
            if (!resp.IsSuccessStatusCode)
                return new RemoteManifestProbe(false, null, false, Reachable: false);

            string? tag = ExtractChangeTag(resp);
            return new RemoteManifestProbe(true, tag, false, Reachable: true);
        }
        catch
        {
            return new RemoteManifestProbe(false, null, false, Reachable: false);
        }
    }

    /// <summary>
    /// Polls remote manifest via lightweight HEAD; only runs a full bidirectional sync if the remote tag changed.
    /// </summary>
    public async Task<WebDavSyncResult?> SyncIfRemoteChangedAsync(WebDavConfig config, CancellationToken ct = default)
    {
        if (!config.IsConfigured || IsSyncing)
            return null;

        var probe = await ProbeRemoteManifestAsync(config, ct);
        if (!probe.Reachable || probe.RateLimited)
            return null;

        // If remote doesn't exist yet or its ETag/Last-Modified differs from our last synced tag, sync!
        if (!probe.Exists && LastKnownRemoteTag != null)
            return null;
        if (probe.Exists && !string.IsNullOrEmpty(probe.ChangeTag) &&
            string.Equals(probe.ChangeTag, LastKnownRemoteTag, StringComparison.Ordinal))
        {
            return null; // Identical cloud state -> 0 bytes transferred!
        }

        return await SyncBidirectionalAsync(config, onProgress: null, ct: ct);
    }

    public async Task<WebDavSyncResult> SyncBidirectionalAsync(
        WebDavConfig config,
        Action<string, int, int>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new WebDavSyncResult(false, 0, 0, 0, "请先填写 WebDAV 配置");

        if (!await _syncGate.WaitAsync(TimeSpan.FromSeconds(15), ct))
            return new WebDavSyncResult(false, 0, 0, 0, "已有同步任务正在进行中，请稍候");

        using var client = CreateClient(config);
        try
        {
            string root = config.BuildRootUrl();
            string stickersUrl = $"{root}/stickers";
            string manifestUrl = $"{root}/manifest.json";

            onProgress?.Invoke("正在检查云端同步目录...", 0, 0);
            var mkRoot = await EnsureDirectoryAsync(client, root, ct);
            if (!mkRoot.Ok)
                return new WebDavSyncResult(false, 0, 0, 0, mkRoot.Error ?? "无法创建云端目录");

            var mkStickers = await EnsureDirectoryAsync(client, stickersUrl, ct);
            if (!mkStickers.Ok)
                return new WebDavSyncResult(false, 0, 0, 0, mkStickers.Error ?? "无法创建云端 stickers 目录");

            // 1. Download remote manifest.json
            onProgress?.Invoke("正在读取云端表情清单...", 0, 0);
            var remoteManifest = await DownloadManifestAsync(client, manifestUrl, ct);

            var remoteById = new Dictionary<string, CloudStickerEntry>(StringComparer.OrdinalIgnoreCase);
            if (remoteManifest?.Stickers != null)
            {
                foreach (var s in remoteManifest.Stickers)
                {
                    if (!string.IsNullOrWhiteSpace(s.Id))
                        remoteById[s.Id.Trim().ToLowerInvariant()] = s;
                }
            }

            // Merge local + remote LWW-Element-Set sets (deletedIds vs explicit readdedIds).
            // CRITICAL: A deletion tombstone is ONLY overridden by an explicit re-add event (readdedIds[id] > delTs),
            // NEVER by a sticker's AddedAtUtc wall-clock timestamp! This makes deletion 100% immune to:
            //   1) Legacy v1.6/v1.7.0 clients re-uploading deleted stickers with addedAtUtc=nowIso and no deletedIds
            //   2) Cross-device clock skew between Windows PC and Android
            var localDeleted = _libraryService.GetDeletedIdsSnapshot();
            var localReadded = _libraryService.GetReaddedIdsSnapshot();

            var mergedDeleted = new Dictionary<string, long>(localDeleted, StringComparer.OrdinalIgnoreCase);
            if (remoteManifest?.DeletedIds != null)
            {
                foreach (var (id, ts) in remoteManifest.DeletedIds)
                {
                    if (string.IsNullOrWhiteSpace(id) || ts <= 0) continue;
                    string key = id.Trim().ToLowerInvariant();
                    if (!mergedDeleted.TryGetValue(key, out long cur) || ts > cur)
                        mergedDeleted[key] = ts;
                }
            }

            var mergedReadded = new Dictionary<string, long>(localReadded, StringComparer.OrdinalIgnoreCase);
            if (remoteManifest?.ReaddedIds != null)
            {
                foreach (var (id, ts) in remoteManifest.ReaddedIds)
                {
                    if (string.IsNullOrWhiteSpace(id) || ts <= 0) continue;
                    string key = id.Trim().ToLowerInvariant();
                    if (!mergedReadded.TryGetValue(key, out long cur) || ts > cur)
                        mergedReadded[key] = ts;
                }
            }

            var allTrackedIds = mergedDeleted.Keys.Union(mergedReadded.Keys, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string id in allTrackedIds)
            {
                long delTs = mergedDeleted.TryGetValue(id, out long d) ? d : 0L;
                long readdTs = mergedReadded.TryGetValue(id, out long r) ? r : 0L;
                if (delTs > 0 && delTs >= readdTs)
                {
                    mergedReadded.Remove(id);
                }
                else if (readdTs > delTs)
                {
                    mergedDeleted.Remove(id);
                    _libraryService.ClearDeletedTombstone(id);
                }
            }

            var localList = _libraryService.GetSnapshotOrdered();
            var localById = localList.ToDictionary(x => x.Id.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);

            int deletedLocally = 0;
            int deletedRemotely = 0;

            // Apply winning tombstones to local items
            foreach (var (id, delTs) in mergedDeleted)
            {
                if (localById.ContainsKey(id))
                {
                    if (_libraryService.DeleteByIdFromRemoteSync(id, delTs))
                        deletedLocally++;
                    localById.Remove(id);
                }
            }

            // Apply winning tombstones to remote items (remove from cloud instead of downloading back!)
            foreach (var (id, _) in mergedDeleted)
            {
                if (remoteById.TryGetValue(id, out var remoteItem))
                {
                    string fileName = !string.IsNullOrWhiteSpace(remoteItem.FileName)
                        ? remoteItem.FileName
                        : $"{remoteItem.Id}{FormatToExt(remoteItem.Format)}";
                    await DeleteRemoteFileAsync(client, $"{stickersUrl}/{Uri.EscapeDataString(fileName)}", ct);
                    remoteById.Remove(id);
                    deletedRemotely++;
                }
            }

            _libraryService.MergeDeletedIds(mergedDeleted);
            _libraryService.MergeReaddedIds(mergedReadded);

            localList = _libraryService.GetSnapshotOrdered();
            localById = localList.ToDictionary(x => x.Id.ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);

            var toDownload = remoteById.Values.Where(r => !localById.ContainsKey(r.Id.ToLowerInvariant())).ToList();
            var toUpload = localList.Where(l => !remoteById.ContainsKey(l.Id.ToLowerInvariant()) && File.Exists(l.FilePath)).ToList();

            int totalOps = toDownload.Count + toUpload.Count;
            int doneOps = 0;
            int downloaded = 0;
            int uploaded = 0;
            int skipped = 0;

            // 2. Cloud -> Desktop (download missing stickers)
            foreach (var r in toDownload)
            {
                ct.ThrowIfCancellationRequested();
                doneOps++;
                onProgress?.Invoke($"正在从云端下载「{r.DisplayName}」({doneOps}/{totalOps})", doneOps, totalOps);

                string fileName = !string.IsNullOrWhiteSpace(r.FileName) ? r.FileName : $"{r.Id}{FormatToExt(r.Format)}";
                byte[]? bytes = await DownloadBytesAsync(client, $"{stickersUrl}/{Uri.EscapeDataString(fileName)}", ct);
                if (bytes == null || bytes.Length < 64)
                    continue;

                var importRes = await _libraryService.ImportBytesAsync(
                    bytes,
                    StickerSource.CloudSync,
                    displayName: r.DisplayName,
                    originalPath: "webdav_sync",
                    addedAtUtc: r.AddedAtUtc);

                if (importRes.Success && importRes.Item != null)
                {
                    if (!string.IsNullOrWhiteSpace(r.Tags) || !string.IsNullOrWhiteSpace(r.DisplayName))
                        _libraryService.UpdateMetadata(importRes.Item, r.DisplayName, r.Tags, raiseMutated: false);
                    if (r.IsFavorite)
                        _libraryService.SetFavorite(importRes.Item, true, raiseMutated: false);

                    localById[importRes.Item.Id] = importRes.Item;
                    downloaded++;
                }
            }

            // 3. Merge metadata for shared items
            foreach (var (id, r) in remoteById)
            {
                if (localById.TryGetValue(id, out var localItem))
                {
                    skipped++;
                    if (r.IsFavorite && !localItem.IsFavorite)
                        _libraryService.SetFavorite(localItem, true, raiseMutated: false);
                    if (string.IsNullOrWhiteSpace(localItem.Tags) && !string.IsNullOrWhiteSpace(r.Tags))
                        _libraryService.UpdateMetadata(localItem, localItem.DisplayName, r.Tags, raiseMutated: false);
                }
            }

            // 4. Desktop -> Cloud (upload local stickers missing in cloud)
            foreach (var l in toUpload)
            {
                ct.ThrowIfCancellationRequested();
                doneOps++;
                onProgress?.Invoke($"正在上传到云端「{l.DisplayName}」({doneOps}/{totalOps})", doneOps, totalOps);

                byte[] bytes = await File.ReadAllBytesAsync(l.FilePath, ct);
                string ext = FormatToExt(l.Format);
                string fileName = $"{l.Id}{ext}";
                string mime = FormatToMime(l.Format);

                var putRes = await PutBytesAsync(client, $"{stickersUrl}/{Uri.EscapeDataString(fileName)}", bytes, mime, ct);
                if (putRes.Ok)
                {
                    uploaded++;
                }
                else if (putRes.QuotaOrRateLimited)
                {
                    return new WebDavSyncResult(
                        false,
                        downloaded,
                        uploaded,
                        skipped,
                        putRes.FriendlyError ?? "云端上传流量或频率已受限，请稍后再试",
                        deletedLocally + deletedRemotely,
                        QuotaOrRateLimited: true);
                }
            }

            // 5. Merge Recent Emojis
            var mergedEmojis = new List<string>();
            if (_settingsService.Current.RecentEmojis != null)
            {
                foreach (var e in _settingsService.Current.RecentEmojis)
                    if (!string.IsNullOrWhiteSpace(e) && !mergedEmojis.Contains(e, StringComparer.Ordinal))
                        mergedEmojis.Add(e);
            }
            if (remoteManifest?.RecentEmojis != null)
            {
                foreach (var e in remoteManifest.RecentEmojis)
                    if (!string.IsNullOrWhiteSpace(e) && !mergedEmojis.Contains(e, StringComparer.Ordinal))
                        mergedEmojis.Add(e);
            }
            if (mergedEmojis.Count > 24)
                mergedEmojis = mergedEmojis.Take(24).ToList();

            _settingsService.Current.RecentEmojis = mergedEmojis;
            _settingsService.Save();

            // 6. Write merged manifest.json back to cloud ONLY when something actually changed (saves Jianguoyun monthly quota!)
            // Mid-sync race guard: re-check local tombstones in case user deleted a sticker while step 2/4 ran!
            foreach (var (id, ts) in _libraryService.GetDeletedIdsSnapshot())
            {
                long readdTs = mergedReadded.TryGetValue(id, out long r) ? r : 0L;
                if (ts >= readdTs)
                {
                    if (!mergedDeleted.TryGetValue(id, out long cur) || ts > cur)
                        mergedDeleted[id] = ts;
                    mergedReadded.Remove(id);
                    if (remoteById.TryGetValue(id, out var staleRemote))
                    {
                        string fn = !string.IsNullOrWhiteSpace(staleRemote.FileName)
                            ? staleRemote.FileName
                            : $"{staleRemote.Id}{FormatToExt(staleRemote.Format)}";
                        await DeleteRemoteFileAsync(client, $"{stickersUrl}/{Uri.EscapeDataString(fn)}", ct);
                        remoteById.Remove(id);
                        deletedRemotely++;
                    }
                }
            }

            var finalLocal = _libraryService.GetSnapshotOrdered();
            var mergedEntries = new Dictionary<string, CloudStickerEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in remoteById.Values)
            {
                if (!mergedDeleted.ContainsKey(r.Id))
                    mergedEntries[r.Id] = r;
            }

            foreach (var l in finalLocal)
            {
                if (mergedDeleted.ContainsKey(l.Id))
                    continue;
                string ext = FormatToExt(l.Format);
                mergedEntries[l.Id] = new CloudStickerEntry
                {
                    Id = l.Id,
                    FileName = $"{l.Id}{ext}",
                    DisplayName = l.DisplayName,
                    Format = l.Format,
                    IsAnimated = l.IsAnimated,
                    Width = l.Width,
                    Height = l.Height,
                    FileSize = l.FileSize,
                    IsFavorite = l.IsFavorite,
                    SortOrder = l.SortOrder,
                    Tags = l.Tags,
                    UseCount = l.UseCount,
                    AddedAtUtc = l.AddedAt.ToUniversalTime()
                };
            }

            var orderedOutStickers = mergedEntries.Values.OrderBy(x => x.SortOrder).ThenByDescending(x => x.AddedAtUtc).ToList();
            bool needManifestWrite = NeedsManifestWrite(
                remoteManifest,
                uploaded,
                deletedRemotely,
                orderedOutStickers,
                mergedDeleted,
                mergedReadded,
                mergedEmojis);

            if (needManifestWrite)
            {
                onProgress?.Invoke("正在更新云端表情清单...", totalOps, totalOps);
                var outManifest = new CloudManifest
                {
                    Version = 2,
                    UpdatedBy = Environment.MachineName,
                    UpdatedAtUtc = DateTime.UtcNow,
                    RecentEmojis = mergedEmojis,
                    DeletedIds = mergedDeleted,
                    ReaddedIds = mergedReadded,
                    Stickers = orderedOutStickers
                };

                byte[] manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(outManifest, JsonOpts));
                var manifestPut = await PutBytesAsync(client, manifestUrl, manifestBytes, "application/json; charset=utf-8", ct);
                if (!manifestPut.Ok)
                {
                    string errMsg = !string.IsNullOrWhiteSpace(manifestPut.FriendlyError)
                        ? manifestPut.FriendlyError
                        : $"写入云端 manifest.json 失败（HTTP {manifestPut.StatusCode}）";
                    return new WebDavSyncResult(
                        false,
                        downloaded,
                        uploaded,
                        skipped,
                        errMsg,
                        deletedLocally + deletedRemotely,
                        QuotaOrRateLimited: manifestPut.QuotaOrRateLimited);
                }
            }

            // Refresh our cached remote ETag/Last-Modified so the next 60s HEAD poll knows we're already up-to-date
            var postProbe = await ProbeRemoteManifestAsync(config, ct);
            if (postProbe.Exists && !string.IsNullOrEmpty(postProbe.ChangeTag))
                LastKnownRemoteTag = postProbe.ChangeTag;

            if (downloaded > 0 || deletedLocally > 0)
                LibraryUpdated?.Invoke();

            string delPart = (deletedLocally + deletedRemotely) > 0 ? $" · 同步删除 {deletedLocally + deletedRemotely} 个" : "";
            return new WebDavSyncResult(
                true,
                downloaded,
                uploaded,
                skipped,
                $"云同步完成：下载 {downloaded} 个 · 上传 {uploaded} 个{delPart} · 云端共 {orderedOutStickers.Count} 个表情",
                deletedLocally + deletedRemotely);
        }
        catch (OperationCanceledException)
        {
            return new WebDavSyncResult(false, 0, 0, 0, "已取消云同步");
        }
        catch (Exception ex)
        {
            return new WebDavSyncResult(false, 0, 0, 0, $"云同步失败：{ex.Message}");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private static bool NeedsManifestWrite(
        CloudManifest? remote,
        int uploaded,
        int deletedRemotely,
        List<CloudStickerEntry> outStickers,
        Dictionary<string, long> mergedDeleted,
        Dictionary<string, long> mergedReadded,
        List<string> mergedEmojis)
    {
        if (remote == null || remote.Version < 2 || uploaded > 0 || deletedRemotely > 0)
            return true;

        if (!DictEquals(remote.DeletedIds, mergedDeleted) || !DictEquals(remote.ReaddedIds, mergedReadded))
            return true;

        var remoteEmojis = remote.RecentEmojis ?? new List<string>();
        if (!remoteEmojis.SequenceEqual(mergedEmojis, StringComparer.Ordinal))
            return true;

        var remoteStickers = remote.Stickers ?? new List<CloudStickerEntry>();
        if (remoteStickers.Count != outStickers.Count)
            return true;

        for (int i = 0; i < outStickers.Count; i++)
        {
            var a = remoteStickers[i];
            var b = outStickers[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.DisplayName, b.DisplayName, StringComparison.Ordinal) ||
                a.IsFavorite != b.IsFavorite ||
                a.SortOrder != b.SortOrder ||
                !string.Equals(a.Tags ?? string.Empty, b.Tags ?? string.Empty, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static bool DictEquals(Dictionary<string, long>? a, Dictionary<string, long> b)
    {
        int aCount = a?.Count ?? 0;
        if (aCount != b.Count) return false;
        if (a == null) return true;
        foreach (var (k, v) in b)
        {
            if (!a.TryGetValue(k, out long av) || av != v)
                return false;
        }
        return true;
    }

    private static string? ExtractChangeTag(HttpResponseMessage resp)
    {
        if (resp.Headers.ETag != null && !string.IsNullOrWhiteSpace(resp.Headers.ETag.Tag))
            return resp.Headers.ETag.Tag.Trim();
        // Jianguoyun sometimes returns unquoted ETag headers that .NET's strict EntityTagHeaderValue ignores
        if (resp.Headers.TryGetValues("ETag", out var rawEtags))
        {
            string? first = rawEtags.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
            if (!string.IsNullOrEmpty(first))
                return first;
        }
        if (resp.Content.Headers.LastModified.HasValue)
            return resp.Content.Headers.LastModified.Value.ToUnixTimeSeconds().ToString();
        if (resp.Content.Headers.ContentLength.HasValue && resp.Content.Headers.ContentLength.Value > 0)
            return "len:" + resp.Content.Headers.ContentLength.Value;
        return null;
    }

    private static HttpClient CreateClient(WebDavConfig config)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        string raw = $"{config.Username.Trim()}:{config.Password}";
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", b64);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WQStickerBridge/1.6");
        return client;
    }

    private static async Task<(bool Ok, string? Error)> EnsureDirectoryAsync(HttpClient client, string dirUrl, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(MkColMethod, dirUrl.TrimEnd('/') + "/");
            using var resp = await client.SendAsync(req, ct);

            // 201 Created, 405 Method Not Allowed (already exists on standard WebDAV/Jianguoyun), 301/200/204 = OK
            if (resp.IsSuccessStatusCode ||
                resp.StatusCode == HttpStatusCode.MethodNotAllowed ||
                resp.StatusCode == HttpStatusCode.MovedPermanently ||
                resp.StatusCode == HttpStatusCode.Conflict)
            {
                return (true, null);
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                return (false, "认证失败（401/403），请核对 WebDAV 账号与应用密码");

            return (false, $"MKCOL 返回 HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static async Task<CloudManifest?> DownloadManifestAsync(HttpClient client, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await client.GetAsync(url, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
            {
                string errBody = await resp.Content.ReadAsStringAsync(ct);
                if (errBody.Contains("TrafficRateExhausted", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("坚果云本月免费流量已用尽（TrafficRateExhausted），请等次月 1 日重置或临时改用「局域网 Wi-Fi 直连」");
                throw new InvalidOperationException("WebDAV 认证失败（401/403），请核对账号和应用密码");
            }
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize<CloudManifest>(json, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> DownloadBytesAsync(HttpClient client, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    private sealed record PutOutcome(bool Ok, int StatusCode, bool QuotaOrRateLimited, string? FriendlyError);

    private static async Task<PutOutcome> PutBytesAsync(HttpClient client, string url, byte[] bytes, string contentType, CancellationToken ct)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        using var resp = await client.PutAsync(url, content, ct);
        int code = (int)resp.StatusCode;
        if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Created || resp.StatusCode == HttpStatusCode.NoContent)
            return new PutOutcome(true, code, false, null);

        string errBody = string.Empty;
        try { errBody = await resp.Content.ReadAsStringAsync(ct); } catch { }

        if (errBody.Contains("TrafficRateExhausted", StringComparison.OrdinalIgnoreCase))
        {
            return new PutOutcome(
                false,
                code,
                QuotaOrRateLimited: true,
                "坚果云本月免费上传流量（1 GB/月）已用尽（HTTP 403 TrafficRateExhausted），请等次月 1 日重置、切换其他 WebDAV，或临时改用「局域网 Wi-Fi 直连」同步");
        }
        if (code == 507)
            return new PutOutcome(false, code, QuotaOrRateLimited: true, "云盘存储空间已满（HTTP 507），请清理空间后重试");
        if (code == 429 || code == 503)
            return new PutOutcome(false, code, QuotaOrRateLimited: true, $"云端服务触发频率限制（HTTP {code}），已自动暂停，请稍后再试");
        if (code == 401 || code == 403)
            return new PutOutcome(false, code, QuotaOrRateLimited: false, $"WebDAV 写入被拒绝（HTTP {code}），请检查账号、应用密码或目录权限");

        return new PutOutcome(false, code, QuotaOrRateLimited: false, $"写入云端失败（HTTP {code} {resp.ReasonPhrase}）");
    }

    private static async Task DeleteRemoteFileAsync(HttpClient client, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await client.DeleteAsync(url, ct);
        }
        catch { }
    }

    private static string FormatToExt(string format) => format.ToUpperInvariant() switch
    {
        "GIF" => ".gif",
        "JPG" or "JPEG" => ".jpg",
        "WEBP" => ".webp",
        _ => ".png"
    };

    private static string FormatToMime(string format) => format.ToUpperInvariant() switch
    {
        "GIF" => "image/gif",
        "JPG" or "JPEG" => "image/jpeg",
        "WEBP" => "image/webp",
        _ => "image/png"
    };

    private sealed class CloudManifest
    {
        public int Version { get; set; } = 2;
        public string UpdatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public List<string> RecentEmojis { get; set; } = new();
        public Dictionary<string, long> DeletedIds { get; set; } = new();
        public Dictionary<string, long> ReaddedIds { get; set; } = new();
        public List<CloudStickerEntry> Stickers { get; set; } = new();
    }

    private sealed class CloudStickerEntry
    {
        public string Id { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Format { get; set; } = "PNG";
        public bool IsAnimated { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public long FileSize { get; set; }
        public bool IsFavorite { get; set; }
        public int SortOrder { get; set; }
        public string Tags { get; set; } = string.Empty;
        public int UseCount { get; set; }
        public DateTime AddedAtUtc { get; set; }
    }
}
