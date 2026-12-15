using System;
using System.IO;
using System.Security.Cryptography;
using ImageMagick;

namespace WQStickerBridge.Services;

public sealed class ConvertedStickerData
{
    public string Id { get; init; } = string.Empty;
    public byte[] QQReadyBytes { get; init; } = Array.Empty<byte>();
    public byte[] ThumbnailPngBytes { get; init; } = Array.Empty<byte>();
    public string Extension { get; init; } = ".png"; // .gif, .png, .jpg
    public string FormatLabel { get; init; } = "PNG"; // GIF, PNG, JPG
    public bool IsAnimated { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

public static class StickerConverter
{
    private const uint MaxThumbnailSize = 180;
    private const long MaxStickerFileBytes = 25 * 1024 * 1024; // 25 MB safety guard

    public static ConvertedStickerData? ConvertForQQ(byte[] rawBytes)
    {
        if (rawBytes == null || rawBytes.Length < 12 || rawBytes.Length > MaxStickerFileBytes)
            return null;

        var (detectedFormat, decodedBytes, _) = ImageFormatDetector.DetectAndDecode(rawBytes);
        if (detectedFormat == DetectedImageFormat.Unknown || detectedFormat == DetectedImageFormat.EncryptedWeChat)
            return null;

        try
        {
            using var collection = new MagickImageCollection(decodedBytes);
            if (collection.Count == 0)
                return null;

            int width = (int)collection[0].Width;
            int height = (int)collection[0].Height;
            if (width <= 0 || height <= 0)
                return null;

            bool isAnimated = collection.Count > 1;
            byte[] finalBytes;
            string extension;
            string formatLabel;

            switch (detectedFormat)
            {
                case DetectedImageFormat.Gif:
                    // Keep original GIF bytes untouched to preserve exact timing & palette
                    finalBytes = decodedBytes;
                    extension = ".gif";
                    formatLabel = "GIF";
                    break;

                case DetectedImageFormat.Png:
                    finalBytes = decodedBytes;
                    extension = ".png";
                    formatLabel = "PNG";
                    break;

                case DetectedImageFormat.Jpeg:
                    finalBytes = decodedBytes;
                    extension = ".jpg";
                    formatLabel = "JPG";
                    break;

                case DetectedImageFormat.WebP:
                    if (isAnimated)
                    {
                        // QQNT often drops animated WebP as a static image or file attachment;
                        // converting to animated GIF guarantees native animated sticker display in QQ.
                        collection.Coalesce();
                        collection.OptimizePlus();
                        using var gifMs = new MemoryStream();
                        collection.Write(gifMs, MagickFormat.Gif);
                        finalBytes = gifMs.ToArray();
                        extension = ".gif";
                        formatLabel = "GIF";
                    }
                    else
                    {
                        using var pngMs = new MemoryStream();
                        collection[0].Write(pngMs, MagickFormat.Png);
                        finalBytes = pngMs.ToArray();
                        extension = ".png";
                        formatLabel = "PNG";
                    }
                    break;

                case DetectedImageFormat.Bmp:
                default:
                    using (var pngMs = new MemoryStream())
                    {
                        collection[0].Write(pngMs, MagickFormat.Png);
                        finalBytes = pngMs.ToArray();
                    }
                    extension = ".png";
                    formatLabel = "PNG";
                    break;
            }

            // Generate lightweight static first-frame thumbnail for buttery-smooth scrolling
            byte[] thumbBytes = GenerateThumbnailPng(collection[0]);
            string id = ComputeId(finalBytes);

            return new ConvertedStickerData
            {
                Id = id,
                QQReadyBytes = finalBytes,
                ThumbnailPngBytes = thumbBytes,
                Extension = extension,
                FormatLabel = formatLabel,
                IsAnimated = isAnimated,
                Width = width,
                Height = height
            };
        }
        catch
        {
            return null;
        }
    }

    private static byte[] GenerateThumbnailPng(IMagickImage<byte> firstFrame)
    {
        using var clone = firstFrame.Clone();
        if (clone.Width > MaxThumbnailSize || clone.Height > MaxThumbnailSize)
        {
            clone.Resize(new MagickGeometry(MaxThumbnailSize, MaxThumbnailSize)
            {
                IgnoreAspectRatio = false
            });
        }

        using var ms = new MemoryStream();
        clone.Write(ms, MagickFormat.Png);
        return ms.ToArray();
    }

    private static string ComputeId(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }
}
