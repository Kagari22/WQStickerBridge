using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using ImageMagick;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed class StickerVisualFingerprint
{
    public ulong PHash { get; init; }
    public ulong DHash { get; init; }
    public byte[] ColorSig { get; init; } = Array.Empty<byte>(); // 12x12x3 = 432 bytes
    public bool HasMidFrame { get; init; }
    public ulong MidPHash { get; init; }
    public byte[] MidColorSig { get; init; } = Array.Empty<byte>();
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed class SimilarStickerMatch
{
    public StickerItem ExistingItem { get; init; } = null!;
    public double SimilarityPercent { get; init; }
    public bool IsExactHash { get; init; }
}

/// <summary>
/// Fast perceptual visual similarity engine for smart sticker deduplication.
/// Combines 64-bit 2D-DCT pHash + 64-bit dHash + shift-tolerant 12x12 RGB layout similarity
/// (plus mid-frame matching for animated GIFs captured at different loop phases).
/// </summary>
public static class StickerSimilarityService
{
    private const int DctSize = 32;
    private const int DctLow = 8;
    private const int ColorGrid = 12; // 12x12x3 = 432 bytes

    private static readonly double[,] CosTable = BuildCosTable();

    private static double[,] BuildCosTable()
    {
        var table = new double[DctLow, DctSize];
        for (int u = 0; u < DctLow; u++)
        {
            for (int x = 0; x < DctSize; x++)
            {
                table[u, x] = Math.Cos(((2 * x + 1) * u * Math.PI) / (2.0 * DctSize));
            }
        }
        return table;
    }

    public static StickerVisualFingerprint? ComputeFromBytes(byte[] imageBytes)
    {
        if (imageBytes == null || imageBytes.Length < 12)
            return null;

        try
        {
            using var collection = new MagickImageCollection(imageBytes);
            if (collection.Count == 0)
                return null;

            int width = (int)collection[0].Width;
            int height = (int)collection[0].Height;
            if (width <= 0 || height <= 0)
                return null;

            if (collection.Count > 1)
                collection.Coalesce();

            var (p0, d0, rgb0) = ExtractFrameHashes(collection[0]);

            bool hasMid = false;
            ulong pMid = 0;
            byte[] rgbMid = Array.Empty<byte>();

            if (collection.Count >= 4)
            {
                int midIdx = collection.Count / 2;
                var (pm, _, rgbm) = ExtractFrameHashes(collection[midIdx]);
                hasMid = true;
                pMid = pm;
                rgbMid = rgbm;
            }

            return new StickerVisualFingerprint
            {
                PHash = p0,
                DHash = d0,
                ColorSig = rgb0,
                HasMidFrame = hasMid,
                MidPHash = pMid,
                MidColorSig = rgbMid,
                Width = width,
                Height = height
            };
        }
        catch
        {
            return null;
        }
    }

    public static StickerVisualFingerprint? ComputeFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            return ComputeFromBytes(File.ReadAllBytes(filePath));
        }
        catch
        {
            return null;
        }
    }

    public static void ApplyToStickerItem(StickerItem item, StickerVisualFingerprint fp)
    {
        item.HasVisualFingerprint = true;
        item.PerceptualHash = fp.PHash;
        item.DifferenceHash = fp.DHash;
        item.ColorSignatureBase64 = fp.ColorSig.Length > 0 ? Convert.ToBase64String(fp.ColorSig) : string.Empty;
        item.MidPerceptualHash = fp.HasMidFrame ? fp.MidPHash : 0;
        item.MidColorSignatureBase64 = fp.HasMidFrame && fp.MidColorSig.Length > 0
            ? Convert.ToBase64String(fp.MidColorSig)
            : string.Empty;
    }

    public static StickerVisualFingerprint? FromStickerItem(StickerItem item)
    {
        if (!item.HasVisualFingerprint || string.IsNullOrEmpty(item.ColorSignatureBase64))
            return null;

        try
        {
            byte[] rgb = Convert.FromBase64String(item.ColorSignatureBase64);
            if (rgb.Length != ColorGrid * ColorGrid * 3)
                return null;

            byte[] midRgb = Array.Empty<byte>();
            bool hasMid = false;
            if (!string.IsNullOrEmpty(item.MidColorSignatureBase64))
            {
                var decodedMid = Convert.FromBase64String(item.MidColorSignatureBase64);
                if (decodedMid.Length == ColorGrid * ColorGrid * 3)
                {
                    midRgb = decodedMid;
                    hasMid = true;
                }
            }

            return new StickerVisualFingerprint
            {
                PHash = item.PerceptualHash,
                DHash = item.DifferenceHash,
                ColorSig = rgb,
                HasMidFrame = hasMid,
                MidPHash = item.MidPerceptualHash,
                MidColorSig = midRgb,
                Width = item.Width,
                Height = item.Height
            };
        }
        catch
        {
            return null;
        }
    }

    public static double ComputeSimilarityPercent(StickerVisualFingerprint a, StickerVisualFingerprint b)
    {
        if (a.ColorSig.Length != ColorGrid * ColorGrid * 3 || b.ColorSig.Length != ColorGrid * ColorGrid * 3)
            return 0;

        // Aspect ratio compatibility factor (prevents matching a tall strip with a wide banner)
        double aspectFactor = 1.0;
        if (a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0)
        {
            double ra = (double)a.Width / a.Height;
            double rb = (double)b.Width / b.Height;
            double ratioDiff = Math.Abs(ra - rb) / Math.Max(ra, rb);
            if (ratioDiff > 0.35)
                aspectFactor = Math.Max(0.45, 1.0 - (ratioDiff - 0.35) * 0.9);
        }

        double bestScore = ComputeSinglePairScore(a.PHash, a.DHash, a.ColorSig, b.PHash, b.DHash, b.ColorSig);

        // Cross-phase check for animated GIFs recorded starting at a different loop phase
        if (a.HasMidFrame)
        {
            double s = ComputeSinglePairScore(a.MidPHash, a.DHash, a.MidColorSig, b.PHash, b.DHash, b.ColorSig, useDHash: false);
            if (s > bestScore) bestScore = s;
        }
        if (b.HasMidFrame)
        {
            double s = ComputeSinglePairScore(a.PHash, a.DHash, a.ColorSig, b.MidPHash, b.DHash, b.MidColorSig, useDHash: false);
            if (s > bestScore) bestScore = s;
        }
        if (a.HasMidFrame && b.HasMidFrame)
        {
            double s = ComputeSinglePairScore(a.MidPHash, a.DHash, a.MidColorSig, b.MidPHash, b.DHash, b.MidColorSig, useDHash: false);
            if (s > bestScore) bestScore = s;
        }

        return Math.Round(Math.Clamp(bestScore * aspectFactor * 100.0, 0.0, 99.9), 1);
    }

    public static SimilarStickerMatch? FindMostSimilar(
        StickerVisualFingerprint candidateFp,
        string? candidateId,
        IEnumerable<StickerItem> existingItems,
        double thresholdPercent,
        string? excludeId = null)
    {
        SimilarStickerMatch? best = null;

        foreach (var item in existingItems)
        {
            if (!string.IsNullOrEmpty(excludeId) && item.Id.Equals(excludeId, StringComparison.OrdinalIgnoreCase))
                continue;

            // Exact byte hash match -> 100%
            if (!string.IsNullOrEmpty(candidateId) && item.Id.Equals(candidateId, StringComparison.OrdinalIgnoreCase))
            {
                return new SimilarStickerMatch
                {
                    ExistingItem = item,
                    SimilarityPercent = 100.0,
                    IsExactHash = true
                };
            }

            var itemFp = FromStickerItem(item);
            if (itemFp == null)
                continue;

            double sim = ComputeSimilarityPercent(candidateFp, itemFp);
            if (sim >= thresholdPercent && (best == null || sim > best.SimilarityPercent))
            {
                best = new SimilarStickerMatch
                {
                    ExistingItem = item,
                    SimilarityPercent = sim,
                    IsExactHash = false
                };
            }
        }

        return best;
    }

    public static List<(StickerItem Older, StickerItem Newer, double SimilarityPercent)> FindAllSimilarPairs(
        IReadOnlyList<StickerItem> items,
        double thresholdPercent)
    {
        var fps = new StickerVisualFingerprint?[items.Count];
        for (int i = 0; i < items.Count; i++)
            fps[i] = FromStickerItem(items[i]);

        var pairs = new List<(StickerItem Older, StickerItem Newer, double SimilarityPercent)>();
        for (int i = 0; i < items.Count; i++)
        {
            if (fps[i] == null) continue;
            for (int j = i + 1; j < items.Count; j++)
            {
                if (fps[j] == null) continue;
                double sim = ComputeSimilarityPercent(fps[i]!, fps[j]!);
                if (sim >= thresholdPercent)
                {
                    var (older, newer) = items[i].AddedAt <= items[j].AddedAt
                        ? (items[i], items[j])
                        : (items[j], items[i]);
                    pairs.Add((older, newer, sim));
                }
            }
        }

        pairs.Sort((a, b) => b.SimilarityPercent.CompareTo(a.SimilarityPercent));
        return pairs;
    }

    private static double ComputeSinglePairScore(
        ulong p1, ulong d1, byte[] rgb1,
        ulong p2, ulong d2, byte[] rgb2,
        bool useDHash = true)
    {
        double pSim = 1.0 - BitOperations.PopCount(p1 ^ p2) / 64.0;
        double rgbSim = ComputeShiftTolerantRgbSimilarity(rgb1, rgb2);

        // Guard: if color layout is drastically different, prevent false positives on simple line art
        if (rgbSim < 0.60)
            return rgbSim * 0.8;

        if (useDHash)
        {
            double dSim = 1.0 - BitOperations.PopCount(d1 ^ d2) / 64.0;
            return 0.45 * pSim + 0.20 * dSim + 0.35 * rgbSim;
        }
        else
        {
            return 0.55 * pSim + 0.45 * rgbSim;
        }
    }

    /// <summary>
    /// Compares two 12x12 RGB grids with +/-1 cell shift tolerance (handles ~5-8% crop box offset!).
    /// </summary>
    private static double ComputeShiftTolerantRgbSimilarity(byte[] a, byte[] b)
    {
        double bestSim = 0;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                long diffSum = 0;
                int count = 0;

                int yStart = Math.Max(0, -dy);
                int yEnd = Math.Min(ColorGrid, ColorGrid - dy);
                int xStart = Math.Max(0, -dx);
                int xEnd = Math.Min(ColorGrid, ColorGrid - dx);

                for (int y = yStart; y < yEnd; y++)
                {
                    int rowA = y * ColorGrid;
                    int rowB = (y + dy) * ColorGrid;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        int idxA = (rowA + x) * 3;
                        int idxB = (rowB + (x + dx)) * 3;
                        diffSum += Math.Abs(a[idxA] - b[idxB]);
                        diffSum += Math.Abs(a[idxA + 1] - b[idxB + 1]);
                        diffSum += Math.Abs(a[idxA + 2] - b[idxB + 2]);
                        count += 3;
                    }
                }

                if (count > 0)
                {
                    // Tiny shift penalty (0.015) so exact alignment wins on ties
                    double shiftPenalty = (dx == 0 && dy == 0) ? 0.0 : 0.015;
                    double sim = Math.Max(0.0, 1.0 - (diffSum / (count * 255.0)) - shiftPenalty);
                    if (sim > bestSim) bestSim = sim;
                }
            }
        }

        return bestSim;
    }

    private static (ulong PHash, ulong DHash, byte[] ColorSig) ExtractFrameHashes(IMagickImage<byte> frame)
    {
        // Flatten transparency onto a neutral mid-gray background so transparent borders compare consistently
        using var flat = frame.Clone();
        flat.BackgroundColor = MagickColors.Gray;
        flat.Alpha(AlphaAction.Remove);

        // 1. 32x32 grayscale -> 2D DCT 8x8 -> 64-bit pHash
        ulong pHash;
        using (var img32 = flat.Clone())
        {
            img32.Resize(new MagickGeometry(DctSize, DctSize) { IgnoreAspectRatio = true });
            var px = img32.GetPixelsUnsafe();
            var gray = new double[DctSize, DctSize];
            for (int y = 0; y < DctSize; y++)
            {
                for (int x = 0; x < DctSize; x++)
                {
                    var c = px.GetPixel(x, y).ToColor();
                    gray[y, x] = c != null ? (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) : 0;
                }
            }
            pHash = ComputeDctPHash(gray);
        }

        // 2. 9x8 grayscale -> 64-bit dHash
        ulong dHash = 0;
        using (var img9x8 = flat.Clone())
        {
            img9x8.Resize(new MagickGeometry(9, 8) { IgnoreAspectRatio = true });
            var px = img9x8.GetPixelsUnsafe();
            int bit = 0;
            for (int y = 0; y < 8; y++)
            {
                double prev = 0;
                for (int x = 0; x < 9; x++)
                {
                    var c = px.GetPixel(x, y).ToColor();
                    double lum = c != null ? (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) : 0;
                    if (x > 0)
                    {
                        if (lum > prev)
                            dHash |= (1UL << bit);
                        bit++;
                    }
                    prev = lum;
                }
            }
        }

        // 3. 12x12 RGB color layout signature
        var colorSig = new byte[ColorGrid * ColorGrid * 3];
        using (var img12 = flat.Clone())
        {
            img12.Resize(new MagickGeometry(ColorGrid, ColorGrid) { IgnoreAspectRatio = true });
            var px = img12.GetPixelsUnsafe();
            int dst = 0;
            for (int y = 0; y < ColorGrid; y++)
            {
                for (int x = 0; x < ColorGrid; x++)
                {
                    var c = px.GetPixel(x, y).ToColor();
                    if (c != null)
                    {
                        colorSig[dst++] = c.R;
                        colorSig[dst++] = c.G;
                        colorSig[dst++] = c.B;
                    }
                    else
                    {
                        colorSig[dst++] = 0;
                        colorSig[dst++] = 0;
                        colorSig[dst++] = 0;
                    }
                }
            }
        }

        return (pHash, dHash, colorSig);
    }

    private static ulong ComputeDctPHash(double[,] gray)
    {
        // Separable 2D DCT: first along rows (32 -> 8), then along columns (32 -> 8)
        var temp = new double[DctSize, DctLow];
        for (int y = 0; y < DctSize; y++)
        {
            for (int u = 0; u < DctLow; u++)
            {
                double sum = 0;
                for (int x = 0; x < DctSize; x++)
                    sum += gray[y, x] * CosTable[u, x];
                temp[y, u] = sum;
            }
        }

        var dct = new double[DctLow * DctLow];
        int k = 0;
        for (int v = 0; v < DctLow; v++)
        {
            for (int u = 0; u < DctLow; u++)
            {
                double sum = 0;
                for (int y = 0; y < DctSize; y++)
                    sum += temp[y, u] * CosTable[v, y];
                dct[k++] = sum;
            }
        }

        // Compute median of the 63 AC coefficients (excluding DC dct[0])
        var ac = new double[63];
        Array.Copy(dct, 1, ac, 0, 63);
        Array.Sort(ac);
        double median = ac[31];

        ulong hash = 0;
        for (int i = 0; i < 64; i++)
        {
            if (i == 0) continue; // Keep DC bit 0 constant
            if (dct[i] > median)
                hash |= (1UL << i);
        }
        return hash;
    }
}
