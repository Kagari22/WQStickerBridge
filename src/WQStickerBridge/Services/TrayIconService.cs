using System;
using System.Windows.Forms;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _dockWeChatItem;
    private readonly ToolStripMenuItem _dockQQItem;
    private readonly ToolStripMenuItem _captureItem;

    public event Action? ShowRequested;
    public event Action? GrabStickerRequested;
    public event Action? DockToWeChatRequested;
    public event Action? DockToQQRequested;
    public event Action? ToggleCaptureRequested;
    public event Action? OpenFolderRequested;
    public event Action? ExitRequested;

    public TrayIconService(bool initialCaptureEnabled, DockTarget initialDockTarget)
    {
        var menu = new ContextMenuStrip();

        var showItem = new ToolStripMenuItem("显示 / 隐藏面板 (Alt+Q)");
        showItem.Click += (_, _) => ShowRequested?.Invoke();

        var grabItem = new ToolStripMenuItem("🎯 抓取微信表情 (Alt+S)");
        grabItem.Click += (_, _) => GrabStickerRequested?.Invoke();

        _dockWeChatItem = new ToolStripMenuItem("吸附到 微信 窗口旁")
        {
            Checked = initialDockTarget == DockTarget.WeChat
        };
        _dockWeChatItem.Click += (_, _) => DockToWeChatRequested?.Invoke();

        _dockQQItem = new ToolStripMenuItem("吸附到 QQ 窗口旁")
        {
            Checked = initialDockTarget == DockTarget.QQ
        };
        _dockQQItem.Click += (_, _) => DockToQQRequested?.Invoke();

        _captureItem = new ToolStripMenuItem("剪贴板自动捕获")
        {
            Checked = initialCaptureEnabled,
            CheckOnClick = false
        };
        _captureItem.Click += (_, _) => ToggleCaptureRequested?.Invoke();

        var folderItem = new ToolStripMenuItem("打开表情库文件夹");
        folderItem.Click += (_, _) => OpenFolderRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出 WQ表情桥");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(showItem);
        menu.Items.Add(grabItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_dockWeChatItem);
        menu.Items.Add(_dockQQItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_captureItem);
        menu.Items.Add(folderItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = IconGenerator.CreateTrayIcon(),
            Text = "WQ表情桥 - 微信到QQ表情拖拽工具",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    public void UpdateCaptureState(bool enabled)
    {
        _captureItem.Checked = enabled;
    }

    public void UpdateDockState(DockTarget target)
    {
        _dockWeChatItem.Checked = target == DockTarget.WeChat;
        _dockQQItem.Checked = target == DockTarget.QQ;
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2000, title, message, ToolTipIcon.Info);
        }
        catch { }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
