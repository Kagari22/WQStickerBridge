using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ImageMagick;

namespace WQStickerBridge.Services;

public static class ScreenGifRecorder
{
    public const int FrameIntervalMs = 60; // ~16.6 FPS uniform sampling for accurate loop detection

    /// <summary>
    /// Records raw uniform-interval frames of a screen region until stopToken is signaled
    /// or maxDurationMs is reached. Caller owns and must dispose the returned CapturedGifFrame items.
    /// </summary>
    public static async Task<List<CapturedGifFrame>> RecordRawFramesAsync(
        Rectangle physicalRect,
        CancellationToken stopToken,
        int maxDurationMs = 15000,
        Action<int, double>? onProgress = null)
    {
        var frames = new List<CapturedGifFrame>(260);
        var sw = Stopwatch.StartNew();

        try
        {
            long nextCaptureMs = 0;

            while (!stopToken.IsCancellationRequested && sw.ElapsedMilliseconds < maxDurationMs)
            {
                long waitMs = nextCaptureMs - sw.ElapsedMilliseconds;
                if (waitMs > 0)
                {
                    try
                    {
                        await Task.Delay((int)waitMs, stopToken);
                    }
                    catch (TaskCanceledException)
                    {
                        break;
                    }
                }

                var bmp = ScreenCaptureHelper.CaptureRect(physicalRect);
                byte[] pngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp);
                frames.Add(new CapturedGifFrame
                {
                    Bitmap = bmp,
                    DelayMs = FrameIntervalMs,
                    PngBytes = pngBytes
                });

                nextCaptureMs = sw.ElapsedMilliseconds + FrameIntervalMs;
                onProgress?.Invoke(frames.Count, sw.Elapsed.TotalSeconds);
            }
        }
        catch
        {
            // Return whatever frames were captured cleanly so far
        }

        return frames;
    }

    /// <summary>
    /// Encodes a selected inclusive frame range [startIndex..endIndex] into a compact,
    /// seamlessly looping GIF (or PNG if only 1 frame is selected).
    /// </summary>
    public static (byte[] Bytes, bool IsAnimated, int OutputFrameCount) EncodeRangeToGif(
        IReadOnlyList<CapturedGifFrame> frames,
        int startIndex,
        int endIndex,
        double speedMultiplier = 1.0)
    {
        if (frames.Count == 0)
            return (Array.Empty<byte>(), false, 0);

        startIndex = Math.Clamp(startIndex, 0, frames.Count - 1);
        endIndex = Math.Clamp(endIndex, startIndex, frames.Count - 1);
        speedMultiplier = Math.Clamp(speedMultiplier, 0.25, 3.0);

        if (startIndex == endIndex)
        {
            return (frames[startIndex].PngBytes, false, 1);
        }

        // Collapse consecutive near-identical frames inside the selected loop into combined delays
        var merged = new List<(CapturedGifFrame Frame, int DelayMs)>();
        for (int i = startIndex; i <= endIndex; i++)
        {
            var cur = frames[i];
            int scaledDelay = Math.Max(20, (int)Math.Round(cur.DelayMs / speedMultiplier));

            if (merged.Count > 0 && ScreenCaptureHelper.ComputeDiffRatio(merged[^1].Frame.Bitmap, cur.Bitmap) < 0.0012)
            {
                var prev = merged[^1];
                merged[^1] = (prev.Frame, prev.DelayMs + scaledDelay);
            }
            else
            {
                merged.Add((cur, scaledDelay));
            }
        }

        if (merged.Count <= 1)
        {
            return (merged[0].Frame.PngBytes, false, 1);
        }

        using var collection = new MagickImageCollection();
        foreach (var (frame, delayMs) in merged)
        {
            var magickFrame = new MagickImage(frame.PngBytes)
            {
                AnimationDelay = (uint)Math.Max(2, Math.Round(delayMs / 10.0)), // 1/100th sec units
                AnimationIterations = 0, // Loop forever
                GifDisposeMethod = GifDisposeMethod.None
            };
            collection.Add(magickFrame);
        }

        collection.Quantize(new QuantizeSettings
        {
            Colors = 256,
            DitherMethod = DitherMethod.FloydSteinberg
        });
        collection.OptimizePlus();
        collection.OptimizeTransparency();

        using var ms = new MemoryStream();
        collection.Write(ms, MagickFormat.Gif);
        return (ms.ToArray(), true, merged.Count);
    }
}
