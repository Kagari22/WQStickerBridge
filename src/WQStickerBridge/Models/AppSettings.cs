using System.Collections.Generic;

namespace WQStickerBridge.Models;

public enum GifPlaybackMode
{
    HoverOnly,
    AlwaysPlay
}

public enum ClipboardFilterMode
{
    WeChatOnly,
    AllApps
}

public enum DockTarget
{
    None,
    QQ,
    WeChat
}

public class AppSettings
{
    public bool TopMost { get; set; } = true;
    public DockTarget DockTarget { get; set; } = DockTarget.None;
    public double WindowOpacity { get; set; } = 0.98;
    public bool AutoCaptureClipboard { get; set; } = true;
    public ClipboardFilterMode ClipboardFilter { get; set; } = ClipboardFilterMode.WeChatOnly;
    public bool AutoRewriteClipboardForQQ { get; set; } = true;
    public bool AutoPasteOnDoubleClick { get; set; } = false;
    public bool SmartDedupEnabled { get; set; } = true;
    public double SmartDedupThreshold { get; set; } = 86.0;
    public GifPlaybackMode GifPlayback { get; set; } = GifPlaybackMode.HoverOnly;
    public double TileSize { get; set; } = 92;
    public bool CompactMode { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool DismissedWeChat4Banner { get; set; } = false;
    public List<string> WatchedFolders { get; set; } = new();
    public List<string> RecentEmojis { get; set; } = new();

    // LAN Mobile Sync (PC <-> Android over Wi-Fi)
    public bool LanSyncAutoStart { get; set; } = false;
    public int LanSyncPort { get; set; } = 19527;
    public string LanSyncToken { get; set; } = string.Empty;

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 390;
    public double WindowHeight { get; set; } = 640;
}
