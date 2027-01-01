using System;
using System.Threading;
using System.Threading.Tasks;

namespace WQStickerBridge.Services;

/// <summary>
/// Coordinates automatic near-real-time cloud sync on Desktop (supports BOTH S3-compatible object storage and WebDAV):
/// 1) Debounced 3-second auto-push whenever the user captures, imports, favorites, renames, reorders, or deletes stickers.
/// 2) Lightweight 60-second HEAD manifest.json polling (0 body bytes, automatic 429/quota backoff)
///    so stickers added/deleted on Android sync automatically on Desktop without manual clicking.
/// </summary>
public sealed class WebDavAutoSyncCoordinator : IDisposable
{
    private readonly WebDavSyncService _webDavService;
    private readonly S3SyncService? _s3Service;
    private readonly SettingsService _settingsService;
    private readonly TimeSpan _debounceDelay;
    private readonly TimeSpan _pollInterval;

    private readonly object _debounceLock = new();
    private CancellationTokenSource? _debounceCts;
    private CancellationTokenSource? _loopCts;
    private DateTime _quotaPauseUntilUtc = DateTime.MinValue;
    private bool _disposed;

    public event Action<WebDavSyncResult>? AutoSyncCompleted;

    public WebDavAutoSyncCoordinator(
        WebDavSyncService webDavService,
        SettingsService settingsService,
        TimeSpan? debounceDelay = null,
        TimeSpan? pollInterval = null,
        S3SyncService? s3Service = null)
    {
        _webDavService = webDavService;
        _s3Service = s3Service;
        _settingsService = settingsService;
        _debounceDelay = debounceDelay ?? TimeSpan.FromSeconds(3);
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(60);
    }

    public void Start()
    {
        if (_disposed || _loopCts != null)
            return;

        _loopCts = new CancellationTokenSource();
        var ct = _loopCts.Token;

        _ = Task.Run(async () =>
        {
            // Initial startup sync (if configured and enabled)
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                if (_settingsService.Current.WebDavAutoSyncOnStartup && TryResolveActiveCloud(out var useS3, out var s3Cfg, out var davCfg))
                {
                    var res = useS3
                        ? await _s3Service!.SyncBidirectionalAsync(s3Cfg!, null, ct)
                        : await _webDavService.SyncBidirectionalAsync(davCfg!, null, ct);
                    HandleAutoSyncOutcome(res);
                }
            }
            catch { }

            int backoffMultiplier = 1;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_pollInterval.TotalMilliseconds * backoffMultiplier), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (DateTime.UtcNow < _quotaPauseUntilUtc || !TryResolveActiveCloud(out var useS3, out var s3Cfg, out var davCfg))
                {
                    backoffMultiplier = 1;
                    continue;
                }

                try
                {
                    var probe = useS3
                        ? await _s3Service!.ProbeRemoteManifestAsync(s3Cfg!, ct)
                        : await _webDavService.ProbeRemoteManifestAsync(davCfg!, ct);

                    if (probe.RateLimited)
                    {
                        backoffMultiplier = Math.Min(backoffMultiplier * 2, 4);
                        continue;
                    }

                    backoffMultiplier = 1;
                    if (!probe.Reachable)
                        continue;

                    string? lastTag = useS3 ? _s3Service!.LastKnownRemoteTag : _webDavService.LastKnownRemoteTag;
                    if (probe.Exists && !string.IsNullOrEmpty(probe.ChangeTag) &&
                        string.Equals(probe.ChangeTag, lastTag, StringComparison.Ordinal))
                    {
                        continue; // Unchanged -> 0 body bytes transferred!
                    }

                    var res = useS3
                        ? await _s3Service!.SyncBidirectionalAsync(s3Cfg!, null, ct)
                        : await _webDavService.SyncBidirectionalAsync(davCfg!, null, ct);
                    HandleAutoSyncOutcome(res);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
            }
        }, ct);
    }

    public void ResetQuotaBackoff()
    {
        _quotaPauseUntilUtc = DateTime.MinValue;
    }

    /// <summary>
    /// Schedules a debounced background cloud push whenever local stickers/metadata change.
    /// Multiple rapid edits coalesce into a single clean cloud sync.
    /// </summary>
    public void NotifyLocalChange()
    {
        if (_disposed || DateTime.UtcNow < _quotaPauseUntilUtc || !TryResolveActiveCloud(out _, out _, out _))
            return;

        CancellationToken token;
        lock (_debounceLock)
        {
            try { _debounceCts?.Cancel(); } catch { }
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_debounceDelay, token);
                if (token.IsCancellationRequested || !TryResolveActiveCloud(out var useS3, out var s3Cfg, out var davCfg))
                    return;

                var res = useS3
                    ? await _s3Service!.SyncBidirectionalAsync(s3Cfg!, null, token)
                    : await _webDavService.SyncBidirectionalAsync(davCfg!, null, token);
                HandleAutoSyncOutcome(res);
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    private void HandleAutoSyncOutcome(WebDavSyncResult res)
    {
        if (res.QuotaOrRateLimited)
        {
            _quotaPauseUntilUtc = DateTime.UtcNow.AddMinutes(30);
            return;
        }
        if (res.Success && (res.Downloaded > 0 || res.Uploaded > 0 || res.Deleted > 0))
            AutoSyncCompleted?.Invoke(res);
    }

    private bool TryResolveActiveCloud(out bool useS3, out S3Config? s3Config, out WebDavConfig? webDavConfig)
    {
        useS3 = false;
        s3Config = null;
        webDavConfig = null;

        var s = _settingsService.Current;
        if (!s.WebDavRealtimeSyncEnabled)
            return false;

        var s3 = new S3Config(s.S3Endpoint, s.S3Bucket, s.S3Region, s.S3Prefix, s.S3AccessKeyId, s.S3SecretAccessKey, s.S3ForcePathStyle);
        var dav = new WebDavConfig(s.WebDavUrl, s.WebDavFolder, s.WebDavUsername, s.WebDavPassword);
        string mode = (s.PreferredSyncMode ?? string.Empty).Trim().ToLowerInvariant();

        if (mode == "s3" && _s3Service != null && s3.IsConfigured)
        {
            useS3 = true;
            s3Config = s3;
            return true;
        }
        if (mode == "webdav" && dav.IsConfigured)
        {
            useS3 = false;
            webDavConfig = dav;
            return true;
        }
        // If user switched to LAN or unset, still auto-sync configured S3 first, else WebDAV
        if (_s3Service != null && s3.IsConfigured)
        {
            useS3 = true;
            s3Config = s3;
            return true;
        }
        if (dav.IsConfigured)
        {
            useS3 = false;
            webDavConfig = dav;
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _loopCts?.Cancel(); } catch { }
        _loopCts?.Dispose();
        lock (_debounceLock)
        {
            try { _debounceCts?.Cancel(); } catch { }
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }
}
