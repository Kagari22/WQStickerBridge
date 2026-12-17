using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;

namespace WQStickerBridge.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ObservableCollection<string> _folders;

    public bool RescanRequested { get; private set; }
    public bool ScanDuplicatesRequested { get; private set; }

    public SettingsWindow(AppSettings settings, WeChatEnvironmentInfo envInfo)
    {
        InitializeComponent();
        _settings = settings;

        AutoCaptureCheck.IsChecked = settings.AutoCaptureClipboard;
        WeChatOnlyCheck.IsChecked = settings.ClipboardFilter == ClipboardFilterMode.WeChatOnly;
        AutoRewriteCheck.IsChecked = settings.AutoRewriteClipboardForQQ;
        AutoPasteDoubleClickCheck.IsChecked = settings.AutoPasteOnDoubleClick;
        SmartDedupCheck.IsChecked = settings.SmartDedupEnabled;
        DedupThresholdSlider.Value = Math.Clamp(settings.SmartDedupThreshold, 78, 96);
        AlwaysPlayGifCheck.IsChecked = settings.GifPlayback == GifPlaybackMode.AlwaysPlay;
        MinimizeToTrayCheck.IsChecked = settings.MinimizeToTrayOnClose;
        TileSizeSlider.Value = Math.Clamp(settings.TileSize, 72, 132);
        OpacitySlider.Value = Math.Clamp(settings.WindowOpacity, 0.65, 1.0);
        UpdateSliderLabels();

        EnvInfoText.Text = envInfo.Summary;

        _folders = new ObservableCollection<string>(
            settings.WatchedFolders
                .Concat(envInfo.WeChat3EmotionFolders)
                .Distinct(StringComparer.OrdinalIgnoreCase));
        FoldersList.ItemsSource = _folders;
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded)
            UpdateSliderLabels();
    }

    private void UpdateSliderLabels()
    {
        TileSizeText.Text = $"{(int)TileSizeSlider.Value} px";
        OpacityText.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";
        DedupThresholdText.Text = $"{(int)DedupThresholdSlider.Value}%";
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var picked = FolderPicker.PickFolder("选择要监控同步的表情包文件夹（支持微信 CustomEmotion 或任意图片目录）");
        if (!string.IsNullOrWhiteSpace(picked) && !_folders.Contains(picked, StringComparer.OrdinalIgnoreCase))
        {
            _folders.Add(picked);
        }
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (FoldersList.SelectedItem is string sel)
        {
            _folders.Remove(sel);
        }
    }

    private void OnScanDuplicatesClick(object sender, RoutedEventArgs e)
    {
        ApplyToSettings();
        ScanDuplicatesRequested = true;
        DialogResult = true;
        Close();
    }

    private void OnRescanClick(object sender, RoutedEventArgs e)
    {
        ApplyToSettings();
        RescanRequested = true;
        DialogResult = true;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        ApplyToSettings();
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ApplyToSettings()
    {
        _settings.AutoCaptureClipboard = AutoCaptureCheck.IsChecked == true;
        _settings.ClipboardFilter = WeChatOnlyCheck.IsChecked == true
            ? ClipboardFilterMode.WeChatOnly
            : ClipboardFilterMode.AllApps;
        _settings.AutoRewriteClipboardForQQ = AutoRewriteCheck.IsChecked == true;
        _settings.AutoPasteOnDoubleClick = AutoPasteDoubleClickCheck.IsChecked == true;
        _settings.SmartDedupEnabled = SmartDedupCheck.IsChecked == true;
        _settings.SmartDedupThreshold = DedupThresholdSlider.Value;
        _settings.GifPlayback = AlwaysPlayGifCheck.IsChecked == true
            ? GifPlaybackMode.AlwaysPlay
            : GifPlaybackMode.HoverOnly;
        _settings.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;
        _settings.TileSize = TileSizeSlider.Value;
        _settings.WindowOpacity = OpacitySlider.Value;
        _settings.WatchedFolders = _folders.ToList();
    }
}
