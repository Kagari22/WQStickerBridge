using System;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WQStickerBridge.Helpers;

internal static class IconGenerator
{
    private static readonly Uri IcoPackUri = new("pack://application:,,,/Assets/app.ico", UriKind.Absolute);
    private static readonly Uri PngPackUri = new("pack://application:,,,/Assets/app.png", UriKind.Absolute);

    public static Icon CreateTrayIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(IcoPackUri);
            if (streamInfo != null)
            {
                using var stream = streamInfo.Stream;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                ms.Position = 0;
                return new Icon(ms);
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public static ImageSource CreateWindowIcon()
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = PngPackUri;
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
