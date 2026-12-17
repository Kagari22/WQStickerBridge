using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;
using WQStickerBridge.Services;
using XamlAnimatedGif;

namespace WQStickerBridge.Controls;

public partial class StickerTileControl : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty StickerProperty =
        DependencyProperty.Register(nameof(Sticker), typeof(StickerItem), typeof(StickerTileControl),
            new PropertyMetadata(null, OnStickerChanged));

    public static readonly DependencyProperty AlwaysPlayGifProperty =
        DependencyProperty.Register(nameof(AlwaysPlayGif), typeof(bool), typeof(StickerTileControl),
            new PropertyMetadata(false, OnAlwaysPlayChanged));

    public static readonly DependencyProperty TileSizeProperty =
        DependencyProperty.Register(nameof(TileSize), typeof(double), typeof(StickerTileControl),
            new PropertyMetadata(92.0, OnTileSizeChanged));

    private System.Windows.Point _dragStartPoint;
    private bool _isMouseDown;
    private bool _isDragging;
    private MemoryStream? _gifStream;

    public event Action<StickerItem>? StickerDragged;
    public event Action<string, StickerItem, bool>? ReorderRequested; // draggedId, targetSticker, placeAfter
    public event Action<StickerItem>? MoveToFrontRequested;
    public event Action<StickerItem, int>? MoveStepRequested;
    public event Action<StickerItem>? OpenViewerRequested;
    public event Action<StickerItem>? QuickCopyRequested;
    public event Action<StickerItem>? FavoriteToggleRequested;
    public event Action<StickerItem>? EditRequested;
    public event Action<StickerItem>? OpenLocationRequested;
    public event Action<StickerItem>? DeleteRequested;

    public StickerItem? Sticker
    {
        get => (StickerItem?)GetValue(StickerProperty);
        set => SetValue(StickerProperty, value);
    }

    public bool AlwaysPlayGif
    {
        get => (bool)GetValue(AlwaysPlayGifProperty);
        set => SetValue(AlwaysPlayGifProperty, value);
    }

    public double TileSize
    {
        get => (double)GetValue(TileSizeProperty);
        set => SetValue(TileSizeProperty, value);
    }

    public StickerTileControl()
    {
        InitializeComponent();
        Width = TileSize;
        Height = TileSize;
        Unloaded += (_, _) => StopGifAnimation();
    }

    private static void OnStickerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StickerTileControl tile)
            tile.BindSticker();
    }

    private static void OnAlwaysPlayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StickerTileControl tile)
            tile.UpdateGifPlayback(tile.IsMouseOver);
    }

    private static void OnTileSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StickerTileControl tile && e.NewValue is double sz)
        {
            tile.Width = sz;
            tile.Height = sz;
        }
    }

    private void BindSticker()
    {
        StopGifAnimation();

        var item = Sticker;
        if (item == null)
        {
            ThumbImage.Source = null;
            return;
        }

        string previewPath = File.Exists(item.ThumbnailPath) ? item.ThumbnailPath : item.FilePath;
        ThumbImage.Source = BitmapLoader.LoadUnlocked(previewPath, 180);

        GifBadge.Visibility = item.IsAnimated ? Visibility.Visible : Visibility.Collapsed;
        CaptionText.Text = string.IsNullOrWhiteSpace(item.DisplayName) ? "按住拖进QQ" : item.DisplayName;
        ToolTip = $"{item.DisplayName}\n格式: {item.Format} ({item.Width}×{item.Height}) · {item.FileSizeText}\n来源: {item.SourceBadge}\n\n提示: 拖出到 QQ 聊天框即可发送；拖到其他表情上可调整顺序；双击看原图；右键可移到最前";

        UpdateFavoriteVisual();
        UpdateGifPlayback(IsMouseOver);
    }

    public void UpdateFavoriteVisual()
    {
        bool fav = Sticker?.IsFavorite == true;
        FavoriteIcon.Text = fav ? "★" : "☆";
        FavoriteBtn.Opacity = fav || IsMouseOver ? 1.0 : 0.0;
        FavoriteMenuItem.Header = fav ? "☆ 取消收藏" : "⭐ 收藏置顶";
    }

    private void UpdateGifPlayback(bool isHovering)
    {
        var item = Sticker;
        if (item == null || !item.IsAnimated || !File.Exists(item.FilePath))
        {
            StopGifAnimation();
            return;
        }

        bool shouldPlay = AlwaysPlayGif || isHovering;
        if (shouldPlay)
        {
            StartGifAnimation(item.FilePath);
        }
        else
        {
            StopGifAnimation();
        }
    }

    private void StartGifAnimation(string gifPath)
    {
        if (_gifStream != null) return;

        try
        {
            byte[] bytes = File.ReadAllBytes(gifPath);
            _gifStream = new MemoryStream(bytes);
            AnimatedImage.Visibility = Visibility.Visible;
            ThumbImage.Visibility = Visibility.Hidden;
            AnimationBehavior.SetSourceStream(AnimatedImage, _gifStream);
        }
        catch
        {
            StopGifAnimation();
        }
    }

    private void StopGifAnimation()
    {
        try
        {
            AnimationBehavior.SetSourceStream(AnimatedImage, null);
        }
        catch { }

        AnimatedImage.Visibility = Visibility.Collapsed;
        ThumbImage.Visibility = Visibility.Visible;

        if (_gifStream != null)
        {
            try { _gifStream.Dispose(); } catch { }
            _gifStream = null;
        }
    }

    private void OnTileMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        CardBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 183, 245));
        CardBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 40, 51));
        CardScale.ScaleX = 1.03;
        CardScale.ScaleY = 1.03;
        DragHintOverlay.Opacity = 1.0;
        FavoriteBtn.Opacity = 1.0;
        UpdateGifPlayback(true);
    }

    private void OnTileMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isMouseDown = false;
        CardBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 48, 60));
        CardBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 33, 41));
        CardScale.ScaleX = 1.0;
        CardScale.ScaleY = 1.0;
        DragHintOverlay.Opacity = 0.0;
        FavoriteBtn.Opacity = Sticker?.IsFavorite == true ? 1.0 : 0.0;
        UpdateGifPlayback(false);
    }

    private void OnTilePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Do not start drag if user clicked the favorite star button
        if (IsClickInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (e.ClickCount == 2 && Sticker != null)
        {
            _isMouseDown = false;
            OpenViewerRequested?.Invoke(Sticker);
            e.Handled = true;
            return;
        }

        _dragStartPoint = e.GetPosition(this);
        _isMouseDown = true;
    }

    private void OnTilePreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isMouseDown || _isDragging || e.LeftButton != MouseButtonState.Pressed || Sticker == null)
            return;

        var current = e.GetPosition(this);
        var diff = current - _dragStartPoint;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            _isMouseDown = false;
            _isDragging = true;

            try
            {
                var effect = DragDropService.StartDragToQQ(this, Sticker);
                if (effect != System.Windows.DragDropEffects.None && !DragDropService.LastDragWasInternalReorder)
                {
                    StickerDragged?.Invoke(Sticker);
                }
            }
            finally
            {
                _isDragging = false;
            }
        }
    }

    private void OnTilePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isMouseDown = false;
    }

    private static bool IsClickInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Button)
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnFavoriteButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Sticker != null)
        {
            FavoriteToggleRequested?.Invoke(Sticker);
            UpdateFavoriteVisual();
        }
    }

    private void OnTileDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (Sticker == null) return;

        string? draggedId = DragDropService.GetInternalDraggedStickerId(e.Data);
        if (string.IsNullOrEmpty(draggedId))
            return; // Let external file drops bubble up to MainWindow!

        e.Handled = true;
        if (draggedId.Equals(Sticker.Id, StringComparison.OrdinalIgnoreCase))
        {
            HideDropIndicators();
            e.Effects = System.Windows.DragDropEffects.None;
            return;
        }

        var pos = e.GetPosition(this);
        bool after = pos.X >= ActualWidth * 0.5;
        LeftDropIndicator.Visibility = after ? Visibility.Collapsed : Visibility.Visible;
        RightDropIndicator.Visibility = after ? Visibility.Visible : Visibility.Collapsed;
        e.Effects = System.Windows.DragDropEffects.Copy;
    }

    private void OnTileDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        HideDropIndicators();
    }

    private void OnTileDrop(object sender, System.Windows.DragEventArgs e)
    {
        HideDropIndicators();
        if (Sticker == null) return;

        string? draggedId = DragDropService.GetInternalDraggedStickerId(e.Data);
        if (string.IsNullOrEmpty(draggedId))
            return; // External file drop bubbles to MainWindow

        e.Handled = true;
        if (draggedId.Equals(Sticker.Id, StringComparison.OrdinalIgnoreCase))
            return;

        bool after = e.GetPosition(this).X >= ActualWidth * 0.5;
        DragDropService.LastDragWasInternalReorder = true;
        ReorderRequested?.Invoke(draggedId, Sticker, after);
    }

    private void HideDropIndicators()
    {
        LeftDropIndicator.Visibility = Visibility.Collapsed;
        RightDropIndicator.Visibility = Visibility.Collapsed;
    }

    private void OnMenuMoveToFrontClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) MoveToFrontRequested?.Invoke(Sticker);
    }

    private void OnMenuMovePrevClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) MoveStepRequested?.Invoke(Sticker, -1);
    }

    private void OnMenuMoveNextClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) MoveStepRequested?.Invoke(Sticker, +1);
    }

    private void OnMenuOpenViewerClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) OpenViewerRequested?.Invoke(Sticker);
    }

    private void OnMenuCopyClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) QuickCopyRequested?.Invoke(Sticker);
    }

    private void OnMenuFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null)
        {
            FavoriteToggleRequested?.Invoke(Sticker);
            UpdateFavoriteVisual();
        }
    }

    private void OnMenuEditClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) EditRequested?.Invoke(Sticker);
    }

    private void OnMenuOpenLocationClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) OpenLocationRequested?.Invoke(Sticker);
    }

    private void OnMenuDeleteClick(object sender, RoutedEventArgs e)
    {
        if (Sticker != null) DeleteRequested?.Invoke(Sticker);
    }
}
