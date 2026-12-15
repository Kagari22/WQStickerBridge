using System;
using System.Windows;
using System.Windows.Interop;
using WQStickerBridge.Helpers;

namespace WQStickerBridge.Views;

public partial class GifRecordingHudWindow : Window
{
    public event Action? StopRequested;

    public GifRecordingHudWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ExcludeFromScreenCapture(hwnd);
        };
    }

    public void UpdateProgress(int frames, double seconds)
    {
        ProgressText.Text = $"录制 GIF 动图中 {seconds:F1}s ({frames}帧)";
    }

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        StopRequested?.Invoke();
    }
}
