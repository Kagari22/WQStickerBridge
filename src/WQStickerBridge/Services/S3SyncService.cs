using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed record S3Config(
    string Endpoint,
    string Bucket,
    string Region,
    string KeyPrefix,
    string AccessKeyId,
    string SecretAccessKey,
    bool ForcePathStyle = true)
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Endpoint) &&
        !string.IsNullOrWhiteSpace(Bucket) &&
        !string.IsNullOrWhiteSpace(AccessKeyId) &&
        !string.IsNullOrWhiteSpace(SecretAccessKey);

    public string NormalizedRegion => string.IsNullOrWhiteSpace(Region) ? "auto" : Region.Trim();

    public string NormalizedPrefix => (KeyPrefix ?? string.Empty).Trim().Trim('/');

    public string BuildObjectKey(string relativePath)
    {
        string rel = relativePath.Trim().TrimStart('/');
        string prefix = NormalizedPrefix;
        return string.IsNullOrEmpty(prefix) ? rel : $"{prefix}/{rel}";
    }
}

/// <summary>
/// Pure-C# AWS Signature Version 4 (AWS4-HMAC-SHA256) signer — zero external SDK dependencies.
/// Compatible with Cloudflare R2, Aliyun OSS, Tencent COS, Qiniu Kodo S3, MinIO, Backblaze B2, and AWS S3.
/// </summary>
public static class S3SigV4Signer
{
    public const string EmptyPayloadSha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    public static (Uri RequestUri, string CanonicalPath) BuildRequestTarget(
        S3Config config,
        string? objectKey,
        IReadOnlyDictionary<string, string>? queryParams = null)
    {
        string rawEp = config.Endpoint.Trim().TrimEnd('/');
        if (!rawEp.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !rawEp.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            rawEp = "https://" + rawEp;
        }

        var baseUri = new Uri(rawEp);
        string bucket = config.Bucket.Trim().Trim('/');
        string basePath = baseUri.AbsolutePath.TrimEnd('/');

        string host = baseUri.Host;
        bool alreadyHasBucketHost = host.StartsWith(bucket + ".", StringComparison.OrdinalIgnoreCase);
        bool usePathStyle = config.ForcePathStyle || alreadyHasBucketHost || IPAddress.TryParse(host, out _);

        string targetHost;
        string path;
        if (!usePathStyle)
        {
            targetHost = $"{bucket}.{host}";
            path = string.IsNullOrEmpty(objectKey)
                ? "/"
                : "/" + EncodeObjectPath(objectKey);
        }
        else if (alreadyHasBucketHost)
        {
            targetHost = host;
            path = string.IsNullOrEmpty(objectKey)
                ? (string.IsNullOrEmpty(basePath) ? "/" : basePath + "/")
                : (string.IsNullOrEmpty(basePath) ? "/" : basePath + "/") + EncodeObjectPath(objectKey);
        }
        else
        {
            targetHost = host;
            string prefixPath = string.IsNullOrEmpty(basePath) ? $"/{EncodeUriSegment(bucket)}" : $"{basePath}/{EncodeUriSegment(bucket)}";
            path = string.IsNullOrEmpty(objectKey)
                ? prefixPath + "/"
                : $"{prefixPath}/{EncodeObjectPath(objectKey)}";
        }

        string portPart = baseUri.IsDefaultPort ? string.Empty : $":{baseUri.Port}";
        string canonicalQuery = BuildCanonicalQueryString(queryParams);
        string fullUrl = string.IsNullOrEmpty(canonicalQuery)
            ? $"{baseUri.Scheme}://{targetHost}{portPart}{path}"
            : $"{baseUri.Scheme}://{targetHost}{portPart}{path}?{canonicalQuery}";

        return (new Uri(fullUrl), path);
    }

    public static HttpRequestMessage CreateSignedRequest(
        HttpMethod method,
        S3Config config,
        string? objectKey,
        byte[]? payload = null,
        string? contentType = null,
        IReadOnlyDictionary<string, string>? queryParams = null,
        DateTime? utcNowOverride = null)
    {
        var (uri, canonicalUri) = BuildRequestTarget(config, objectKey, queryParams);
        DateTime utcNow = (utcNowOverride ?? DateTime.UtcNow).ToUniversalTime();
        string amzDate = utcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
        string dateStamp = utcNow.ToString("yyyyMMdd");
        string region = config.NormalizedRegion;

        string payloadHash = (payload == null || payload.Length == 0)
            ? EmptyPayloadSha256
            : Sha256Hex(payload);

        string hostHeader = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        string canonicalQuery = BuildCanonicalQueryString(queryParams);

        string canonicalHeaders =
            $"host:{hostHeader}\n" +
            $"x-amz-content-sha256:{payloadHash}\n" +
            $"x-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";

        string canonicalRequest =
            $"{method.Method.ToUpperInvariant()}\n" +
            $"{canonicalUri}\n" +
            $"{canonicalQuery}\n" +
            $"{canonicalHeaders}\n" +
            $"{signedHeaders}\n" +
            $"{payloadHash}";

        string credentialScope = $"{dateStamp}/{region}/s3/aws4_request";
        string stringToSign =
            $"AWS4-HMAC-SHA256\n" +
            $"{amzDate}\n" +
            $"{credentialScope}\n" +
            $"{Sha256Hex(Encoding.UTF8.GetBytes(canonicalRequest))}";

        byte[] signingKey = DeriveSigningKey(config.SecretAccessKey, dateStamp, region, "s3");
        string signature = ToLowerHex(HmacSha256(signingKey, Encoding.UTF8.GetBytes(stringToSign)));

        string authHeader =
            $"AWS4-HMAC-SHA256 Credential={config.AccessKeyId.Trim()}/{credentialScope}, " +
            $"SignedHeaders={signedHeaders}, Signature={signature}";

        var req = new HttpRequestMessage(method, uri);
        req.Headers.Host = hostHeader;
        req.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        req.Headers.TryAddWithoutValidation("Authorization", authHeader);

        if (payload != null)
        {
            var content = new ByteArrayContent(payload);
            if (!string.IsNullOrWhiteSpace(contentType))
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            req.Content = content;
        }

        return req;
    }

    public static string BuildCanonicalQueryString(IReadOnlyDictionary<string, string>? queryParams)
    {
        if (queryParams == null || queryParams.Count == 0)
            return string.Empty;

        return string.Join("&", queryParams
            .Select(kv => (K: EncodeUriSegment(kv.Key), V: EncodeUriSegment(kv.Value ?? string.Empty)))
            .OrderBy(p => p.K, StringComparer.Ordinal)
            .ThenBy(p => p.V, StringComparer.Ordinal)
            .Select(p => $"{p.K}={p.V}"));
    }

    public static string EncodeObjectPath(string objectKey)
    {
        var segments = objectKey.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join("/", segments.Select(EncodeUriSegment));
    }

    public static string EncodeUriSegment(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(value.Length * 2);
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            bool unreserved = (b >= 'A' && b <= 'Z') ||
                              (b >= 'a' && b <= 'z') ||
                              (b >= '0' && b <= '9') ||
                              b == '-' || b == '_' || b == '.' || b == '~';
            if (unreserved)
                sb.Append((char)b);
            else
                sb.Append($"%{b:X2}");
        }
        return sb.ToString();
    }

    private static byte[] DeriveSigningKey(string secretKey, string dateStamp, string region, string service)
    {
        byte[] kDate = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(dateStamp));
        byte[] kRegion = HmacSha256(kDate, Encoding.UTF8.GetBytes(region));
        byte[] kService = HmacSha256(kRegion, Encoding.UTF8.GetBytes(service));
        return HmacSha256(kService, Encoding.UTF8.GetBytes("aws4_request"));
    }

    private static byte[] HmacSha256(byte[] key, byte[] data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(data);
    }

    public static string Sha256Hex(byte[] data) => ToLowerHex(SHA256.HashData(data));

    private static string ToLowerHex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (byte b in bytes)
            sb.Append(b.ToString("x2"));
        return sb.ToString();
    }
}

/// <summary>
/// S3-compatible object storage bidirectional sync engine (Cloudflare R2, Aliyun OSS, Tencent COS, Qiniu Kodo, MinIO, AWS S3).
/// Uses the exact same version:2 LWW-Element-Set causal tombstone manifest protocol as WebDavSyncService.
/// </summary>
public sealed class S3SyncService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly StickerLibraryService _libraryService;
    private readonly SettingsService _settingsService;
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    public string? LastKnownRemoteTag { get; private set; }
    public bool IsSyncing => _syncGate.CurrentCount == 0;

    public event Action? LibraryUpdated;

    public S3SyncService(StickerLibraryService libraryService, SettingsService settingsService)
    {
        _libraryService = libraryService;
        _settingsService = settingsService;
    }

    public static string BuildConfigQrPayload(S3Config cfg)
    {
        var payload = new
        {
            v = 1,
            type = "s3",
            ep = cfg.Endpoint.Trim(),
            bucket = cfg.Bucket.Trim(),
            region = cfg.NormalizedRegion,
            prefix = cfg.NormalizedPrefix,
            ak = cfg.AccessKeyId.Trim(),
            sk = cfg.SecretAccessKey,
            pathStyle = cfg.ForcePathStyle
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    public async Task<WebDavTestResult> TestConnectionAsync(S3Config config, CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new WebDavTestResult(false, "请填写完整的 S3 Endpoint、Bucket、AccessKey 和 SecretKey");

        string ep = config.Endpoint.Trim();
        if (!Uri.TryCreate(ep.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? ep : "https://" + ep, UriKind.Absolute, out _))
            return new WebDavTestResult(false, "S3 Endpoint 格式无效，请填写类似 https://xxx.r2.cloudflarestorage.com 的地址");

        using var client = CreateClient();
        try
        {
            // 1. Try standard S3 ListObjectsV2 (max-keys=1) to verify bucket + credentials
            var query = new Dictionary<string, string> { ["list-type"] = "2", ["max-keys"] = "1" };
            using var req = S3SigV4Signer.CreateSignedRequest(HttpMethod.Get, config, null, queryParams: query);
            using var resp = await client.SendAsync(req, ct);

            if (resp.IsSuccessStatusCode)
                return new WebDavTestResult(true, $"连接成功！S3 存储桶「{config.Bucket.Trim()}」已就绪");

            // 2. If bucket listing is restricted by IAM policy, probe manifest.json via HEAD
            if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.MethodNotAllowed)
            {
                string manifestKey = config.BuildObjectKey("manifest.json");
                using var headReq = S3SigV4Signer.CreateSignedRequest(HttpMethod.Head, config, manifestKey);
                using var headResp = await client.SendAsync(headReq, ct);
                if (headResp.IsSuccessStatusCode || headResp.StatusCode == HttpStatusCode.NotFound)
                    return new WebDavTestResult(true, $"连接成功！S3 对象访问已就绪（Bucket: {config.Bucket.Trim()}）");
            }

            string errBody = string.Empty;
            try { errBody = await resp.Content.ReadAsStringAsync(ct); } catch { }
            return new WebDavTestResult(false, FormatS3Error((int)resp.StatusCode, resp.ReasonPhrase, errBody));
        }
        catch (Exception ex)
        {
            return new WebDavTestResult(false, $"连接 S3 失败：{ex.Message}");
        }
    }

    public async Task<WebDavSyncService.RemoteManifestProbe> ProbeRemoteManifestAsync(S3Config config, CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new WebDavSyncService.RemoteManifestProbe(false, null, false, false);

        using var client = CreateClient();
        try
        {
            string manifestKey = config.BuildObjectKey("manifest.json");
            using var req = S3SigV4Signer.CreateSignedRequest(HttpMethod.Head, config, manifestKey);
            using var resp = await client.SendAsync(req, ct);

            if ((int)resp.StatusCode == 429 || (int)resp.StatusCode == 503)
                return new WebDavSyncService.RemoteManifestProbe(false, null, RateLimited: true, Reachable: true);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new WebDavSyncService.RemoteManifestProbe(false, null, false, Reachable: true);
            if (!resp.IsSuccessStatusCode)
                return new WebDavSyncService.RemoteManifestProbe(false, null, false, Reachable: false);

            string? tag = ExtractChangeTag(resp);
            return new WebDavSyncService.RemoteManifestProbe(true, tag, false, Reachable: true);
        }
        catch
        {
            return new WebDavSyncService.RemoteManifestProbe(false, null, false, Reachable: false);
        }
    }

    public async Task<WebDavSyncResult> SyncBidirectionalAsync(
        S3Config config,
        Action<string, int, int>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!config.IsConfigured)
            return new WebDavSyncResult(false, 0, 0, 0, "请先填写完整的 S3 存储配置");

        if (!await _syncGate.WaitAsync(TimeSpan.FromSeconds(15), ct))
            return new WebDavSyncResult(false, 0, 0, 0, "已有同步任务正在进行中，请稍候");

        using var client = CreateClient();
        try
        {
            string manifestKey = config.BuildObjectKey("manifest.json");

            // 1. Download remote manifest.json
            onProgress?.Invoke("正在读取 S3 云端表情清单...", 0, 0);
            var remoteManifest = await DownloadManifestAsync(client, config, manifestKey, ct);

            var remoteById = new Dictionary<string, CloudStickerEntry>(StringComparer.OrdinalIgnoreCase);
            if (remoteManifest?.Stickers != null)
            {
                foreach (var s in remoteManifest.Stickers)
                {
                    if (!string.IsNullOrWhiteSpace(s.Id))
                        remoteById[s.Id.Trim().ToLowerInvariant()] = s;
                }
            }

            // Merge LWW-Element-Set tombstones & explicit re-adds (identical to WebDavSyncService v2)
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

            foreach (string id in mergedDeleted.Keys.Union(mergedReadded.Keys, StringComparer.OrdinalIgnoreCase).ToList())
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

            foreach (var (id, delTs) in mergedDeleted)
            {
                if (localById.ContainsKey(id))
                {
                    if (_libraryService.DeleteByIdFromRemoteSync(id, delTs))
                        deletedLocally++;
                    localById.Remove(id);
                }
            }

            foreach (var (id, _) in mergedDeleted)
            {
                if (remoteById.TryGetValue(id, out var remoteItem))
                {
                    string fileName = !string.IsNullOrWhiteSpace(remoteItem.FileName)
                        ? remoteItem.FileName
                        : $"{remoteItem.Id}{FormatToExt(remoteItem.Format)}";
                    await DeleteObjectAsync(client, config, config.BuildObjectKey($"stickers/{fileName}"), ct);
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

            // 2. S3 -> Desktop
            foreach (var r in toDownload)
            {
                ct.ThrowIfCancellationRequested();
                doneOps++;
                onProgress?.Invoke($"正在从 S3 下载「{r.DisplayName}」({doneOps}/{totalOps})", doneOps, totalOps);

                string fileName = !string.IsNullOrWhiteSpace(r.FileName) ? r.FileName : $"{r.Id}{FormatToExt(r.Format)}";
                byte[]? bytes = await GetObjectBytesAsync(client, config, config.BuildObjectKey($"stickers/{fileName}"), ct);
                if (bytes == null || bytes.Length < 64)
                    continue;

                var importRes = await _libraryService.ImportBytesAsync(
                    bytes,
                    StickerSource.CloudSync,
                    displayName: r.DisplayName,
                    originalPath: "s3_sync",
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

            // 4. Desktop -> S3
            foreach (var l in toUpload)
            {
                ct.ThrowIfCancellationRequested();
                doneOps++;
                onProgress?.Invoke($"正在上传到 S3「{l.DisplayName}」({doneOps}/{totalOps})", doneOps, totalOps);

                byte[] bytes = await File.ReadAllBytesAsync(l.FilePath, ct);
                string ext = FormatToExt(l.Format);
                string fileName = $"{l.Id}{ext}";
                string mime = FormatToMime(l.Format);

                var putRes = await PutObjectAsync(client, config, config.BuildObjectKey($"stickers/{fileName}"), bytes, mime, ct);
                if (putRes.Ok)
                {
                    uploaded++;
                }
                else if (putRes.QuotaOrRateLimited || putRes.StatusCode is 401 or 403)
                {
                    return new WebDavSyncResult(
                        false,
                        downloaded,
                        uploaded,
                        skipped,
                        putRes.FriendlyError ?? $"上传到 S3 失败（HTTP {putRes.StatusCode}）",
                        deletedLocally + deletedRemotely,
                        QuotaOrRateLimited: putRes.QuotaOrRateLimited);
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

            // 6. Mid-sync race guard + write compact manifest.json ONLY when changed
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
                        await DeleteObjectAsync(client, config, config.BuildObjectKey($"stickers/{fn}"), ct);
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
                onProgress?.Invoke("正在更新 S3 云端表情清单...", totalOps, totalOps);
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
                var manifestPut = await PutObjectAsync(client, config, manifestKey, manifestBytes, "application/json; charset=utf-8", ct);
                if (!manifestPut.Ok)
                {
                    return new WebDavSyncResult(
                        false,
                        downloaded,
                        uploaded,
                        skipped,
                        manifestPut.FriendlyError ?? $"写入 S3 manifest.json 失败（HTTP {manifestPut.StatusCode}）",
                        deletedLocally + deletedRemotely,
                        QuotaOrRateLimited: manifestPut.QuotaOrRateLimited);
                }
            }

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
                $"S3 云同步完成：下载 {downloaded} 个 · 上传 {uploaded} 个{delPart} · 云端共 {orderedOutStickers.Count} 个表情",
                deletedLocally + deletedRemotely);
        }
        catch (OperationCanceledException)
        {
            return new WebDavSyncResult(false, 0, 0, 0, "已取消 S3 云同步");
        }
        catch (Exception ex)
        {
            return new WebDavSyncResult(false, 0, 0, 0, $"S3 云同步失败：{ex.Message}");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WQStickerBridge/1.8");
        return client;
    }

    private static async Task<CloudManifest?> DownloadManifestAsync(HttpClient client, S3Config config, string key, CancellationToken ct)
    {
        try
        {
            using var req = S3SigV4Signer.CreateSignedRequest(HttpMethod.Get, config, key);
            using var resp = await client.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!resp.IsSuccessStatusCode)
            {
                string errBody = string.Empty;
                try { errBody = await resp.Content.ReadAsStringAsync(ct); } catch { }
                throw new InvalidOperationException(FormatS3Error((int)resp.StatusCode, resp.ReasonPhrase, errBody));
            }
            string json = await resp.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize<CloudManifest>(json, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> GetObjectBytesAsync(HttpClient client, S3Config config, string key, CancellationToken ct)
    {
        try
        {
            using var req = S3SigV4Signer.CreateSignedRequest(HttpMethod.Get, config, key);
            using var resp = await client.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    private sealed record PutOutcome(bool Ok, int StatusCode, bool QuotaOrRateLimited, string? FriendlyError);

    private static async Task<PutOutcome> PutObjectAsync(
        HttpClient client,
        S3Config config,
        string key,
        byte[] bytes,
        string contentType,
        CancellationToken ct)
    {
        using var req = S3SigV4Signer.CreateSignedRequest(HttpMethod.Put, config, key, bytes, contentType);
        using var resp = await client.SendAsync(req, ct);
        int code = (int)resp.StatusCode;
        if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Created || resp.StatusCode == HttpStatusCode.NoContent)
            return new PutOutcome(true, code, false, null);

        string errBody = string.Empty;
        try { errBody = await resp.Content.ReadAsStringAsync(ct); } catch { }
        bool rateOrQuota = code is 429 or 503 or 507;
        return new PutOutcome(false, code, rateOrQuota, FormatS3Error(code, resp.ReasonPhrase, errBody));
    }

    private static async Task DeleteObjectAsync(HttpClient client, S3Config config, string key, CancellationToken ct)
    {
        try
        {
            using var req = S3SigV4Signer.CreateSignedRequest(HttpMethod.Delete, config, key);
            using var resp = await client.SendAsync(req, ct);
        }
        catch { }
    }

    private static string FormatS3Error(int code, string? reason, string body)
    {
        if (body.Contains("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase))
            return "S3 签名校验失败（SignatureDoesNotMatch）：请检查 SecretAccessKey、Region 和「使用 Path-Style」开关";
        if (body.Contains("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase))
            return "S3 AccessKeyId 无效，请核对控制台生成的 Access Key";
        if (body.Contains("NoSuchBucket", StringComparison.OrdinalIgnoreCase))
            return "指定的 Bucket 存储桶不存在，请检查存储桶名称与区域 Endpoint";
        if (body.Contains("SecondLevelDomainForbidden", StringComparison.OrdinalIgnoreCase))
            return "该云厂商要求使用虚拟主机域名（Virtual-Hosted Style），请取消勾选「Path-Style 路径模式」后重试";
        if (body.Contains("RequestTimeTooSkewed", StringComparison.OrdinalIgnoreCase))
            return "本地系统时间与 S3 服务器偏差过大（RequestTimeTooSkewed），请同步系统时间";
        if (code == 403)
            return "S3 拒绝访问（HTTP 403）：请检查密钥读写权限、Bucket 名称及 Path-Style 设置";
        if (code == 429 || code == 503)
            return $"S3 触发频率限制（HTTP {code}），请稍后再试";
        return $"S3 请求失败（HTTP {code} {reason}）";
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
