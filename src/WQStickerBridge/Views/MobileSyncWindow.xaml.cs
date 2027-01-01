using System;
using System.Collections.Generic;
using System.IO;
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
    private readonly S3SyncService _s3Service;
    private readonly SettingsService _settingsService;
    private List<LanAddressCandidate> _ipCandidates = new();
    private bool _initializing = true;
    private bool _webDavBusy;
    private bool _s3Busy;

    public MobileSyncWindow(
        LanSyncServerService syncServer,
        WebDavSyncService webDavService,
        S3SyncService s3Service,
        SettingsService settingsService)
    {
        InitializeComponent();
        _syncServer = syncServer;
        _webDavService = webDavService;
        _s3Service = s3Service;
        _settingsService = settingsService;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.EnableWindows11RoundedCorners(hwnd);
        };

        // Load saved S3 & WebDAV settings
        var s = _settingsService.Current;
        S3EndpointBox.Text = s.S3Endpoint ?? string.Empty;
        S3BucketBox.Text = s.S3Bucket ?? string.Empty;
        S3RegionBox.Text = string.IsNullOrWhiteSpace(s.S3Region) ? "auto" : s.S3Region;
        S3PrefixBox.Text = string.IsNullOrWhiteSpace(s.S3Prefix) ? "WQStickerBridge" : s.S3Prefix;
        S3AccessKeyBox.Text = s.S3AccessKeyId ?? string.Empty;
        S3SecretKeyBox.Password = s.S3SecretAccessKey ?? string.Empty;
        S3PathStyleCheckBox.IsChecked = s.S3ForcePathStyle;

        WebDavUrlBox.Text = string.IsNullOrWhiteSpace(s.WebDavUrl) ? "https://dav.jianguoyun.com/dav/" : s.WebDavUrl;
        WebDavFolderBox.Text = string.IsNullOrWhiteSpace(s.WebDavFolder) ? "WQStickerBridge" : s.WebDavFolder;
        WebDavUserBox.Text = s.WebDavUsername ?? string.Empty;
        WebDavPassBox.Password = s.WebDavPassword ?? string.Empty;

        S3RealtimeSyncCheckBox.IsChecked = s.WebDavRealtimeSyncEnabled;
        WebDavRealtimeSyncCheckBox.IsChecked = s.WebDavRealtimeSyncEnabled;
        S3AutoSyncCheckBox.IsChecked = s.WebDavAutoSyncOnStartup;
        WebDavAutoSyncCheckBox.IsChecked = s.WebDavAutoSyncOnStartup;

        // Restore preferred tab
        string pref = (s.PreferredSyncMode ?? "s3").Trim().ToLowerInvariant();
        if (pref == "lan")
        {
            ModeLanTab.IsChecked = true;
            if (!_syncServer.IsRunning)
                _syncServer.Start(out _);
        }
        else if (pref == "webdav")
        {
            ModeWebDavTab.IsChecked = true;
        }
        else
        {
            ModeS3Tab.IsChecked = true;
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
            SaveS3Fields();
            SaveWebDavFields();
            _syncServer.ActivityLogged -= OnActivityLogged;
            _syncServer.RunningStateChanged -= OnRunningStateChanged;
        };

        _initializing = false;
    }

    private void OnSyncModeTabChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        string mode = ModeLanTab.IsChecked == true
            ? "lan"
            : (ModeWebDavTab.IsChecked == true ? "webdav" : "s3");
        _settingsService.Current.PreferredSyncMode = mode;
        _settingsService.Save();

        if (mode == "lan" && !_syncServer.IsRunning)
        {
            _syncServer.Start(out _);
            UpdateUiState();
        }
        ApplyTabVisibility();
    }

    private void ApplyTabVisibility()
    {
        S3Panel.Visibility = ModeS3Tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WebDavPanel.Visibility = ModeWebDavTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LanPanel.Visibility = ModeLanTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- Shared Realtime / Startup Checkboxes ---

    private void OnRealtimeSyncChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool val = sender == S3RealtimeSyncCheckBox
            ? S3RealtimeSyncCheckBox.IsChecked == true
            : WebDavRealtimeSyncCheckBox.IsChecked == true;
        _initializing = true;
        S3RealtimeSyncCheckBox.IsChecked = val;
        WebDavRealtimeSyncCheckBox.IsChecked = val;
        _initializing = false;
        _settingsService.Current.WebDavRealtimeSyncEnabled = val;
        _settingsService.Save();
    }

    private void OnAutoSyncOnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool val = sender == S3AutoSyncCheckBox
            ? S3AutoSyncCheckBox.IsChecked == true
            : WebDavAutoSyncCheckBox.IsChecked == true;
        _initializing = true;
        S3AutoSyncCheckBox.IsChecked = val;
        WebDavAutoSyncCheckBox.IsChecked = val;
        _initializing = false;
        _settingsService.Current.WebDavAutoSyncOnStartup = val;
        _settingsService.Save();
    }

    // --- S3 Tab Logic ---

    private S3Config ReadAndSaveS3Config()
    {
        SaveS3Fields();
        var s = _settingsService.Current;
        return new S3Config(s.S3Endpoint, s.S3Bucket, s.S3Region, s.S3Prefix, s.S3AccessKeyId, s.S3SecretAccessKey, s.S3ForcePathStyle);
    }

    private void SaveS3Fields()
    {
        var s = _settingsService.Current;
        s.S3Endpoint = S3EndpointBox.Text.Trim();
        s.S3Bucket = S3BucketBox.Text.Trim();
        s.S3Region = string.IsNullOrWhiteSpace(S3RegionBox.Text) ? "auto" : S3RegionBox.Text.Trim();
        s.S3Prefix = string.IsNullOrWhiteSpace(S3PrefixBox.Text) ? "WQStickerBridge" : S3PrefixBox.Text.Trim();
        s.S3AccessKeyId = S3AccessKeyBox.Text.Trim();
        s.S3SecretAccessKey = S3SecretKeyBox.Password;
        s.S3ForcePathStyle = S3PathStyleCheckBox.IsChecked == true;
        _settingsService.Save();
    }

    private void OnPresetR2Click(object sender, RoutedEventArgs e)
    {
        S3EndpointBox.Text = "https://<你的AccountID>.r2.cloudflarestorage.com";
        S3RegionBox.Text = "auto";
        if (string.IsNullOrWhiteSpace(S3PrefixBox.Text)) S3PrefixBox.Text = "WQStickerBridge";
        S3PathStyleCheckBox.IsChecked = true;
        SetS3Status("已套用 Cloudflare R2 预设（永久免费 10GB · 零出站费）：请替换 <你的AccountID> 并填入 R2 API Token 的 AccessKey/SecretKey", isError: false);
    }

    private void OnPresetCosClick(object sender, RoutedEventArgs e)
    {
        S3EndpointBox.Text = "https://cos.ap-shanghai.myqcloud.com";
        S3RegionBox.Text = "ap-shanghai";
        if (string.IsNullOrWhiteSpace(S3PrefixBox.Text)) S3PrefixBox.Text = "WQStickerBridge";
        S3PathStyleCheckBox.IsChecked = false;
        SetS3Status("已套用腾讯云 COS 预设：请按存储桶所在地域调整 Endpoint/Region，Bucket 需填完整名（如 wq-125xxxxxxx）", isError: false);
    }

    private void OnPresetOssClick(object sender, RoutedEventArgs e)
    {
        S3EndpointBox.Text = "https://oss-cn-hangzhou.aliyuncs.com";
        S3RegionBox.Text = "cn-hangzhou";
        if (string.IsNullOrWhiteSpace(S3PrefixBox.Text)) S3PrefixBox.Text = "WQStickerBridge";
        S3PathStyleCheckBox.IsChecked = false;
        SetS3Status("已套用阿里云 OSS 预设（自动使用 Virtual-Hosted 模式）：请按 Bucket 地域填写 Endpoint、Region 和 RAM 密钥", isError: false);
    }

    private void OnPresetQiniuClick(object sender, RoutedEventArgs e)
    {
        S3EndpointBox.Text = "https://s3.cn-east-1.qiniucs.com";
        S3RegionBox.Text = "cn-east-1";
        if (string.IsNullOrWhiteSpace(S3PrefixBox.Text)) S3PrefixBox.Text = "WQStickerBridge";
        S3PathStyleCheckBox.IsChecked = true;
        SetS3Status("已套用七牛云 Kodo S3 预设（每月免费 10GB）：请按存储区域修改 cn-east-1/cn-north-1/cn-south-1 并填入 AK/SK", isError: false);
    }

    private void OnPresetMinioClick(object sender, RoutedEventArgs e)
    {
        S3EndpointBox.Text = "http://127.0.0.1:9000";
        S3RegionBox.Text = "us-east-1";
        if (string.IsNullOrWhiteSpace(S3PrefixBox.Text)) S3PrefixBox.Text = "WQStickerBridge";
        S3PathStyleCheckBox.IsChecked = true;
        SetS3Status("已套用 MinIO 自建预设：请替换为你的 MinIO 地址、Bucket 和 AccessKey/SecretKey", isError: false);
    }

    private async void OnS3TestClick(object sender, RoutedEventArgs e)
    {
        if (_s3Busy) return;
        var cfg = ReadAndSaveS3Config();
        SetS3Busy(true, "正在验证 S3 SigV4 签名与存储桶访问...");
        try
        {
            var res = await _s3Service.TestConnectionAsync(cfg);
            SetS3Status(res.Success ? $"✅ {res.Message}" : $"⚠️ {res.Message}", isError: !res.Success);
        }
        finally
        {
            SetS3Busy(false);
        }
    }

    private async void OnS3SyncNowClick(object sender, RoutedEventArgs e)
    {
        if (_s3Busy) return;
        var cfg = ReadAndSaveS3Config();
        if (!cfg.IsConfigured)
        {
            SetS3Status("⚠️ 请先填写完整的 S3 Endpoint、Bucket、AccessKey 和 SecretKey", isError: true);
            return;
        }

        _settingsService.Current.PreferredSyncMode = "s3";
        _settingsService.Save();

        SetS3Busy(true, "正在连接 S3 对象存储...");
        try
        {
            var res = await _s3Service.SyncBidirectionalAsync(cfg, (stage, cur, total) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    S3StatusText.Text = stage;
                    if (total > 0)
                    {
                        S3ProgressBar.IsIndeterminate = false;
                        S3ProgressBar.Maximum = total;
                        S3ProgressBar.Value = cur;
                    }
                    else
                    {
                        S3ProgressBar.IsIndeterminate = true;
                    }
                });
            });

            SetS3Status(res.Success ? $"✅ {res.Message}" : $"⚠️ {res.Message}", isError: !res.Success);
        }
        finally
        {
            SetS3Busy(false);
        }
    }

    private void OnShowS3QrClick(object sender, RoutedEventArgs e)
    {
        var cfg = ReadAndSaveS3Config();
        if (!cfg.IsConfigured)
        {
            SetS3Status("⚠️ 请先填写完整的 S3 配置，再生成手机导入二维码", isError: true);
            return;
        }

        if (S3QrCard.Visibility == Visibility.Visible)
        {
            S3QrCard.Visibility = Visibility.Collapsed;
            return;
        }

        string payload = S3SyncService.BuildConfigQrPayload(cfg);
        S3QrImage.Source = RenderQrBitmap(payload);
        S3QrCard.Visibility = Visibility.Visible;
        SetS3Status("已生成 S3 配置二维码：打开安卓端「电脑同步 → 扫码」即可免输入一键切换 S3 同步", isError: false);
    }

    private void SetS3Busy(bool busy, string? status = null)
    {
        _s3Busy = busy;
        S3TestBtn.IsEnabled = !busy;
        S3SyncBtn.IsEnabled = !busy;
        S3ProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        S3ProgressBar.IsIndeterminate = busy;
        if (!string.IsNullOrWhiteSpace(status))
            SetS3Status(status, isError: false);
    }

    private void SetS3Status(string text, bool isError)
    {
        S3StatusText.Text = text;
        S3StatusText.Foreground = new SolidColorBrush(isError
            ? System.Windows.Media.Color.FromRgb(253, 164, 175)
            : (text.StartsWith("✅")
                ? System.Windows.Media.Color.FromRgb(110, 231, 183)
                : System.Windows.Media.Color.FromRgb(157, 176, 204)));
        S3StatusCard.BorderBrush = new SolidColorBrush(isError
            ? System.Windows.Media.Color.FromRgb(168, 45, 65)
            : (text.StartsWith("✅")
                ? System.Windows.Media.Color.FromRgb(22, 146, 100)
                : System.Windows.Media.Color.FromRgb(37, 51, 72)));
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

    private void OnPresetInfiniCloudClick(object sender, RoutedEventArgs e)
    {
        WebDavUrlBox.Text = "https://<你的节点名>.infini-cloud.net/dav/";
        if (string.IsNullOrWhiteSpace(WebDavFolderBox.Text))
            WebDavFolderBox.Text = "WQStickerBridge";
        SetWebDavStatus("已填入 InfiniCLOUD 模板（免费 20GB 无月限流）：请在 My Page → Apps Connection 复制你的节点 URL、ID 和 Apps Password", isError: false);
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

        _settingsService.Current.PreferredSyncMode = "webdav";
        _settingsService.Save();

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
