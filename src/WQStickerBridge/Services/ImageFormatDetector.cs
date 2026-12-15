using System;

namespace WQStickerBridge.Services;

public enum DetectedImageFormat
{
    Unknown,
    EncryptedWeChat,
    Gif,
    Png,
    Jpeg,
    WebP,
    Bmp
}

public static class ImageFormatDetector
{
    private static readonly byte[] Gif89a = { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 };
    private static readonly byte[] Gif87a = { 0x47, 0x49, 0x46, 0x38, 0x37, 0x61 };
    private static readonly byte[] PngSig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] RiffSig = { 0x52, 0x49, 0x46, 0x46 };
    private static readonly byte[] WebpSig = { 0x57, 0x45, 0x42, 0x50 };
    private static readonly byte[] V1MmWx = { 0x56, 0x31, 0x4D, 0x4D, 0x57, 0x58 }; // "V1MMWX"

    public static DetectedImageFormat DetectRaw(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
            return DetectedImageFormat.Unknown;

        if (data.Slice(0, 6).SequenceEqual(V1MmWx))
            return DetectedImageFormat.EncryptedWeChat;

        if (data.Slice(0, 6).SequenceEqual(Gif89a) || data.Slice(0, 6).SequenceEqual(Gif87a))
            return DetectedImageFormat.Gif;

        if (data.Slice(0, 8).SequenceEqual(PngSig))
            return DetectedImageFormat.Png;

        if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return DetectedImageFormat.Jpeg;

        if (data.Slice(0, 4).SequenceEqual(RiffSig) && data.Slice(8, 4).SequenceEqual(WebpSig))
            return DetectedImageFormat.WebP;

        if (data[0] == 0x42 && data[1] == 0x4D)
            return DetectedImageFormat.Bmp;

        return DetectedImageFormat.Unknown;
    }

    /// <summary>
    /// Detects standard image bytes OR decodes WeChat 3.x single-byte XOR .dat images.
    /// </summary>
    public static (DetectedImageFormat Format, byte[] Data, bool WasXorDecoded) DetectAndDecode(byte[] raw)
    {
        var rawFmt = DetectRaw(raw);
        if (rawFmt != DetectedImageFormat.Unknown)
            return (rawFmt, raw, false);

        if (raw.Length < 16)
            return (DetectedImageFormat.Unknown, raw, false);

        if (TryDetectSingleByteXor(raw, out byte xorKey, out var xorFmt))
        {
            var decoded = new byte[raw.Length];
            for (int i = 0; i < raw.Length; i++)
                decoded[i] = (byte)(raw[i] ^ xorKey);
            return (xorFmt, decoded, true);
        }

        return (DetectedImageFormat.Unknown, raw, false);
    }

    private static bool TryDetectSingleByteXor(ReadOnlySpan<byte> data, out byte key, out DetectedImageFormat format)
    {
        // 1. PNG (8 bytes match)
        byte kPng = (byte)(data[0] ^ PngSig[0]);
        if (kPng != 0 && MatchesXor(data, 0, PngSig, kPng))
        {
            key = kPng;
            format = DetectedImageFormat.Png;
            return true;
        }

        // 2. GIF89a / GIF87a (6 bytes match)
        byte kGif = (byte)(data[0] ^ Gif89a[0]);
        if (kGif != 0 && (MatchesXor(data, 0, Gif89a, kGif) || MatchesXor(data, 0, Gif87a, kGif)))
        {
            key = kGif;
            format = DetectedImageFormat.Gif;
            return true;
        }

        // 3. WebP (RIFF....WEBP -> 8 bytes match)
        byte kWebp = (byte)(data[0] ^ RiffSig[0]);
        if (kWebp != 0 && MatchesXor(data, 0, RiffSig, kWebp) && MatchesXor(data, 8, WebpSig, kWebp))
        {
            key = kWebp;
            format = DetectedImageFormat.WebP;
            return true;
        }

        // 4. JPEG (FF D8 FF + marker + trailing FF D9)
        byte kJpg = (byte)(data[0] ^ 0xFF);
        if (kJpg != 0 &&
            (data[1] ^ kJpg) == 0xD8 &&
            (data[2] ^ kJpg) == 0xFF)
        {
            byte m = (byte)(data[3] ^ kJpg);
            if (m == 0xE0 || m == 0xE1 || m == 0xE2 || m == 0xDB || m == 0xEE || m == 0xFE)
            {
                // Also verify EOI marker FF D9 near end (within last 8 bytes for padding tolerance)
                int startCheck = Math.Max(4, data.Length - 16);
                for (int i = data.Length - 2; i >= startCheck; i--)
                {
                    if ((data[i] ^ kJpg) == 0xFF && (data[i + 1] ^ kJpg) == 0xD9)
                    {
                        key = kJpg;
                        format = DetectedImageFormat.Jpeg;
                        return true;
                    }
                }
            }
        }

        key = 0;
        format = DetectedImageFormat.Unknown;
        return false;
    }

    private static bool MatchesXor(ReadOnlySpan<byte> data, int offset, ReadOnlySpan<byte> signature, byte xorKey)
    {
        if (data.Length < offset + signature.Length)
            return false;

        for (int i = 0; i < signature.Length; i++)
        {
            if ((byte)(data[offset + i] ^ xorKey) != signature[i])
                return false;
        }
        return true;
    }
}
