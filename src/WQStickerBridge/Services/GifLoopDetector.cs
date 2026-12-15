using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WQStickerBridge.Services;

public sealed class CapturedGifFrame : IDisposable
{
    public Bitmap Bitmap { get; init; } = null!;
    public int DelayMs { get; set; } = 60;
    public byte[] PngBytes { get; init; } = Array.Empty<byte>();

    public void Dispose()
    {
        try { Bitmap?.Dispose(); } catch { }
    }
}

public sealed class LoopDetectionResult
{
    public int StartIndex { get; init; }
    public int EndIndex { get; init; } // Inclusive
    public double MatchScorePercent { get; init; }
    public bool FoundCleanLoop { get; init; }
    public string Summary { get; init; } = string.Empty;
}

/// <summary>
/// Automatically finds the cleanest single seamless animation cycle [StartIndex..EndIndex]
/// inside a recorded sequence of sticker frames using multi-frame autocorrelation.
/// </summary>
public static class GifLoopDetector
{
    private const int FingerSize = 24; // 24x24 RGB fingerprint per frame (fast even for 250+ frames)

    public static LoopDetectionResult DetectBestLoop(IReadOnlyList<CapturedGifFrame> frames)
    {
        int n = frames.Count;
        if (n <= 1)
        {
            return new LoopDetectionResult
            {
                StartIndex = 0,
                EndIndex = Math.Max(0, n - 1),
                MatchScorePercent = 100,
                FoundCleanLoop = false,
                Summary = "仅录制到 1 帧（静态图）"
            };
        }

        // 1. Extract compact 32x32 RGB fingerprints for fast O(N^2) distance matrix
        var fps = new byte[n][];
        for (int i = 0; i < n; i++)
            fps[i] = ExtractFingerprint(frames[i].Bitmap);

        double[,] dist = new double[n, n];
        double globalMotion = 0;
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                double d = ComputeL1Distance(fps[i], fps[j]);
                dist[i, j] = d;
                dist[j, i] = d;
                if (d > globalMotion) globalMotion = d;
            }
        }

        if (globalMotion < 0.008)
        {
            return new LoopDetectionResult
            {
                StartIndex = 0,
                EndIndex = 0,
                MatchScorePercent = 100,
                FoundCleanLoop = false,
                Summary = "画面几乎无变化，建议保存为静态图或重新录制"
            };
        }

        // 2. Multi-frame autocorrelation: score each candidate period P (single cycle length)
        int minP = Math.Min(4, n - 1);
        int maxP = n - 2;

        if (maxP >= minP)
        {
            var avgDiff = new double[maxP + 1];
            var validP = new bool[maxP + 1];
            double bestAvgDiff = double.MaxValue;

            for (int p = minP; p <= maxP; p++)
            {
                int overlap = n - p;
                if (overlap < 2) continue;

                // Ensure the cycle of length p actually contains animation motion (not a static pause)
                double cycleMotion = 0;
                int sampleSpan = Math.Min(p, n);
                for (int a = 0; a < sampleSpan; a += Math.Max(1, sampleSpan / 6))
                {
                    for (int b = a + 1; b < sampleSpan; b += Math.Max(1, sampleSpan / 6))
                    {
                        if (dist[a, b] > cycleMotion) cycleMotion = dist[a, b];
                    }
                }
                if (cycleMotion < globalMotion * 0.35)
                    continue;

                double sum = 0;
                for (int t = 0; t < overlap; t++)
                    sum += dist[t, t + p];

                avgDiff[p] = sum / overlap;
                validP[p] = true;
                if (avgDiff[p] < bestAvgDiff)
                    bestAvgDiff = avgDiff[p];
            }

            // Pick the SMALLEST strong local minimum (fundamental 1-cycle period, avoiding 2x duplicates)
            int chosenP = -1;
            double acceptThreshold = Math.Max(bestAvgDiff * 1.28, 0.030);

            for (int p = minP; p <= maxP; p++)
            {
                if (!validP[p]) continue;
                bool isLocalMin =
                    (!validP[p - 1] || avgDiff[p] <= avgDiff[p - 1]) &&
                    (p == maxP || !validP[p + 1] || avgDiff[p] <= avgDiff[p + 1]);

                if (isLocalMin && avgDiff[p] <= acceptThreshold && avgDiff[p] < 0.068)
                {
                    chosenP = p;
                    break;
                }
            }

            // If no local min met strict check, take global best if reasonably cyclic
            if (chosenP < 0 && bestAvgDiff < 0.068)
            {
                for (int p = minP; p <= maxP; p++)
                {
                    if (validP[p] && Math.Abs(avgDiff[p] - bestAvgDiff) < 1e-9)
                    {
                        chosenP = p;
                        break;
                    }
                }
            }

            if (chosenP >= minP)
            {
                // Find the cleanest seam start index s in [0 .. n - 1 - chosenP]
                // Because F[s + chosenP] ~= F[s], loop [s .. s + chosenP - 1] wraps seamlessly back to s!
                int bestS = 0;
                double bestSeamCost = double.MaxValue;
                int maxS = n - 1 - chosenP;

                for (int s = 0; s <= maxS; s++)
                {
                    double seam0 = dist[s, s + chosenP];
                    double seam1 = (s + 1 + chosenP < n) ? dist[s + 1, s + 1 + chosenP] : seam0;
                    // Tiny bias toward starting near the beginning where the user hit record
                    double cost = 0.65 * seam0 + 0.35 * seam1 + 0.00025 * s;

                    if (cost < bestSeamCost)
                    {
                        bestSeamCost = cost;
                        bestS = s;
                    }
                }

                int endIdx = bestS + chosenP - 1;
                double rawSeam = dist[bestS, bestS + chosenP];
                double scorePct = Math.Clamp((1.0 - rawSeam * 4.5) * 100.0, 50.0, 99.9);
                double durationSec = ComputeDurationSec(frames, bestS, endIdx);

                return new LoopDetectionResult
                {
                    StartIndex = bestS,
                    EndIndex = endIdx,
                    MatchScorePercent = Math.Round(scorePct, 1),
                    FoundCleanLoop = true,
                    Summary = $"已自动识别无缝单循环：第 {bestS + 1} → {endIdx + 1} 帧（共 {chosenP} 帧 · {durationSec:F2}秒 · 衔接度 {scorePct:F0}%）"
                };
            }
        }

        // 3. Fallback when recording was shorter than ~1.1 full cycles:
        //    Find the closest-matching pair (s, e) with sufficient length & motion
        int fbStart = 0;
        int fbEnd = n - 1;
        double fbBest = double.MaxValue;
        int minSpan = Math.Min(6, n - 1);

        for (int s = 0; s < n - minSpan; s++)
        {
            for (int e = s + minSpan; e < n; e++)
            {
                // Check next-wrap frame if available, else direct end-to-start similarity
                double wrapDist = (e + 1 < n) ? dist[s, e + 1] : dist[s, e];
                // Prefer longer span slightly so we don't pick a tiny static segment
                double spanBonus = -0.0005 * (e - s);
                double cost = wrapDist + spanBonus;

                if (cost < fbBest)
                {
                    // Ensure real motion inside [s..e]
                    double spanMotion = dist[s, (s + e) / 2];
                    if (spanMotion >= globalMotion * 0.25)
                    {
                        fbBest = cost;
                        fbStart = s;
                        fbEnd = e;
                    }
                }
            }
        }

        double fbRaw = (fbEnd + 1 < n) ? dist[fbStart, fbEnd + 1] : dist[fbStart, fbEnd];
        double fbScore = Math.Clamp((1.0 - fbRaw * 4.5) * 100.0, 10.0, 95.0);
        double fbDur = ComputeDurationSec(frames, fbStart, fbEnd);

        return new LoopDetectionResult
        {
            StartIndex = fbStart,
            EndIndex = fbEnd,
            MatchScorePercent = Math.Round(fbScore, 1),
            FoundCleanLoop = fbRaw < 0.045,
            Summary = fbRaw < 0.045
                ? $"已自动选取最佳循环：第 {fbStart + 1} → {fbEnd + 1} 帧（共 {fbEnd - fbStart + 1} 帧 · {fbDur:F2}秒）"
                : $"未录满完整周期，已选取最接近衔接点（第 {fbStart + 1} → {fbEnd + 1} 帧），可拖动下方滑块微调"
        };
    }

    private static double ComputeDurationSec(IReadOnlyList<CapturedGifFrame> frames, int start, int end)
    {
        int totalMs = 0;
        for (int i = start; i <= end && i < frames.Count; i++)
            totalMs += frames[i].DelayMs;
        return totalMs / 1000.0;
    }

    private static byte[] ExtractFingerprint(Bitmap source)
    {
        using var small = new Bitmap(FingerSize, FingerSize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(source, 0, 0, FingerSize, FingerSize);
        }

        var rect = new Rectangle(0, 0, FingerSize, FingerSize);
        var data = small.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] raw = new byte[stride * FingerSize];
            Marshal.Copy(data.Scan0, raw, 0, raw.Length);

            byte[] result = new byte[FingerSize * FingerSize * 3];
            int dst = 0;
            for (int y = 0; y < FingerSize; y++)
            {
                int row = y * stride;
                for (int x = 0; x < FingerSize; x++)
                {
                    int src = row + x * 3;
                    result[dst++] = raw[src];
                    result[dst++] = raw[src + 1];
                    result[dst++] = raw[src + 2];
                }
            }
            return result;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    private static double ComputeL1Distance(byte[] a, byte[] b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i++)
            sum += Math.Abs(a[i] - b[i]);
        return sum / (a.Length * 255.0);
    }
}
