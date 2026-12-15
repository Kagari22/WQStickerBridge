using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace WQStickerBridge.Services;

public static class ScreenCaptureHelper
{
    public static Bitmap CaptureRect(Rectangle physicalRect)
    {
        int w = Math.Max(1, physicalRect.Width);
        int h = Math.Max(1, physicalRect.Height);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(physicalRect.Left, physicalRect.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
        return bmp;
    }

    public static byte[] BitmapToPngBytes(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>
    /// Fast pixel-difference ratio [0..1] between two same-size 32bpp bitmaps.
    /// </summary>
    public static double ComputeDiffRatio(Bitmap a, Bitmap b, int channelTolerance = 14)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            return 1.0;

        int w = a.Width;
        int h = a.Height;
        var rect = new Rectangle(0, 0, w, h);

        var dataA = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var dataB = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int totalBytes = Math.Abs(dataA.Stride) * h;
            byte[] bufA = new byte[totalBytes];
            byte[] bufB = new byte[totalBytes];
            Marshal.Copy(dataA.Scan0, bufA, 0, totalBytes);
            Marshal.Copy(dataB.Scan0, bufB, 0, totalBytes);

            int diffPixels = 0;
            int sampledPixels = 0;
            int stride = Math.Abs(dataA.Stride);

            // Sample every 2nd pixel for speed (<0.5ms)
            for (int y = 0; y < h; y += 2)
            {
                int row = y * stride;
                for (int x = 0; x < w; x += 2)
                {
                    int idx = row + x * 4;
                    int db = Math.Abs(bufA[idx] - bufB[idx]);
                    int dg = Math.Abs(bufA[idx + 1] - bufB[idx + 1]);
                    int dr = Math.Abs(bufA[idx + 2] - bufB[idx + 2]);
                    sampledPixels++;
                    if (dr + dg + db > channelTolerance * 3)
                        diffPixels++;
                }
            }

            return sampledPixels == 0 ? 0.0 : (double)diffPixels / sampledPixels;
        }
        finally
        {
            a.UnlockBits(dataA);
            b.UnlockBits(dataB);
        }
    }
}
