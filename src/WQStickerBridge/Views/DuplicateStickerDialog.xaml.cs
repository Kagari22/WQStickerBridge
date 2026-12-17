using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using WQStickerBridge.Models;
using WQStickerBridge.Services;
using XamlAnimatedGif;

namespace WQStickerBridge.Views;

public enum DuplicateResolution
{
    KeepExisting,    // Discard incoming / delete newer duplicate
    ReplaceExisting, // Replace existing with incoming / delete older duplicate
    KeepBoth,        // Keep both stickers
    StopScan         // Cancel remaining library cleanup scan
}

public partial class DuplicateStickerDialog : Window
{
    private MemoryStream? _leftStream;
    private MemoryStream? _rightStream;

    public DuplicateResolution Resolution { get; private set; } = DuplicateResolution.KeepExisting;

    /// <summary>
    /// Mode 1: Real-time prompt when importing a new sticker that matches an existing one.
    /// </summary>
    public DuplicateStickerDialog(StickerItem existing, PreparedStickerImport incoming, double similarityPercent, bool isExactHash)
    {
        InitializeComponent();

        SimilarityBadgeText.Text = isExactHash ? "完全相同 100%" : $"相似度 {similarityPercent:F0}%";
        TitleText.Text = isExactHash
            ? "表情库中已存在完全相同的表情包"
            : "检测到新表情与已有表情高度相似，是否去重？";

        LeftHeader.Text = "库中已有表情";
        RightHeader.Text = "即将新增的表情";

        if (File.Exists(existing.FilePath))
            LoadPreview(File.ReadAllBytes(existing.FilePath), existing.IsAnimated, LeftStaticImg, LeftGifImg, ref _leftStream);

        LoadPreview(incoming.Converted.QQReadyBytes, incoming.Converted.IsAnimated, RightStaticImg, RightGifImg, ref _rightStream);

        LeftMetaText.Text = $"{existing.Format} · {existing.Width}×{existing.Height} · {existing.FileSizeText}\n「{existing.DisplayName}」";
        RightMetaText.Text = $"{incoming.Converted.FormatLabel} · {incoming.Converted.Width}×{incoming.Converted.Height} · {FormatSize(incoming.Converted.QQReadyBytes.Length)}\n「{incoming.DisplayName}」";

        if (isExactHash)
        {
            ReplaceBtn.Visibility = Visibility.Collapsed;
            KeepBothBtn.Visibility = Visibility.Collapsed;
            KeepExistingBtn.Content = "✓ 知道了（直接置顶复用）";
        }

        Closed += (_, _) => DisposeStreams();
    }

    /// <summary>
    /// Mode 2: Retroactive library cleanup prompt comparing two already-saved similar stickers.
    /// </summary>
    public DuplicateStickerDialog(StickerItem older, StickerItem newer, double similarityPercent, int currentIndex, int totalCount)
    {
        InitializeComponent();

        Title = $"清理相似表情 ({currentIndex}/{totalCount}) - WQ表情桥";
        SimilarityBadgeText.Text = $"相似度 {similarityPercent:F0}%";
        TitleText.Text = $"发现库内第 {currentIndex}/{totalCount} 组高度相似表情";
        SubtitleText.Text = "选择要保留的表情（另一张将从表情库移除），或跳过保留两张";

        LeftHeader.Text = $"较早添加 ({older.AddedAt:MM-dd HH:mm})";
        RightHeader.Text = $"较新添加 ({newer.AddedAt:MM-dd HH:mm})";

        if (File.Exists(older.FilePath))
            LoadPreview(File.ReadAllBytes(older.FilePath), older.IsAnimated, LeftStaticImg, LeftGifImg, ref _leftStream);
        if (File.Exists(newer.FilePath))
            LoadPreview(File.ReadAllBytes(newer.FilePath), newer.IsAnimated, RightStaticImg, RightGifImg, ref _rightStream);

        LeftMetaText.Text = $"{older.Format} · {older.Width}×{older.Height} · {older.FileSizeText}\n「{older.DisplayName}」";
        RightMetaText.Text = $"{newer.Format} · {newer.Width}×{newer.Height} · {newer.FileSizeText}\n「{newer.DisplayName}」";

        KeepExistingBtn.Content = "✓ 保留左侧（删右侧）";
        ReplaceBtn.Content = "✓ 保留右侧（删左侧）";
        KeepBothBtn.Content = "跳过（都保留）";

        Closed += (_, _) => DisposeStreams();
    }

    private static void LoadPreview(
        byte[] bytes,
        bool isAnimated,
        System.Windows.Controls.Image staticImg,
        System.Windows.Controls.Image gifImg,
        ref MemoryStream? gifStreamField)
    {
        try
        {
            if (isAnimated)
            {
                gifStreamField = new MemoryStream(bytes);
                staticImg.Visibility = Visibility.Collapsed;
                gifImg.Visibility = Visibility.Visible;
                AnimationBehavior.SetSourceStream(gifImg, gifStreamField);
            }
            else
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                staticImg.Source = bmp;
                staticImg.Visibility = Visibility.Visible;
                gifImg.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    private void DisposeStreams()
    {
        try { AnimationBehavior.SetSourceStream(LeftGifImg, null); } catch { }
        try { AnimationBehavior.SetSourceStream(RightGifImg, null); } catch { }
        try { _leftStream?.Dispose(); } catch { }
        try { _rightStream?.Dispose(); } catch { }
        _leftStream = null;
        _rightStream = null;
    }

    private static string FormatSize(long size) => size switch
    {
        < 1024 => $"{size} B",
        < 1024 * 1024 => $"{size / 1024.0:F1} KB",
        _ => $"{size / (1024.0 * 1024.0):F2} MB"
    };

    private void OnKeepExistingClick(object sender, RoutedEventArgs e)
    {
        Resolution = DuplicateResolution.KeepExisting;
        DialogResult = true;
        Close();
    }

    private void OnReplaceExistingClick(object sender, RoutedEventArgs e)
    {
        Resolution = DuplicateResolution.ReplaceExisting;
        DialogResult = true;
        Close();
    }

    private void OnKeepBothClick(object sender, RoutedEventArgs e)
    {
        Resolution = DuplicateResolution.KeepBoth;
        DialogResult = true;
        Close();
    }
}
