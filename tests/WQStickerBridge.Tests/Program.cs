using System;
using System.IO;
using System.Linq;
using ImageMagick;
using WQStickerBridge.Services;

int passed = 0;
int failed = 0;

void Assert(bool condition, string name)
{
    if (condition)
    {
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    else
    {
        Console.WriteLine($"[FAIL] {name}");
        failed++;
    }
}

// 1. Test static PNG conversion
byte[] pngBytes;
using (var img = new MagickImage(MagickColors.MediumSeaGreen, 64, 64))
{
    using var ms = new MemoryStream();
    img.Write(ms, MagickFormat.Png);
    pngBytes = ms.ToArray();
}

var pngRes = StickerConverter.ConvertForQQ(pngBytes);
Assert(pngRes != null && pngRes.Extension == ".png" && !pngRes.IsAnimated && pngRes.Width == 64 && pngRes.ThumbnailPngBytes.Length > 0,
    "Static PNG -> kept as .png with thumbnail");

// 2. Test animated GIF preservation
byte[] gifBytes;
using (var col = new MagickImageCollection())
{
    var f1 = new MagickImage(MagickColors.Red, 48, 48) { AnimationDelay = 20 };
    var f2 = new MagickImage(MagickColors.Blue, 48, 48) { AnimationDelay = 20 };
    col.Add(f1);
    col.Add(f2);
    using var ms = new MemoryStream();
    col.Write(ms, MagickFormat.Gif);
    gifBytes = ms.ToArray();
}

var gifRes = StickerConverter.ConvertForQQ(gifBytes);
Assert(gifRes != null && gifRes.Extension == ".gif" && gifRes.IsAnimated && gifRes.QQReadyBytes.SequenceEqual(gifBytes),
    "Animated GIF -> preserved verbatim as .gif (IsAnimated=true)");

// 3. Test animated WebP -> animated GIF conversion for QQNT compatibility
byte[] animWebpBytes;
using (var col = new MagickImageCollection())
{
    var f1 = new MagickImage(MagickColors.LimeGreen, 48, 48) { AnimationDelay = 15 };
    var f2 = new MagickImage(MagickColors.DeepSkyBlue, 48, 48) { AnimationDelay = 15 };
    col.Add(f1);
    col.Add(f2);
    using var ms = new MemoryStream();
    col.Write(ms, MagickFormat.WebP);
    animWebpBytes = ms.ToArray();
}

var webpAnimRes = StickerConverter.ConvertForQQ(animWebpBytes);
Assert(webpAnimRes != null && webpAnimRes.Extension == ".gif" && webpAnimRes.IsAnimated,
    "Animated WebP -> converted to animated .gif for QQNT");

// Verify the converted GIF actually has 2 frames
if (webpAnimRes != null)
{
    using var checkGif = new MagickImageCollection(webpAnimRes.QQReadyBytes);
    Assert(checkGif.Count == 2, "Converted animated WebP->GIF has 2 valid frames");
}

// 4. Test static WebP -> PNG conversion
byte[] staticWebpBytes;
using (var img = new MagickImage(MagickColors.Orange, 40, 40))
{
    using var ms = new MemoryStream();
    img.Write(ms, MagickFormat.WebP);
    staticWebpBytes = ms.ToArray();
}

var webpStaticRes = StickerConverter.ConvertForQQ(staticWebpBytes);
Assert(webpStaticRes != null && webpStaticRes.Extension == ".png" && !webpStaticRes.IsAnimated,
    "Static WebP -> converted to .png");

// 5. Test WeChat 3.x single-byte XOR .dat GIF decoding
byte xorKey = 0x5A;
byte[] xorGif = gifBytes.Select(b => (byte)(b ^ xorKey)).ToArray();
var (detFmt, decoded, wasXor) = ImageFormatDetector.DetectAndDecode(xorGif);
Assert(detFmt == DetectedImageFormat.Gif && wasXor && decoded.SequenceEqual(gifBytes),
    "WeChat 3.x XOR .dat GIF -> auto-detected and decoded cleanly");

var xorConverted = StickerConverter.ConvertForQQ(xorGif);
Assert(xorConverted != null && xorConverted.Extension == ".gif" && xorConverted.IsAnimated,
    "WeChat 3.x XOR .dat GIF -> converted to QQ-ready .gif");

// 6. Test WeChat V1MMWX encrypted blob safely skipped
byte[] v1mmwx = { 0x56, 0x31, 0x4D, 0x4D, 0x57, 0x58, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A };
Assert(ImageFormatDetector.DetectRaw(v1mmwx) == DetectedImageFormat.EncryptedWeChat && StickerConverter.ConvertForQQ(v1mmwx) == null,
    "WeChat V1MMWX encrypted file -> safely identified & skipped");

// 7. Test WeChatPathDetector runs without error
var envInfo = WeChatPathDetector.Detect();
Assert(!string.IsNullOrWhiteSpace(envInfo.Summary), $"WeChatPathDetector runs cleanly ({envInfo.Summary})");

// 8. Test SmartStickerDetector on synthetic WeChat Light & Dark chat canvas
using (var lightCanvas = new System.Drawing.Bitmap(320, 320))
{
    using (var g = System.Drawing.Graphics.FromImage(lightCanvas))
    {
        g.Clear(System.Drawing.Color.FromArgb(245, 245, 245)); // WeChat light bg
        g.FillRectangle(System.Drawing.Brushes.Pink, 10, 80, 36, 36);
        g.FillRectangle(System.Drawing.Brushes.Gray, 60, 62, 80, 12);
        g.FillRectangle(System.Drawing.Brushes.SandyBrown, 60, 80, 128, 128);
    }
    var box = SmartStickerDetector.DetectInBitmap(lightCanvas, 110, 130);
    Assert(box.Left == 60 && box.Top == 80 && box.Width == 128 && box.Height == 128,
        $"SmartStickerDetector Light WeChat exact crop (got {box})");
}

using (var darkCanvas = new System.Drawing.Bitmap(320, 320))
{
    using (var g = System.Drawing.Graphics.FromImage(darkCanvas))
    {
        g.Clear(System.Drawing.Color.FromArgb(25, 25, 25)); // WeChat dark bg
        g.FillRectangle(System.Drawing.Brushes.DodgerBlue, 70, 90, 120, 110);
    }
    var box = SmartStickerDetector.DetectInBitmap(darkCanvas, 120, 140);
    Assert(box.Left == 70 && box.Top == 90 && box.Width == 120 && box.Height == 110,
        $"SmartStickerDetector Dark WeChat exact crop (got {box})");
}

// 9. Test GifLoopDetector finds exact 1-cycle fundamental period (P=10) inside 26 recorded frames (2.6 cycles!)
{
    var syntheticFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    const int truePeriod = 10;
    for (int f = 0; f < 26; f++)
    {
        int phase = f % truePeriod;
        var bmp = new System.Drawing.Bitmap(64, 64);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.White);
            // Moving colored ball + rotating indicator so phase 0..9 are all uniquely distinguishable
            float angle = (float)(phase * 2.0 * Math.PI / truePeriod);
            int cx = 32 + (int)(Math.Cos(angle) * 18);
            int cy = 32 + (int)(Math.Sin(angle) * 18);
            g.FillEllipse(System.Drawing.Brushes.Crimson, cx - 8, cy - 8, 16, 16);
        }
        syntheticFrames.Add(new CapturedGifFrame
        {
            Bitmap = bmp,
            DelayMs = 60,
            PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp)
        });
    }

    var loopRes = GifLoopDetector.DetectBestLoop(syntheticFrames);
    int detectedLen = loopRes.EndIndex - loopRes.StartIndex + 1;
    Assert(loopRes.FoundCleanLoop && detectedLen == truePeriod,
        $"GifLoopDetector exact fundamental 1-cycle detection (expected len={truePeriod}, got {detectedLen}, [{loopRes.StartIndex}..{loopRes.EndIndex}], {loopRes.Summary})");

    var (encodedGif, isAnim, outFrames) = ScreenGifRecorder.EncodeRangeToGif(syntheticFrames, loopRes.StartIndex, loopRes.EndIndex, 1.0);
    Assert(isAnim && outFrames == truePeriod && encodedGif.Length > 200,
        $"ScreenGifRecorder.EncodeRangeToGif outputs clean {outFrames}-frame GIF ({encodedGif.Length} bytes)");

    foreach (var sf in syntheticFrames) sf.Dispose();
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
