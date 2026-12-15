using System.Collections.Generic;

namespace WQStickerBridge.Models;

public class WeChatEnvironmentInfo
{
    public bool HasWeChat3 { get; set; }
    public bool HasWeChat4 { get; set; }
    public List<string> WeChat3EmotionFolders { get; set; } = new();
    public List<string> WeChat4Roots { get; set; } = new();
    public string Summary { get; set; } = string.Empty;
}
