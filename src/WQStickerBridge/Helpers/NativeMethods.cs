using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WQStickerBridge.Helpers;

public static class NativeMethods
{
    public const int WM_CLIPBOARDUPDATE = 0x031D;
    public const int WM_HOTKEY = 0x0312;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWCP_ROUND = 2;

    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_SYSMENU = 0x00080000;
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_MAXIMIZE = 0x01000000;

    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const uint LWA_ALPHA = 0x00000002;
    public const uint GW_OWNER = 4;

    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    // WinEventHook constants for real-time QQ window tracking
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    public const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    public const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_HIDE = 0x8003;
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const int OBJID_WINDOW = 0;

    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_MINIMIZE = 6;
    public const int SW_RESTORE = 9;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    public static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MAPVK_VK_TO_VSC = 0;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_V = 0x56;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    /// <summary>
    /// Reliably copies Unicode text (including surrogate-pair Emojis) directly via Win32 clipboard API.
    /// Avoids WPF Clipboard.SetText's notorious OleFlushClipboard CLIPBRD_E_CANT_OPEN false exception.
    /// </summary>
    public static bool TrySetClipboardUnicodeText(string text)
    {
        if (text == null) return false;

        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    EmptyClipboard();
                    byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                    IntPtr hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                    if (hGlobal == IntPtr.Zero)
                        return false;

                    IntPtr locked = GlobalLock(hGlobal);
                    if (locked == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }

                    try
                    {
                        Marshal.Copy(bytes, 0, locked, bytes.Length);
                    }
                    finally
                    {
                        GlobalUnlock(hGlobal);
                    }

                    if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }

                    // Ownership of hGlobal now belongs to Windows
                    return true;
                }
                finally
                {
                    CloseClipboard();
                }
            }

            System.Threading.Thread.Sleep(25);
        }

        return false;
    }

    /// <summary>
    /// Reliably activates a target top-level window across threads and waits until it actually owns foreground focus.
    /// </summary>
    public static async System.Threading.Tasks.Task<bool> TryActivateWindowAsync(IntPtr targetHwnd, int timeoutMs = 260)
    {
        if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd))
            return false;

        if (GetForegroundWindow() == targetHwnd)
            return true;

        if (IsIconic(targetHwnd))
            ShowWindow(targetHwnd, SW_RESTORE);

        IntPtr curFg = GetForegroundWindow();
        uint curThread = GetCurrentThreadId();
        uint fgThread = curFg != IntPtr.Zero ? GetWindowThreadProcessId(curFg, out _) : 0;
        uint targetThread = GetWindowThreadProcessId(targetHwnd, out _);

        bool attachedFg = false;
        bool attachedTarget = false;
        try
        {
            if (fgThread != 0 && fgThread != curThread)
                attachedFg = AttachThreadInput(curThread, fgThread, true);
            if (targetThread != 0 && targetThread != curThread && targetThread != fgThread)
                attachedTarget = AttachThreadInput(curThread, targetThread, true);

            BringWindowToTop(targetHwnd);
            SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
            if (attachedFg) AttachThreadInput(curThread, fgThread, false);
        }

        int waited = 0;
        while (waited < timeoutMs)
        {
            if (GetForegroundWindow() == targetHwnd)
                return true;
            await System.Threading.Tasks.Task.Delay(20);
            waited += 20;
        }

        return GetForegroundWindow() == targetHwnd;
    }

    /// <summary>
    /// Sends hardware-scancode Ctrl+V with proper inter-key timing so Chromium (QQNT), Qt (WeChat 4.0),
    /// Electron, and standard Win32 input boxes all reliably receive the paste command.
    /// </summary>
    public static async System.Threading.Tasks.Task<bool> SendCtrlVAsync()
    {
        ushort ctrlScan = (ushort)MapVirtualKey(VK_LCONTROL, MAPVK_VK_TO_VSC);
        ushort vScan = (ushort)MapVirtualKey(VK_V, MAPVK_VK_TO_VSC);

        // If Alt is somehow still held (e.g. from hotkey), release it cleanly before Ctrl+V
        if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0)
        {
            SendSingleKey(VK_MENU, (ushort)MapVirtualKey(VK_MENU, MAPVK_VK_TO_VSC), KEYEVENTF_KEYUP);
            await System.Threading.Tasks.Task.Delay(15);
        }

        bool ok = true;
        ok &= SendSingleKey(VK_LCONTROL, ctrlScan, 0);
        await System.Threading.Tasks.Task.Delay(25);
        ok &= SendSingleKey(VK_V, vScan, 0);
        await System.Threading.Tasks.Task.Delay(25);
        ok &= SendSingleKey(VK_V, vScan, KEYEVENTF_KEYUP);
        await System.Threading.Tasks.Task.Delay(20);
        ok &= SendSingleKey(VK_LCONTROL, ctrlScan, KEYEVENTF_KEYUP);
        return ok;
    }

    private static bool SendSingleKey(ushort vk, ushort scan, uint flags)
    {
        var input = new[]
        {
            new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = scan,
                        dwFlags = flags
                    }
                }
            }
        };
        return SendInput(1, input, Marshal.SizeOf<INPUT>()) == 1;
    }

    public static void SendCtrlV()
    {
        ushort ctrlScan = (ushort)MapVirtualKey(VK_LCONTROL, MAPVK_VK_TO_VSC);
        ushort vScan = (ushort)MapVirtualKey(VK_V, MAPVK_VK_TO_VSC);
        var inputs = new INPUT[4];
        inputs[0] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LCONTROL, wScan = ctrlScan } } };
        inputs[1] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_V, wScan = vScan } } };
        inputs[2] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_V, wScan = vScan, dwFlags = KEYEVENTF_KEYUP } } };
        inputs[3] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LCONTROL, wScan = ctrlScan, dwFlags = KEYEVENTF_KEYUP } } };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static bool GetVisibleWindowRect(IntPtr hWnd, out RECT rect)
    {
        if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) == 0 &&
            rect.Width > 0 && rect.Height > 0)
        {
            return true;
        }
        return GetWindowRect(hWnd, out rect);
    }

    public static string? GetProcessNameFromHwnd(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return null;
        try
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return null;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    public static (IntPtr Handle, uint Pid, RECT Rect, string Title)? FindMainQQWindow() =>
        FindMainWindowByProcesses(
            new[] { "QQ", "TIM" },
            preferredTitles: new[] { "QQ", "TIM" },
            preferredClasses: new[] { "Chrome_WidgetWin_1", "TXGuiFoundation" });

    public static (IntPtr Handle, uint Pid, RECT Rect, string Title)? FindMainWeChatWindow() =>
        FindMainWindowByProcesses(
            new[] { "Weixin", "WeChat" },
            preferredTitles: new[] { "微信", "WeChat", "Weixin" },
            preferredClasses: new[] { "Qt51514QWindowIcon", "WeChatMainWndForPC" });

    public static bool IsWindowCloaked(IntPtr hWnd)
    {
        try
        {
            return DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsToolWindow(IntPtr hWnd)
    {
        try
        {
            return (GetWindowLong(hWnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0;
        }
        catch
        {
            return false;
        }
    }

    public static string GetWindowClassName(IntPtr hWnd)
    {
        try
        {
            var sb = new StringBuilder(128);
            int len = GetClassName(hWnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Rejects non-chat helper, popup, message-only, transparent, click-through, and full-screen recording/screenshot overlay windows.
    /// </summary>
    public static bool IsDockableAppWindow(IntPtr hWnd, out RECT rect, out string title, out string className, out int style, out int exStyle)
    {
        rect = default;
        title = string.Empty;
        className = string.Empty;
        style = 0;
        exStyle = 0;

        if (!IsWindowVisible(hWnd) || IsIconic(hWnd) || !IsWindowEnabled(hWnd) || IsWindowCloaked(hWnd))
            return false;

        // Owned popups / tooltips / menus (e.g. WeChat popup panes) are never the main chat window
        if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero)
            return false;

        style = GetWindowLong(hWnd, GWL_STYLE);
        exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);

        // Exclude tool windows, click-through overlays (e.g. QQ screen recorder border), and non-activatable HUDs
        if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0)
            return false;

        // Exclude invisible/near-transparent layered helper windows
        if ((exStyle & WS_EX_LAYERED) != 0 &&
            GetLayeredWindowAttributes(hWnd, out _, out byte alpha, out uint lwaFlags) &&
            (lwaFlags & LWA_ALPHA) != 0 &&
            alpha < 200)
        {
            return false;
        }

        className = GetWindowClassName(hWnd);
        if (string.IsNullOrEmpty(className) ||
            className.Equals("Chrome_WidgetWin_0", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("MessageWindow", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("TrayIcon", StringComparison.OrdinalIgnoreCase) ||
            className.Contains("ToolSaveBits", StringComparison.OrdinalIgnoreCase) ||
            className.Equals("CiceroUIWndFrame", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Main chat windows of QQ / TIM / WeChat 3.x / WeChat 4.0 always have a minimize button or resizable frame
        bool hasStandardAppFrame = (style & WS_MINIMIZEBOX) != 0 ||
                                   ((style & WS_THICKFRAME) != 0 && (style & WS_SYSMENU) != 0);
        if (!hasStandardAppFrame)
            return false;

        if (!GetVisibleWindowRect(hWnd, out rect))
            return false;

        if (rect.Width < 320 || rect.Height < 260 || rect.Left < -10000)
            return false;

        // Exclude full-screen borderless topmost overlays (e.g., QQ screenshot/recording region overlay)
        if ((exStyle & WS_EX_TOPMOST) != 0 && (style & WS_MAXIMIZE) == 0)
        {
            var monBounds = System.Windows.Forms.Screen.FromHandle(hWnd).Bounds;
            if (rect.Width >= monBounds.Width - 16 && rect.Height >= monBounds.Height - 16)
                return false;
        }

        int titleLen = GetWindowTextLength(hWnd);
        if (titleLen <= 0)
            return false;

        var sb = new StringBuilder(Math.Min(titleLen + 2, 256));
        GetWindowText(hWnd, sb, sb.Capacity);
        title = sb.ToString().Trim();
        return title.Length > 0;
    }

    public static (IntPtr Handle, uint Pid, RECT Rect, string Title)? FindMainWindowByProcesses(
        string[] processNames,
        string[]? preferredTitles = null,
        string[]? preferredClasses = null)
    {
        (IntPtr Handle, uint Pid, RECT Rect, string Title)? best = null;
        long bestScore = long.MinValue;
        IntPtr fgHwnd = GetForegroundWindow();

        EnumWindows((hWnd, _) =>
        {
            if (!IsDockableAppWindow(hWnd, out var rect, out var title, out var className, out int style, out int exStyle))
                return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0) return true;

            string? procName;
            IntPtr procMainHwnd;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
                procMainHwnd = proc.MainWindowHandle;
            }
            catch
            {
                return true;
            }

            bool matched = false;
            foreach (var target in processNames)
            {
                if (procName.Equals(target, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched)
                return true;

            long score = 0;

            // Strongly prefer the process's primary main window & known main window titles/classes
            if (procMainHwnd == hWnd)
                score += 60_000;

            if (preferredTitles != null)
            {
                foreach (var pt in preferredTitles)
                {
                    if (title.Equals(pt, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 100_000;
                        break;
                    }
                    if (title.Contains(pt, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 40_000;
                        break;
                    }
                }
            }

            if (preferredClasses != null)
            {
                foreach (var pc in preferredClasses)
                {
                    if (className.Equals(pc, StringComparison.OrdinalIgnoreCase) ||
                        (pc.Contains("QWindowIcon", StringComparison.OrdinalIgnoreCase) &&
                         className.Contains("QWindowIcon", StringComparison.OrdinalIgnoreCase)))
                    {
                        score += 50_000;
                        break;
                    }
                }
            }

            if ((style & WS_MINIMIZEBOX) != 0 && (style & WS_THICKFRAME) != 0)
                score += 30_000;

            if (hWnd == fgHwnd)
                score += 15_000;

            // Penalize topmost overlays if any slip past the full-screen check
            if ((exStyle & WS_EX_TOPMOST) != 0)
                score -= 25_000;

            // Capped area tie-breaker so a giant overlay can never outscore a real chat window
            long area = Math.Min((long)rect.Width * rect.Height, 2_000_000L);
            score += area / 100;

            if (score > bestScore)
            {
                bestScore = score;
                best = (hWnd, pid, rect, title);
            }
            return true;
        }, IntPtr.Zero);

        return best;
    }

    public static void EnableWindows11RoundedCorners(IntPtr hWnd)
    {
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { }
    }

    public static void ExcludeFromScreenCapture(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return;
        try
        {
            SetWindowDisplayAffinity(hWnd, WDA_EXCLUDEFROMCAPTURE);
        }
        catch { }
    }
}
