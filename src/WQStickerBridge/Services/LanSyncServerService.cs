using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed record LanAddressCandidate(string Ip, string AdapterLabel);

public sealed class SyncStickerDto
{
    public string Id { get; set; } = string.Empty;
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

/// <summary>
/// Lightweight LAN Wi-Fi HTTP/1.1 sync server built on pure TcpListener (zero admin privileges required on Windows).
/// Enables bidirectional sticker, metadata, and common Emoji sync between Desktop WQStickerBridge and the Android app.
/// </summary>
public sealed class LanSyncServerService : IDisposable
{
    private const int MaxUploadBytes = 25 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly StickerLibraryService _libraryService;
    private readonly SettingsService _settingsService;
    private readonly object _logLock = new();
    private readonly List<string> _activityLog = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    public bool IsRunning => _listener != null && _cts != null && !_cts.IsCancellationRequested;
    public int ActivePort { get; private set; }
    public string Token => EnsureToken();

    public event Action<StickerItem>? StickerReceivedFromMobile;
    public event Action? LibraryChangedFromMobile;
    public event Action<string>? ActivityLogged;
    public event Action<bool>? RunningStateChanged;

    public LanSyncServerService(StickerLibraryService libraryService, SettingsService settingsService)
    {
        _libraryService = libraryService;
        _settingsService = settingsService;
        EnsureToken();
    }

    public string EnsureToken()
    {
        if (string.IsNullOrWhiteSpace(_settingsService.Current.LanSyncToken) ||
            _settingsService.Current.LanSyncToken.Length < 6)
        {
            _settingsService.Current.LanSyncToken = GeneratePin();
            _settingsService.Save();
        }
        return _settingsService.Current.LanSyncToken;
    }

    public string RegenerateToken()
    {
        _settingsService.Current.LanSyncToken = GeneratePin();
        _settingsService.Save();
        Log($"已刷新同步码：{_settingsService.Current.LanSyncToken}");
        return _settingsService.Current.LanSyncToken;
    }

    public IReadOnlyList<string> GetActivityLogSnapshot()
    {
        lock (_logLock)
        {
            return _activityLog.ToList();
        }
    }

    public string BuildPairingQrPayload(string hostIp)
    {
        var payload = new
        {
            v = 1,
            host = hostIp,
            port = ActivePort > 0 ? ActivePort : _settingsService.Current.LanSyncPort,
            token = Token,
            name = Environment.MachineName
        };
        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    public bool Start(out string? error)
    {
        error = null;
        if (IsRunning)
            return true;

        int preferredPort = Math.Clamp(_settingsService.Current.LanSyncPort, 1024, 65000);
        Exception? lastEx = null;

        for (int offset = 0; offset < 10; offset++)
        {
            int port = preferredPort + offset;
            try
            {
                var listener = new TcpListener(IPAddress.Any, port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();

                _listener = listener;
                ActivePort = port;
                _cts = new CancellationTokenSource();
                _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));

                if (port != _settingsService.Current.LanSyncPort)
                {
                    _settingsService.Current.LanSyncPort = port;
                    _settingsService.Save();
                }

                Log($"局域网同步服务已启动（端口 {port}）");
                RunningStateChanged?.Invoke(true);
                return true;
            }
            catch (Exception ex)
            {
                lastEx = ex;
            }
        }

        error = lastEx?.Message ?? "端口被占用";
        Log($"启动失败：{error}");
        return false;
    }

    public void Stop()
    {
        if (!IsRunning && _listener == null)
            return;

        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        ActivePort = 0;

        Log("局域网同步服务已停止");
        RunningStateChanged?.Invoke(false);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                await Task.Delay(100, ct).ConfigureAwait(false);
                continue;
            }

            if (client != null)
            {
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 20_000;
                client.SendTimeout = 20_000;

                using var stream = client.GetStream();
                var req = await ReadHttpRequestAsync(stream, ct);
                if (req == null)
                    return;

                string remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "mobile";

                if (req.Method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponseAsync(stream, 204, "No Content", "text/plain", Array.Empty<byte>(), ct);
                    return;
                }

                // Parse path & query
                string path = req.RawTarget;
                var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int qIdx = path.IndexOf('?');
                if (qIdx >= 0)
                {
                    string qStr = path[(qIdx + 1)..];
                    path = path[..qIdx];
                    foreach (var pair in qStr.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = pair.IndexOf('=');
                        if (eq > 0)
                        {
                            string k = Uri.UnescapeDataString(pair[..eq]);
                            string v = Uri.UnescapeDataString(pair[(eq + 1)..]);
                            query[k] = v;
                        }
                    }
                }

                string providedToken = req.Headers.TryGetValue("x-wq-token", out var hTok)
                    ? hTok.Trim()
                    : (query.TryGetValue("token", out var qTok) ? qTok.Trim() : string.Empty);
                bool tokenOk = string.Equals(providedToken, Token, StringComparison.Ordinal);

                // 1. Ping (connectivity check)
                if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/ping", StringComparison.OrdinalIgnoreCase))
                {
                    var items = _libraryService.GetSnapshotOrdered();
                    var pingObj = new
                    {
                        app = "WQStickerBridge",
                        version = "1.5.0",
                        device = Environment.MachineName,
                        stickerCount = items.Count,
                        requiresToken = true,
                        tokenValid = tokenOk
                    };
                    await WriteJsonAsync(stream, 200, pingObj, ct);
                    return;
                }

                // All other endpoints require valid pairing token
                if (!tokenOk)
                {
                    await WriteJsonAsync(stream, 401, new { ok = false, error = "invalid_token" }, ct);
                    return;
                }

                // 2. Manifest
                if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/manifest", StringComparison.OrdinalIgnoreCase))
                {
                    var items = _libraryService.GetSnapshotOrdered();
                    var dtos = items.Select(ToDto).ToList();
                    var resp = new
                    {
                        device = Environment.MachineName,
                        version = "1.7.2",
                        serverTimeUtc = DateTime.UtcNow,
                        stickerCount = dtos.Count,
                        recentEmojis = _settingsService.Current.RecentEmojis ?? new List<string>(),
                        deletedIds = _libraryService.GetDeletedIdsSnapshot(),
                        readdedIds = _libraryService.GetReaddedIdsSnapshot(),
                        stickers = dtos
                    };
                    Log($"手机 ({remoteIp}) 拉取表情清单（共 {dtos.Count} 个）");
                    await WriteJsonAsync(stream, 200, resp, ct);
                    return;
                }

                // 3. Download original sticker
                if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.StartsWith("/api/sticker/", StringComparison.OrdinalIgnoreCase))
                {
                    string id = Uri.UnescapeDataString(path["/api/sticker/".Length..]).Trim('/');
                    var item = _libraryService.GetById(id);
                    if (item == null || !File.Exists(item.FilePath))
                    {
                        await WriteJsonAsync(stream, 404, new { ok = false, error = "not_found" }, ct);
                        return;
                    }

                    byte[] bytes = await File.ReadAllBytesAsync(item.FilePath, ct);
                    string mime = item.Format.ToUpperInvariant() switch
                    {
                        "GIF" => "image/gif",
                        "JPG" or "JPEG" => "image/jpeg",
                        _ => "image/png"
                    };
                    await WriteResponseAsync(stream, 200, "OK", mime, bytes, ct);
                    return;
                }

                // 4. Download PNG thumbnail
                if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                    path.StartsWith("/api/thumb/", StringComparison.OrdinalIgnoreCase))
                {
                    string id = Uri.UnescapeDataString(path["/api/thumb/".Length..]).Trim('/');
                    var item = _libraryService.GetById(id);
                    if (item == null)
                    {
                        await WriteJsonAsync(stream, 404, new { ok = false, error = "not_found" }, ct);
                        return;
                    }

                    string filePath = File.Exists(item.ThumbnailPath) ? item.ThumbnailPath : item.FilePath;
                    if (!File.Exists(filePath))
                    {
                        await WriteJsonAsync(stream, 404, new { ok = false, error = "not_found" }, ct);
                        return;
                    }

                    byte[] bytes = await File.ReadAllBytesAsync(filePath, ct);
                    string mime = filePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                        ? "image/gif"
                        : (filePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png");
                    await WriteResponseAsync(stream, 200, "OK", mime, bytes, ct);
                    return;
                }

                // 5. Upload sticker from Android -> Desktop
                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/sticker", StringComparison.OrdinalIgnoreCase))
                {
                    if (req.Body.Length < 64)
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, error = "empty_body" }, ct);
                        return;
                    }

                    string? name = req.Headers.TryGetValue("x-wq-name", out var rawName) && !string.IsNullOrWhiteSpace(rawName)
                        ? SafeUriUnescape(rawName)
                        : null;
                    string tags = req.Headers.TryGetValue("x-wq-tags", out var rawTags)
                        ? SafeUriUnescape(rawTags)
                        : string.Empty;
                    bool isFav = req.Headers.TryGetValue("x-wq-favorite", out var rawFav) &&
                                 (rawFav == "1" || rawFav.Equals("true", StringComparison.OrdinalIgnoreCase));

                    var res = await _libraryService.ImportBytesAsync(
                        req.Body,
                        StickerSource.MobileSync,
                        displayName: name,
                        originalPath: "android_sync");

                    if (!res.Success || res.Item == null)
                    {
                        await WriteJsonAsync(stream, 422, new { ok = false, error = "unsupported_image" }, ct);
                        return;
                    }

                    if (!string.IsNullOrWhiteSpace(tags))
                        _libraryService.UpdateMetadata(res.Item, res.Item.DisplayName, tags);
                    if (isFav)
                        _libraryService.SetFavorite(res.Item, true);

                    Log($"收到手机 ({remoteIp}) 回传表情「{res.Item.DisplayName}」({res.Item.Format}{(res.IsNew ? " · 新增" : " · 已存在")})");
                    StickerReceivedFromMobile?.Invoke(res.Item);

                    await WriteJsonAsync(stream, 200, new
                    {
                        ok = true,
                        isNew = res.IsNew,
                        item = ToDto(res.Item)
                    }, ct);
                    return;
                }

                // 6. Update metadata from Android -> Desktop
                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.StartsWith("/api/meta/", StringComparison.OrdinalIgnoreCase))
                {
                    string id = Uri.UnescapeDataString(path["/api/meta/".Length..]).Trim('/');
                    var item = _libraryService.GetById(id);
                    if (item == null)
                    {
                        await WriteJsonAsync(stream, 404, new { ok = false, error = "not_found" }, ct);
                        return;
                    }

                    var meta = JsonSerializer.Deserialize<MetaUpdatePayload>(req.Body, JsonOpts);
                    if (meta != null)
                    {
                        if (!string.IsNullOrWhiteSpace(meta.DisplayName) || meta.Tags != null)
                        {
                            _libraryService.UpdateMetadata(
                                item,
                                string.IsNullOrWhiteSpace(meta.DisplayName) ? item.DisplayName : meta.DisplayName,
                                meta.Tags ?? item.Tags);
                        }
                        if (meta.IsFavorite.HasValue)
                        {
                            _libraryService.SetFavorite(item, meta.IsFavorite.Value);
                        }
                        if (meta.MoveToFront == true)
                        {
                            _libraryService.MoveToFront(item.Id);
                        }
                        LibraryChangedFromMobile?.Invoke();
                    }

                    await WriteJsonAsync(stream, 200, new { ok = true, item = ToDto(item) }, ct);
                    return;
                }

                // 7. Merge deleted/readded LWW-Element-Set tombstones from Android -> Desktop
                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/deleted", StringComparison.OrdinalIgnoreCase))
                {
                    var payload = JsonSerializer.Deserialize<DeletedSyncPayload>(req.Body, JsonOpts);
                    int removed = 0;
                    var localReadded = _libraryService.GetReaddedIdsSnapshot();
                    if (payload?.ReaddedIds != null && payload.ReaddedIds.Count > 0)
                    {
                        _libraryService.MergeReaddedIds(payload.ReaddedIds);
                        localReadded = _libraryService.GetReaddedIdsSnapshot();
                    }
                    if (payload?.DeletedIds != null && payload.DeletedIds.Count > 0)
                    {
                        foreach (var (id, delTs) in payload.DeletedIds)
                        {
                            string key = id.Trim().ToLowerInvariant();
                            long readdTs = localReadded.TryGetValue(key, out long r) ? r : 0L;
                            if (delTs >= readdTs)
                            {
                                if (_libraryService.DeleteByIdFromRemoteSync(key, delTs))
                                    removed++;
                            }
                        }
                        if (removed > 0)
                            LibraryChangedFromMobile?.Invoke();
                    }

                    await WriteJsonAsync(stream, 200, new
                    {
                        ok = true,
                        removed,
                        deletedIds = _libraryService.GetDeletedIdsSnapshot(),
                        readdedIds = _libraryService.GetReaddedIdsSnapshot()
                    }, ct);
                    return;
                }

                // 8. Merge recent Emojis
                if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                    path.Equals("/api/emojis/recent", StringComparison.OrdinalIgnoreCase))
                {
                    var payload = JsonSerializer.Deserialize<RecentEmojiPayload>(req.Body, JsonOpts);
                    var merged = new List<string>();
                    if (payload?.RecentEmojis != null)
                    {
                        foreach (var e in payload.RecentEmojis)
                        {
                            if (!string.IsNullOrWhiteSpace(e) && !merged.Contains(e, StringComparer.Ordinal))
                                merged.Add(e);
                        }
                    }
                    if (_settingsService.Current.RecentEmojis != null)
                    {
                        foreach (var e in _settingsService.Current.RecentEmojis)
                        {
                            if (!string.IsNullOrWhiteSpace(e) && !merged.Contains(e, StringComparer.Ordinal))
                                merged.Add(e);
                        }
                    }
                    if (merged.Count > 24)
                        merged = merged.Take(24).ToList();

                    _settingsService.Current.RecentEmojis = merged;
                    _settingsService.Save();
                    LibraryChangedFromMobile?.Invoke();

                    await WriteJsonAsync(stream, 200, new { ok = true, recentEmojis = merged }, ct);
                    return;
                }

                await WriteJsonAsync(stream, 404, new { ok = false, error = "unknown_endpoint" }, ct);
            }
            catch
            {
                // Ignore disconnected / malformed client sockets cleanly
            }
        }
    }

    private static SyncStickerDto ToDto(StickerItem item) => new()
    {
        Id = item.Id,
        DisplayName = item.DisplayName,
        Format = item.Format,
        IsAnimated = item.IsAnimated,
        Width = item.Width,
        Height = item.Height,
        FileSize = item.FileSize,
        IsFavorite = item.IsFavorite,
        SortOrder = item.SortOrder,
        Tags = item.Tags,
        UseCount = item.UseCount,
        AddedAtUtc = item.AddedAt.ToUniversalTime()
    };

    private static string SafeUriUnescape(string input)
    {
        try { return Uri.UnescapeDataString(input).Trim(); }
        catch { return input.Trim(); }
    }

    private static string GeneratePin()
    {
        int num = RandomNumberGenerator.GetInt32(100000, 1000000);
        return num.ToString();
    }

    private void Log(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_logLock)
        {
            _activityLog.Insert(0, line);
            if (_activityLog.Count > 40)
                _activityLog.RemoveRange(40, _activityLog.Count - 40);
        }
        ActivityLogged?.Invoke(line);
    }

    /// <summary>
    /// Discovers LAN IPv4 addresses sorted with real Wi-Fi / Ethernet private addresses first,
    /// pushing virtual/VPN/TUN adapters (Clash, VMware, WSL, Hyper-V) to the bottom.
    /// </summary>
    public static List<LanAddressCandidate> GetCandidateLanIps()
    {
        var ranked = new List<(int Priority, LanAddressCandidate Item)>();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;

                string desc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                bool isVirtual = desc.Contains("virtual") || desc.Contains("vmware") ||
                                 desc.Contains("vbox") || desc.Contains("hyper-v") ||
                                 desc.Contains("vethernet") || desc.Contains("wsl") ||
                                 desc.Contains("clash") || desc.Contains("mihomo") ||
                                 desc.Contains("wintun") || desc.Contains("tap-") ||
                                 desc.Contains("tun") || desc.Contains("vpn") ||
                                 desc.Contains("radmin") || desc.Contains("zerotier") ||
                                 desc.Contains("tailscale") || desc.Contains("bluetooth");

                var props = ni.GetIPProperties();
                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    byte[] b = uni.Address.GetAddressBytes();
                    if (b[0] == 127 || (b[0] == 169 && b[1] == 254))
                        continue; // Skip loopback & APIPA

                    string ip = uni.Address.ToString();
                    bool isPrivate = b[0] == 192 && b[1] == 168 ||
                                     b[0] == 10 ||
                                     (b[0] == 172 && b[1] >= 16 && b[1] <= 31);

                    int priority = 0;
                    if (!isVirtual) priority += 100;
                    if (hasGateway) priority += 50;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) priority += 30;
                    else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) priority += 20;
                    if (isPrivate) priority += 15;
                    if (b[0] == 192 && b[1] == 168) priority += 10;

                    string tag = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        ? "Wi-Fi"
                        : (isVirtual ? "虚拟网卡" : "以太网");
                    ranked.Add((priority, new LanAddressCandidate(ip, $"{ip} ({tag} · {ni.Name})")));
                }
            }
        }
        catch { }

        return ranked
            .OrderByDescending(x => x.Priority)
            .GroupBy(x => x.Item.Ip)
            .Select(g => g.First().Item)
            .ToList();
    }

    private sealed class SimpleHttpRequest
    {
        public string Method { get; init; } = "GET";
        public string RawTarget { get; init; } = "/";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; init; } = Array.Empty<byte>();
    }

    private sealed class MetaUpdatePayload
    {
        public string? DisplayName { get; set; }
        public bool? IsFavorite { get; set; }
        public string? Tags { get; set; }
        public bool? MoveToFront { get; set; }
    }

    private sealed class RecentEmojiPayload
    {
        public List<string>? RecentEmojis { get; set; }
    }

    private sealed class DeletedSyncPayload
    {
        public Dictionary<string, long>? DeletedIds { get; set; }
        public Dictionary<string, long>? ReaddedIds { get; set; }
    }

    private static async Task<SimpleHttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var headerBuf = new MemoryStream();
        byte[] chunk = new byte[4096];
        int headerEndIdx = -1;
        byte[]? leftover = null;

        while (headerBuf.Length < 64 * 1024)
        {
            int n = await stream.ReadAsync(chunk, ct);
            if (n <= 0) return null;

            int prevLen = (int)headerBuf.Length;
            headerBuf.Write(chunk, 0, n);

            var arr = headerBuf.GetBuffer();
            int total = (int)headerBuf.Length;
            int searchStart = Math.Max(0, prevLen - 3);
            for (int i = searchStart; i <= total - 4; i++)
            {
                if (arr[i] == '\r' && arr[i + 1] == '\n' && arr[i + 2] == '\r' && arr[i + 3] == '\n')
                {
                    headerEndIdx = i;
                    int bodyStart = i + 4;
                    int rem = total - bodyStart;
                    leftover = rem > 0 ? arr.AsSpan(bodyStart, rem).ToArray() : Array.Empty<byte>();
                    break;
                }
            }
            if (headerEndIdx >= 0) break;
        }

        if (headerEndIdx < 0)
            return null;

        string headerText = Encoding.ASCII.GetString(headerBuf.GetBuffer(), 0, headerEndIdx);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
            return null;

        var reqLineParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (reqLineParts.Length < 2)
            return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                string k = lines[i][..colon].Trim();
                string v = lines[i][(colon + 1)..].Trim();
                headers[k] = v;
            }
        }

        int contentLength = 0;
        if (headers.TryGetValue("content-length", out var clStr) && int.TryParse(clStr, out int cl))
        {
            if (cl < 0 || cl > MaxUploadBytes)
                return null;
            contentLength = cl;
        }

        byte[] body;
        if (contentLength == 0)
        {
            body = Array.Empty<byte>();
        }
        else
        {
            body = new byte[contentLength];
            int copied = 0;
            if (leftover != null && leftover.Length > 0)
            {
                copied = Math.Min(leftover.Length, contentLength);
                Buffer.BlockCopy(leftover, 0, body, 0, copied);
            }
            while (copied < contentLength)
            {
                int n = await stream.ReadAsync(body.AsMemory(copied, contentLength - copied), ct);
                if (n <= 0) return null;
                copied += n;
            }
        }

        return new SimpleHttpRequest
        {
            Method = reqLineParts[0],
            RawTarget = reqLineParts[1],
            Headers = headers,
            Body = body
        };
    }

    private static Task WriteJsonAsync(NetworkStream stream, int statusCode, object payload, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        string reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            422 => "Unprocessable Entity",
            _ => "Error"
        };
        return WriteResponseAsync(stream, statusCode, reason, "application/json; charset=utf-8", bytes, ct);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        byte[] body,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("Access-Control-Allow-Origin: *\r\n");
        sb.Append("Access-Control-Allow-Headers: X-WQ-Token, X-WQ-Name, X-WQ-Favorite, X-WQ-Tags, Content-Type\r\n");
        sb.Append("Connection: close\r\n\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, ct);
        }
        await stream.FlushAsync(ct);
    }

    public void Dispose()
    {
        Stop();
    }
}
