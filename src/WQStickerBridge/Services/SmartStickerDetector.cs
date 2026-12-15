using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WQStickerBridge.Services;

public static class SmartStickerDetector
{
    private const int PatchHalfSize = 180;
    private const int MinStickerSize = 28;
    private const int MaxStickerSize = 330;

    /// <summary>
    /// Detects the exact sticker bounding rectangle on screen around physical point (screenX, screenY).
    /// Designed for WeChat chat windows and sticker panels (light & dark themes).
    /// </summary>
    public static Rectangle DetectOnScreen(int screenX, int screenY)
    {
        var vScreen = System.Windows.Forms.SystemInformation.VirtualScreen;
        int left = Math.Max(vScreen.Left, screenX - PatchHalfSize);
        int top = Math.Max(vScreen.Top, screenY - PatchHalfSize);
        int right = Math.Min(vScreen.Right, screenX + PatchHalfSize);
        int bottom = Math.Min(vScreen.Bottom, screenY + PatchHalfSize);

        var patchRect = Rectangle.FromLTRB(left, top, right, bottom);
        if (patchRect.Width < 32 || patchRect.Height < 32)
            return new Rectangle(screenX - 64, screenY - 64, 128, 128);

        using var patch = ScreenCaptureHelper.CaptureRect(patchRect);
        var localBox = DetectInBitmap(patch, screenX - patchRect.Left, screenY - patchRect.Top);
        return new Rectangle(
            patchRect.Left + localBox.Left,
            patchRect.Top + localBox.Top,
            localBox.Width,
            localBox.Height);
    }

    /// <summary>
    /// Detects the sticker bounding rectangle inside a bitmap around (clickX, clickY).
    /// Automatically scopes to a local 360x360 patch on large screenshots for speed & accuracy.
    /// </summary>
    public static Rectangle DetectInBitmap(Bitmap bmp, int clickX, int clickY)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        clickX = Math.Clamp(clickX, 0, w - 1);
        clickY = Math.Clamp(clickY, 0, h - 1);

        if (w > PatchHalfSize * 2 + 20 || h > PatchHalfSize * 2 + 20)
        {
            int pLeft = Math.Max(0, clickX - PatchHalfSize);
            int pTop = Math.Max(0, clickY - PatchHalfSize);
            int pRight = Math.Min(w, clickX + PatchHalfSize);
            int pBottom = Math.Min(h, clickY + PatchHalfSize);
            var subRect = Rectangle.FromLTRB(pLeft, pTop, pRight, pBottom);
            using var subBmp = bmp.Clone(subRect, PixelFormat.Format32bppArgb);
            var local = DetectInSmallBitmap(subBmp, clickX - pLeft, clickY - pTop);
            return new Rectangle(pLeft + local.Left, pTop + local.Top, local.Width, local.Height);
        }

        return DetectInSmallBitmap(bmp, clickX, clickY);
    }

    private static Rectangle DetectInSmallBitmap(Bitmap bmp, int clickX, int clickY)
    {
        int w = bmp.Width;
        int h = bmp.Height;

        var lockRect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(lockRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] buf;
        int stride = Math.Abs(data.Stride);
        try
        {
            buf = new byte[stride * h];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        // 1. Estimate canvas background color using a quantized color histogram
        //    WeChat chat/panel backgrounds are flat neutral grays (#F5F5F5, #EDEDED, #FFFFFF, #191919, #111111).
        var (bgR, bgG, bgB, bgCoverage) = EstimateBackgroundColor(buf, w, h, stride);

        if (bgCoverage < 0.08)
        {
            // No clean solid background detected -> fallback centered box
            return ClampBox(clickX - 64, clickY - 64, 128, 128, w, h);
        }

        // 2. Build foreground mask (pixels differing from background color)
        const int colorThreshold = 20;
        bool[,] fg = new bool[h, w];
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                int idx = row + x * 4;
                int b = buf[idx];
                int g = buf[idx + 1];
                int r = buf[idx + 2];
                int dist = Math.Abs(r - bgR) + Math.Abs(g - bgG) + Math.Abs(b - bgB);
                fg[y, x] = dist > colorThreshold;
            }
        }

        // 3. Find seed foreground pixel near click point
        if (!FindNearestForeground(fg, w, h, clickX, clickY, maxRadius: 24, out int seedX, out int seedY))
        {
            return ClampBox(clickX - 64, clickY - 64, 128, 128, w, h);
        }

        // 4. Connected-component flood fill (1px radius = 8-connected, avoids bridging to username/avatar!)
        var box = FloodFillBoundingBox(fg, w, h, seedX, seedY, bridgeRadius: 1);

        // If very small (e.g., cutout sticker with floating pieces), try a gentle 3px bridge
        if (box.Width < 40 || box.Height < 40)
        {
            var bridged = FloodFillBoundingBox(fg, w, h, seedX, seedY, bridgeRadius: 3);
            if (bridged.Width <= MaxStickerSize && bridged.Height <= MaxStickerSize &&
                bridged.Width >= box.Width && bridged.Height >= box.Height)
            {
                box = bridged;
            }
        }

        if (box.Width < MinStickerSize || box.Height < MinStickerSize ||
            box.Width > MaxStickerSize || box.Height > MaxStickerSize)
        {
            return ClampBox(clickX - 64, clickY - 64, 128, 128, w, h);
        }

        return box;
    }

    private static (int R, int G, int B, double Coverage) EstimateBackgroundColor(byte[] buf, int w, int h, int stride)
    {
        var counts = new Dictionary<int, (int Count, double Score, long SumR, long SumG, long SumB)>();
        int totalSampled = 0;

        for (int y = 0; y < h; y += 2)
        {
            int row = y * stride;
            for (int x = 0; x < w; x += 2)
            {
                int idx = row + x * 4;
                int b = buf[idx];
                int g = buf[idx + 1];
                int r = buf[idx + 2];

                int key = ((r >> 2) << 12) | ((g >> 2) << 6) | (b >> 2);
                int chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                // Favor neutral gray canvas backgrounds (WeChat light/dark chat bg)
                double weight = chroma <= 12 ? 2.2 : 1.0;

                if (counts.TryGetValue(key, out var entry))
                {
                    counts[key] = (entry.Count + 1, entry.Score + weight, entry.SumR + r, entry.SumG + g, entry.SumB + b);
                }
                else
                {
                    counts[key] = (1, weight, r, g, b);
                }

                totalSampled++;
            }
        }

        int bestCount = 0;
        double bestScore = -1;
        int bestR = 245, bestG = 245, bestB = 245;

        foreach (var kv in counts.Values)
        {
            if (kv.Score > bestScore)
            {
                bestScore = kv.Score;
                bestCount = kv.Count;
                bestR = (int)(kv.SumR / kv.Count);
                bestG = (int)(kv.SumG / kv.Count);
                bestB = (int)(kv.SumB / kv.Count);
            }
        }

        double coverage = totalSampled > 0 ? (double)bestCount / totalSampled : 0;
        return (bestR, bestG, bestB, coverage);
    }

    private static bool FindNearestForeground(bool[,] fg, int w, int h, int cx, int cy, int maxRadius, out int sx, out int sy)
    {
        if (fg[cy, cx])
        {
            sx = cx;
            sy = cy;
            return true;
        }

        for (int r = 1; r <= maxRadius; r++)
        {
            int minX = Math.Max(0, cx - r);
            int maxX = Math.Min(w - 1, cx + r);
            int minY = Math.Max(0, cy - r);
            int maxY = Math.Min(h - 1, cy + r);

            for (int x = minX; x <= maxX; x++)
            {
                if (fg[minY, x]) { sx = x; sy = minY; return true; }
                if (fg[maxY, x]) { sx = x; sy = maxY; return true; }
            }
            for (int y = minY; y <= maxY; y++)
            {
                if (fg[y, minX]) { sx = minX; sy = y; return true; }
                if (fg[y, maxX]) { sx = maxX; sy = y; return true; }
            }
        }

        sx = cx;
        sy = cy;
        return false;
    }

    private static Rectangle FloodFillBoundingBox(bool[,] fg, int w, int h, int seedX, int seedY, int bridgeRadius)
    {
        bool[,] visited = new bool[h, w];
        var queue = new Queue<(int X, int Y)>(4096);
        visited[seedY, seedX] = true;
        queue.Enqueue((seedX, seedY));

        int minX = seedX, maxX = seedX;
        int minY = seedY, maxY = seedY;

        while (queue.Count > 0)
        {
            var (x, y) = queue.Dequeue();
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;

            // Stop runaway growth if component gets too huge
            if (maxX - minX > MaxStickerSize + 20 || maxY - minY > MaxStickerSize + 20)
                break;

            int nyMin = Math.Max(0, y - bridgeRadius);
            int nyMax = Math.Min(h - 1, y + bridgeRadius);
            int nxMin = Math.Max(0, x - bridgeRadius);
            int nxMax = Math.Min(w - 1, x + bridgeRadius);

            for (int ny = nyMin; ny <= nyMax; ny++)
            {
                for (int nx = nxMin; nx <= nxMax; nx++)
                {
                    if (!visited[ny, nx] && fg[ny, nx])
                    {
                        visited[ny, nx] = true;
                        queue.Enqueue((nx, ny));
                    }
                }
            }
        }

        return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    private static Rectangle ClampBox(int x, int y, int width, int height, int maxW, int maxH)
    {
        int left = Math.Clamp(x, 0, Math.Max(0, maxW - 1));
        int top = Math.Clamp(y, 0, Math.Max(0, maxH - 1));
        int right = Math.Clamp(left + width, left + 1, maxW);
        int bottom = Math.Clamp(top + height, top + 1, maxH);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }
}
