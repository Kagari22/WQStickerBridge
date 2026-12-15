using System;
using System.Threading;
using System.Windows;

namespace WQStickerBridge;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "WQStickerBridge_SingleInstance_Mutex_v1", out bool isNew);
        if (!isNew)
        {
            System.Windows.MessageBox.Show(
                "WQ表情桥已在后台运行，请点击右下角系统托盘图标或按 Alt+Q 呼出。",
                "WQ表情桥",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }
}
