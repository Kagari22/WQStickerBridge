using System;
using System.Windows.Threading;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

/// <summary>
/// Tracks the visible QQ / TIM or WeChat main window in real time using Win32 SetWinEventHook
/// so WQStickerBridge smoothly follows whenever the user drags, resizes, minimizes, hides, or restores the docked app.
/// Strictly tracks at most one target app at a time (mutually exclusive).
/// </summary>
internal sealed class QQWindowTrackerService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _watchdogTimer;

    private DockTarget _currentTarget = DockTarget.None;
    private IntPtr _trackedHwnd = IntPtr.Zero;
    private uint _trackedPid;
    private IntPtr _locationHook = IntPtr.Zero;
    private IntPtr _stateHook = IntPtr.Zero;
    private IntPtr _visibilityHook = IntPtr.Zero;
    private IntPtr _foregroundHook = IntPtr.Zero;
    private NativeMethods.WinEventDelegate? _winEventDelegate;

    private NativeMethods.RECT _lastReportedRect;
    private bool _hasLastRect;
    private bool _wasTargetVisible;
    private DateTime _suppressRestoreUntilUtc = DateTime.MinValue;

    public DockTarget CurrentTarget => _currentTarget;
    public IntPtr TrackedHwnd => _trackedHwnd;
    public bool IsEnabled => _currentTarget != DockTarget.None;
    public bool IsAttached => _trackedHwnd != IntPtr.Zero && _wasTargetVisible && NativeMethods.IsWindow(_trackedHwnd);

    public event Action<DockTarget, IntPtr, NativeMethods.RECT>? TargetBoundsChanged;
    public event Action<DockTarget, IntPtr, bool>? TargetVisibilityChanged; // true = restored/opened, false = minimized/hidden/closed
    public event Action<DockTarget, IntPtr>? TargetForegroundActivated;

    public QQWindowTrackerService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventDelegate = OnWinEvent;

        _watchdogTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _watchdogTimer.Tick += OnWatchdogTick;
    }

    /// <summary>
    /// Starts tracking the specified target (QQ or WeChat), automatically stopping any previous target.
    /// </summary>
    public bool Start(DockTarget target)
    {
        Stop();

        if (target == DockTarget.None)
            return false;

        _currentTarget = target;
        _hasLastRect = false;
        _wasTargetVisible = false;
        _suppressRestoreUntilUtc = DateTime.MinValue;
        _watchdogTimer.Start();
        return TryAttachAndEmit(forceEmit: true, emitVisibilityTransition: false);
    }

    public void Stop()
    {
        _currentTarget = DockTarget.None;
        _watchdogTimer.Stop();
        DetachHooks();
        _trackedHwnd = IntPtr.Zero;
        _trackedPid = 0;
        _hasLastRect = false;
        _wasTargetVisible = false;
    }

    private void OnWatchdogTick(object? sender, EventArgs e)
    {
        if (_currentTarget == DockTarget.None) return;

        if (_trackedHwnd != IntPtr.Zero)
        {
            if (!NativeMethods.IsWindow(_trackedHwnd))
            {
                // Window handle destroyed (app closed or recreated its main window)
                DetachHooks();
                _trackedHwnd = IntPtr.Zero;
                _trackedPid = 0;
                _hasLastRect = false;

                if (!TryAttachAndEmit(forceEmit: true, emitVisibilityTransition: true))
                {
                    NotifyVisibilityState(IntPtr.Zero, isVisible: false);
                }
                return;
            }

            bool nowVisible = IsWindowUsableVisible(_trackedHwnd, out var rect);
            if (!nowVisible)
            {
                // Keep hooks alive while minimized/hidden in tray so restore fires instantaneously!
                _hasLastRect = false;

                // CRITICAL: If the user minimized our tracked main chat window (IsIconic == true),
                // stay locked on it so we never get hijacked by a stray overlay/recording/auxiliary window!
                if (!NativeMethods.IsIconic(_trackedHwnd))
                {
                    var alt = FindTargetWindow(_currentTarget);
                    if (alt != null && alt.Value.Handle != _trackedHwnd)
                    {
                        AttachToWindow(alt.Value.Handle, alt.Value.Pid);
                        NotifyVisibilityState(_trackedHwnd, isVisible: true);
                        EmitIfValidAndChanged(_trackedHwnd, alt.Value.Rect, forceEmit: true);
                        return;
                    }
                }

                NotifyVisibilityState(_trackedHwnd, isVisible: false);
                return;
            }

            // Target is visible & not minimized
            if (!_wasTargetVisible && DateTime.UtcNow < _suppressRestoreUntilUtc)
                return; // Wait for OS minimize animation to settle

            bool justRestored = !_wasTargetVisible;
            NotifyVisibilityState(_trackedHwnd, isVisible: true);
            EmitIfValidAndChanged(_trackedHwnd, rect, forceEmit: justRestored);
            return;
        }

        // Not attached yet — try finding target window (e.g. user just launched QQ or WeChat)
        TryAttachAndEmit(forceEmit: true, emitVisibilityTransition: true);
    }

    private bool TryAttachAndEmit(bool forceEmit, bool emitVisibilityTransition)
    {
        var win = FindTargetWindow(_currentTarget);
        if (win == null)
            return false;

        AttachToWindow(win.Value.Handle, win.Value.Pid);

        if (emitVisibilityTransition)
        {
            NotifyVisibilityState(_trackedHwnd, isVisible: true);
        }
        else
        {
            _wasTargetVisible = true;
        }

        EmitIfValidAndChanged(_trackedHwnd, win.Value.Rect, forceEmit);
        return true;
    }

    private void AttachToWindow(IntPtr hwnd, uint pid)
    {
        if (_trackedHwnd == hwnd && _trackedPid == pid && _locationHook != IntPtr.Zero)
            return;

        DetachHooks();
        _trackedHwnd = hwnd;
        _trackedPid = pid;
        InstallHooks(_trackedPid);
    }

    private static (IntPtr Handle, uint Pid, NativeMethods.RECT Rect, string Title)? FindTargetWindow(DockTarget target) =>
        target switch
        {
            DockTarget.QQ => NativeMethods.FindMainQQWindow(),
            DockTarget.WeChat => NativeMethods.FindMainWeChatWindow(),
            _ => null
        };

    private static bool IsWindowUsableVisible(IntPtr hwnd, out NativeMethods.RECT rect)
    {
        rect = default;
        if (!NativeMethods.IsWindowVisible(hwnd) ||
            NativeMethods.IsIconic(hwnd) ||
            NativeMethods.IsWindowCloaked(hwnd) ||
            NativeMethods.IsToolWindow(hwnd))
            return false;

        if (!NativeMethods.GetVisibleWindowRect(hwnd, out rect))
            return false;

        return rect.Width >= 300 && rect.Height >= 250 && rect.Left > -10000;
    }

    private void InstallHooks(uint pid)
    {
        if (_winEventDelegate == null || pid == 0) return;

        // Real-time drag / resize location updates (60Hz+)
        _locationHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _winEventDelegate,
            pid,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);

        // Move/size end + minimize/restore transitions
        _stateHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
            NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero,
            _winEventDelegate,
            pid,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);

        // Hide-to-tray / show-from-tray transitions (WeChat/QQ tray toggle)
        _visibilityHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_SHOW,
            NativeMethods.EVENT_OBJECT_HIDE,
            IntPtr.Zero,
            _winEventDelegate,
            pid,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);

        // Foreground activation (keeps docked WQ cleanly raised beside QQ/WeChat above maximized windows)
        _foregroundHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            pid,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);
    }

    private void DetachHooks()
    {
        if (_locationHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_locationHook);
            _locationHook = IntPtr.Zero;
        }
        if (_stateHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_stateHook);
            _stateHook = IntPtr.Zero;
        }
        if (_visibilityHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_visibilityHook);
            _visibilityHook = IntPtr.Zero;
        }
        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_currentTarget == DockTarget.None || hwnd == IntPtr.Zero) return;
        if (idObject != NativeMethods.OBJID_WINDOW) return;
        if (hwnd != _trackedHwnd) return;

        if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART ||
            eventType == NativeMethods.EVENT_OBJECT_HIDE)
        {
            _hasLastRect = false;
            _suppressRestoreUntilUtc = DateTime.UtcNow.AddMilliseconds(450);
            NotifyVisibilityState(hwnd, isVisible: false);
            return;
        }

        // CRITICAL: Never let transient LOCATIONCHANGE events during a minimize animation flip state back to visible!
        if (eventType == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE && !_wasTargetVisible)
            return;

        if (!IsWindowUsableVisible(hwnd, out var rect))
            return;

        if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZEEND ||
            eventType == NativeMethods.EVENT_OBJECT_SHOW)
        {
            _suppressRestoreUntilUtc = DateTime.MinValue;
            NotifyVisibilityState(hwnd, isVisible: true);
            EmitIfValidAndChanged(hwnd, rect, forceEmit: true);
            return;
        }

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            if (NativeMethods.GetForegroundWindow() != hwnd)
                return;

            if (!_wasTargetVisible)
            {
                _suppressRestoreUntilUtc = DateTime.MinValue;
                NotifyVisibilityState(hwnd, isVisible: true);
                EmitIfValidAndChanged(hwnd, rect, forceEmit: true);
            }

            NotifyForegroundActivated(hwnd);
            return;
        }

        if (_wasTargetVisible)
        {
            EmitIfValidAndChanged(hwnd, rect, forceEmit: false);
        }
    }

    private void NotifyVisibilityState(IntPtr hwnd, bool isVisible)
    {
        if (_wasTargetVisible == isVisible)
            return;

        _wasTargetVisible = isVisible;
        var targetSnapshot = _currentTarget;
        if (targetSnapshot == DockTarget.None)
            return;

        if (_dispatcher.CheckAccess())
        {
            TargetVisibilityChanged?.Invoke(targetSnapshot, hwnd, isVisible);
        }
        else
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (_currentTarget == targetSnapshot)
                    TargetVisibilityChanged?.Invoke(targetSnapshot, hwnd, isVisible);
            });
        }
    }

    private void NotifyForegroundActivated(IntPtr hwnd)
    {
        var targetSnapshot = _currentTarget;
        if (targetSnapshot == DockTarget.None || hwnd == IntPtr.Zero)
            return;

        if (_dispatcher.CheckAccess())
        {
            TargetForegroundActivated?.Invoke(targetSnapshot, hwnd);
        }
        else
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (_currentTarget == targetSnapshot)
                    TargetForegroundActivated?.Invoke(targetSnapshot, hwnd);
            });
        }
    }

    private void EmitIfValidAndChanged(IntPtr hwnd, NativeMethods.RECT rect, bool forceEmit)
    {
        if (rect.Width < 300 || rect.Height < 250 || rect.Left < -10000)
            return;

        if (!forceEmit && _hasLastRect &&
            rect.Left == _lastReportedRect.Left &&
            rect.Top == _lastReportedRect.Top &&
            rect.Right == _lastReportedRect.Right &&
            rect.Bottom == _lastReportedRect.Bottom)
        {
            return;
        }

        _lastReportedRect = rect;
        _hasLastRect = true;

        var targetSnapshot = _currentTarget;
        if (_dispatcher.CheckAccess())
        {
            TargetBoundsChanged?.Invoke(targetSnapshot, hwnd, rect);
        }
        else
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (_currentTarget == targetSnapshot)
                    TargetBoundsChanged?.Invoke(targetSnapshot, hwnd, rect);
            });
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
