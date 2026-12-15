using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public static class WeChatPathDetector
{
    public static WeChatEnvironmentInfo Detect()
    {
        var info = new WeChatEnvironmentInfo();
        var wechat3Roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wechat4Roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        // 1. Registry: HKCU\Software\Tencent\WeChat -> FileSavePath (WeChat 3.x)
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Tencent\WeChat");
            var savePath = key?.GetValue("FileSavePath") as string;
            if (!string.IsNullOrWhiteSpace(savePath))
            {
                string resolved = savePath.Equals("MyDocument:", StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(docs, "WeChat Files")
                    : Path.Combine(savePath, "WeChat Files");
                if (Directory.Exists(resolved))
                    wechat3Roots.Add(resolved);
            }
        }
        catch { }

        // 2. WeChat 3.x 3ebffe94.ini config
        try
        {
            string iniPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Tencent\WeChat\All Users\config\3ebffe94.ini");
            if (File.Exists(iniPath))
            {
                string raw = File.ReadAllText(iniPath).Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    string resolved = raw.Equals("MyDocument:", StringComparison.OrdinalIgnoreCase)
                        ? Path.Combine(docs, "WeChat Files")
                        : Path.Combine(raw, "WeChat Files");
                    if (Directory.Exists(resolved))
                        wechat3Roots.Add(resolved);
                }
            }
        }
        catch { }

        // 3. Default Documents paths
        string defaultWx3 = Path.Combine(docs, "WeChat Files");
        if (Directory.Exists(defaultWx3))
            wechat3Roots.Add(defaultWx3);

        string defaultWx4 = Path.Combine(docs, "xwechat_files");
        if (Directory.Exists(defaultWx4))
            wechat4Roots.Add(defaultWx4);

        // 4. Registry: HKCU\Software\Tencent\Weixin (WeChat 4.0+)
        try
        {
            using var key4 = Registry.CurrentUser.OpenSubKey(@"Software\Tencent\Weixin");
            if (key4 != null)
            {
                info.HasWeChat4 = true;
                var oldPath = key4.GetValue("OldFileSavePath") as string;
                if (!string.IsNullOrWhiteSpace(oldPath) && !oldPath.Equals("MyDocument:", StringComparison.OrdinalIgnoreCase))
                {
                    string p3 = Path.Combine(oldPath, "WeChat Files");
                    if (Directory.Exists(p3)) wechat3Roots.Add(p3);
                }
            }
        }
        catch { }

        // 5. Scan root drives for migrated WeChat Files / xwechat_files
        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                string c3 = Path.Combine(drive.RootDirectory.FullName, "WeChat Files");
                if (Directory.Exists(c3)) wechat3Roots.Add(c3);

                string c4 = Path.Combine(drive.RootDirectory.FullName, "xwechat_files");
                if (Directory.Exists(c4)) wechat4Roots.Add(c4);
            }
        }
        catch { }

        // Discover CustomEmotion directories inside WeChat 3.x roots
        var emoFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in wechat3Roots)
        {
            try
            {
                foreach (var acctDir in Directory.EnumerateDirectories(root))
                {
                    string name = Path.GetFileName(acctDir);
                    if (name.Equals("All Users", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Applet", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("WMPF", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string ce1 = Path.Combine(acctDir, "FileStorage", "CustomEmotion");
                    if (Directory.Exists(ce1))
                        emoFolders.Add(ce1);

                    string ce2 = Path.Combine(acctDir, "CustomEmotion");
                    if (Directory.Exists(ce2))
                        emoFolders.Add(ce2);
                }
            }
            catch { }
        }

        info.WeChat3EmotionFolders = emoFolders.ToList();
        info.HasWeChat3 = info.WeChat3EmotionFolders.Count > 0;
        info.WeChat4Roots = wechat4Roots.ToList();
        if (info.WeChat4Roots.Count > 0)
            info.HasWeChat4 = true;

        if (info.HasWeChat3 && info.HasWeChat4)
        {
            info.Summary = $"已检测到微信 3.x 表情目录 ({info.WeChat3EmotionFolders.Count} 个) 及微信 4.0（4.0 缓存加密，可用复制/拖入秒捕获）";
        }
        else if (info.HasWeChat3)
        {
            info.Summary = $"已自动关联微信 3.x 表情目录 ({info.WeChat3EmotionFolders.Count} 个)";
        }
        else if (info.HasWeChat4)
        {
            info.Summary = "检测到微信 4.0（本地缓存已加密）：在微信中右键复制表情或直接拖入窗口，即可秒级入库并拖进 QQ";
        }
        else
        {
            info.Summary = "未自动发现微信 3.x 表情目录：可直接从微信复制/拖入表情，或在设置中添加表情文件夹";
        }

        return info;
    }
}
