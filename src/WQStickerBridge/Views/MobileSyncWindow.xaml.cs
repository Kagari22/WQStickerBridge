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
    private readonly SettingsService _settingsService;
    private List<LanAddressCandidate> _ipCandidates = new();
    private bool _initializing = true;

    public MobileSyncWindow(LanSyncServerService syncServer, SettingsService settingsService)
    {
        InitializeComponent();
        _syncServer = syncServer;
        _settingsService = settingsService;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.EnableWindows11RoundedCorners(hwnd);
        };

        // Auto-start server when opening this window for zero-friction UX
        if (!_syncServer.IsRunning)
        {
            _syncServer.Start(out _);
        }

        LoadIpCandidates();
        AutoStartCheckBox.IsChecked = _settingsService.Current.LanSyncAutoStart;
        RefreshLogList();
        UpdateUiState();

        _syncServer.ActivityLogged += OnActivityLogged;
        _syncServer.RunningStateChanged += OnRunningStateChanged;
        Closed += (_, _) =>
        {
            _syncServer.ActivityLogged -= OnActivityLogged;
            _syncServer.RunningStateChanged -= OnRunningStateChanged;
        };

        _initializing = false;
    }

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

        RenderQrCode();
    }

    private void RenderQrCode()
    {
        try
        {
            string payload = _syncServer.BuildPairingQrPayload(GetSelectedIp());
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
            QrImage.Source = bmp;
        }
        catch
        {
            QrImage.Source = null;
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
            RenderQrCode();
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
