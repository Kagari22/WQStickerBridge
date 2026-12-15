using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WQStickerBridge.Services;

namespace WQStickerBridge.Views;

public partial class GifLoopEditorWindow : Window
{
    private readonly IReadOnlyList<CapturedGifFrame> _frames;
    private readonly List<BitmapImage> _wpfFrames = new();
    private readonly List<BitmapImage> _thumbFrames = new();
    private readonly List<Border> _filmstripBorders = new();
    private readonly List<(LoopCandidate Candidate, Border ChipBorder)> _candidateChips = new();
    private readonly LoopDetectionResult _autoDetection;
    private readonly DispatcherTimer _playTimer;

    private int _startIndex;
    private int _endIndex;
    private int _currentPlayIndex;
    private double _speedMultiplier = 1.0;
    private bool _isPlaying = true;
    private bool _suppressSliderEvent;
    private bool _suppressTimelineScrollSync;

    public byte[]? ExportedBytes { get; private set; }
    public bool ExportedIsAnimated { get; private set; }
    public int ExportedFrameCount { get; private set; }

    public GifLoopEditorWindow(IReadOnlyList<CapturedGifFrame> frames, LoopDetectionResult autoDetection)
    {
        InitializeComponent();
        _frames = frames;
        _autoDetection = autoDetection;

        // Decode full preview frames + lightweight 64px filmstrip thumbnails for instant 250+ frame scrolling
        foreach (var frame in frames)
        {
            using (var ms = new MemoryStream(frame.PngBytes))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                _wpfFrames.Add(bmp);
            }

            using (var msThumb = new MemoryStream(frame.PngBytes))
            {
                var thumb = new BitmapImage();
                thumb.BeginInit();
                thumb.CacheOption = BitmapCacheOption.OnLoad;
                thumb.DecodePixelWidth = 64;
                thumb.StreamSource = msThumb;
                thumb.EndInit();
                thumb.Freeze();
                _thumbFrames.Add(thumb);
            }
        }

        _playTimer = new DispatcherTimer(DispatcherPriority.Render);
        _playTimer.Tick += OnPlayTick;

        BuildFilmstrip();
        BuildCandidateChips();
        TotalFramesHint.Text = $"共 {_frames.Count} 帧";
        ApplyDetectionBanner(autoDetection);

        _suppressSliderEvent = true;
        StartSlider.Minimum = 0;
        StartSlider.Maximum = Math.Max(0, _frames.Count - 1);
        EndSlider.Minimum = 0;
        EndSlider.Maximum = Math.Max(0, _frames.Count - 1);
        _suppressSliderEvent = false;

        SetRange(autoDetection.StartIndex, autoDetection.EndIndex);
        StartPlayback();

        Closed += (_, _) => _playTimer.Stop();
    }

    private void ApplyDetectionBanner(LoopDetectionResult res)
    {
        DetectionText.Text = res.FoundCleanLoop ? $"✨ {res.Summary}" : $"⚠️ {res.Summary}";
        DetectionBanner.Background = new SolidColorBrush(res.FoundCleanLoop
            ? System.Windows.Media.Color.FromRgb(21, 43, 34)
            : System.Windows.Media.Color.FromRgb(46, 35, 22));
        DetectionBanner.BorderBrush = new SolidColorBrush(res.FoundCleanLoop
            ? System.Windows.Media.Color.FromRgb(31, 89, 63)
            : System.Windows.Media.Color.FromRgb(110, 76, 34));
        DetectionText.Foreground = new SolidColorBrush(res.FoundCleanLoop
            ? System.Windows.Media.Color.FromRgb(184, 243, 212)
            : System.Windows.Media.Color.FromRgb(255, 214, 153));
    }

    private void BuildCandidateChips()
    {
        CandidateChipsPanel.Children.Clear();
        _candidateChips.Clear();

        var cands = _autoDetection.Candidates;
        if (cands == null || cands.Count == 0)
        {
            CandidatesBar.Visibility = Visibility.Collapsed;
            return;
        }

        CandidatesBar.Visibility = Visibility.Visible;

        foreach (var cand in cands)
        {
            string tag = cand.Strategy switch
            {
                "Periodic" => "周期无缝",
                "FromStart" => "从第1帧起",
                "ActionLead" => "动作前置",
                "AltPhase" => "备选相位",
                "CompleteAction" => "完整动作",
                _ => "全长"
            };
            string title = cand.Rank == 1 ? $"★ 推荐 · {tag}" : $"方案 {cand.Rank} · {tag}";
            string sub = $"{cand.StartIndex + 1}→{cand.EndIndex + 1}帧 ({cand.DurationSec:F2}s) · 衔接{cand.SeamMatchPercent:F0}% · 动作{cand.ActionCoveragePercent:F0}%";

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = cand.Rank == 1
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(138, 244, 188))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 232, 248))
            });
            sp.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 162, 188)),
                Margin = new Thickness(0, 2, 0, 0)
            });

            var chip = new Border
            {
                Child = sp,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 34, 44)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 55, 72)),
                BorderThickness = new Thickness(1.3),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 7, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = cand.Description
            };

            var captured = cand;
            chip.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SetRange(captured.StartIndex, captured.EndIndex);
                _currentPlayIndex = captured.StartIndex;
                ScrollFrameIntoView(captured.StartIndex);
                RenderCurrentFrame(false);
                if (!_isPlaying) StartPlayback();
            };

            _candidateChips.Add((cand, chip));
            CandidateChipsPanel.Children.Add(chip);
        }
    }

    private void UpdateCandidateChipHighlights()
    {
        foreach (var (cand, chip) in _candidateChips)
        {
            bool active = cand.StartIndex == _startIndex && cand.EndIndex == _endIndex;
            chip.Background = new SolidColorBrush(active
                ? System.Windows.Media.Color.FromRgb(20, 52, 46)
                : System.Windows.Media.Color.FromRgb(28, 34, 44));
            chip.BorderBrush = new SolidColorBrush(active
                ? System.Windows.Media.Color.FromRgb(7, 193, 96)
                : System.Windows.Media.Color.FromRgb(45, 55, 72));
        }
    }

    private void BuildFilmstrip()
    {
        FilmstripPanel.Children.Clear();
        _filmstripBorders.Clear();

        for (int i = 0; i < _thumbFrames.Count; i++)
        {
            int idx = i;
            var img = new System.Windows.Controls.Image
            {
                Source = _thumbFrames[i],
                Width = 42,
                Height = 42,
                Stretch = Stretch.UniformToFill
            };

            var num = new TextBlock
            {
                Text = (i + 1).ToString(),
                FontSize = 9,
                Foreground = System.Windows.Media.Brushes.White,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(165, 10, 14, 20)),
                Padding = new Thickness(3, 0, 3, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            var grid = new Grid();
            grid.Children.Add(img);
            grid.Children.Add(num);

            var border = new Border
            {
                Child = grid,
                Width = 46,
                Height = 46,
                Margin = new Thickness(2, 0, 2, 0),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(2),
                BorderBrush = System.Windows.Media.Brushes.Transparent,
                ClipToBounds = true,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"第 {i + 1} 帧\n左键：设为起始帧\n右键：设为结束帧"
            };

            border.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SetRange(idx, Math.Max(idx, _endIndex));
            };
            border.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                SetRange(Math.Min(_startIndex, idx), idx);
            };

            _filmstripBorders.Add(border);
            FilmstripPanel.Children.Add(border);
        }
    }

    private void SetRange(int start, int end)
    {
        if (_frames.Count == 0) return;

        _startIndex = Math.Clamp(start, 0, _frames.Count - 1);
        _endIndex = Math.Clamp(end, _startIndex, _frames.Count - 1);

        _suppressSliderEvent = true;
        StartSlider.Value = _startIndex;
        EndSlider.Value = _endIndex;
        _suppressSliderEvent = false;

        StartValueText.Text = $"第 {_startIndex + 1} 帧";
        EndValueText.Text = $"第 {_endIndex + 1} 帧";

        int count = _endIndex - _startIndex + 1;
        double sec = ComputeRangeDurationSec(_startIndex, _endIndex) / _speedMultiplier;
        SelectedSummaryText.Text = $"已选 {count} 帧 · {sec:F2} 秒";

        if (_currentPlayIndex < _startIndex || _currentPlayIndex > _endIndex)
            _currentPlayIndex = _startIndex;

        UpdateFilmstripVisuals();
        UpdateCandidateChipHighlights();
        RenderCurrentFrame(justWrapped: false);
    }

    private double ComputeRangeDurationSec(int start, int end)
    {
        int ms = 0;
        for (int i = start; i <= end && i < _frames.Count; i++)
            ms += _frames[i].DelayMs;
        return ms / 1000.0;
    }

    private void UpdateFilmstripVisuals()
    {
        for (int i = 0; i < _filmstripBorders.Count; i++)
        {
            var b = _filmstripBorders[i];
            bool inRange = i >= _startIndex && i <= _endIndex;
            bool isCurrent = i == _currentPlayIndex;

            b.Opacity = inRange ? 1.0 : 0.28;
            if (isCurrent)
            {
                b.BorderBrush = System.Windows.Media.Brushes.White;
            }
            else if (i == _startIndex)
            {
                b.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(7, 193, 96));
            }
            else if (i == _endIndex)
            {
                b.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 183, 245));
            }
            else if (inRange)
            {
                b.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 62, 82));
            }
            else
            {
                b.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }
    }

    private void StartPlayback()
    {
        _isPlaying = true;
        PlayPauseBtn.Content = "⏸ 暂停";
        ScheduleNextTick();
    }

    private void ScheduleNextTick()
    {
        if (!_isPlaying || _frames.Count == 0) return;

        int delayMs = _frames[Math.Clamp(_currentPlayIndex, 0, _frames.Count - 1)].DelayMs;
        int scaled = Math.Max(20, (int)Math.Round(delayMs / _speedMultiplier));
        _playTimer.Interval = TimeSpan.FromMilliseconds(scaled);
        _playTimer.Start();
    }

    private void OnPlayTick(object? sender, EventArgs e)
    {
        _playTimer.Stop();
        if (!_isPlaying || _frames.Count == 0) return;

        bool wrapped = false;
        _currentPlayIndex++;
        if (_currentPlayIndex > _endIndex)
        {
            _currentPlayIndex = _startIndex;
            wrapped = true;
        }

        RenderCurrentFrame(wrapped);
        UpdateFilmstripVisuals();
        ScheduleNextTick();
    }

    private void RenderCurrentFrame(bool justWrapped)
    {
        if (_wpfFrames.Count == 0) return;

        int idx = Math.Clamp(_currentPlayIndex, 0, _wpfFrames.Count - 1);
        PreviewImage.Source = _wpfFrames[idx];
        PlayFrameBadge.Text = $"第 {idx + 1} 帧（循环 {_startIndex + 1}→{_endIndex + 1}）";
        SeamBadge.Opacity = justWrapped ? 1.0 : 0.0;
    }

    private void OnRangeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSliderEvent || !IsLoaded) return;

        int s = (int)Math.Round(StartSlider.Value);
        int en = (int)Math.Round(EndSlider.Value);

        bool startChanged = ReferenceEquals(sender, StartSlider);
        if (startChanged && s > en)
            en = s;
        else if (!startChanged && en < s)
            s = en;

        SetRange(s, en);
        ScrollFrameIntoView(startChanged ? _startIndex : _endIndex);
    }

    private void OnStartMinusClick(object sender, RoutedEventArgs e)
    {
        SetRange(_startIndex - 1, _endIndex);
        ScrollFrameIntoView(_startIndex);
    }

    private void OnStartPlusClick(object sender, RoutedEventArgs e)
    {
        SetRange(Math.Min(_startIndex + 1, _endIndex), _endIndex);
        ScrollFrameIntoView(_startIndex);
    }

    private void OnEndMinusClick(object sender, RoutedEventArgs e)
    {
        SetRange(_startIndex, Math.Max(_endIndex - 1, _startIndex));
        ScrollFrameIntoView(_endIndex);
    }

    private void OnEndPlusClick(object sender, RoutedEventArgs e)
    {
        SetRange(_startIndex, _endIndex + 1);
        ScrollFrameIntoView(_endIndex);
    }

    private void ScrollFrameIntoView(int frameIndex)
    {
        if (frameIndex < 0 || frameIndex >= _filmstripBorders.Count) return;

        const double itemWidth = 50.0; // 46px border + 4px horizontal margin
        double itemLeft = frameIndex * itemWidth;
        double itemRight = itemLeft + itemWidth;
        double viewLeft = FilmstripScroll.HorizontalOffset;
        double viewRight = viewLeft + FilmstripScroll.ViewportWidth;

        if (itemLeft < viewLeft)
        {
            FilmstripScroll.ScrollToHorizontalOffset(Math.Max(0, itemLeft - 16));
        }
        else if (itemRight > viewRight)
        {
            FilmstripScroll.ScrollToHorizontalOffset(Math.Max(0, itemRight - FilmstripScroll.ViewportWidth + 16));
        }
    }

    private void OnFilmstripMouseWheel(object sender, MouseWheelEventArgs e)
    {
        double step = e.Delta > 0 ? -150 : 150;
        double next = Math.Clamp(FilmstripScroll.HorizontalOffset + step, 0, FilmstripScroll.ScrollableWidth);
        FilmstripScroll.ScrollToHorizontalOffset(next);
        e.Handled = true;
    }

    private void OnFilmstripScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_suppressTimelineScrollSync) return;

        _suppressTimelineScrollSync = true;
        double max = FilmstripScroll.ScrollableWidth;
        TimelineScrollSlider.IsEnabled = max > 0.5;
        TimelineScrollSlider.Maximum = Math.Max(1, max);
        TimelineScrollSlider.Value = max > 0.5 ? FilmstripScroll.HorizontalOffset : 0;
        _suppressTimelineScrollSync = false;
    }

    private void OnTimelineScrollSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTimelineScrollSync || !IsLoaded) return;

        _suppressTimelineScrollSync = true;
        FilmstripScroll.ScrollToHorizontalOffset(TimelineScrollSlider.Value);
        _suppressTimelineScrollSync = false;
    }

    private void OnScrollLeftClick(object sender, RoutedEventArgs e)
    {
        double next = Math.Max(0, FilmstripScroll.HorizontalOffset - Math.Max(150, FilmstripScroll.ViewportWidth * 0.7));
        FilmstripScroll.ScrollToHorizontalOffset(next);
    }

    private void OnScrollRightClick(object sender, RoutedEventArgs e)
    {
        double next = Math.Min(FilmstripScroll.ScrollableWidth, FilmstripScroll.HorizontalOffset + Math.Max(150, FilmstripScroll.ViewportWidth * 0.7));
        FilmstripScroll.ScrollToHorizontalOffset(next);
    }

    private void OnAutoDetectClick(object sender, RoutedEventArgs e)
    {
        SetRange(_autoDetection.StartIndex, _autoDetection.EndIndex);
        _currentPlayIndex = _startIndex;
        RenderCurrentFrame(false);
    }

    private void OnSelectAllFramesClick(object sender, RoutedEventArgs e)
    {
        SetRange(0, _frames.Count - 1);
    }

    private void OnPreviewSeamClick(object sender, RoutedEventArgs e)
    {
        _currentPlayIndex = Math.Max(_startIndex, _endIndex - 3);
        RenderCurrentFrame(false);
        UpdateFilmstripVisuals();
        if (!_isPlaying)
            StartPlayback();
    }

    private void OnTogglePlayClick(object sender, RoutedEventArgs e)
    {
        if (_isPlaying)
        {
            _isPlaying = false;
            _playTimer.Stop();
            PlayPauseBtn.Content = "▶ 播放";
        }
        else
        {
            StartPlayback();
        }
    }

    private void OnSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (SpeedCombo.SelectedItem is ComboBoxItem item &&
            double.TryParse(item.Tag?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double spd))
        {
            _speedMultiplier = spd;
            SetRange(_startIndex, _endIndex);
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        SaveBtn.IsEnabled = false;
        SaveBtn.Content = "编码中...";
        EncodingHintText.Text = "正在生成无缝循环 GIF，请稍候...";
        _playTimer.Stop();

        int s = _startIndex;
        int en = _endIndex;
        double spd = _speedMultiplier;

        var (bytes, isAnim, outFrames) = await Task.Run(() =>
            ScreenGifRecorder.EncodeRangeToGif(_frames, s, en, spd));

        ExportedBytes = bytes;
        ExportedIsAnimated = isAnim;
        ExportedFrameCount = outFrames;

        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
