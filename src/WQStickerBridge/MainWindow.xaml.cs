using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WQStickerBridge.Controls;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;
using WQStickerBridge.Services;
using WQStickerBridge.Views;

namespace WQStickerBridge;

public partial class MainWindow : Window
{
    private const int HotkeyIdToggle = 0x5157; // Alt+Q
    private const int HotkeyIdGrab = 0x5357;   // Alt+S
    private const uint VkQ = 0x51;
    private const uint VkS = 0x53;

    private readonly SettingsService _settingsService;
    private readonly StickerLibraryService _libraryService;
    private readonly WeChatFolderSyncService _folderSyncService;
    private readonly ClipboardCaptureService _clipboardService;
    private readonly QQWindowTrackerService _qqTracker;
    private readonly LanSyncServerService _lanSyncServer;
    private readonly WebDavSyncService _webDavSyncService;
    private readonly S3SyncService _s3SyncService;
    private readonly WebDavAutoSyncCoordinator _webDavAutoSync;
    private readonly TrayIconService _trayService;
    private readonly WeChatEnvironmentInfo _weChatEnv;
    private bool _isCapturingOverlay;

    private readonly List<StickerItem> _allStickers = new();
    private HwndSource? _hwndSource;
    private bool _isExiting;
    private double _normalWidth = 390;
    private string _selectedEmojiCategory = "全部";
    private readonly Dictionary<string, System.Windows.Controls.Border> _emojiCategoryChips = new();
    private IntPtr _lastExternalForegroundHwnd = IntPtr.Zero;
    private IntPtr _foregroundHook = IntPtr.Zero;
    private NativeMethods.WinEventDelegate? _foregroundHookProc;
    private CancellationTokenSource? _recentEmojiRefreshCts;

    public MainWindow()
    {
        InitializeComponent();

        Icon = IconGenerator.CreateWindowIcon();

        _settingsService = new SettingsService();
        _libraryService = new StickerLibraryService();
        _folderSyncService = new WeChatFolderSyncService(_libraryService);
        _clipboardService = new ClipboardCaptureService(_libraryService, _settingsService);
        _qqTracker = new QQWindowTrackerService(Dispatcher);
        _lanSyncServer = new LanSyncServerService(_libraryService, _settingsService);
        _webDavSyncService = new WebDavSyncService(_libraryService, _settingsService);
        _s3SyncService = new S3SyncService(_libraryService, _settingsService);
        _webDavAutoSync = new WebDavAutoSyncCoordinator(_webDavSyncService, _settingsService, s3Service: _s3SyncService);
        _weChatEnv = WeChatPathDetector.Detect();
        _trayService = new TrayIconService(
            _settingsService.Current.AutoCaptureClipboard,
            _settingsService.Current.DockTarget);

        WireEvents();
        ApplySettingsToWindow();
        BuildEmojiCategoryChips();
        LoadInitialStickers();
        SetupWeChatInfoBanner();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    private void WireEvents()
    {
        _clipboardService.StickerCaptured += (item, isNew) =>
        {
            Dispatcher.Invoke(() =>
            {
                UpsertStickerInMemory(item, bringToFront: true);
                RefreshGrid();
            });
        };

        _clipboardService.SimilarStickerDetected += prepared =>
        {
            Dispatcher.Invoke(() => _ = HandlePreparedImportWithDedupAsync(prepared, copyToClipboard: _settingsService.Current.AutoRewriteClipboardForQQ));
        };

        _clipboardService.StatusMessage += msg =>
        {
            Dispatcher.Invoke(() => SetStatus(msg));
        };

        _folderSyncService.StickerSynced += item =>
        {
            Dispatcher.Invoke(() =>
            {
                UpsertStickerInMemory(item, bringToFront: true);
                RefreshGrid();
                SetStatus($"已同步微信新表情 ({item.Format}) — 可直接拖入 QQ");
            });
        };

        _qqTracker.TargetBoundsChanged += (target, hwnd, rect) => SnapToTargetRect(target, hwnd, rect);
        _qqTracker.TargetVisibilityChanged += OnDockedTargetVisibilityChanged;
        _qqTracker.TargetForegroundActivated += OnDockedTargetForegroundActivated;

        _lanSyncServer.StickerReceivedFromMobile += item =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpsertStickerInMemory(item, bringToFront: true);
                RefreshGrid();
                SetStatus($"已同步手机表情「{item.DisplayName}」({item.Format}) — 可直接拖入 QQ！");
            });
        };

        _lanSyncServer.LibraryChangedFromMobile += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                LoadInitialStickers();
            });
        };

        _lanSyncServer.RunningStateChanged += _ =>
        {
            Dispatcher.BeginInvoke(UpdateMobileSyncVisual);
        };

        _webDavSyncService.LibraryUpdated += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                LoadInitialStickers();
                SetStatus("WebDAV 云同步已完成，表情库已自动刷新");
            });
        };

        _s3SyncService.LibraryUpdated += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                LoadInitialStickers();
                SetStatus("S3 对象存储同步已完成，表情库已自动刷新");
            });
        };

        _webDavAutoSync.AutoSyncCompleted += res =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (res.Downloaded > 0 || res.Deleted > 0)
                    LoadInitialStickers();
                string delStr = res.Deleted > 0 ? $" · 删除 {res.Deleted} 个" : "";
                SetStatus($"☁️ 自动实时同步完成：下载 {res.Downloaded} 个 · 上传 {res.Uploaded} 个{delStr}");
            });
        };

        _libraryService.LibraryMutated += () =>
        {
            // CloudSync pull mutations pass raiseMutated:false, so every LibraryMutated event is a genuine
            // local user mutation (delete, import, rename, favorite, reorder) and MUST always schedule a push!
            _webDavAutoSync.NotifyLocalChange();
        };

        _trayService.ShowRequested += () => Dispatcher.Invoke(ToggleWindowVisibility);
        _trayService.GrabStickerRequested += () => Dispatcher.Invoke(() => _ = LaunchScreenCaptureAsync());
        _trayService.DockToWeChatRequested += () => Dispatcher.Invoke(() => ToggleDockTarget(DockTarget.WeChat));
        _trayService.DockToQQRequested += () => Dispatcher.Invoke(() => ToggleDockTarget(DockTarget.QQ));
        _trayService.ToggleCaptureRequested += () => Dispatcher.Invoke(ToggleCapture);
        _trayService.OpenFolderRequested += () => Dispatcher.Invoke(OpenLibraryFolder);
        _trayService.ExitRequested += () => Dispatcher.Invoke(ExitApplication);
    }

    private void ApplySettingsToWindow()
    {
        var s = _settingsService.Current;
        Topmost = s.TopMost;
        Opacity = Math.Clamp(s.WindowOpacity, 0.65, 1.0);
        _normalWidth = Math.Max(310, s.WindowWidth);

        if (s.CompactMode)
        {
            Width = 280;
            Height = Math.Max(420, s.WindowHeight);
        }
        else
        {
            Width = Math.Max(310, _normalWidth);
            Height = Math.Max(420, s.WindowHeight);
        }

        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop))
        {
            // Ensure restored window is still visible on screen
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;

            if (s.WindowLeft >= vLeft - 50 && s.WindowLeft <= vRight - 80 &&
                s.WindowTop >= vTop - 20 && s.WindowTop <= vBottom - 80)
            {
                Left = s.WindowLeft;
                Top = s.WindowTop;
            }
        }

        ApplyCompactLayout(s.CompactMode);
        UpdatePinVisual();
        UpdateMobileSyncVisual();
        UpdateDockVisual(waiting: false);
    }

    private void SetupWeChatInfoBanner()
    {
        if (_settingsService.Current.DismissedWeChat4Banner || _settingsService.Current.CompactMode)
        {
            InfoBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (_weChatEnv.HasWeChat4 && !_weChatEnv.HasWeChat3)
        {
            InfoBannerText.Text =
                "微信 4.0 提示：按 Alt+S（或点上方「🎯 抓表情」）框选微信里的表情，录动图后可自动修复为无缝单循环 GIF 并拖进 QQ！";
            InfoBanner.Visibility = Visibility.Visible;
        }
        else if (_weChatEnv.HasWeChat3)
        {
            InfoBannerText.Text = _weChatEnv.Summary;
            InfoBanner.Visibility = Visibility.Visible;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.EnableWindows11RoundedCorners(hwnd);

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        // Listen for clipboard updates globally
        NativeMethods.AddClipboardFormatListener(hwnd);

        // Register Alt+Q (show/hide) and Alt+S (grab sticker) global hotkeys
        NativeMethods.RegisterHotKey(hwnd, HotkeyIdToggle, NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VkQ);
        NativeMethods.RegisterHotKey(hwnd, HotkeyIdGrab, NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VkS);

        // Track the last external foreground window globally so double-clicking an emoji/sticker
        // always pastes back into the exact input box the user was typing in (QQ, WeChat, pop-out chat, Chrome, etc.)
        IntPtr initialFg = NativeMethods.GetForegroundWindow();
        if (initialFg != IntPtr.Zero && initialFg != hwnd)
            _lastExternalForegroundHwnd = initialFg;

        _foregroundHookProc = (_, eventType, fgHwnd, _, _, _, _) =>
        {
            if (eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND || fgHwnd == IntPtr.Zero)
                return;
            if (fgHwnd == hwnd)
                return;
            string? procName = NativeMethods.GetProcessNameFromHwnd(fgHwnd);
            if (!string.Equals(procName, "WQStickerBridge", StringComparison.OrdinalIgnoreCase))
            {
                _lastExternalForegroundHwnd = fgHwnd;
            }
        };
        _foregroundHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _foregroundHookProc,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_settingsService.Current.DockTarget != DockTarget.None)
        {
            bool found = _qqTracker.Start(_settingsService.Current.DockTarget);
            UpdateDockVisual(waiting: !found);
        }

        if (_settingsService.Current.LanSyncAutoStart)
        {
            _lanSyncServer.Start(out _);
            UpdateMobileSyncVisual();
        }

        _webDavAutoSync.Start();

        if (_settingsService.Current.CheckUpdateOnStartup)
        {
            _ = CheckDesktopUpdateSilentlyAsync();
        }

        // Lazily backfill perceptual visual fingerprints for existing stickers in background
        _ = _libraryService.EnsureVisualFingerprintsAsync();

        await StartWeChatSyncAsync();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            // When clicking inside the Emoji panel (tiles or category chips) while typing in ANY external
            // chat/browser input box, return MA_NOACTIVATE so the target input box NEVER loses focus or blurs its caret!
            if (TabEmoji.IsChecked == true && IsCursorInsideElement(EmojiViewContainer))
            {
                handled = true;
                return new IntPtr(NativeMethods.MA_NOACTIVATE);
            }
        }
        else if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            _clipboardService.OnClipboardUpdateMessage();
        }
        else if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyIdToggle)
        {
            ToggleWindowVisibility();
            handled = true;
        }
        else if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyIdGrab)
        {
            _ = LaunchScreenCaptureAsync();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static bool IsCursorInsideElement(FrameworkElement element)
    {
        try
        {
            if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;
            var screenPt = System.Windows.Forms.Control.MousePosition;
            var localPt = element.PointFromScreen(new System.Windows.Point(screenPt.X, screenPt.Y));
            return localPt.X >= 0 && localPt.Y >= 0 &&
                   localPt.X <= element.ActualWidth && localPt.Y <= element.ActualHeight;
        }
        catch
        {
            return false;
        }
    }

    private void LoadInitialStickers()
    {
        _allStickers.Clear();
        _allStickers.AddRange(_libraryService.LoadAll());
        RefreshGrid();
    }

    private List<string> GetAllSyncFolders()
    {
        return _weChatEnv.WeChat3EmotionFolders
            .Concat(_settingsService.Current.WatchedFolders)
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task StartWeChatSyncAsync()
    {
        var folders = GetAllSyncFolders();
        _folderSyncService.StartWatching(folders);

        if (folders.Count == 0)
            return;

        SetStatus("正在扫描同步微信/自定义表情文件夹...");
        var (added, _, encrypted) = await _folderSyncService.SyncFoldersOnceAsync(folders);

        if (added > 0)
        {
            SetStatus($"同步完成：新增 {added} 个表情，可直接拖入 QQ 聊天框");
        }
        else if (encrypted > 0 && _allStickers.Count == 0)
        {
            SetStatus($"跳过 {encrypted} 个加密缓存文件 — 可直接在微信右键「复制」表情秒入库");
        }
        else
        {
            SetStatus("就绪 · 按住表情拖入 QQ 聊天框即可发送");
        }
    }

    private void UpsertStickerInMemory(StickerItem item, bool bringToFront)
    {
        int idx = _allStickers.FindIndex(x => x.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _allStickers.RemoveAt(idx);
        }

        if (bringToFront)
            _allStickers.Insert(0, item);
        else
            _allStickers.Add(item);
    }

    private void RefreshGrid()
    {
        bool isEmojiMode = TabEmoji.IsChecked == true;
        SearchPlaceholder.Text = isEmojiMode
            ? "搜索 Emoji（如：笑、猫、赞、奶茶）..."
            : "搜索表情名称 / 标签...";

        if (isEmojiMode)
        {
            GridScrollViewer.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            EmojiViewContainer.Visibility = Visibility.Visible;
            RefreshEmojiGrid();
            return;
        }

        EmojiViewContainer.Visibility = Visibility.Collapsed;
        GridScrollViewer.Visibility = Visibility.Visible;

        IEnumerable<StickerItem> query = _allStickers;

        string keyword = SearchBox.Text.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(x =>
                x.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                x.Tags.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                x.Format.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        if (TabGif.IsChecked == true)
        {
            query = query
                .Where(x => x.IsAnimated)
                .OrderBy(x => x.SortOrder < 0 ? int.MaxValue : x.SortOrder)
                .ThenByDescending(x => x.AddedAt);
        }
        else if (TabFav.IsChecked == true)
        {
            query = query
                .Where(x => x.IsFavorite)
                .OrderBy(x => x.SortOrder < 0 ? int.MaxValue : x.SortOrder)
                .ThenByDescending(x => x.AddedAt);
        }
        else if (TabRecent.IsChecked == true)
        {
            query = query
                .Where(x => x.UseCount > 0)
                .OrderByDescending(x => x.LastUsedAt);
        }
        else
        {
            query = query
                .OrderBy(x => x.SortOrder < 0 ? int.MaxValue : x.SortOrder)
                .ThenByDescending(x => x.AddedAt);
        }

        var items = query.ToList();
        bool alwaysPlay = _settingsService.Current.GifPlayback == GifPlaybackMode.AlwaysPlay;
        double tileSize = _settingsService.Current.CompactMode
            ? Math.Min(88, _settingsService.Current.TileSize)
            : _settingsService.Current.TileSize;

        StickerWrapPanel.Children.Clear();
        foreach (var item in items)
        {
            var tile = new StickerTileControl
            {
                Sticker = item,
                AlwaysPlayGif = alwaysPlay,
                TileSize = tileSize
            };

            tile.StickerDragged += OnTileDragged;
            tile.ReorderRequested += OnTileReorderRequested;
            tile.MoveToFrontRequested += OnTileMoveToFront;
            tile.MoveStepRequested += OnTileMoveStep;
            tile.OpenViewerRequested += OnTileOpenViewer;
            tile.QuickCopyRequested += OnTileQuickCopy;
            tile.FavoriteToggleRequested += OnTileFavoriteToggle;
            tile.EditRequested += OnTileEdit;
            tile.OpenLocationRequested += OnTileOpenLocation;
            tile.DeleteRequested += OnTileDelete;

            StickerWrapPanel.Children.Add(tile);
        }

        EmptyStatePanel.Visibility = _allStickers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = items.Count == _allStickers.Count
            ? $"{_allStickers.Count} 个表情 · Alt+Q"
            : $"{items.Count}/{_allStickers.Count} 个表情";
    }

    private void OnTileDragged(StickerItem item)
    {
        _libraryService.RecordUse(item);
        SetStatus($"已拖出 {item.Format} 表情「{item.DisplayName}」");
    }

    private void OnTileReorderRequested(string draggedId, StickerItem target, bool placeAfter)
    {
        var updated = _libraryService.MoveRelativeTo(draggedId, target.Id, placeAfter);
        _allStickers.Clear();
        _allStickers.AddRange(updated);
        RefreshGrid();
        var moved = _allStickers.FirstOrDefault(x => x.Id.Equals(draggedId, StringComparison.OrdinalIgnoreCase));
        if (moved != null)
            SetStatus($"已将表情「{moved.DisplayName}」移至「{target.DisplayName}」{(placeAfter ? "之后" : "之前")}");
    }

    private void OnTileMoveToFront(StickerItem item)
    {
        var updated = _libraryService.MoveToFront(item.Id);
        _allStickers.Clear();
        _allStickers.AddRange(updated);
        RefreshGrid();
        GridScrollViewer.ScrollToHome();
        SetStatus($"已将表情「{item.DisplayName}」移到最前");
    }

    private void OnTileMoveStep(StickerItem item, int delta)
    {
        // When viewing a filtered subset (e.g. GIF / Favorite), swap relative to the visible neighbor!
        var visibleList = StickerWrapPanel.Children
            .OfType<StickerTileControl>()
            .Select(t => t.Sticker)
            .Where(s => s != null)
            .Cast<StickerItem>()
            .ToList();

        int visIdx = visibleList.FindIndex(x => x.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
        List<StickerItem> updated;
        if (visIdx >= 0 && visIdx + delta >= 0 && visIdx + delta < visibleList.Count)
        {
            var neighbor = visibleList[visIdx + delta];
            updated = _libraryService.MoveRelativeTo(item.Id, neighbor.Id, placeAfter: delta > 0);
        }
        else
        {
            updated = _libraryService.MoveStep(item.Id, delta);
        }

        _allStickers.Clear();
        _allStickers.AddRange(updated);
        RefreshGrid();
        SetStatus(delta < 0
            ? $"已将表情「{item.DisplayName}」向前移动"
            : $"已将表情「{item.DisplayName}」向后移动");
    }

    // --- Common Emoji Panel ---

    private void BuildEmojiCategoryChips()
    {
        EmojiCategoryPanel.Children.Clear();
        _emojiCategoryChips.Clear();

        foreach (var cat in CommonEmojiCatalog.Categories)
        {
            string capturedCat = cat;
            var label = new System.Windows.Controls.TextBlock
            {
                Text = cat,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };

            var chip = new System.Windows.Controls.Border
            {
                Child = label,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 5, 0),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            chip.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                _selectedEmojiCategory = capturedCat;
                UpdateEmojiCategoryVisuals();
                RefreshEmojiGrid();
            };

            _emojiCategoryChips[cat] = chip;
            EmojiCategoryPanel.Children.Add(chip);
        }

        UpdateEmojiCategoryVisuals();
    }

    private void UpdateEmojiCategoryVisuals()
    {
        foreach (var (cat, chip) in _emojiCategoryChips)
        {
            bool active = cat == _selectedEmojiCategory;
            chip.Background = new SolidColorBrush(active
                ? System.Windows.Media.Color.FromRgb(22, 54, 48)
                : System.Windows.Media.Color.FromRgb(27, 32, 41));
            chip.BorderBrush = new SolidColorBrush(active
                ? System.Windows.Media.Color.FromRgb(7, 193, 96)
                : System.Windows.Media.Color.FromRgb(42, 49, 62));

            if (chip.Child is System.Windows.Controls.TextBlock tb)
            {
                tb.Foreground = new SolidColorBrush(active
                    ? System.Windows.Media.Color.FromRgb(145, 246, 194)
                    : System.Windows.Media.Color.FromRgb(166, 178, 198));
                tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
    }

    private void RefreshEmojiGrid()
    {
        string keyword = SearchBox.Text.Trim();
        string effectiveCat = (!string.IsNullOrEmpty(keyword) && _selectedEmojiCategory == "最近")
            ? "全部"
            : _selectedEmojiCategory;

        var items = CommonEmojiCatalog.Filter(effectiveCat, keyword, _settingsService.Current.RecentEmojis).ToList();
        EmojiWrapPanel.Children.Clear();

        if (items.Count == 0)
        {
            EmojiWrapPanel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = _selectedEmojiCategory == "最近" && string.IsNullOrEmpty(keyword)
                    ? "还没有最近使用的 Emoji，点选任意 Emoji 后会自动出现在这里"
                    : "未找到匹配的 Emoji，换个关键词试试吧",
                FontSize = 12,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(130, 144, 166)),
                Margin = new Thickness(8, 24, 8, 8),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            foreach (var entry in items)
            {
                EmojiWrapPanel.Children.Add(CreateEmojiTile(entry));
            }
        }

        CountText.Text = $"{items.Count} 个 Emoji · Alt+Q";
    }

    private System.Windows.Controls.Border CreateEmojiTile(EmojiEntry entry)
    {
        var glyph = new System.Windows.Controls.TextBlock
        {
            Text = entry.Glyph,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Emoji"),
            FontSize = 22,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var scale = new ScaleTransform(1.0, 1.0);
        var tile = new System.Windows.Controls.Border
        {
            Child = glyph,
            Width = 46,
            Height = 46,
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 31, 45)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(39, 50, 71)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            RenderTransform = scale,
            ToolTip = $"{entry.Glyph}  {entry.Name}\n单击复制 · 按住拖入聊天框 · 双击自动粘贴"
        };

        System.Windows.Point dragStart = default;
        bool isMouseDown = false;
        bool didDrag = false;
        bool pendingDoubleClick = false;
        long lastSingleClickUpMs = 0;

        tile.MouseEnter += (_, _) =>
        {
            tile.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(33, 45, 65));
            tile.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            var anim = new System.Windows.Media.Animation.DoubleAnimation(1.08, TimeSpan.FromMilliseconds(110));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        };

        tile.MouseLeave += (_, _) =>
        {
            isMouseDown = false;
            pendingDoubleClick = false;
            tile.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 31, 45));
            tile.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(39, 50, 71));
            var anim = new System.Windows.Media.Animation.DoubleAnimation(1.0, TimeSpan.FromMilliseconds(110));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        };

        tile.PreviewMouseLeftButtonDown += (_, e) =>
        {
            long nowMs = Environment.TickCount64;
            int dblTime = Math.Max(300, System.Windows.Forms.SystemInformation.DoubleClickTime);
            bool isSecondClick = e.ClickCount >= 2 || (lastSingleClickUpMs > 0 && (nowMs - lastSingleClickUpMs) <= dblTime);

            if (isSecondClick)
            {
                isMouseDown = false;
                didDrag = false;
                pendingDoubleClick = true;
                lastSingleClickUpMs = 0;
                e.Handled = true;
                return;
            }

            dragStart = e.GetPosition(tile);
            isMouseDown = true;
            didDrag = false;
            pendingDoubleClick = false;
        };

        tile.PreviewMouseMove += (_, e) =>
        {
            if (!isMouseDown || e.LeftButton != MouseButtonState.Pressed)
                return;

            var cur = e.GetPosition(tile);
            var diff = cur - dragStart;
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                isMouseDown = false;
                didDrag = true;
                pendingDoubleClick = false;

                var dataObj = new System.Windows.DataObject();
                dataObj.SetData(System.Windows.DataFormats.UnicodeText, entry.Glyph);
                dataObj.SetData(System.Windows.DataFormats.Text, entry.Glyph);
                dataObj.SetData(DragDropService.InternalDragFormat, "emoji:" + entry.Glyph);

                var res = DragDrop.DoDragDrop(tile, dataObj, System.Windows.DragDropEffects.Copy);
                if (res != System.Windows.DragDropEffects.None)
                {
                    RecordRecentEmoji(entry.Glyph, deferRefresh: false);
                    SetStatus($"已拖出 Emoji {entry.Glyph}（{entry.Name}）");
                }
            }
        };

        tile.PreviewMouseLeftButtonUp += (_, e) =>
        {
            // Trigger double-click auto-paste AFTER left mouse button is physically released
            // so WM_LBUTTONUP never races with foreground focus or Ctrl+V!
            if (pendingDoubleClick)
            {
                pendingDoubleClick = false;
                isMouseDown = false;
                e.Handled = true;
                tile.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(7, 193, 96));
                _ = PasteEmojiIntoChatAsync(entry);
                return;
            }

            if (!isMouseDown || didDrag)
            {
                isMouseDown = false;
                return;
            }

            isMouseDown = false;
            lastSingleClickUpMs = Environment.TickCount64;
            CopyEmojiToClipboard(entry, deferRecentRefresh: true);
            tile.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(7, 193, 96));
        };

        return tile;
    }

    private void CopyEmojiToClipboard(EmojiEntry entry, bool silent = false, bool deferRecentRefresh = false)
    {
        bool ok = NativeMethods.TrySetClipboardUnicodeText(entry.Glyph);
        if (ok)
        {
            RecordRecentEmoji(entry.Glyph, deferRefresh: deferRecentRefresh);
            if (!silent)
                SetStatus($"已复制 {entry.Glyph}（{entry.Name}） — 在聊天框按 Ctrl+V 或双击自动粘贴");
        }
        else if (!silent)
        {
            SetStatus("复制 Emoji 失败：剪贴板正被其他程序长时间占用");
        }
    }

    private IntPtr ResolveAutoPasteTargetHwnd()
    {
        IntPtr myHwnd = new WindowInteropHelper(this).Handle;

        // 1. If an external app ALREADY has live foreground focus (because MA_NOACTIVATE kept it focused!), use it directly!
        IntPtr curFg = NativeMethods.GetForegroundWindow();
        if (curFg != IntPtr.Zero && curFg != myHwnd &&
            !string.Equals(NativeMethods.GetProcessNameFromHwnd(curFg), "WQStickerBridge", StringComparison.OrdinalIgnoreCase))
        {
            return curFg;
        }

        // 2. Otherwise prefer the exact last external foreground window (works for QQ pop-out chats, WeChat, Chrome, Notepad, etc.)
        if (_lastExternalForegroundHwnd != IntPtr.Zero &&
            _lastExternalForegroundHwnd != myHwnd &&
            NativeMethods.IsWindow(_lastExternalForegroundHwnd) &&
            NativeMethods.IsWindowVisible(_lastExternalForegroundHwnd) &&
            !NativeMethods.IsIconic(_lastExternalForegroundHwnd))
        {
            return _lastExternalForegroundHwnd;
        }

        // 3. Fallback to docked / open QQ or WeChat main window
        var fallback = _settingsService.Current.DockTarget switch
        {
            DockTarget.WeChat => NativeMethods.FindMainWeChatWindow() ?? NativeMethods.FindMainQQWindow(),
            DockTarget.QQ => NativeMethods.FindMainQQWindow() ?? NativeMethods.FindMainWeChatWindow(),
            _ => NativeMethods.FindMainQQWindow() ?? NativeMethods.FindMainWeChatWindow()
        };
        return fallback?.Handle ?? IntPtr.Zero;
    }

    private async Task PasteEmojiIntoChatAsync(EmojiEntry entry)
    {
        if (!NativeMethods.TrySetClipboardUnicodeText(entry.Glyph))
        {
            SetStatus("复制 Emoji 失败：剪贴板正被其他程序占用");
            return;
        }
        RecordRecentEmoji(entry.Glyph, deferRefresh: true);

        IntPtr myHwnd = new WindowInteropHelper(this).Handle;
        IntPtr targetHwnd = ResolveAutoPasteTargetHwnd();
        if (targetHwnd == IntPtr.Zero)
        {
            SetStatus($"已复制 {entry.Glyph}（{entry.Name}），未检测到可粘贴的目标输入框窗口");
            return;
        }

        bool alreadyFocused = NativeMethods.GetForegroundWindow() == targetHwnd;
        if (!alreadyFocused)
        {
            bool activated = await NativeMethods.TryActivateWindowAsync(targetHwnd);
            if (!activated)
            {
                SetStatus($"已复制 {entry.Glyph}（{entry.Name}），无法切回目标窗口，请直接按 Ctrl+V");
                return;
            }
            // Give Chromium/Electron (QQNT) & Qt (WeChat 4.0) time to restore internal input focus
            await Task.Delay(70);
        }
        else
        {
            await Task.Delay(25);
        }

        bool sent = await NativeMethods.SendCtrlVAsync();
        if (sent)
            SetStatus($"已自动粘贴 {entry.Glyph}（{entry.Name}）到当前输入框");
        else
            SetStatus($"已复制 {entry.Glyph}（目标窗口可能为管理员权限，请手动按 Ctrl+V）");
    }

    private void RecordRecentEmoji(string glyph, bool deferRefresh = false)
    {
        var list = _settingsService.Current.RecentEmojis;
        list.RemoveAll(g => g == glyph);
        list.Insert(0, glyph);
        if (list.Count > 24)
            list.RemoveRange(24, list.Count - 24);
        _settingsService.Save();

        if (TabEmoji.IsChecked == true && _selectedEmojiCategory == "最近")
        {
            if (!deferRefresh)
            {
                RefreshEmojiGrid();
            }
            else
            {
                // Never destroy Emoji tiles during a potential double-click window!
                try { _recentEmojiRefreshCts?.Cancel(); } catch { }
                _recentEmojiRefreshCts?.Dispose();
                _recentEmojiRefreshCts = new CancellationTokenSource();
                var ct = _recentEmojiRefreshCts.Token;
                int waitMs = Math.Max(480, System.Windows.Forms.SystemInformation.DoubleClickTime + 80);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(waitMs, ct);
                        if (!ct.IsCancellationRequested)
                        {
                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (TabEmoji.IsChecked == true && _selectedEmojiCategory == "最近")
                                    RefreshEmojiGrid();
                            });
                        }
                    }
                    catch { }
                }, ct);
            }
        }
    }

    private void OnTileOpenViewer(StickerItem item)
    {
        try
        {
            if (File.Exists(item.FilePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = item.FilePath,
                    UseShellExecute = true
                });
                SetStatus($"已调用默认图片查看器打开「{item.DisplayName}」");
            }
        }
        catch
        {
            SetStatus("无法打开默认图片查看器，请检查系统默认应用关联");
        }
    }

    private async void OnTileQuickCopy(StickerItem item)
    {
        _libraryService.RecordUse(item);
        _clipboardService.CopyStickerForQQ(item);

        if (_settingsService.Current.AutoPasteOnDoubleClick)
        {
            IntPtr targetHwnd = ResolveAutoPasteTargetHwnd();
            if (targetHwnd != IntPtr.Zero && await NativeMethods.TryActivateWindowAsync(targetHwnd))
            {
                await Task.Delay(80);
                await NativeMethods.SendCtrlVAsync();
                SetStatus($"已将 {item.Format} 表情自动粘贴到聊天框");
            }
        }
    }

    private void OnTileFavoriteToggle(StickerItem item)
    {
        _libraryService.ToggleFavorite(item);
        RefreshGrid();
        SetStatus(item.IsFavorite ? $"已收藏「{item.DisplayName}」" : $"已取消收藏「{item.DisplayName}」");
    }

    private void OnTileEdit(StickerItem item)
    {
        var dlg = new EditStickerDialog(item.DisplayName, item.Tags) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _libraryService.UpdateMetadata(item, dlg.StickerName, dlg.StickerTags);
            RefreshGrid();
            SetStatus($"已更新表情「{item.DisplayName}」");
        }
    }

    private void OnTileOpenLocation(StickerItem item)
    {
        try
        {
            if (File.Exists(item.FilePath))
                Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
        }
        catch { }
    }

    private void OnTileDelete(StickerItem item)
    {
        _libraryService.Delete(item);
        _allStickers.RemoveAll(x => x.Id == item.Id);
        RefreshGrid();
        SetStatus($"已删除表情「{item.DisplayName}」");
    }

    // --- Drag-In from WeChat / Explorer / Browser ---

    private void OnWindowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (DragDropService.CanAcceptDrop(e.Data))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
            DropOverlay.Visibility = Visibility.Collapsed;
        }
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void OnWindowDrop(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!DragDropService.CanAcceptDrop(e.Data))
            return;

        e.Handled = true;
        SetStatus("正在解析并转换拖入的表情...");

        // For 1-3 individual dropped stickers with smart dedup enabled, run visual similarity check & prompt!
        if (_settingsService.Current.SmartDedupEnabled)
        {
            var rawPayloads = await _clipboardService.ExtractRawPayloadsAsync(e.Data);
            if (rawPayloads.Count is >= 1 and <= 3)
            {
                foreach (var p in rawPayloads)
                {
                    await ImportBytesWithDedupPromptAsync(p.Bytes, StickerSource.DragDropImport, p.DisplayName, p.OriginalPath, copyToClipboard: false);
                }
                return;
            }
        }

        var imported = await _clipboardService.ExtractAndImportAsync(e.Data, StickerSource.DragDropImport);
        if (imported.Count == 0)
        {
            SetStatus("未识别到可用图片（微信 4.0 加密缓存文件请先在微信内右键「复制」表情）");
            return;
        }

        int newCount = 0;
        foreach (var res in imported)
        {
            if (res.Item != null)
            {
                UpsertStickerInMemory(res.Item, bringToFront: true);
                if (res.IsNew) newCount++;
            }
        }

        RefreshGrid();
        var latest = imported[^1].Item!;
        SetStatus(newCount > 0
            ? $"已入库 {newCount} 个表情（最新: {latest.Format}），可直接拖进 QQ 聊天框！"
            : $"表情「{latest.DisplayName}」已在库中并置顶，可直接拖进 QQ！");
    }

    // --- Window & Toolbar Actions ---

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            if (e.ClickCount == 2)
            {
                OnToggleCompactClick(sender, e);
            }
            else
            {
                double startLeft = Left;
                double startTop = Top;
                DragMove();

                // If user deliberately dragged the panel away while docked, detach auto-follow cleanly
                if (_settingsService.Current.DockTarget != DockTarget.None &&
                    (Math.Abs(Left - startLeft) > 25 || Math.Abs(Top - startTop) > 25))
                {
                    string prevName = _settingsService.Current.DockTarget == DockTarget.WeChat ? "微信" : "QQ";
                    SetDockTarget(DockTarget.None, $"已手动移动面板，自动解除吸附 {prevName}");
                }
            }
        }
    }

    private void OnDockToWeChatClick(object sender, RoutedEventArgs e)
    {
        ToggleDockTarget(DockTarget.WeChat);
    }

    private void OnDockToQQClick(object sender, RoutedEventArgs e)
    {
        ToggleDockTarget(DockTarget.QQ);
    }

    private void ToggleDockTarget(DockTarget requested)
    {
        // Clicking the already-active target turns docking OFF;
        // clicking the other target switches cleanly (strictly mutually exclusive).
        DockTarget next = _settingsService.Current.DockTarget == requested
            ? DockTarget.None
            : requested;
        SetDockTarget(next);
    }

    private void SetDockTarget(DockTarget target, string? customStatus = null)
    {
        _settingsService.Current.DockTarget = target;
        _settingsService.Save();
        _trayService.UpdateDockState(target);

        if (target == DockTarget.None)
        {
            _qqTracker.Stop();
            UpdateDockVisual(waiting: false);
            SetStatus(customStatus ?? "已关闭窗口吸附跟随");
            return;
        }

        string appName = target == DockTarget.WeChat ? "微信" : "QQ";
        bool found = _qqTracker.Start(target);
        UpdateDockVisual(waiting: !found);

        SetStatus(customStatus ?? (found
            ? $"已开启吸附 {appName}：窗口将实时跟随 {appName} 拖动与缩放！"
            : $"已开启吸附 {appName}（等待检测到 {appName} 窗口后自动吸附）"));
    }

    private void UpdateDockVisual(bool waiting)
    {
        DockTarget active = _settingsService.Current.DockTarget;

        // WeChat Dock Button
        bool wxOn = active == DockTarget.WeChat;
        if (wxOn)
        {
            DockWeChatBtn.Background = new SolidColorBrush(waiting
                ? System.Windows.Media.Color.FromRgb(46, 38, 22)
                : System.Windows.Media.Color.FromRgb(18, 52, 36));
            DockWeChatBtn.BorderBrush = new SolidColorBrush(waiting
                ? System.Windows.Media.Color.FromRgb(118, 92, 38)
                : System.Windows.Media.Color.FromRgb(22, 146, 84));
            DockWeChatLabel.Text = waiting ? "等微信" : "已附微信";
            DockWeChatLabel.Foreground = new SolidColorBrush(waiting
                ? System.Windows.Media.Color.FromRgb(255, 214, 130)
                : System.Windows.Media.Color.FromRgb(150, 248, 196));
        }
        else
        {
            DockWeChatBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(25, 33, 30));
            DockWeChatBtn.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(38, 51, 45));
            DockWeChatLabel.Text = "吸附微信";
            DockWeChatLabel.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(96, 211, 148));
        }

        // QQ Dock Button
        bool qqOn = active == DockTarget.QQ;
        if (qqOn)
        {
            DockQQBtn.Background = new SolidColorBrush(waiting
                ? System.Windows.Media.Color.FromRgb(46, 38, 22)
                : System.Windows.Media.Color.FromRgb(20, 48, 66));
            DockQQBtn.BorderBrush = new SolidColorBrush(waiting
                ? System.Windows.Media.Color.FromRgb(118, 92, 38)
                : System.Windows.Media.Color.FromRgb(26, 128, 178));
            DockQQLabel.Text = waiting ? "等QQ" : "已附QQ";
            DockQQLabel.Foreground = new SolidColorBrush(waiting
                ? System.Windows.Media.Color.FromRgb(255, 214, 130)
                : System.Windows.Media.Color.FromRgb(118, 222, 255));
        }
        else
        {
            DockQQBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(25, 32, 40));
            DockQQBtn.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 49, 61));
            DockQQLabel.Text = "吸附QQ";
            DockQQLabel.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
        }
    }

    private void OnDockedTargetVisibilityChanged(DockTarget target, IntPtr targetHwnd, bool isVisible)
    {
        if (_isCapturingOverlay || _settingsService.Current.DockTarget != target)
            return;

        string appName = target == DockTarget.WeChat ? "微信" : "QQ";

        if (!isVisible)
        {
            UpdateDockVisual(waiting: true);
            var myHwnd = new WindowInteropHelper(this).Handle;
            if (IsVisible && WindowState != WindowState.Minimized && (myHwnd == IntPtr.Zero || !NativeMethods.IsIconic(myHwnd)))
            {
                MinimizeWindowSafely();
            }
            SetStatus($"吸附的 {appName} 已最小化/隐藏，表情桥同步最小化");
        }
        else
        {
            RestoreWithoutStealingFocus(targetHwnd);
            UpdateDockVisual(waiting: false);
            SetStatus($"吸附的 {appName} 已打开，表情桥同步恢复跟随");
        }
    }

    private void OnDockedTargetForegroundActivated(DockTarget target, IntPtr targetHwnd)
    {
        if (_isCapturingOverlay || _settingsService.Current.DockTarget != target)
            return;

        if (!IsVisible)
            return;

        var myHwnd = new WindowInteropHelper(this).Handle;
        if (WindowState == WindowState.Minimized || (myHwnd != IntPtr.Zero && NativeMethods.IsIconic(myHwnd)))
            return;

        RaiseBesideTarget(targetHwnd);
    }

    private void RestoreWithoutStealingFocus(IntPtr targetHwnd)
    {
        if (!IsVisible)
        {
            bool prevShowAct = ShowActivated;
            ShowActivated = false;
            Show();
            ShowActivated = prevShowAct;
        }

        var myHwnd = new WindowInteropHelper(this).Handle;
        if (myHwnd != IntPtr.Zero)
        {
            if (WindowState == WindowState.Minimized || NativeMethods.IsIconic(myHwnd))
            {
                NativeMethods.ShowWindow(myHwnd, NativeMethods.SW_SHOWNOACTIVATE);

                // Defensive fallback in case Windows left the window iconic
                if (NativeMethods.IsIconic(myHwnd))
                {
                    NativeMethods.ShowWindow(myHwnd, NativeMethods.SW_RESTORE);
                    if (targetHwnd != IntPtr.Zero && NativeMethods.IsWindow(targetHwnd))
                        NativeMethods.SetForegroundWindow(targetHwnd);
                }
            }

            RaiseBesideTarget(targetHwnd);

            // Re-sync Z-order once more after Windows finishes the target app's taskbar restore animation
            IntPtr capturedTarget = targetHwnd;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(120);
                if (!_isCapturingOverlay &&
                    _settingsService.Current.DockTarget != DockTarget.None &&
                    IsVisible &&
                    WindowState != WindowState.Minimized)
                {
                    RaiseBesideTarget(capturedTarget != IntPtr.Zero ? capturedTarget : _qqTracker.TrackedHwnd);
                }
            });
        }
        else if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
    }

    /// <summary>
    /// Places WQStickerBridge immediately beside the docked QQ/WeChat window in Z-order (above maximized background
    /// apps like Chrome) without stealing keyboard focus. Using hWndInsertAfter = targetHwnd is permitted cross-process
    /// by Windows even when Topmost is OFF, whereas HWND_TOP is silently demoted behind maximized windows.
    /// </summary>
    private void RaiseBesideTarget(IntPtr targetHwnd)
    {
        if (_isCapturingOverlay || !IsVisible)
            return;

        var myHwnd = new WindowInteropHelper(this).Handle;
        if (myHwnd == IntPtr.Zero || NativeMethods.IsIconic(myHwnd))
            return;

        IntPtr insertAfter;
        if (Topmost)
        {
            insertAfter = NativeMethods.HWND_TOPMOST;
        }
        else if (targetHwnd != IntPtr.Zero &&
                 targetHwnd != myHwnd &&
                 NativeMethods.IsWindow(targetHwnd) &&
                 NativeMethods.IsWindowVisible(targetHwnd) &&
                 !NativeMethods.IsIconic(targetHwnd))
        {
            insertAfter = targetHwnd;
        }
        else
        {
            insertAfter = NativeMethods.HWND_TOP;
        }

        NativeMethods.SetWindowPos(
            myHwnd,
            insertAfter,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    private void SnapToTargetRect(DockTarget target, IntPtr targetHwnd, NativeMethods.RECT targetRect)
    {
        if (_isCapturingOverlay || _settingsService.Current.DockTarget != target)
            return;

        var myHwnd = new WindowInteropHelper(this).Handle;
        if (!IsVisible || WindowState == WindowState.Minimized || (myHwnd != IntPtr.Zero && NativeMethods.IsIconic(myHwnd)))
            return;

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget == null)
            return;

        var transform = source.CompositionTarget.TransformFromDevice;
        var tgtTopLeft = transform.Transform(new System.Windows.Point(targetRect.Left, targetRect.Top));
        var tgtBottomRight = transform.Transform(new System.Windows.Point(targetRect.Right, targetRect.Bottom));

        var screenWork = System.Windows.Forms.Screen.FromHandle(targetHwnd).WorkingArea;
        var monTopLeft = transform.Transform(new System.Windows.Point(screenWork.Left, screenWork.Top));
        var monBottomRight = transform.Transform(new System.Windows.Point(screenWork.Right, screenWork.Bottom));

        double tgtLeft = tgtTopLeft.X;
        double tgtTop = tgtTopLeft.Y;
        double tgtRight = tgtBottomRight.X;
        double tgtHeight = tgtBottomRight.Y - tgtTopLeft.Y;

        double gap = 4;
        double targetLeft;
        if (tgtRight + gap + Width <= monBottomRight.X)
        {
            // Preferred: right outside edge of QQ / WeChat
            targetLeft = tgtRight + gap;
        }
        else if (tgtLeft - gap - Width >= monTopLeft.X)
        {
            // Fallback when target is near right monitor edge: left outside edge
            targetLeft = tgtLeft - gap - Width;
        }
        else
        {
            // Target spans almost full screen width (e.g. maximized): tuck neatly along right edge instead of covering left sidebar at x=0
            targetLeft = Math.Max(monTopLeft.X, monBottomRight.X - Width - 6);
        }

        double targetTop = Math.Clamp(tgtTop, monTopLeft.Y, Math.Max(monTopLeft.Y, monBottomRight.Y - MinHeight));
        double maxHeight = Math.Max(MinHeight, monBottomRight.Y - targetTop);
        double targetHeight = Math.Clamp(tgtHeight, MinHeight, maxHeight);

        Left = targetLeft;
        Top = targetTop;
        Height = targetHeight;

        UpdateDockVisual(waiting: false);
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        _settingsService.Current.TopMost = !_settingsService.Current.TopMost;
        Topmost = _settingsService.Current.TopMost;
        _settingsService.Save();
        UpdatePinVisual();
        SetStatus(Topmost ? "窗口已置顶" : "已取消窗口置顶");
    }

    private void UpdatePinVisual()
    {
        PinBtn.Foreground = Topmost
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 183, 245))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(130, 142, 162));
        PinBtn.ToolTip = Topmost ? "取消窗口置顶" : "窗口置顶";
    }

    private void OnToggleCompactClick(object sender, RoutedEventArgs e)
    {
        bool enteringCompact = !_settingsService.Current.CompactMode;
        if (enteringCompact)
        {
            _normalWidth = Math.Max(340, Width);
            _settingsService.Current.WindowWidth = _normalWidth;
            Width = 280;
        }
        else
        {
            Width = Math.Max(340, _normalWidth);
        }

        _settingsService.Current.CompactMode = enteringCompact;
        _settingsService.Save();
        ApplyCompactLayout(enteringCompact);
        RefreshGrid();
    }

    private void ApplyCompactLayout(bool compact)
    {
        SearchToolbar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        FilterBar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateDockVisual(waiting: _settingsService.Current.DockTarget != DockTarget.None && !_qqTracker.IsAttached);
        if (compact)
        {
            InfoBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            SetupWeChatInfoBanner();
        }
    }

    private void ToggleCapture()
    {
        _settingsService.Current.AutoCaptureClipboard = !_settingsService.Current.AutoCaptureClipboard;
        _settingsService.Save();
        _trayService.UpdateCaptureState(_settingsService.Current.AutoCaptureClipboard);
        SetStatus(_settingsService.Current.AutoCaptureClipboard
            ? "已开启剪贴板自动捕获"
            : "已暂停剪贴板自动捕获");
    }

    private async void OnGrabStickerClick(object sender, RoutedEventArgs e)
    {
        await LaunchScreenCaptureAsync();
    }

    private async Task LaunchScreenCaptureAsync()
    {
        if (_isCapturingOverlay) return;
        _isCapturingOverlay = true;

        bool wasVisible = IsVisible;
        double prevOpacity = Opacity;
        try
        {
            // Temporarily hide our own window so it never covers WeChat during selection or GIF recording
            Opacity = 0;
            await Task.Delay(90);

            var overlay = new StickerCaptureOverlayWindow();
            overlay.ShowDialog();

            if (overlay.SelectedAction == CaptureOverlayAction.StaticPng && overlay.CapturedStaticPngBytes != null)
            {
                Opacity = prevOpacity;
                if (wasVisible && !IsVisible) Show();
                await ImportBytesWithDedupPromptAsync(
                    overlay.CapturedStaticPngBytes,
                    StickerSource.DragDropImport,
                    $"微信表情_{DateTime.Now:HHmmss}",
                    originalPath: null,
                    copyToClipboard: true);
            }
            else if (overlay.SelectedAction == CaptureOverlayAction.RecordGif && !overlay.SelectedPhysicalRect.IsEmpty)
            {
                // Allow DWM to flush the closed overlay frame completely before frame 0 capture
                await Task.Delay(150);
                await RecordGifFromRectAsync(overlay.SelectedPhysicalRect, prevOpacity, wasVisible);
            }
        }
        finally
        {
            Opacity = prevOpacity;
            if (wasVisible && !IsVisible) Show();
            _isCapturingOverlay = false;
        }
    }

    private async Task RecordGifFromRectAsync(System.Drawing.Rectangle physicalRect, double restoreOpacity, bool restoreVisible)
    {
        using var cts = new CancellationTokenSource();
        var hud = new GifRecordingHudWindow();
        hud.StopRequested += () => cts.Cancel();

        // Position HUD below or above the recording rectangle so it never blocks the sticker itself
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var topLeft = source.CompositionTarget.TransformFromDevice.Transform(
                new System.Windows.Point(physicalRect.Left, physicalRect.Top));
            var bottomRight = source.CompositionTarget.TransformFromDevice.Transform(
                new System.Windows.Point(physicalRect.Right, physicalRect.Bottom));

            hud.Left = Math.Max(12, topLeft.X);
            hud.Top = (bottomRight.Y + 56 < SystemParameters.WorkArea.Bottom)
                ? bottomRight.Y + 10
                : Math.Max(12, topLeft.Y - 56);
        }

        hud.Show();
        SetStatus("正在录制微信动图，建议录满 1.5~2 个循环后点击停止（最长 15 秒 / 约 250 帧）...");

        var rawFrames = await Task.Run(() => ScreenGifRecorder.RecordRawFramesAsync(
            physicalRect,
            cts.Token,
            maxDurationMs: 15000,
            onProgress: (frames, secs) =>
            {
                Dispatcher.BeginInvoke(() => hud.UpdateProgress(frames, secs));
            }));

        try { hud.Close(); } catch { }

        if (rawFrames.Count == 0)
        {
            SetStatus("未录制到画面，请重试");
            return;
        }

        try
        {
            // Automatically detect the best seamless single animation loop!
            SetStatus("正在智能分析并修复最佳无缝循环...");
            var detection = await Task.Run(() => GifLoopDetector.DetectBestLoop(rawFrames));

            var editor = new GifLoopEditorWindow(rawFrames, detection);
            if (editor.ShowDialog() != true || editor.ExportedBytes == null || editor.ExportedBytes.Length == 0)
            {
                SetStatus("已取消保存动图");
                return;
            }

            // Restore MainWindow cleanly before any potential DuplicateStickerDialog modal
            Opacity = restoreOpacity;
            if (restoreVisible && !IsVisible) Show();

            await ImportBytesWithDedupPromptAsync(
                editor.ExportedBytes,
                StickerSource.DragDropImport,
                editor.ExportedIsAnimated ? $"微信动图_{DateTime.Now:HHmmss}" : $"微信表情_{DateTime.Now:HHmmss}",
                originalPath: null,
                copyToClipboard: true,
                customSuccessMessage: editor.ExportedIsAnimated
                    ? $"已保存无缝循环动图 GIF（{editor.ExportedFrameCount}帧）并复制 — 可直接拖进 QQ！"
                    : "已存为高清 PNG 静图并复制 — 可直接拖进 QQ！");
        }
        finally
        {
            foreach (var f in rawFrames)
                f.Dispose();
        }
    }

    private async Task ImportBytesWithDedupPromptAsync(
        byte[] rawBytes,
        StickerSource source,
        string? displayName,
        string? originalPath,
        bool copyToClipboard,
        string? customSuccessMessage = null)
    {
        var prepared = await _libraryService.PrepareImportFromBytesAsync(
            rawBytes,
            source,
            displayName,
            originalPath,
            _settingsService.Current.SmartDedupEnabled,
            _settingsService.Current.SmartDedupThreshold);

        if (prepared == null)
        {
            SetStatus("无法识别该图片格式");
            return;
        }

        await HandlePreparedImportWithDedupAsync(prepared, copyToClipboard, customSuccessMessage);
    }

    private async Task HandlePreparedImportWithDedupAsync(
        PreparedStickerImport prepared,
        bool copyToClipboard,
        string? customSuccessMessage = null)
    {
        if (prepared.SimilarMatch != null)
        {
            var match = prepared.SimilarMatch;
            var dlg = new DuplicateStickerDialog(
                match.ExistingItem,
                prepared,
                match.SimilarityPercent,
                match.IsExactHash);

            if (IsVisible && WindowState != WindowState.Minimized)
                dlg.Owner = this;

            bool confirmed = dlg.ShowDialog() == true;
            var choice = confirmed ? dlg.Resolution : DuplicateResolution.KeepExisting;

            if (choice == DuplicateResolution.KeepExisting)
            {
                var updated = _libraryService.MoveToFront(match.ExistingItem.Id);
                _allStickers.Clear();
                _allStickers.AddRange(updated);
                RefreshGrid();
                GridScrollViewer.ScrollToHome();
                if (copyToClipboard)
                    _clipboardService.CopyStickerForQQ(match.ExistingItem, silent: true);
                SetStatus($"已智能去重：保留已有表情「{match.ExistingItem.DisplayName}」并移到最前（相似度 {match.SimilarityPercent:F0}%）");
                return;
            }

            if (choice == DuplicateResolution.ReplaceExisting && !match.IsExactHash)
            {
                string oldId = match.ExistingItem.Id;
                var replaced = await _libraryService.ReplaceExistingStickerAsync(match.ExistingItem, prepared);
                _allStickers.RemoveAll(x => x.Id.Equals(oldId, StringComparison.OrdinalIgnoreCase));
                UpsertStickerInMemory(replaced, bringToFront: true);
                RefreshGrid();
                if (copyToClipboard)
                    _clipboardService.CopyStickerForQQ(replaced, silent: true);
                SetStatus($"已用新表情替换库中旧表情「{replaced.DisplayName}」 — 可直接拖进 QQ！");
                return;
            }
        }

        var res = await _libraryService.CommitPreparedImportAsync(prepared);
        if (res.Success && res.Item != null)
        {
            UpsertStickerInMemory(res.Item, bringToFront: true);
            RefreshGrid();
            if (copyToClipboard)
                _clipboardService.CopyStickerForQQ(res.Item, silent: true);
            SetStatus(customSuccessMessage ?? $"已入库 {res.Item.Format} 表情「{res.Item.DisplayName}」 — 可直接拖进 QQ！");
        }
    }

    private async Task RunLibraryDuplicateScanAsync()
    {
        double threshold = _settingsService.Current.SmartDedupThreshold;
        SetStatus($"正在扫描表情库中相似度 ≥ {threshold:F0}% 的重复表情...");

        var pairs = await _libraryService.FindSimilarPairsInLibraryAsync(threshold);
        if (pairs.Count == 0)
        {
            SetStatus($"扫描完成：未发现相似度 ≥ {threshold:F0}% 的重复表情");
            System.Windows.MessageBox.Show(
                $"扫描完成！当前表情库中没有相似度 ≥ {threshold:F0}% 的重复表情。",
                "智能去重扫描",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var deletedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int removedCount = 0;

        for (int i = 0; i < pairs.Count; i++)
        {
            var (older, newer, sim) = pairs[i];
            if (deletedIds.Contains(older.Id) || deletedIds.Contains(newer.Id))
                continue;

            var dlg = new DuplicateStickerDialog(older, newer, sim, i + 1, pairs.Count) { Owner = this };
            if (dlg.ShowDialog() != true)
                break; // User closed dialog to stop scanning early

            if (dlg.Resolution == DuplicateResolution.KeepExisting)
            {
                _libraryService.Delete(newer);
                _allStickers.RemoveAll(x => x.Id.Equals(newer.Id, StringComparison.OrdinalIgnoreCase));
                deletedIds.Add(newer.Id);
                removedCount++;
                RefreshGrid();
            }
            else if (dlg.Resolution == DuplicateResolution.ReplaceExisting)
            {
                _libraryService.Delete(older);
                _allStickers.RemoveAll(x => x.Id.Equals(older.Id, StringComparison.OrdinalIgnoreCase));
                deletedIds.Add(older.Id);
                removedCount++;
                RefreshGrid();
            }
        }

        SetStatus(removedCount > 0
            ? $"智能去重完成：共清理了 {removedCount} 个重复表情"
            : "智能去重扫描已结束，未删除表情");
    }

    private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        RefreshGrid();
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
            RefreshGrid();
    }

    private async void OnQuickImportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择表情包图片文件（支持 GIF / PNG / JPG / WebP / 微信无后缀表情）",
            Multiselect = true,
            Filter = "表情图片|*.gif;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.dat|所有文件|*.*"
        };

        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0)
            return;

        // Interactive dedup prompt for 1-3 selected files
        if (_settingsService.Current.SmartDedupEnabled && dlg.FileNames.Length <= 3)
        {
            foreach (var file in dlg.FileNames)
            {
                var prepared = await _libraryService.PrepareImportFromFileAsync(
                    file,
                    StickerSource.FolderImport,
                    checkSimilarity: true,
                    _settingsService.Current.SmartDedupThreshold);
                if (prepared != null)
                    await HandlePreparedImportWithDedupAsync(prepared, copyToClipboard: false);
            }
            return;
        }

        int added = 0;
        foreach (var file in dlg.FileNames)
        {
            var res = await _libraryService.ImportFileAsync(file, StickerSource.FolderImport);
            if (res.Success && res.Item != null)
            {
                UpsertStickerInMemory(res.Item, bringToFront: true);
                if (res.IsNew) added++;
            }
        }

        RefreshGrid();
        SetStatus(added > 0 ? $"成功导入 {added} 个表情，可直接拖进 QQ 聊天框" : "选中的表情已在库中或无法解码");
    }

    private async void OnImportFolderClick(object sender, RoutedEventArgs e)
    {
        var folder = FolderPicker.PickFolder("选择包含表情包的文件夹（如微信 CustomEmotion 或本地动图文件夹）");
        if (string.IsNullOrWhiteSpace(folder))
            return;

        SetStatus("正在扫描导入文件夹...");
        var (added, _, encrypted) = await _libraryService.ImportFolderAsync(
            folder,
            StickerSource.FolderImport,
            item => Dispatcher.Invoke(() => UpsertStickerInMemory(item, bringToFront: true)));

        RefreshGrid();
        SetStatus(added > 0
            ? $"从文件夹导入 {added} 个表情" + (encrypted > 0 ? $"（跳过 {encrypted} 个加密文件）" : "")
            : (encrypted > 0 ? $"目录中 {encrypted} 个文件已加密，请在微信内右键「复制」表情捕获" : "未在文件夹中找到可导入的图片"));
    }

    private async void OnSyncNowClick(object sender, RoutedEventArgs e)
    {
        await StartWeChatSyncAsync();
    }

    private void OnOpenMobileSyncClick(object sender, RoutedEventArgs e)
    {
        var dlg = new MobileSyncWindow(_lanSyncServer, _webDavSyncService, _s3SyncService, _settingsService) { Owner = this };
        dlg.ShowDialog();
        _webDavAutoSync.ResetQuotaBackoff();
        UpdateMobileSyncVisual();
    }

    private void UpdateMobileSyncVisual()
    {
        if (MobileSyncBtn == null) return;
        bool running = _lanSyncServer.IsRunning;
        MobileSyncBtn.Foreground = running
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(168, 178, 198));
        MobileSyncBtn.ToolTip = running
            ? $"手机局域网同步运行中（端口 {_lanSyncServer.ActivePort} · 同步码 {_lanSyncServer.Token}）"
            : "手机局域网同步（安卓端扫码互传表情）";
    }

    private async void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_settingsService.Current, _weChatEnv) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _settingsService.Save();
            Opacity = Math.Clamp(_settingsService.Current.WindowOpacity, 0.65, 1.0);
            _trayService.UpdateCaptureState(_settingsService.Current.AutoCaptureClipboard);
            RefreshGrid();

            if (dlg.ScanDuplicatesRequested)
            {
                await RunLibraryDuplicateScanAsync();
            }
            else if (dlg.RescanRequested)
            {
                await StartWeChatSyncAsync();
            }
            else
            {
                _folderSyncService.StartWatching(GetAllSyncFolders());
                SetStatus("设置已保存");
            }
        }
    }

    private void OnDismissBannerClick(object sender, RoutedEventArgs e)
    {
        _settingsService.Current.DismissedWeChat4Banner = true;
        _settingsService.Save();
        InfoBanner.Visibility = Visibility.Collapsed;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        MinimizeWindowSafely();
    }

    private void MinimizeWindowSafely()
    {
        var myHwnd = new WindowInteropHelper(this).Handle;
        if (myHwnd != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(myHwnd, NativeMethods.SW_MINIMIZE);
        }
        else
        {
            WindowState = WindowState.Minimized;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_settingsService.Current.MinimizeToTrayOnClose)
        {
            Hide();
            _trayService.ShowBalloon("WQ表情桥仍在后台运行", "在微信复制表情会自动捕获；按 Alt+Q 随时呼出面板");
        }
        else
        {
            ExitApplication();
        }
    }

    private void ToggleWindowVisibility()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            Hide();
        }
        else
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }
    }

    private void OpenLibraryFolder()
    {
        try
        {
            Process.Start("explorer.exe", _libraryService.StickersDirectory);
        }
        catch { }
    }

    private async Task CheckDesktopUpdateSilentlyAsync()
    {
        try
        {
            var latest = await AppUpdateService.CheckLatestReleaseAsync();
            if (latest != null && AppUpdateService.IsNewerVersion(latest.VersionNumber))
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    SetStatus($"🎉 发现新版本 {latest.TagName}（当前 v{AppUpdateService.CurrentVersion}），可在 GitHub Release 下载更新");
                });
            }
        }
        catch { }
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private void SaveWindowBounds()
    {
        if (WindowState == WindowState.Normal)
        {
            _settingsService.Current.WindowLeft = Left;
            _settingsService.Current.WindowTop = Top;
            if (!_settingsService.Current.CompactMode)
                _settingsService.Current.WindowWidth = Width;
            _settingsService.Current.WindowHeight = Height;
            _settingsService.Save();
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowBounds();

        if (!_isExiting && _settingsService.Current.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        CleanupResources();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        SaveWindowBounds();
        CleanupResources();
        System.Windows.Application.Current.Shutdown();
    }

    private void CleanupResources()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.RemoveClipboardFormatListener(hwnd);
                NativeMethods.UnregisterHotKey(hwnd, HotkeyIdToggle);
                NativeMethods.UnregisterHotKey(hwnd, HotkeyIdGrab);
            }
            if (_foregroundHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
            try { _recentEmojiRefreshCts?.Cancel(); } catch { }
            _recentEmojiRefreshCts?.Dispose();
            _hwndSource?.RemoveHook(WndProc);
            _webDavAutoSync.Dispose();
            _lanSyncServer.Dispose();
            _qqTracker.Dispose();
            _folderSyncService.Dispose();
            _trayService.Dispose();
        }
        catch { }
    }
}
