using System;
using System.Threading;
using System.Threading.Tasks;

namespace WQStickerBridge.Services;

/// <summary>
/// Coordinates automatic near-real-time WebDAV sync on Desktop:
/// 1) Debounced 3-second auto-push whenever the user captures, imports, favorites, renames, or reorders stickers.
/// 2) Lightweight 60-second HEAD manifest.json polling (0 body bytes, automatic 429 rate-limit backoff)
///    so stickers added on Android appear automatically on Desktop without manual clicking.
/// </summary>
public sealed class WebDavAutoSyncCoordinator : IDisposable
{
    private readonly WebDavSyncService _webDavService;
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
        TimeSpan? pollInterval = null)
    {
        _webDavService = webDavService;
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
                if (IsEnabledAndConfigured(out var initCfg) && _settingsService.Current.WebDavAutoSyncOnStartup)
                {
                    var res = await _webDavService.SyncBidirectionalAsync(initCfg, null, ct);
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

                if (!IsEnabledAndConfigured(out var cfg) || DateTime.UtcNow < _quotaPauseUntilUtc)
                {
                    backoffMultiplier = 1;
                    continue;
                }

                try
                {
                    var probe = await _webDavService.ProbeRemoteManifestAsync(cfg, ct);
                    if (probe.RateLimited)
                    {
                        backoffMultiplier = Math.Min(backoffMultiplier * 2, 4);
                        continue;
                    }

                    backoffMultiplier = 1;
                    if (!probe.Reachable)
                        continue;

                    if (probe.Exists && !string.IsNullOrEmpty(probe.ChangeTag) &&
                        string.Equals(probe.ChangeTag, _webDavService.LastKnownRemoteTag, StringComparison.Ordinal))
                    {
                        continue; // Unchanged
                    }

                    var res = await _webDavService.SyncBidirectionalAsync(cfg, null, ct);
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

    /// <summary>
    /// Schedules a debounced background WebDAV push whenever local stickers/metadata change.
    /// Multiple rapid edits coalesce into a single clean cloud sync.
    /// </summary>
    public void NotifyLocalChange()
    {
        if (_disposed || !IsEnabledAndConfigured(out _) || DateTime.UtcNow < _quotaPauseUntilUtc)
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
                if (token.IsCancellationRequested || !IsEnabledAndConfigured(out var cfg))
                    return;

                var res = await _webDavService.SyncBidirectionalAsync(cfg, null, token);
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
            // Stop hammering Jianguoyun when monthly traffic quota / rate limit is hit
            _quotaPauseUntilUtc = DateTime.UtcNow.AddMinutes(30);
            return;
        }
        if (res.Success && (res.Downloaded > 0 || res.Uploaded > 0 || res.Deleted > 0))
            AutoSyncCompleted?.Invoke(res);
    }

    private bool IsEnabledAndConfigured(out WebDavConfig config)
    {
        var s = _settingsService.Current;
        config = new WebDavConfig(s.WebDavUrl, s.WebDavFolder, s.WebDavUsername, s.WebDavPassword);
        return s.WebDavRealtimeSyncEnabled && config.IsConfigured;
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
