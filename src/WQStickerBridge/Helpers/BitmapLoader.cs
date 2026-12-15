using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace WQStickerBridge.Helpers;

internal static class BitmapLoader
{
    /// <summary>
    /// Loads a BitmapImage fully into memory so the underlying file on disk is NEVER locked.
    /// </summary>
    public static BitmapImage? LoadUnlocked(string filePath, int decodePixelWidth = 180)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth > 0)
                bmp.DecodePixelWidth = decodePixelWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
