using System;
using System.Windows.Threading;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

/// <summary>
/// Tracks the visible QQ / TIM or WeChat main window in real time using Win32 SetWinEventHook
/// so WQStickerBridge smoothly follows whenever the user drags or resizes the docked app.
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
    private NativeMethods.WinEventDelegate? _winEventDelegate;

    private NativeMethods.RECT _lastReportedRect;
    private bool _hasLastRect;

    public DockTarget CurrentTarget => _currentTarget;
    public bool IsEnabled => _currentTarget != DockTarget.None;
    public bool IsAttached => _trackedHwnd != IntPtr.Zero && NativeMethods.IsWindow(_trackedHwnd);

    public event Action<DockTarget, IntPtr, NativeMethods.RECT>? TargetBoundsChanged;
    public event Action<DockTarget>? TargetNotFoundOrHidden;

    public QQWindowTrackerService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventDelegate = OnWinEvent;

        _watchdogTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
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
        _watchdogTimer.Start();
        return TryAttachAndEmit(forceEmit: true);
    }

    public void Stop()
    {
        _currentTarget = DockTarget.None;
        _watchdogTimer.Stop();
        DetachHooks();
        _trackedHwnd = IntPtr.Zero;
        _trackedPid = 0;
        _hasLastRect = false;
    }

    private void OnWatchdogTick(object? sender, EventArgs e)
    {
        if (_currentTarget == DockTarget.None) return;

        if (_trackedHwnd != IntPtr.Zero)
        {
            if (!NativeMethods.IsWindow(_trackedHwnd) ||
                !NativeMethods.IsWindowVisible(_trackedHwnd) ||
                NativeMethods.IsIconic(_trackedHwnd))
            {
                DetachHooks();
                _trackedHwnd = IntPtr.Zero;
                _trackedPid = 0;
                _hasLastRect = false;

                if (!TryAttachAndEmit(forceEmit: true))
                {
                    TargetNotFoundOrHidden?.Invoke(_currentTarget);
                }
                return;
            }

            if (NativeMethods.GetVisibleWindowRect(_trackedHwnd, out var rect))
            {
                EmitIfValidAndChanged(_trackedHwnd, rect, forceEmit: false);
            }
            return;
        }

        TryAttachAndEmit(forceEmit: true);
    }

    private bool TryAttachAndEmit(bool forceEmit)
    {
        var win = _currentTarget switch
        {
            DockTarget.QQ => NativeMethods.FindMainQQWindow(),
            DockTarget.WeChat => NativeMethods.FindMainWeChatWindow(),
            _ => null
        };

        if (win == null)
            return false;

        if (_trackedHwnd != win.Value.Handle || _trackedPid != win.Value.Pid)
        {
            DetachHooks();
            _trackedHwnd = win.Value.Handle;
            _trackedPid = win.Value.Pid;
            InstallHooks(_trackedPid);
        }

        EmitIfValidAndChanged(_trackedHwnd, win.Value.Rect, forceEmit);
        return true;
    }

    private void InstallHooks(uint pid)
    {
        if (_winEventDelegate == null || pid == 0) return;

        _locationHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _winEventDelegate,
            pid,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);

        _stateHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
            NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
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

        if (eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART)
        {
            _hasLastRect = false;
            TargetNotFoundOrHidden?.Invoke(_currentTarget);
            return;
        }

        if (NativeMethods.IsIconic(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
            return;

        if (NativeMethods.GetVisibleWindowRect(hwnd, out var rect))
        {
            EmitIfValidAndChanged(hwnd, rect, forceEmit: eventType == NativeMethods.EVENT_SYSTEM_MINIMIZEEND);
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
