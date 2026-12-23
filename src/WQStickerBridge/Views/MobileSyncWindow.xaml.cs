using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using WQStickerBridge.Helpers;
using WQStickerBridge.Services;

namespace WQStickerBridge.Views;

public partial class MobileSyncWindow : Window
{
    private readonly LanSyncServerService _syncServer;
    private readonly WebDavSyncService _webDavService;
    private readonly SettingsService _settingsService;
    private List<LanAddressCandidate> _ipCandidates = new();
    private bool _initializing = true;
    private bool _webDavBusy;

    public MobileSyncWindow(
        LanSyncServerService syncServer,
        WebDavSyncService webDavService,
        SettingsService settingsService)
    {
        InitializeComponent();
        _syncServer = syncServer;
        _webDavService = webDavService;
        _settingsService = settingsService;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.EnableWindows11RoundedCorners(hwnd);
        };

        // Load WebDAV saved settings
        var s = _settingsService.Current;
        WebDavUrlBox.Text = string.IsNullOrWhiteSpace(s.WebDavUrl) ? "https://dav.jianguoyun.com/dav/" : s.WebDavUrl;
        WebDavFolderBox.Text = string.IsNullOrWhiteSpace(s.WebDavFolder) ? "WQStickerBridge" : s.WebDavFolder;
        WebDavUserBox.Text = s.WebDavUsername ?? string.Empty;
        WebDavPassBox.Password = s.WebDavPassword ?? string.Empty;
        WebDavRealtimeSyncCheckBox.IsChecked = s.WebDavRealtimeSyncEnabled;
        WebDavAutoSyncCheckBox.IsChecked = s.WebDavAutoSyncOnStartup;

        // Restore preferred tab
        if (string.Equals(s.PreferredSyncMode, "lan", StringComparison.OrdinalIgnoreCase))
        {
            ModeLanTab.IsChecked = true;
            if (!_syncServer.IsRunning)
                _syncServer.Start(out _);
        }
        else
        {
            ModeWebDavTab.IsChecked = true;
        }

        LoadIpCandidates();
        AutoStartCheckBox.IsChecked = s.LanSyncAutoStart;
        RefreshLogList();
        UpdateUiState();
        ApplyTabVisibility();

        _syncServer.ActivityLogged += OnActivityLogged;
        _syncServer.RunningStateChanged += OnRunningStateChanged;
        Closed += (_, _) =>
        {
            SaveWebDavFields();
            _syncServer.ActivityLogged -= OnActivityLogged;
            _syncServer.RunningStateChanged -= OnRunningStateChanged;
        };

        _initializing = false;
    }

    private void OnSyncModeTabChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool isLan = ModeLanTab.IsChecked == true;
        _settingsService.Current.PreferredSyncMode = isLan ? "lan" : "webdav";
        _settingsService.Save();

        if (isLan && !_syncServer.IsRunning)
        {
            _syncServer.Start(out _);
            UpdateUiState();
        }
        ApplyTabVisibility();
    }

    private void ApplyTabVisibility()
    {
        bool isLan = ModeLanTab.IsChecked == true;
        WebDavPanel.Visibility = isLan ? Visibility.Collapsed : Visibility.Visible;
        LanPanel.Visibility = isLan ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- WebDAV Tab Logic ---

    private WebDavConfig ReadAndSaveWebDavConfig()
    {
        SaveWebDavFields();
        var s = _settingsService.Current;
        return new WebDavConfig(s.WebDavUrl, s.WebDavFolder, s.WebDavUsername, s.WebDavPassword);
    }

    private void SaveWebDavFields()
    {
        var s = _settingsService.Current;
        s.WebDavUrl = WebDavUrlBox.Text.Trim();
        s.WebDavFolder = string.IsNullOrWhiteSpace(WebDavFolderBox.Text) ? "WQStickerBridge" : WebDavFolderBox.Text.Trim();
        s.WebDavUsername = WebDavUserBox.Text.Trim();
        s.WebDavPassword = WebDavPassBox.Password;
        _settingsService.Save();
    }

    private void OnPresetJianguoyunClick(object sender, RoutedEventArgs e)
    {
        WebDavUrlBox.Text = "https://dav.jianguoyun.com/dav/";
        if (string.IsNullOrWhiteSpace(WebDavFolderBox.Text))
            WebDavFolderBox.Text = "WQStickerBridge";
        SetWebDavStatus("已填入坚果云 WebDAV 地址，请填写你的坚果云邮箱和第三方应用密码", isError: false);
    }

    private void OnPresetAlistClick(object sender, RoutedEventArgs e)
    {
        WebDavUrlBox.Text = "http://你的Alist域名或IP:5244/dav/";
        if (string.IsNullOrWhiteSpace(WebDavFolderBox.Text))
            WebDavFolderBox.Text = "WQStickerBridge";
        SetWebDavStatus("已填入 Alist WebDAV 模板地址，请替换为你的真实地址和账号密码", isError: false);
    }

    private async void OnWebDavTestClick(object sender, RoutedEventArgs e)
    {
        if (_webDavBusy) return;
        var cfg = ReadAndSaveWebDavConfig();
        SetWebDavBusy(true, "正在测试 WebDAV 连接与鉴权...");
        try
        {
            var res = await _webDavService.TestConnectionAsync(cfg);
            SetWebDavStatus(res.Success ? $"✅ {res.Message}" : $"⚠️ {res.Message}", isError: !res.Success);
        }
        finally
        {
            SetWebDavBusy(false);
        }
    }

    private async void OnWebDavSyncNowClick(object sender, RoutedEventArgs e)
    {
        if (_webDavBusy) return;
        var cfg = ReadAndSaveWebDavConfig();
        if (!cfg.IsConfigured)
        {
            SetWebDavStatus("⚠️ 请先填写完整的 WebDAV 地址、账号和应用密码", isError: true);
            return;
        }

        SetWebDavBusy(true, "正在连接 WebDAV 云端目录...");
        try
        {
            var res = await _webDavService.SyncBidirectionalAsync(cfg, (stage, cur, total) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    WebDavStatusText.Text = stage;
                    if (total > 0)
                    {
                        WebDavProgressBar.IsIndeterminate = false;
                        WebDavProgressBar.Maximum = total;
                        WebDavProgressBar.Value = cur;
                    }
                    else
                    {
                        WebDavProgressBar.IsIndeterminate = true;
                    }
                });
            });

            SetWebDavStatus(res.Success ? $"✅ {res.Message}" : $"⚠️ {res.Message}", isError: !res.Success);
        }
        finally
        {
            SetWebDavBusy(false);
        }
    }

    private void OnShowWebDavQrClick(object sender, RoutedEventArgs e)
    {
        var cfg = ReadAndSaveWebDavConfig();
        if (!cfg.IsConfigured)
        {
            SetWebDavStatus("⚠️ 请先填写完整的 WebDAV 地址、账号和应用密码，再生成手机配置二维码", isError: true);
            return;
        }

        if (WebDavQrCard.Visibility == Visibility.Visible)
        {
            WebDavQrCard.Visibility = Visibility.Collapsed;
            return;
        }

        string payload = WebDavSyncService.BuildConfigQrPayload(cfg);
        WebDavQrImage.Source = RenderQrBitmap(payload);
        WebDavQrCard.Visibility = Visibility.Visible;
        SetWebDavStatus("已生成 WebDAV 配对二维码：打开安卓端「电脑同步 → 扫码」即可一键导入配置并同步", isError: false);
    }

    private void OnWebDavRealtimeSyncChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settingsService.Current.WebDavRealtimeSyncEnabled = WebDavRealtimeSyncCheckBox.IsChecked == true;
        _settingsService.Save();
    }

    private void OnWebDavAutoSyncChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settingsService.Current.WebDavAutoSyncOnStartup = WebDavAutoSyncCheckBox.IsChecked == true;
        _settingsService.Save();
    }

    private void SetWebDavBusy(bool busy, string? status = null)
    {
        _webDavBusy = busy;
        WebDavTestBtn.IsEnabled = !busy;
        WebDavSyncBtn.IsEnabled = !busy;
        WebDavProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        WebDavProgressBar.IsIndeterminate = busy;
        if (!string.IsNullOrWhiteSpace(status))
            SetWebDavStatus(status, isError: false);
    }

    private void SetWebDavStatus(string text, bool isError)
    {
        WebDavStatusText.Text = text;
        WebDavStatusText.Foreground = new SolidColorBrush(isError
            ? System.Windows.Media.Color.FromRgb(253, 164, 175)
            : (text.StartsWith("✅")
                ? System.Windows.Media.Color.FromRgb(110, 231, 183)
                : System.Windows.Media.Color.FromRgb(157, 176, 204)));
        WebDavStatusCard.BorderBrush = new SolidColorBrush(isError
            ? System.Windows.Media.Color.FromRgb(168, 45, 65)
            : (text.StartsWith("✅")
                ? System.Windows.Media.Color.FromRgb(22, 146, 100)
                : System.Windows.Media.Color.FromRgb(37, 51, 72)));
    }

    // --- LAN Tab Logic ---

    private void LoadIpCandidates()
    {
        _ipCandidates = LanSyncServerService.GetCandidateLanIps();
        if (_ipCandidates.Count == 0)
        {
            _ipCandidates.Add(new LanAddressCandidate("127.0.0.1", "127.0.0.1 (未检测到局域网连接)"));
        }

        IpComboBox.Items.Clear();
        foreach (var c in _ipCandidates)
        {
            IpComboBox.Items.Add(c.AdapterLabel);
        }
        IpComboBox.SelectedIndex = 0;
    }

    private string GetSelectedIp()
    {
        int idx = IpComboBox.SelectedIndex;
        if (idx >= 0 && idx < _ipCandidates.Count)
            return _ipCandidates[idx].Ip;
        return "127.0.0.1";
    }

    private void UpdateUiState()
    {
        bool running = _syncServer.IsRunning;
        int port = _syncServer.ActivePort > 0 ? _syncServer.ActivePort : _settingsService.Current.LanSyncPort;

        PortText.Text = port.ToString();
        TokenText.Text = _syncServer.Token;

        if (running)
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
            ServiceStatusTitle.Text = "局域网同步服务运行中";
            ServiceStatusSub.Text = "打开安卓端「WQ表情桥」→ 点击「扫码同步」即可双向同步";
            ToggleServiceBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(185, 56, 68));
            ToggleServiceLabel.Text = "停止服务";
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
            ServiceStatusTitle.Text = "局域网同步服务已停止";
            ServiceStatusSub.Text = "点击右侧「开启服务」后，手机即可扫描下方二维码连接";
            ToggleServiceBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 163, 114));
            ToggleServiceLabel.Text = "开启服务";
        }

        QrImage.Source = RenderQrBitmap(_syncServer.BuildPairingQrPayload(GetSelectedIp()));
    }

    private static BitmapImage? RenderQrBitmap(string payload)
    {
        try
        {
            using var qrGen = new QRCodeGenerator();
            using var qrData = qrGen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            var pngQr = new PngByteQRCode(qrData);
            byte[] pngBytes = pngQr.GetGraphic(8);

            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(pngBytes))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
            }
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshLogList()
    {
        LogListBox.Items.Clear();
        foreach (var line in _syncServer.GetActivityLogSnapshot())
        {
            LogListBox.Items.Add(line);
        }
    }

    private void OnActivityLogged(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            LogListBox.Items.Insert(0, line);
            while (LogListBox.Items.Count > 40)
                LogListBox.Items.RemoveAt(LogListBox.Items.Count - 1);
        });
    }

    private void OnRunningStateChanged(bool running)
    {
        Dispatcher.BeginInvoke(UpdateUiState);
    }

    private void OnIpSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_initializing)
            QrImage.Source = RenderQrBitmap(_syncServer.BuildPairingQrPayload(GetSelectedIp()));
    }

    private void OnToggleServiceClick(object sender, RoutedEventArgs e)
    {
        if (_syncServer.IsRunning)
        {
            _syncServer.Stop();
        }
        else
        {
            if (!_syncServer.Start(out var err))
            {
                System.Windows.MessageBox.Show(
                    $"无法启动局域网同步服务：{err}",
                    "手机同步",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        UpdateUiState();
    }

    private void OnCopyAddressClick(object sender, RoutedEventArgs e)
    {
        int port = _syncServer.ActivePort > 0 ? _syncServer.ActivePort : _settingsService.Current.LanSyncPort;
        string text = $"地址: {GetSelectedIp()}:{port}  同步码: {_syncServer.Token}";
        if (NativeMethods.TrySetClipboardUnicodeText(text))
        {
            ServiceStatusSub.Text = $"已复制配对信息：{text}";
        }
    }

    private void OnRegenerateTokenClick(object sender, RoutedEventArgs e)
    {
        _syncServer.RegenerateToken();
        UpdateUiState();
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settingsService.Current.LanSyncAutoStart = AutoStartCheckBox.IsChecked == true;
        _settingsService.Save();
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
