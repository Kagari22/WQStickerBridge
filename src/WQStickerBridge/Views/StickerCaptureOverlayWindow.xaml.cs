using System;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WQStickerBridge.Services;

namespace WQStickerBridge.Views;

public enum CaptureOverlayAction
{
    Cancelled,
    StaticPng,
    RecordGif
}

public partial class StickerCaptureOverlayWindow : Window
{
    private readonly Rectangle _virtualScreenPhysical;
    private readonly Bitmap _frozenBitmap;

    private bool _isDraggingBox;
    private bool _hasLockedSelection;
    private System.Windows.Point _dragStartDip;
    private Rect _currentDipRect = Rect.Empty;
    private DateTime _lastHoverDetectUtc = DateTime.MinValue;

    public CaptureOverlayAction SelectedAction { get; private set; } = CaptureOverlayAction.Cancelled;
    public Rectangle SelectedPhysicalRect { get; private set; } = Rectangle.Empty;
    public byte[]? CapturedStaticPngBytes { get; private set; }

    public StickerCaptureOverlayWindow()
    {
        InitializeComponent();

        _virtualScreenPhysical = System.Windows.Forms.SystemInformation.VirtualScreen;
        _frozenBitmap = ScreenCaptureHelper.CaptureRect(_virtualScreenPhysical);

        // Cover full virtual screen in WPF DIPs
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        using var ms = new MemoryStream(ScreenCaptureHelper.BitmapToPngBytes(_frozenBitmap));
        var bmpImg = new BitmapImage();
        bmpImg.BeginInit();
        bmpImg.CacheOption = BitmapCacheOption.OnLoad;
        bmpImg.StreamSource = ms;
        bmpImg.EndInit();
        bmpImg.Freeze();
        ScreenBackground.Source = bmpImg;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Helpers.NativeMethods.ExcludeFromScreenCapture(hwnd);
        };

        Loaded += (_, _) =>
        {
            Canvas.SetLeft(TopHint, Math.Max(20, (ActualWidth - TopHint.ActualWidth) / 2));
            UpdateDimGeometry(Rect.Empty);
            Focus();
        };

        Closed += (_, _) =>
        {
            try { _frozenBitmap.Dispose(); } catch { }
        };
    }

    private double ScaleX => ActualWidth > 0 ? _frozenBitmap.Width / ActualWidth : 1.0;
    private double ScaleY => ActualHeight > 0 ? _frozenBitmap.Height / ActualHeight : 1.0;

    private void OnOverlayKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SelectedAction = CaptureOverlayAction.Cancelled;
            Close();
        }
        else if (e.Key == Key.Enter && _hasLockedSelection)
        {
            FinishStaticCapture();
        }
    }

    private void OnCanvasRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_hasLockedSelection)
        {
            ResetSelection();
        }
        else
        {
            SelectedAction = CaptureOverlayAction.Cancelled;
            Close();
        }
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideToolbar(e.OriginalSource as DependencyObject))
            return;

        if (_hasLockedSelection)
        {
            // Starting a new box resets previous lock
            ResetSelection();
        }

        _dragStartDip = e.GetPosition(OverlayCanvas);
        _isDraggingBox = true;
        ActionToolbar.Visibility = Visibility.Collapsed;
        OverlayCanvas.CaptureMouse();
    }

    private void OnCanvasMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(OverlayCanvas);

        if (_isDraggingBox)
        {
            double x = Math.Min(_dragStartDip.X, pos.X);
            double y = Math.Min(_dragStartDip.Y, pos.Y);
            double w = Math.Abs(pos.X - _dragStartDip.X);
            double h = Math.Abs(pos.Y - _dragStartDip.Y);

            if (w >= 12 && h >= 12)
            {
                SetSelectionDipRect(new Rect(x, y, w, h));
            }
            return;
        }

        if (_hasLockedSelection)
            return;

        // Live smart hover auto-detection (throttled to ~25Hz for buttery smoothness)
        var now = DateTime.UtcNow;
        if ((now - _lastHoverDetectUtc).TotalMilliseconds < 40)
            return;
        _lastHoverDetectUtc = now;

        int bx = Math.Clamp((int)Math.Round(pos.X * ScaleX), 0, _frozenBitmap.Width - 1);
        int by = Math.Clamp((int)Math.Round(pos.Y * ScaleY), 0, _frozenBitmap.Height - 1);

        var detected = SmartStickerDetector.DetectInBitmap(_frozenBitmap, bx, by);
        var dipRect = new Rect(
            detected.Left / ScaleX,
            detected.Top / ScaleY,
            detected.Width / ScaleX,
            detected.Height / ScaleY);

        SetSelectionDipRect(dipRect);
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingBox) return;

        _isDraggingBox = false;
        OverlayCanvas.ReleaseMouseCapture();

        var endPos = e.GetPosition(OverlayCanvas);
        double dx = Math.Abs(endPos.X - _dragStartDip.X);
        double dy = Math.Abs(endPos.Y - _dragStartDip.Y);

        // If user clicked (didn't drag a manual box), lock onto smart-detected sticker at click point!
        if (dx < 8 && dy < 8)
        {
            int bx = Math.Clamp((int)Math.Round(endPos.X * ScaleX), 0, _frozenBitmap.Width - 1);
            int by = Math.Clamp((int)Math.Round(endPos.Y * ScaleY), 0, _frozenBitmap.Height - 1);
            var detected = SmartStickerDetector.DetectInBitmap(_frozenBitmap, bx, by);
            SetSelectionDipRect(new Rect(
                detected.Left / ScaleX,
                detected.Top / ScaleY,
                detected.Width / ScaleX,
                detected.Height / ScaleY));
        }

        if (!_currentDipRect.IsEmpty && _currentDipRect.Width >= 16 && _currentDipRect.Height >= 16)
        {
            _hasLockedSelection = true;
            ShowActionToolbar(_currentDipRect);
        }
    }

    private void SetSelectionDipRect(Rect r)
    {
        _currentDipRect = r;
        SelectionBorder.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionBorder, r.Left);
        Canvas.SetTop(SelectionBorder, r.Top);
        SelectionBorder.Width = Math.Max(1, r.Width);
        SelectionBorder.Height = Math.Max(1, r.Height);

        int pw = Math.Max(1, (int)Math.Round(r.Width * ScaleX));
        int ph = Math.Max(1, (int)Math.Round(r.Height * ScaleY));
        SizeBadgeText.Text = $"{pw} × {ph}";
        SizeBadge.Visibility = Visibility.Visible;
        Canvas.SetLeft(SizeBadge, r.Left);
        Canvas.SetTop(SizeBadge, Math.Max(4, r.Top - 24));

        UpdateDimGeometry(r);
    }

    private void UpdateDimGeometry(Rect hole)
    {
        var full = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        if (hole.IsEmpty)
        {
            DimOverlay.Data = full;
            return;
        }

        var cut = new RectangleGeometry(hole);
        DimOverlay.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, cut);
    }

    private void ShowActionToolbar(Rect selection)
    {
        ActionToolbar.Visibility = Visibility.Visible;
        ActionToolbar.UpdateLayout();

        double tbW = ActionToolbar.ActualWidth > 0 ? ActionToolbar.ActualWidth : 310;
        double tbH = ActionToolbar.ActualHeight > 0 ? ActionToolbar.ActualHeight : 42;

        double left = Math.Clamp(selection.Left, 12, Math.Max(12, ActualWidth - tbW - 12));
        double top = selection.Bottom + 10;
        if (top + tbH > ActualHeight - 12)
            top = Math.Max(12, selection.Top - tbH - 10);

        Canvas.SetLeft(ActionToolbar, left);
        Canvas.SetTop(ActionToolbar, top);
    }

    private void ResetSelection()
    {
        _hasLockedSelection = false;
        _currentDipRect = Rect.Empty;
        ActionToolbar.Visibility = Visibility.Collapsed;
        SelectionBorder.Visibility = Visibility.Collapsed;
        SizeBadge.Visibility = Visibility.Collapsed;
        UpdateDimGeometry(Rect.Empty);
    }

    private Rectangle GetSelectedBitmapRect()
    {
        int x = Math.Clamp((int)Math.Round(_currentDipRect.Left * ScaleX), 0, _frozenBitmap.Width - 1);
        int y = Math.Clamp((int)Math.Round(_currentDipRect.Top * ScaleY), 0, _frozenBitmap.Height - 1);
        int w = Math.Clamp((int)Math.Round(_currentDipRect.Width * ScaleX), 1, _frozenBitmap.Width - x);
        int h = Math.Clamp((int)Math.Round(_currentDipRect.Height * ScaleY), 1, _frozenBitmap.Height - y);
        return new Rectangle(x, y, w, h);
    }

    private void FinishStaticCapture()
    {
        if (_currentDipRect.IsEmpty) return;

        var bmpRect = GetSelectedBitmapRect();
        SelectedPhysicalRect = new Rectangle(
            _virtualScreenPhysical.Left + bmpRect.Left,
            _virtualScreenPhysical.Top + bmpRect.Top,
            bmpRect.Width,
            bmpRect.Height);

        using var cropped = _frozenBitmap.Clone(bmpRect, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        CapturedStaticPngBytes = ScreenCaptureHelper.BitmapToPngBytes(cropped);
        SelectedAction = CaptureOverlayAction.StaticPng;
        Close();
    }

    private void OnCaptureStaticClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        FinishStaticCapture();
    }

    private void OnRecordGifClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_currentDipRect.IsEmpty) return;

        var bmpRect = GetSelectedBitmapRect();
        SelectedPhysicalRect = new Rectangle(
            _virtualScreenPhysical.Left + bmpRect.Left,
            _virtualScreenPhysical.Top + bmpRect.Top,
            bmpRect.Width,
            bmpRect.Height);
        SelectedAction = CaptureOverlayAction.RecordGif;
        Close();
    }

    private void OnReselectClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ResetSelection();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        SelectedAction = CaptureOverlayAction.Cancelled;
        Close();
    }

    private bool IsInsideToolbar(DependencyObject? source)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, ActionToolbar))
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }
}
