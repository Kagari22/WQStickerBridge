using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed class ClipboardCaptureService
{
    private readonly StickerLibraryService _library;
    private readonly SettingsService _settings;

    private uint _lastHandledSeq;
    private uint _suppressedUntilSeq;
    private DateTime _suppressUntilUtc = DateTime.MinValue;
    private bool _isProcessing;

    private static readonly Regex HtmlImgSrcRegex = new(
        @"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] WeChatProcessNames =
    {
        "WeChat",
        "Weixin",
        "WeChatAppEx",
        "WeChatPlayer"
    };

    public event Action<StickerItem, bool>? StickerCaptured;
    public event Action<string>? StatusMessage;

    public ClipboardCaptureService(StickerLibraryService library, SettingsService settings)
    {
        _library = library;
        _settings = settings;
        _lastHandledSeq = NativeMethods.GetClipboardSequenceNumber();
    }

    public void CopyStickerForQQ(StickerItem sticker, bool silent = false)
    {
        if (sticker == null || !File.Exists(sticker.FilePath))
            return;

        try
        {
            _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(900);

            var dataObj = new System.Windows.DataObject();
            var files = new StringCollection { sticker.FilePath };
            dataObj.SetFileDropList(files);

            // Preferred DropEffect = Copy
            byte[] dropEffect = BitConverter.GetBytes((int)System.Windows.DragDropEffects.Copy);
            dataObj.SetData("Preferred DropEffect", new MemoryStream(dropEffect));

            System.Windows.Clipboard.SetDataObject(dataObj, true);
            _suppressedUntilSeq = NativeMethods.GetClipboardSequenceNumber();
            _lastHandledSeq = _suppressedUntilSeq;

            if (!silent)
            {
                StatusMessage?.Invoke($"已复制 {sticker.Format} 表情，可在 QQ 聊天框按 Ctrl+V 粘贴");
            }
        }
        catch
        {
            if (!silent)
                StatusMessage?.Invoke("复制失败：剪贴板正被其他程序占用");
        }
    }

    public async void OnClipboardUpdateMessage()
    {
        if (!_settings.Current.AutoCaptureClipboard)
            return;

        uint seq = NativeMethods.GetClipboardSequenceNumber();
        if (seq == _lastHandledSeq || seq == _suppressedUntilSeq)
            return;

        if (DateTime.UtcNow < _suppressUntilUtc)
        {
            _lastHandledSeq = seq;
            return;
        }

        if (_isProcessing)
            return;

        _isProcessing = true;
        _lastHandledSeq = seq;

        try
        {
            // Determine source process BEFORE waiting
            string? ownerProc = NativeMethods.GetProcessNameFromHwnd(NativeMethods.GetClipboardOwner());
            string? fgProc = NativeMethods.GetProcessNameFromHwnd(NativeMethods.GetForegroundWindow());

            // Never re-capture from ourselves
            if (IsSelfProcess(ownerProc) || IsSelfProcess(fgProc))
                return;

            bool fromWeChat = IsWeChatProcess(ownerProc) || IsWeChatProcess(fgProc);

            // Wait briefly for source app to release clipboard lock
            await Task.Delay(55);

            var dataObj = await GetClipboardDataObjectWithRetryAsync();
            if (dataObj == null)
                return;

            // If filter is WeChatOnly, check process OR WeChat path hints inside FileDrop / HTML
            if (_settings.Current.ClipboardFilter == ClipboardFilterMode.WeChatOnly && !fromWeChat)
            {
                if (!ContainsWeChatPathHint(dataObj))
                    return;
            }

            var imported = await ExtractAndImportAsync(dataObj, StickerSource.ClipboardCapture);
            if (imported.Count == 0)
                return;

            var latest = imported[^1];
            foreach (var res in imported)
            {
                if (res.Item != null)
                    StickerCaptured?.Invoke(res.Item, res.IsNew);
            }

            // Optionally rewrite clipboard to clean QQ-compatible CF_HDROP (.gif/.png/.jpg)
            if (_settings.Current.AutoRewriteClipboardForQQ && latest.Item != null)
            {
                CopyStickerForQQ(latest.Item, silent: true);
                StatusMessage?.Invoke($"已捕获微信 {latest.Item.Format} 表情并修复剪贴板 — 可直接拖入或 Ctrl+V 到 QQ");
            }
            else if (latest.Item != null)
            {
                StatusMessage?.Invoke($"已捕获 {latest.Item.Format} 表情 — 可直接拖入 QQ 聊天框");
            }
        }
        catch
        {
            // Ignore clipboard race conditions gracefully
        }
        finally
        {
            _isProcessing = false;
        }
    }

    public async Task<List<ImportResult>> ExtractAndImportAsync(System.Windows.IDataObject dataObj, StickerSource source)
    {
        var results = new List<ImportResult>();

        // 1. FileDrop (CF_HDROP) - highest fidelity (keeps original GIF/WebP/PNG files)
        if (TryGetFileDropList(dataObj, out var dropFiles))
        {
            foreach (var file in dropFiles)
            {
                if (Directory.Exists(file))
                {
                    await _library.ImportFolderAsync(file, source, item =>
                    {
                        results.Add(new ImportResult { Item = item, IsNew = true });
                    });
                }
                else if (File.Exists(file))
                {
                    var res = await _library.ImportFileAsync(file, source);
                    if (res.Success)
                        results.Add(res);
                }
            }

            if (results.Count > 0)
                return results;
        }

        // 2. CF_HTML - WeChat/Chromium often stores real animated GIF path in <img src="file:///...">
        if (TryGetHtml(dataObj, out var html) && !string.IsNullOrWhiteSpace(html))
        {
            var matches = HtmlImgSrcRegex.Matches(html);
            foreach (Match m in matches)
            {
                string src = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                if (src.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    if (Uri.TryCreate(src, UriKind.Absolute, out var uri) && uri.IsFile)
                    {
                        string localPath = uri.LocalPath;
                        if (File.Exists(localPath))
                        {
                            var res = await _library.ImportFileAsync(localPath, source);
                            if (res.Success)
                                results.Add(res);
                        }
                    }
                }
                else if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = src.IndexOf(',');
                    if (comma > 0)
                    {
                        try
                        {
                            byte[] raw = Convert.FromBase64String(src[(comma + 1)..]);
                            var res = await _library.ImportBytesAsync(raw, source);
                            if (res.Success)
                                results.Add(res);
                        }
                        catch { }
                    }
                }
            }

            if (results.Count > 0)
                return results;
        }

        // 3. Raw binary image streams ("GIF", "image/gif", "PNG", "image/png", "JFIF")
        string[] rawFormats = { "GIF", "image/gif", "PNG", "image/png", "JFIF", "image/jpeg" };
        foreach (var fmt in rawFormats)
        {
            if (TryGetRawBytes(dataObj, fmt, out var rawBytes) && rawBytes.Length >= 16)
            {
                var res = await _library.ImportBytesAsync(rawBytes, source);
                if (res.Success)
                {
                    results.Add(res);
                    return results;
                }
            }
        }

        // 4. Fallback: WPF BitmapSource (CF_DIB / Bitmap) -> PNG
        var bmp = TryGetBitmapSource(dataObj);
        if (bmp != null)
        {
            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                var res = await _library.ImportBytesAsync(ms.ToArray(), source);
                if (res.Success)
                    results.Add(res);
            }
            catch { }
        }

        return results;
    }

    private static async Task<System.Windows.IDataObject?> GetClipboardDataObjectWithRetryAsync()
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                return System.Windows.Clipboard.GetDataObject();
            }
            catch
            {
                await Task.Delay(50);
            }
        }
        return null;
    }

    private static bool IsWeChatProcess(string? procName) =>
        procName != null && WeChatProcessNames.Any(p => procName.Equals(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsSelfProcess(string? procName) =>
        procName != null && procName.Equals("WQStickerBridge", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsWeChatPathHint(System.Windows.IDataObject dataObj)
    {
        if (TryGetFileDropList(dataObj, out var files))
        {
            if (files.Any(f => f.Contains("WeChat", StringComparison.OrdinalIgnoreCase) ||
                               f.Contains("xwechat", StringComparison.OrdinalIgnoreCase) ||
                               f.Contains("CustomEmotion", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        if (TryGetHtml(dataObj, out var html) && !string.IsNullOrEmpty(html))
        {
            if (html.Contains("WeChat", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("xwechat", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool TryGetFileDropList(System.Windows.IDataObject dataObj, out string[] files)
    {
        files = Array.Empty<string>();
        try
        {
            if (dataObj.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                if (dataObj.GetData(System.Windows.DataFormats.FileDrop) is string[] arr && arr.Length > 0)
                {
                    files = arr;
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool TryGetHtml(System.Windows.IDataObject dataObj, out string html)
    {
        html = string.Empty;
        try
        {
            if (dataObj.GetDataPresent(System.Windows.DataFormats.Html))
            {
                if (dataObj.GetData(System.Windows.DataFormats.Html) is string s)
                {
                    html = s;
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool TryGetRawBytes(System.Windows.IDataObject dataObj, string format, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        try
        {
            if (!dataObj.GetDataPresent(format))
                return false;

            var data = dataObj.GetData(format);
            if (data is MemoryStream ms)
            {
                bytes = ms.ToArray();
                return bytes.Length > 0;
            }
            if (data is Stream stream)
            {
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                bytes = copy.ToArray();
                return bytes.Length > 0;
            }
            if (data is byte[] arr)
            {
                bytes = arr;
                return bytes.Length > 0;
            }
        }
        catch { }
        return false;
    }

    private static BitmapSource? TryGetBitmapSource(System.Windows.IDataObject dataObj)
    {
        try
        {
            if (dataObj.GetDataPresent(System.Windows.DataFormats.Bitmap))
            {
                if (dataObj.GetData(System.Windows.DataFormats.Bitmap) is BitmapSource bs)
                    return bs;
            }
            if (System.Windows.Clipboard.ContainsImage())
                return System.Windows.Clipboard.GetImage();
        }
        catch { }
        return null;
    }
}
