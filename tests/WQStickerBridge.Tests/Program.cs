using System;
using System.IO;
using System.Linq;
using ImageMagick;
using WQStickerBridge.Helpers;
using WQStickerBridge.Models;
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

// 10. Adversarial Case A: Continuous snow noise + sparse localized breath puff (2.2 cycles, period=52)
{
    var rng = new Random(42);
    var snowFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    const int trueP = 52;
    const int totalN = 115;
    for (int f = 0; f < totalN; f++)
    {
        int phase = f % trueP;
        var bmp = new System.Drawing.Bitmap(128, 128);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            // Static snowy scene + standing yellow character
            g.Clear(System.Drawing.Color.FromArgb(115, 125, 138));
            g.FillEllipse(System.Drawing.Brushes.Goldenrod, 48, 38, 42, 74);
            // Continuous falling snow noise every frame
            for (int s = 0; s < 35; s++)
            {
                int sx = (rng.Next(0, 128) + f * 2) % 128;
                int sy = (rng.Next(0, 128) + f * 3) % 128;
                g.FillRectangle(System.Drawing.Brushes.White, sx, sy, 2, 2);
            }
            // Localized white breath puff ONLY on phases 30..44!
            if (phase >= 30 && phase <= 44)
            {
                double t = 1.0 - Math.Abs(phase - 37) / 8.0; // triangle rise & fall
                int alpha = Math.Clamp((int)(t * 235), 20, 235);
                int r = 6 + (int)(t * 14);
                using var breathBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(alpha, 250, 252, 255));
                g.FillEllipse(breathBrush, 30 - r / 2, 42 - r / 2, r * 2, r + 6);
            }
        }
        snowFrames.Add(new CapturedGifFrame
        {
            Bitmap = bmp,
            DelayMs = 60,
            PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp)
        });
    }

    var res = GifLoopDetector.DetectBestLoop(snowFrames);
    int len = res.EndIndex - res.StartIndex + 1;
    Console.WriteLine("  [Snow+Breath 2.2 cycles candidates]:");
    foreach (var c in res.Candidates) Console.WriteLine($"    #{c.Rank} {c.Description} (score={c.CompositeScore})");
    Assert(Math.Abs(len - trueP) <= 2 && res.Candidates[0].ActionCoveragePercent >= 85.0 && res.Candidates.Count >= 2,
        $"Snow+Breath 2.2 cycles -> detects full period ~{trueP} (got len={len}, [{res.StartIndex}..{res.EndIndex}], cov={res.Candidates[0].ActionCoveragePercent}%)");

    foreach (var sf in snowFrames) sf.Dispose();
}

// 11. Adversarial Case B: Only ~1.15 cycles recorded (breath occurs ONCE at frames 30..44 in 65 frames)
{
    var rng = new Random(99);
    var singleCycleFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    for (int f = 0; f < 65; f++)
    {
        var bmp = new System.Drawing.Bitmap(128, 128);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(115, 125, 138));
            g.FillEllipse(System.Drawing.Brushes.Goldenrod, 48, 38, 42, 74);
            for (int s = 0; s < 35; s++)
            {
                int sx = (rng.Next(0, 128) + f * 2) % 128;
                int sy = (rng.Next(0, 128) + f * 3) % 128;
                g.FillRectangle(System.Drawing.Brushes.White, sx, sy, 2, 2);
            }
            if (f >= 30 && f <= 44)
            {
                double t = 1.0 - Math.Abs(f - 37) / 8.0;
                int alpha = Math.Clamp((int)(t * 235), 20, 235);
                int r = 6 + (int)(t * 14);
                using var breathBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(alpha, 250, 252, 255));
                g.FillEllipse(breathBrush, 30 - r / 2, 42 - r / 2, r * 2, r + 6);
            }
        }
        singleCycleFrames.Add(new CapturedGifFrame
        {
            Bitmap = bmp,
            DelayMs = 60,
            PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp)
        });
    }

    var res = GifLoopDetector.DetectBestLoop(singleCycleFrames);
    Console.WriteLine("  [Snow+Breath 1-cycle candidates]:");
    foreach (var c in res.Candidates) Console.WriteLine($"    #{c.Rank} {c.Description} (score={c.CompositeScore})");
    Assert(res.StartIndex <= 30 && res.EndIndex >= 44 && res.Candidates[0].ActionCoveragePercent >= 90.0,
        $"Snow+Breath 1-cycle -> encloses full breath [30..44] (got [{res.StartIndex}..{res.EndIndex}], cov={res.Candidates[0].ActionCoveragePercent}%)");

    foreach (var sf in singleCycleFrames) sf.Dispose();
}

// 12. Adversarial Case C: Ping-pong symmetrical motion (period=20, trap at half-period=10!)
{
    var ppFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    const int trueP = 20;
    for (int f = 0; f < 50; f++)
    {
        int phase = f % trueP;
        double x = 32 + 22 * Math.Sin(phase * 2.0 * Math.PI / trueP); // crosses x=32 at phase 0 and phase 10!
        var bmp = new System.Drawing.Bitmap(64, 64);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Black);
            g.FillEllipse(System.Drawing.Brushes.Cyan, (float)(x - 8), 24, 16, 16);
        }
        ppFrames.Add(new CapturedGifFrame
        {
            Bitmap = bmp,
            DelayMs = 60,
            PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp)
        });
    }

    var res = GifLoopDetector.DetectBestLoop(ppFrames);
    int len = res.EndIndex - res.StartIndex + 1;
    Console.WriteLine("  [Ping-Pong period=20 candidates]:");
    foreach (var c in res.Candidates) Console.WriteLine($"    #{c.Rank} {c.Description} (score={c.CompositeScore})");
    Assert(Math.Abs(len - trueP) <= 1,
        $"Ping-Pong symmetrical motion -> full period {trueP}, not half-period 10 (got len={len}, [{res.StartIndex}..{res.EndIndex}])");

    foreach (var pf in ppFrames) pf.Dispose();
}

// 13. Real-world diagnostic on user's actual 125-frame snowing sticker (if present locally)
{
    string realGif = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"WQStickerBridge\stickers\0b1579e52cfbc575c2f2f2d5.gif");
    if (File.Exists(realGif))
    {
        using var col = new MagickImageCollection(realGif);
        col.Coalesce();
        var realFrames = new System.Collections.Generic.List<CapturedGifFrame>();
        foreach (var frame in col)
        {
            using var ms = new MemoryStream();
            frame.Write(ms, MagickFormat.Png);
            byte[] png = ms.ToArray();
            using var bmpMs = new MemoryStream(png);
            var bmp = new System.Drawing.Bitmap(bmpMs);
            realFrames.Add(new CapturedGifFrame
            {
                Bitmap = bmp,
                DelayMs = Math.Max(20, (int)frame.AnimationDelay * 10),
                PngBytes = png
            });
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = GifLoopDetector.DetectBestLoop(realFrames);
        sw.Stop();
        Console.WriteLine($"  [REAL 125-frame user GIF ({sw.ElapsedMilliseconds}ms) candidates]:");
        foreach (var c in res.Candidates) Console.WriteLine($"    #{c.Rank} {c.Description} (score={c.CompositeScore})");
        Assert(res.Candidates.Count >= 2 && res.Candidates[0].FrameCount >= 25,
            $"Real user snow+breath GIF -> returns rich candidates & avoids tiny intro loop (top={res.Candidates[0].FrameCount} frames)");
        bool has2xHarmonic = res.Candidates.Skip(1).Any(c => Math.Abs(c.FrameCount - res.Candidates[0].FrameCount * 2) <= 4);
        bool hasLowJunk = res.Candidates[0].SeamMatchPercent >= 80 && res.Candidates.Skip(1).Any(c => c.SeamMatchPercent < 65.0);
        Assert(!has2xHarmonic && !hasLowJunk,
            $"Real user GIF candidate quality -> no 2x harmonic clutter & no broken <65% seams");
        foreach (var rf in realFrames) rf.Dispose();
    }
}

// 14. Multi-event cycle (Action A [10..18] -> pause -> Action B [32..42], 1.15 cycles = 55 frames)
{
    var multi1 = new System.Collections.Generic.List<CapturedGifFrame>();
    for (int f = 0; f < 55; f++)
    {
        var bmp = new System.Drawing.Bitmap(96, 96);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(40, 45, 55));
            g.FillEllipse(System.Drawing.Brushes.Gold, 30, 30, 36, 46);
            // Action A: raise left hand (frames 10..18)
            if (f >= 10 && f <= 18)
                g.FillRectangle(System.Drawing.Brushes.OrangeRed, 8, 22, 20, 20);
            // Action B: exhale white cloud on right (frames 32..42)
            if (f >= 32 && f <= 42)
                g.FillEllipse(System.Drawing.Brushes.White, 64, 18, 24, 22);
        }
        multi1.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var res = GifLoopDetector.DetectBestLoop(multi1);
    Console.WriteLine("  [Multi-event 1.15-cycle candidates]:");
    foreach (var c in res.Candidates) Console.WriteLine($"    #{c.Rank} {c.Description} (score={c.CompositeScore})");
    Assert(res.StartIndex <= 10 && res.EndIndex >= 42,
        $"Multi-event 1.15-cycle -> encloses BOTH Action A [10..18] and Action B [32..42] (got [{res.StartIndex}..{res.EndIndex}])");
    foreach (var m in multi1) m.Dispose();
}

// 15. Multi-event 2.2 cycles (period=48, Action A at 8..16, Action B at 28..38)
{
    var multi2 = new System.Collections.Generic.List<CapturedGifFrame>();
    const int p = 48;
    for (int f = 0; f < 108; f++)
    {
        int ph = f % p;
        var bmp = new System.Drawing.Bitmap(96, 96);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(40, 45, 55));
            g.FillEllipse(System.Drawing.Brushes.Gold, 30, 30, 36, 46);
            if (ph >= 8 && ph <= 16)
                g.FillRectangle(System.Drawing.Brushes.OrangeRed, 8, 22, 20, 20);
            if (ph >= 28 && ph <= 38)
                g.FillEllipse(System.Drawing.Brushes.White, 64, 18, 24, 22);
        }
        multi2.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var res = GifLoopDetector.DetectBestLoop(multi2);
    int len = res.EndIndex - res.StartIndex + 1;
    Console.WriteLine("  [Multi-event 2.2-cycle period=48 candidates]:");
    foreach (var c in res.Candidates) Console.WriteLine($"    #{c.Rank} {c.Description} (score={c.CompositeScore})");
    Assert(Math.Abs(len - p) <= 1 && res.Candidates.Any(c => c.StartIndex == 0),
        $"Multi-event 2.2-cycle -> exact period {p} & offers StartIndex==0 (got len={len}, top=[{res.StartIndex}..{res.EndIndex}])");
    foreach (var m in multi2) m.Dispose();
}

// 16. Full-screen motion (>80% moving blocks: full-frame scrolling color bars, true period=24)
{
    var panFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    const int p = 24;
    for (int f = 0; f < 56; f++)
    {
        int shift = (f % p) * 2; // 3 colors * 16px = 48px pattern -> 48 / 2 = exact period 24 frames!
        var bmp = new System.Drawing.Bitmap(96, 96);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            for (int x = 0; x < 96; x += 16)
            {
                int pos = (x + shift) % 96;
                var col = ((x / 16) % 3) switch
                {
                    0 => System.Drawing.Brushes.Crimson,
                    1 => System.Drawing.Brushes.RoyalBlue,
                    _ => System.Drawing.Brushes.Gold
                };
                g.FillRectangle(col, pos, 0, 16, 96);
            }
        }
        panFrames.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var res = GifLoopDetector.DetectBestLoop(panFrames);
    int len = res.EndIndex - res.StartIndex + 1;
    Assert(Math.Abs(len - p) <= 1,
        $"Full-screen scrolling motion (>80% blocks moving) -> exact period {p} (got len={len})");
    foreach (var pf in panFrames) pf.Dispose();
}

// 17. Short/fast loop (period=4 in 10 frames) + Micro-blink (2-frame blink in 110 frames, period=50)
{
    var shortFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    for (int f = 0; f < 10; f++)
    {
        int ph = f % 4;
        var bmp = new System.Drawing.Bitmap(64, 64);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Navy);
            g.FillRectangle(System.Drawing.Brushes.Yellow, 8 + ph * 12, 20, 14, 24);
        }
        shortFrames.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 80, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var shortRes = GifLoopDetector.DetectBestLoop(shortFrames);
    Assert(shortRes.EndIndex - shortRes.StartIndex + 1 == 4,
        $"Short fast loop (P=4, N=10) -> detects exact 4-frame loop (got {shortRes.EndIndex - shortRes.StartIndex + 1})");
    foreach (var sf in shortFrames) sf.Dispose();

    var blinkFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    for (int f = 0; f < 110; f++)
    {
        int ph = f % 50;
        var bmp = new System.Drawing.Bitmap(96, 96);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.WhiteSmoke);
            g.FillEllipse(System.Drawing.Brushes.PeachPuff, 20, 20, 56, 56);
            // Tiny 2-frame eye blink at ph=20,21!
            var eyeBrush = (ph == 20 || ph == 21) ? System.Drawing.Brushes.PeachPuff : System.Drawing.Brushes.Black;
            g.FillEllipse(eyeBrush, 34, 40, 8, 8);
            g.FillEllipse(eyeBrush, 54, 40, 8, 8);
        }
        blinkFrames.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var blinkRes = GifLoopDetector.DetectBestLoop(blinkFrames);
    int bLen = blinkRes.EndIndex - blinkRes.StartIndex + 1;
    Assert(Math.Abs(bLen - 50) <= 1,
        $"2-frame micro-blink in 110 frames (P=50) -> non-static & exact period 50 (got len={bLen})");
    foreach (var bf in blinkFrames) bf.Dispose();
}

// 18. Dropped frame in Cycle 2 (period=40, drop 1 frame at f=60 -> elastic lag tolerance)
{
    var dropFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    for (int f = 0; f < 90; f++)
    {
        if (f == 60) continue; // Simulate 1 dropped screen capture frame in Cycle 2!
        int ph = f % 40;
        var bmp = new System.Drawing.Bitmap(64, 64);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Black);
            double ang = ph * 2.0 * Math.PI / 40.0;
            int cx = 32 + (int)(Math.Cos(ang) * 20);
            int cy = 32 + (int)(Math.Sin(ang) * 20);
            g.FillEllipse(System.Drawing.Brushes.Lime, cx - 7, cy - 7, 14, 14);
        }
        dropFrames.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var dropRes = GifLoopDetector.DetectBestLoop(dropFrames);
    int dLen = dropRes.EndIndex - dropRes.StartIndex + 1;
    Assert(Math.Abs(dLen - 40) <= 2,
        $"Dropped frame in Cycle 2 (P=40) -> robust period detection (got len={dLen})");
    foreach (var df in dropFrames) df.Dispose();
}

// 19. Transparent-background sticker test (verifies reused scratch bitmap never accumulates alpha ghost trails!)
{
    var alphaFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    const int p = 14;
    for (int f = 0; f < 34; f++)
    {
        int ph = f % p;
        var bmp = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Transparent);
            int x = 6 + ph * 3;
            g.FillEllipse(System.Drawing.Brushes.DeepPink, x, 20, 16, 16);
        }
        alphaFrames.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var alphaRes = GifLoopDetector.DetectBestLoop(alphaFrames);
    int aLen = alphaRes.EndIndex - alphaRes.StartIndex + 1;
    Assert(aLen == p && alphaRes.FoundCleanLoop,
        $"Transparent-background moving sticker (P={p}) -> zero alpha ghosting, exact period {p} (got len={aLen})");
    foreach (var af in alphaFrames) af.Dispose();
}

// 20. Double minor gesture before main climax (Blink1 [6..9] -> Blink2 [16..19] -> BigClimax [32..42], 1.15 cycles = 55f)
{
    var climaxFrames = new System.Collections.Generic.List<CapturedGifFrame>();
    for (int f = 0; f < 55; f++)
    {
        var bmp = new System.Drawing.Bitmap(96, 96);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(35, 40, 50));
            g.FillEllipse(System.Drawing.Brushes.Wheat, 24, 24, 48, 48);
            // Two identical minor gestures (~0.4 salience) before big climax
            if ((f >= 6 && f <= 9) || (f >= 16 && f <= 19))
                g.FillRectangle(System.Drawing.Brushes.Crimson, 28, 36, 40, 16);
            // Main climax (large bright effect)
            if (f >= 32 && f <= 42)
                g.FillEllipse(System.Drawing.Brushes.White, 16, 12, 64, 44);
        }
        climaxFrames.Add(new CapturedGifFrame { Bitmap = bmp, DelayMs = 60, PngBytes = ScreenCaptureHelper.BitmapToPngBytes(bmp) });
    }
    var cRes = GifLoopDetector.DetectBestLoop(climaxFrames);
    Assert(cRes.StartIndex <= 9 && cRes.EndIndex >= 42,
        $"Double minor blink before climax -> encloses climax [32..42] without cutting early (got [{cRes.StartIndex}..{cRes.EndIndex}])");
    foreach (var cf in climaxFrames) cf.Dispose();
}

// 21. Smart Visual Deduplication: slight 4px crop shift + JPEG re-encode -> high similarity (>=88%)
{
    byte[] origPng;
    byte[] croppedJpg;
    using (var full = new System.Drawing.Bitmap(128, 128))
    {
        using (var g = System.Drawing.Graphics.FromImage(full))
        {
            g.Clear(System.Drawing.Color.FromArgb(240, 244, 248));
            g.FillEllipse(System.Drawing.Brushes.Goldenrod, 24, 20, 80, 88);
            g.FillEllipse(System.Drawing.Brushes.Black, 44, 48, 12, 12);
            g.FillEllipse(System.Drawing.Brushes.Black, 72, 48, 12, 12);
            using var pen = new System.Drawing.Pen(System.Drawing.Color.SaddleBrown, 5);
            g.DrawArc(pen, 46, 62, 36, 20, 10, 160);
        }
        origPng = ScreenCaptureHelper.BitmapToPngBytes(full);

        // Simulate Alt+S manual box shifted by 3px and cropped by 6px, re-encoded as JPEG
        using var cropped = full.Clone(new System.Drawing.Rectangle(3, 4, 122, 120), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var mImg = new MagickImage(ScreenCaptureHelper.BitmapToPngBytes(cropped));
        using var jMs = new MemoryStream();
        mImg.Write(jMs, MagickFormat.Jpeg);
        croppedJpg = jMs.ToArray();
    }

    var fpOrig = StickerSimilarityService.ComputeFromBytes(origPng);
    var fpCrop = StickerSimilarityService.ComputeFromBytes(croppedJpg);
    double simSame = (fpOrig != null && fpCrop != null)
        ? StickerSimilarityService.ComputeSimilarityPercent(fpOrig, fpCrop)
        : 0;
    Assert(simSame >= 86.0, $"Smart dedup slight crop + JPEG re-encode -> high similarity (got {simSame}%)");

    // 22. Different sticker -> low similarity (<78%, zero false positive!)
    byte[] diffPng;
    using (var diff = new System.Drawing.Bitmap(128, 128))
    {
        using (var g = System.Drawing.Graphics.FromImage(diff))
        {
            g.Clear(System.Drawing.Color.FromArgb(24, 30, 48));
            g.FillRectangle(System.Drawing.Brushes.Crimson, 16, 68, 96, 44);
            g.FillPolygon(System.Drawing.Brushes.Cyan, new[]
            {
                new System.Drawing.Point(64, 10),
                new System.Drawing.Point(108, 64),
                new System.Drawing.Point(20, 64)
            });
        }
        diffPng = ScreenCaptureHelper.BitmapToPngBytes(diff);
    }
    var fpDiff = StickerSimilarityService.ComputeFromBytes(diffPng);
    double simDiff = (fpOrig != null && fpDiff != null)
        ? StickerSimilarityService.ComputeSimilarityPercent(fpOrig, fpDiff)
        : 100;
    Assert(simDiff < 75.0, $"Smart dedup genuinely different sticker -> low similarity (got {simDiff}%)");

    // 23. Animated GIF recorded at opposite loop phases (starts at phase 0 vs starts at phase 5 of 10-frame loop)
    byte[] MakePhaseShiftedGif(int offset)
    {
        using var col = new MagickImageCollection();
        for (int i = 0; i < 10; i++)
        {
            int ph = (i + offset) % 10;
            using var b = new System.Drawing.Bitmap(96, 96);
            using (var g = System.Drawing.Graphics.FromImage(b))
            {
                g.Clear(System.Drawing.Color.LightSteelBlue);
                g.FillEllipse(System.Drawing.Brushes.DarkOrange, 20, 20, 56, 56);
                if (ph >= 4 && ph <= 6)
                    g.FillEllipse(System.Drawing.Brushes.White, 54, 14, 28, 22);
            }
            col.Add(new MagickImage(ScreenCaptureHelper.BitmapToPngBytes(b)) { AnimationDelay = 8 });
        }
        using var ms = new MemoryStream();
        col.Write(ms, MagickFormat.Gif);
        return ms.ToArray();
    }
    var fpGifA = StickerSimilarityService.ComputeFromBytes(MakePhaseShiftedGif(0));
    var fpGifB = StickerSimilarityService.ComputeFromBytes(MakePhaseShiftedGif(5));
    double simGifPhase = (fpGifA != null && fpGifB != null)
        ? StickerSimilarityService.ComputeSimilarityPercent(fpGifA, fpGifB)
        : 0;
    Assert(simGifPhase >= 88.0, $"Smart dedup phase-shifted animated GIF -> high cross-phase similarity (got {simGifPhase}%)");
}

// 24. Persistent SortOrder: MoveToFront, MoveStep, MoveRelativeTo & reload persistence
{
    string tmpLibDir = Path.Combine(Path.GetTempPath(), "WQStickerBridge_SortTest_" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        var lib = new StickerLibraryService(tmpLibDir);
        byte[] MakeSolidPng(System.Drawing.Color c)
        {
            using var b = new System.Drawing.Bitmap(32, 32);
            using var g = System.Drawing.Graphics.FromImage(b);
            g.Clear(c);
            return ScreenCaptureHelper.BitmapToPngBytes(b);
        }

        var a = lib.ImportBytesAsync(MakeSolidPng(System.Drawing.Color.Red), StickerSource.DragDropImport, "A").GetAwaiter().GetResult().Item!;
        var b = lib.ImportBytesAsync(MakeSolidPng(System.Drawing.Color.Green), StickerSource.DragDropImport, "B").GetAwaiter().GetResult().Item!;
        var c = lib.ImportBytesAsync(MakeSolidPng(System.Drawing.Color.Blue), StickerSource.DragDropImport, "C").GetAwaiter().GetResult().Item!;
        // Newly added goes to front: order is [C, B, A]
        var initOrder = lib.LoadAll().Select(x => x.DisplayName).ToArray();
        Assert(initOrder.SequenceEqual(new[] { "C", "B", "A" }), $"Initial newest-first order [C,B,A] (got {string.Join(",", initOrder)})");

        // MoveToFront(A) -> [A, C, B]
        var afterFront = lib.MoveToFront(a.Id).Select(x => x.DisplayName).ToArray();
        Assert(afterFront.SequenceEqual(new[] { "A", "C", "B" }), $"MoveToFront(A) -> [A,C,B] (got {string.Join(",", afterFront)})");

        // MoveRelativeTo(B before C) -> [A, B, C]
        var afterRel = lib.MoveRelativeTo(b.Id, c.Id, placeAfter: false).Select(x => x.DisplayName).ToArray();
        Assert(afterRel.SequenceEqual(new[] { "A", "B", "C" }), $"MoveRelativeTo(B before C) -> [A,B,C] (got {string.Join(",", afterRel)})");

        // MoveStep(A, +1) -> [B, A, C] and verify persistence on fresh reload!
        lib.MoveStep(a.Id, +1);
        var reloaded = new StickerLibraryService(tmpLibDir).LoadAll().Select(x => x.DisplayName).ToArray();
        Assert(reloaded.SequenceEqual(new[] { "B", "A", "C" }), $"MoveStep(A,+1) persisted across reload -> [B,A,C] (got {string.Join(",", reloaded)})");
    }
    finally
    {
        try { Directory.Delete(tmpLibDir, recursive: true); } catch { }
    }
}

// 25. CommonEmojiCatalog: uniqueness, category filter, Chinese keyword search, recent list
{
    int totalEmojis = CommonEmojiCatalog.All.Count;
    int uniqueGlyphs = CommonEmojiCatalog.All.Select(e => e.Glyph).Distinct(StringComparer.Ordinal).Count();
    Assert(totalEmojis >= 120 && totalEmojis == uniqueGlyphs,
        $"CommonEmojiCatalog has {totalEmojis} unique common emojis");

    var milkTea = CommonEmojiCatalog.Filter("全部", "奶茶", Array.Empty<string>()).ToList();
    Assert(milkTea.Any(e => e.Glyph == "🧋"), $"Emoji Chinese keyword search '奶茶' finds 🧋 (got {milkTea.Count})");
    var zhuHe = CommonEmojiCatalog.Filter("氛围", "祝", Array.Empty<string>()).ToList();
    Assert(zhuHe.Any(e => e.Glyph == "㊗️"), $"Emoji Chinese keyword search '祝' finds ㊗️ (got {zhuHe.Count})");

    var recentFiltered = CommonEmojiCatalog.Filter("最近", "", new[] { "😂", "👍", "🧋" }).Select(e => e.Glyph).ToArray();
    Assert(recentFiltered.SequenceEqual(new[] { "😂", "👍", "🧋" }),
        $"Emoji '最近' filter preserves exact recent order ({string.Join("", recentFiltered)})");
}

// 26. NativeMethods.FindMainWindowByProcesses: rejects full-screen overlay / non-chat helper windows & picks real app window
{
    var staDone = new System.Threading.ManualResetEventSlim(false);
    IntPtr realHandle = IntPtr.Zero;
    IntPtr pickedHandle = IntPtr.Zero;
    bool overlayRejected = false;

    var staThread = new System.Threading.Thread(() =>
    {
        using var overlay = new System.Windows.Forms.Form
        {
            Text = "",
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
            ShowInTaskbar = false,
            TopMost = true,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080),
            Opacity = 0.05
        };
        using var realChat = new System.Windows.Forms.Form
        {
            Text = "QQ",
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.Sizable,
            MinimizeBox = true,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Bounds = new System.Drawing.Rectangle(300, 200, 900, 620)
        };

        overlay.Show();
        realChat.Show();
        System.Windows.Forms.Application.DoEvents();

        realHandle = realChat.Handle;
        overlayRejected = !NativeMethods.IsDockableAppWindow(overlay.Handle, out _, out _, out _, out _, out _);

        string myProc = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        var found = NativeMethods.FindMainWindowByProcesses(new[] { myProc }, preferredTitles: new[] { "QQ" });
        pickedHandle = found?.Handle ?? IntPtr.Zero;

        realChat.Close();
        overlay.Close();
        staDone.Set();
    });
    staThread.SetApartmentState(System.Threading.ApartmentState.STA);
    staThread.Start();
    staDone.Wait(5000);

    Assert(overlayRejected, "Full-screen borderless topmost overlay window is rejected by IsDockableAppWindow");
    Assert(pickedHandle == realHandle && realHandle != IntPtr.Zero,
        $"FindMainWindowByProcesses picks real chat window over full-screen overlay (picked={pickedHandle}, real={realHandle})");

    var liveQQ = NativeMethods.FindMainQQWindow();
    var liveWX = NativeMethods.FindMainWeChatWindow();
    Console.WriteLine($"  [Live desktop check] QQ={(liveQQ != null ? $"{liveQQ.Value.Handle} ({liveQQ.Value.Rect.Width}x{liveQQ.Value.Rect.Height})" : "none/minimized")}, WeChat={(liveWX != null ? $"{liveWX.Value.Handle} ({liveWX.Value.Rect.Width}x{liveWX.Value.Rect.Height})" : "none/minimized")}");
}

// 27. LanSyncServerService end-to-end HTTP sync test (ping, auth, manifest, download, upload, meta, recent emojis)
{
    string tmpSyncDir = Path.Combine(Path.GetTempPath(), "WQStickerBridge_LanSyncTest_" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        var lib = new StickerLibraryService(tmpSyncDir);
        var settings = new SettingsService(tmpSyncDir);
        settings.Current.LanSyncPort = 29527;
        settings.Current.LanSyncToken = "654321";

        byte[] MakeTestPng(System.Drawing.Color c)
        {
            using var b = new System.Drawing.Bitmap(48, 48);
            using var g = System.Drawing.Graphics.FromImage(b);
            g.Clear(c);
            g.FillEllipse(System.Drawing.Brushes.White, 10, 10, 28, 28);
            return ScreenCaptureHelper.BitmapToPngBytes(b);
        }

        var pcSticker = lib.ImportBytesAsync(MakeTestPng(System.Drawing.Color.RoyalBlue), StickerSource.DragDropImport, "PC桌面表情").GetAwaiter().GetResult().Item!;

        using var server = new LanSyncServerService(lib, settings);
        bool started = server.Start(out var startErr);
        Assert(started && server.ActivePort >= 29527, $"LanSyncServerService starts cleanly without admin (port={server.ActivePort}, err={startErr})");

        using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.ActivePort}") };

        // Ping without token
        var pingRes = http.GetAsync("/api/ping").GetAwaiter().GetResult();
        string pingBody = pingRes.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert(pingRes.IsSuccessStatusCode && pingBody.Contains("\"WQStickerBridge\""), "GET /api/ping responds 200 with app info");

        // Manifest rejected without token
        var unauthRes = http.GetAsync("/api/manifest").GetAwaiter().GetResult();
        Assert((int)unauthRes.StatusCode == 401, "GET /api/manifest rejects missing token with 401");

        // Manifest accepted with token
        var reqManifest = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, "/api/manifest");
        reqManifest.Headers.Add("X-WQ-Token", "654321");
        var manRes = http.SendAsync(reqManifest).GetAwaiter().GetResult();
        string manBody = manRes.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert(manRes.IsSuccessStatusCode && manBody.Contains(pcSticker.Id), "GET /api/manifest returns PC sticker metadata");

        // Download original sticker bytes
        var dlReq = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, $"/api/sticker/{pcSticker.Id}");
        dlReq.Headers.Add("X-WQ-Token", "654321");
        var dlRes = http.SendAsync(dlReq).GetAwaiter().GetResult();
        byte[] dlBytes = dlRes.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        Assert(dlRes.IsSuccessStatusCode && dlBytes.Length == pcSticker.FileSize, $"GET /api/sticker/{{id}} downloads exact bytes ({dlBytes.Length})");

        // Upload new sticker from Android -> PC
        byte[] mobileBytes = MakeTestPng(System.Drawing.Color.MediumSeaGreen);
        var upReq = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "/api/sticker")
        {
            Content = new System.Net.Http.ByteArrayContent(mobileBytes)
        };
        upReq.Headers.Add("X-WQ-Token", "654321");
        upReq.Headers.Add("X-WQ-Name", Uri.EscapeDataString("手机回传表情"));
        upReq.Headers.Add("X-WQ-Favorite", "1");
        var upRes = http.SendAsync(upReq).GetAwaiter().GetResult();
        string upBody = upRes.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert(upRes.IsSuccessStatusCode && upBody.Contains("\"isNew\":true"), "POST /api/sticker imports Android sticker into PC library");
        Assert(lib.GetSnapshotOrdered().Count == 2, $"Desktop library now contains 2 stickers after mobile upload (got {lib.GetSnapshotOrdered().Count})");

        // QR payload sanity check
        string qr = server.BuildPairingQrPayload("192.168.1.88");
        Assert(qr.Contains("192.168.1.88") && qr.Contains("654321"), "BuildPairingQrPayload encodes host, port, and 6-digit token");
    }
    finally
    {
        try { Directory.Delete(tmpSyncDir, recursive: true); } catch { }
    }
}

// 28. WebDavSyncService full bidirectional roundtrip test against a real local mock WebDAV server (Basic Auth + MKCOL/PROPFIND/GET/PUT)
{
    string tmpDavA = Path.Combine(Path.GetTempPath(), "WQStickerBridge_DavA_" + Guid.NewGuid().ToString("N")[..8]);
    string tmpDavB = Path.Combine(Path.GetTempPath(), "WQStickerBridge_DavB_" + Guid.NewGuid().ToString("N")[..8]);
    var davFiles = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    var davDirs = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    string expectedAuth = "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("test@example.com:app-secret-16"));

    var mockListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    mockListener.Start();
    int davPort = ((System.Net.IPEndPoint)mockListener.LocalEndpoint).Port;
    using var davCts = new System.Threading.CancellationTokenSource();

    var mockTask = Task.Run(async () =>
    {
        while (!davCts.IsCancellationRequested)
        {
            System.Net.Sockets.TcpClient c;
            try { c = await mockListener.AcceptTcpClientAsync(davCts.Token); }
            catch { break; }

            _ = Task.Run(async () =>
            {
                using (c)
                {
                    using var st = c.GetStream();
                    using var ms = new MemoryStream();
                    byte[] buf = new byte[4096];
                    int headerEnd = -1;
                    byte[] leftover = Array.Empty<byte>();
                    while (true)
                    {
                        int n = await st.ReadAsync(buf);
                        if (n <= 0) return;
                        int prev = (int)ms.Length;
                        ms.Write(buf, 0, n);
                        var raw = ms.GetBuffer();
                        int tot = (int)ms.Length;
                        for (int i = Math.Max(0, prev - 3); i <= tot - 4; i++)
                        {
                            if (raw[i] == '\r' && raw[i + 1] == '\n' && raw[i + 2] == '\r' && raw[i + 3] == '\n')
                            {
                                headerEnd = i;
                                int rem = tot - (i + 4);
                                leftover = rem > 0 ? raw.AsSpan(i + 4, rem).ToArray() : Array.Empty<byte>();
                                break;
                            }
                        }
                        if (headerEnd >= 0) break;
                    }

                    string hText = System.Text.Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
                    var lines = hText.Split("\r\n");
                    var reqParts = lines[0].Split(' ');
                    string method = reqParts[0].ToUpperInvariant();
                    string path = Uri.UnescapeDataString(reqParts[1]).TrimEnd('/');
                    if (string.IsNullOrEmpty(path)) path = "/";

                    var headers = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int col = lines[i].IndexOf(':');
                        if (col > 0) headers[lines[i][..col].Trim()] = lines[i][(col + 1)..].Trim();
                    }

                    int cl = headers.TryGetValue("content-length", out var cls) && int.TryParse(cls, out var clv) ? clv : 0;
                    byte[] body = new byte[cl];
                    if (cl > 0)
                    {
                        int copied = Math.Min(leftover.Length, cl);
                        Buffer.BlockCopy(leftover, 0, body, 0, copied);
                        while (copied < cl)
                        {
                            int n = await st.ReadAsync(body.AsMemory(copied, cl - copied));
                            if (n <= 0) break;
                            copied += n;
                        }
                    }

                    async Task Send(int code, string reason, byte[]? payload = null)
                    {
                        payload ??= Array.Empty<byte>();
                        var resp = $"HTTP/1.1 {code} {reason}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                        await st.WriteAsync(System.Text.Encoding.ASCII.GetBytes(resp));
                        if (payload.Length > 0) await st.WriteAsync(payload);
                        await st.FlushAsync();
                    }

                    if (!headers.TryGetValue("authorization", out var auth) || auth != expectedAuth)
                    {
                        await Send(401, "Unauthorized");
                        return;
                    }

                    if (method == "PROPFIND")
                    {
                        await Send(207, "Multi-Status", System.Text.Encoding.UTF8.GetBytes("<multistatus/>"));
                    }
                    else if (method == "MKCOL")
                    {
                        bool existed = !davDirs.TryAdd(path, true);
                        await Send(existed ? 405 : 201, existed ? "Method Not Allowed" : "Created");
                    }
                    else if (method == "PUT")
                    {
                        davFiles[path] = body;
                        await Send(201, "Created");
                    }
                    else if (method == "DELETE")
                    {
                        davFiles.TryRemove(path, out _);
                        await Send(204, "No Content");
                    }
                    else if (method == "GET" || method == "HEAD")
                    {
                        if (davFiles.TryGetValue(path, out var data))
                        {
                            string etag = $"\"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))[..12]}\"";
                            var hdr = $"HTTP/1.1 200 OK\r\nETag: {etag}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n";
                            await st.WriteAsync(System.Text.Encoding.ASCII.GetBytes(hdr));
                            if (method == "GET" && data.Length > 0) await st.WriteAsync(data);
                            await st.FlushAsync();
                        }
                        else
                        {
                            await Send(404, "Not Found");
                        }
                    }
                    else
                    {
                        await Send(200, "OK");
                    }
                }
            });
        }
    });

    try
    {
        byte[] MakeColoredPng(System.Drawing.Color c)
        {
            using var b = new System.Drawing.Bitmap(48, 48);
            using var g = System.Drawing.Graphics.FromImage(b);
            g.Clear(c);
            g.FillRectangle(System.Drawing.Brushes.White, 12, 12, 24, 24);
            return ScreenCaptureHelper.BitmapToPngBytes(b);
        }

        var libA = new StickerLibraryService(tmpDavA);
        var setA = new SettingsService(tmpDavA);
        setA.Current.RecentEmojis = new System.Collections.Generic.List<string> { "😂", "🐔" };
        libA.ImportBytesAsync(MakeColoredPng(System.Drawing.Color.Coral), StickerSource.DragDropImport, "设备A表情").GetAwaiter().GetResult();

        var libB = new StickerLibraryService(tmpDavB);
        var setB = new SettingsService(tmpDavB);
        setB.Current.RecentEmojis = new System.Collections.Generic.List<string> { "🧋" };
        libB.ImportBytesAsync(MakeColoredPng(System.Drawing.Color.MediumPurple), StickerSource.MobileSync, "设备B表情").GetAwaiter().GetResult();

        var davA = new WebDavSyncService(libA, setA);
        var davB = new WebDavSyncService(libB, setB);

        var badCfg = new WebDavConfig($"http://127.0.0.1:{davPort}/dav/", "WQStickerBridge", "test@example.com", "wrong-pass");
        var goodCfg = new WebDavConfig($"http://127.0.0.1:{davPort}/dav/", "WQStickerBridge", "test@example.com", "app-secret-16");

        var badTest = davA.TestConnectionAsync(badCfg).GetAwaiter().GetResult();
        Assert(!badTest.Success && badTest.Message.Contains("401"), "WebDavSyncService rejects wrong password with 401");

        var goodTest = davA.TestConnectionAsync(goodCfg).GetAwaiter().GetResult();
        Assert(goodTest.Success, $"WebDavSyncService TestConnection succeeds on valid credentials ({goodTest.Message})");

        // Sync Device A -> uploads 1 sticker to cloud
        var syncA1 = davA.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncA1.Success && syncA1.Uploaded == 1 && syncA1.Downloaded == 0,
            $"WebDAV Sync A #1 uploads 1 sticker (up={syncA1.Uploaded}, down={syncA1.Downloaded})");

        // Sync Device B -> downloads A's 1 sticker AND uploads B's 1 sticker + merges Emojis
        var syncB1 = davB.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncB1.Success && syncB1.Downloaded == 1 && syncB1.Uploaded == 1,
            $"WebDAV Sync B #1 downloads A and uploads B (down={syncB1.Downloaded}, up={syncB1.Uploaded})");
        Assert(libB.GetSnapshotOrdered().Count == 2 && setB.Current.RecentEmojis.Contains("🐔") && setB.Current.RecentEmojis.Contains("🧋"),
            "WebDAV Sync B merges both stickers and recent Emojis");

        // Sync Device A again -> downloads B's sticker -> both have 2 stickers
        var syncA2 = davA.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncA2.Success && syncA2.Downloaded == 1 && syncA2.Uploaded == 0 && libA.GetSnapshotOrdered().Count == 2,
            $"WebDAV Sync A #2 pulls B's sticker cleanly (total={libA.GetSnapshotOrdered().Count})");

        string davQr = WebDavSyncService.BuildConfigQrPayload(goodCfg);
        Assert(davQr.Contains("\"type\":\"webdav\"") && davQr.Contains("app-secret-16"),
            "WebDavSyncService.BuildConfigQrPayload encodes type=webdav & credentials cleanly");

        // Lightweight HEAD probe + ETag skip check (zero body bytes when unchanged!)
        var probeA = davA.ProbeRemoteManifestAsync(goodCfg).GetAwaiter().GetResult();
        Assert(probeA.Exists && !string.IsNullOrEmpty(probeA.ChangeTag),
            $"WebDAV HEAD manifest.json returns ETag cleanly ({probeA.ChangeTag})");
        var skipResult = davA.SyncIfRemoteChangedAsync(goodCfg).GetAwaiter().GetResult();
        Assert(skipResult == null, "WebDAV SyncIfRemoteChangedAsync skips full sync when remote ETag is unchanged");

        // Regression test #1: Deleting a sticker on Device A must NOT resurrect on A, and must propagate deletion to Cloud & Device B!
        var toDelete = libA.GetSnapshotOrdered().First(x => x.DisplayName == "设备A表情");
        libA.Delete(toDelete);
        var syncAfterDelA = davA.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncAfterDelA.Success && syncAfterDelA.Downloaded == 0 && libA.GetSnapshotOrdered().Count == 1,
            $"Deleted sticker on A does NOT resurrect after WebDAV sync (down={syncAfterDelA.Downloaded}, countA={libA.GetSnapshotOrdered().Count})");

        // Regression test #2 (EXACT BUG REPRO): A legacy v1.7.0 Android client (which ignores deletedIds and stamps addedAtUtc=nowIso)
        // overwrites cloud manifest.json AND re-uploads the deleted sticker with a FUTURE timestamp (+60s).
        // Device A (v1.7.2) MUST NOT resurrect it, MUST keep the tombstone, and MUST delete it back off the cloud!
        {
            byte[] reuploadedBytes = MakeColoredPng(System.Drawing.Color.Coral);
            davFiles[$"/dav/WQStickerBridge/stickers/{toDelete.Id}.png"] = reuploadedBytes;
            string futureIso = DateTime.UtcNow.AddMinutes(5).ToString("yyyy-MM-ddTHH:mm:ssZ");
            var legacyManifestJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                version = 1,
                updatedBy = "Android",
                updatedAtUtc = futureIso,
                recentEmojis = new[] { "😂" },
                stickers = new object[]
                {
                    new
                    {
                        id = toDelete.Id,
                        fileName = $"{toDelete.Id}.png",
                        displayName = "设备A表情",
                        format = "PNG",
                        isAnimated = false,
                        width = 48,
                        height = 48,
                        fileSize = reuploadedBytes.Length,
                        isFavorite = false,
                        sortOrder = 0,
                        tags = "",
                        useCount = 0,
                        addedAtUtc = futureIso
                    }
                }
            });
            davFiles["/dav/WQStickerBridge/manifest.json"] = System.Text.Encoding.UTF8.GetBytes(legacyManifestJson);

            var syncShieldA = davA.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
            Assert(syncShieldA.Success && syncShieldA.Downloaded == 0 &&
                   !libA.GetSnapshotOrdered().Any(x => x.Id == toDelete.Id) &&
                   libA.GetDeletedIdsSnapshot().ContainsKey(toDelete.Id) &&
                   !davFiles.ContainsKey($"/dav/WQStickerBridge/stickers/{toDelete.Id}.png"),
                $"Legacy v1.7.0 re-upload with future addedAtUtc CANNOT resurrect deleted sticker on A (down={syncShieldA.Downloaded}, del={syncShieldA.Deleted})");
        }

        // Regression test #3 (Clock skew immunity): Even if Device B's local copy has AddedAt +1 hour in the future,
        // Device A's deletion tombstone STILL deletes it cleanly on B!
        var itemOnB = libB.GetSnapshotOrdered().First(x => x.Id == toDelete.Id);
        itemOnB.AddedAt = DateTime.Now.AddHours(1);
        var syncAfterDelB = davB.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncAfterDelB.Success && libB.GetSnapshotOrdered().Count == 1 && !libB.GetSnapshotOrdered().Any(x => x.Id == toDelete.Id),
            $"Deletion tombstone propagates cleanly to Device B even under +1h clock skew (countB={libB.GetSnapshotOrdered().Count})");

        // Regression test #4: Deliberately re-importing the same sticker AFTER deletion records causal readdedIds & syncs cleanly!
        libA.ImportBytesAsync(MakeColoredPng(System.Drawing.Color.Coral), StickerSource.DragDropImport, "设备A表情_重新添加").GetAwaiter().GetResult();
        var syncReAddA = davA.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        var syncReAddB = davB.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncReAddA.Uploaded == 1 && syncReAddB.Downloaded == 1 && libB.GetSnapshotOrdered().Count == 2,
            $"Explicit re-import after deletion clears tombstone via causal readdedIds and syncs to B (countB={libB.GetSnapshotOrdered().Count})");

        // Regression test #5: Deleting the re-added sticker a SECOND time on B propagates back to A cleanly!
        var secondDelOnB = libB.GetSnapshotOrdered().First(x => x.Id == toDelete.Id);
        libB.Delete(secondDelOnB);
        var syncDel2B = davB.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        var syncDel2A = davA.SyncBidirectionalAsync(goodCfg).GetAwaiter().GetResult();
        Assert(syncDel2B.Success && syncDel2A.Success &&
               !libA.GetSnapshotOrdered().Any(x => x.Id == toDelete.Id) &&
               !libB.GetSnapshotOrdered().Any(x => x.Id == toDelete.Id),
            $"Second deletion on B after re-add propagates back to A cleanly (countA={libA.GetSnapshotOrdered().Count}, countB={libB.GetSnapshotOrdered().Count})");
    }
    finally
    {
        davCts.Cancel();
        try { mockListener.Stop(); } catch { }
        try { Directory.Delete(tmpDavA, recursive: true); } catch { }
        try { Directory.Delete(tmpDavB, recursive: true); } catch { }
    }
}

// 29. AppUpdateService SemVer comparison
{
    Assert(AppUpdateService.IsNewerVersion("v1.8.0", "1.7.0"), "SemVer v1.8.0 > 1.7.0");
    Assert(AppUpdateService.IsNewerVersion("v1.7.1", "1.7.0"), "SemVer v1.7.1 > 1.7.0");
    Assert(!AppUpdateService.IsNewerVersion("v1.7.0", "1.7.0"), "SemVer v1.7.0 == 1.7.0 (not newer)");
    Assert(!AppUpdateService.IsNewerVersion("v1.6.9", "1.7.0"), "SemVer v1.6.9 < 1.7.0");
}

// 30. S3SigV4Signer + S3SyncService end-to-end bidirectional sync & LWW deletion tombstones
{
    // 30a. Path-style vs Virtual-Hosted URL & deterministic AWS4-HMAC-SHA256 signature check
    var r2Cfg = new S3Config("https://acct123.r2.cloudflarestorage.com", "my-stickers", "auto", "WQStickerBridge", "AKIAEXAMPLE", "SECRETKEY123", ForcePathStyle: true);
    var (r2Uri, r2Path) = S3SigV4Signer.BuildRequestTarget(r2Cfg, "WQStickerBridge/manifest.json");
    Assert(r2Uri.AbsoluteUri == "https://acct123.r2.cloudflarestorage.com/my-stickers/WQStickerBridge/manifest.json" && r2Path == "/my-stickers/WQStickerBridge/manifest.json",
        $"S3SigV4Signer Path-Style URL correct ({r2Uri.AbsoluteUri})");

    var ossCfg = new S3Config("https://oss-cn-hangzhou.aliyuncs.com", "my-stickers", "cn-hangzhou", "WQStickerBridge", "AKIAEXAMPLE", "SECRETKEY123", ForcePathStyle: false);
    var (ossUri, ossPath) = S3SigV4Signer.BuildRequestTarget(ossCfg, "WQStickerBridge/manifest.json");
    Assert(ossUri.AbsoluteUri == "https://my-stickers.oss-cn-hangzhou.aliyuncs.com/WQStickerBridge/manifest.json" && ossPath == "/WQStickerBridge/manifest.json",
        $"S3SigV4Signer Virtual-Hosted URL correct ({ossUri.AbsoluteUri})");

    var fixedTime = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    using var signedReq = S3SigV4Signer.CreateSignedRequest(System.Net.Http.HttpMethod.Get, r2Cfg, "WQStickerBridge/manifest.json", utcNowOverride: fixedTime);
    string authVal = signedReq.Headers.GetValues("Authorization").First();
    Assert(authVal.StartsWith("AWS4-HMAC-SHA256 Credential=AKIAEXAMPLE/20270101/auto/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature="),
        $"S3SigV4Signer produces valid AWS4-HMAC-SHA256 Authorization header");

    // 30b. Full in-memory Mock S3 server enforcing SigV4 header presence & SHA-256 payload digest
    var tmpS3A = Path.Combine(Path.GetTempPath(), "wq_s3_a_" + Guid.NewGuid().ToString("N")[..8]);
    var tmpS3B = Path.Combine(Path.GetTempPath(), "wq_s3_b_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(tmpS3A);
    Directory.CreateDirectory(tmpS3B);

    var s3Objects = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    var s3Listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    s3Listener.Start();
    int s3Port = ((System.Net.IPEndPoint)s3Listener.LocalEndpoint).Port;
    using var s3Cts = new CancellationTokenSource();

    _ = Task.Run(async () =>
    {
        while (!s3Cts.IsCancellationRequested)
        {
            System.Net.Sockets.TcpClient cli;
            try { cli = await s3Listener.AcceptTcpClientAsync(s3Cts.Token); }
            catch { break; }

            _ = Task.Run(async () =>
            {
                using (cli)
                {
                    using var st = cli.GetStream();
                    using var ms = new MemoryStream();
                    byte[] buf = new byte[4096];
                    int headerEnd = -1;
                    byte[] leftover = Array.Empty<byte>();
                    while (ms.Length < 65536)
                    {
                        int n = await st.ReadAsync(buf);
                        if (n <= 0) return;
                        ms.Write(buf, 0, n);
                        var raw = ms.GetBuffer();
                        int tot = (int)ms.Length;
                        for (int i = 0; i <= tot - 4; i++)
                        {
                            if (raw[i] == '\r' && raw[i + 1] == '\n' && raw[i + 2] == '\r' && raw[i + 3] == '\n')
                            {
                                headerEnd = i;
                                int rem = tot - (i + 4);
                                leftover = rem > 0 ? raw.AsSpan(i + 4, rem).ToArray() : Array.Empty<byte>();
                                break;
                            }
                        }
                        if (headerEnd >= 0) break;
                    }

                    string hText = System.Text.Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
                    var lines = hText.Split("\r\n");
                    var reqParts = lines[0].Split(' ');
                    string method = reqParts[0].ToUpperInvariant();
                    string rawTarget = reqParts[1];
                    int qIdx = rawTarget.IndexOf('?');
                    string path = Uri.UnescapeDataString(qIdx >= 0 ? rawTarget[..qIdx] : rawTarget);
                    string query = qIdx >= 0 ? rawTarget[(qIdx + 1)..] : string.Empty;

                    var headers = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int col = lines[i].IndexOf(':');
                        if (col > 0) headers[lines[i][..col].Trim()] = lines[i][(col + 1)..].Trim();
                    }

                    int cl = headers.TryGetValue("content-length", out var cls) && int.TryParse(cls, out var clv) ? clv : 0;
                    byte[] body = new byte[cl];
                    if (cl > 0)
                    {
                        int copied = Math.Min(leftover.Length, cl);
                        Buffer.BlockCopy(leftover, 0, body, 0, copied);
                        while (copied < cl)
                        {
                            int n = await st.ReadAsync(body.AsMemory(copied, cl - copied));
                            if (n <= 0) break;
                            copied += n;
                        }
                    }

                    async Task Send(int code, string reason, byte[]? payload = null, string? etag = null)
                    {
                        payload ??= Array.Empty<byte>();
                        string etagHdr = string.IsNullOrEmpty(etag) ? "" : $"ETag: {etag}\r\n";
                        var resp = $"HTTP/1.1 {code} {reason}\r\n{etagHdr}Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                        await st.WriteAsync(System.Text.Encoding.ASCII.GetBytes(resp));
                        if (method != "HEAD" && payload.Length > 0) await st.WriteAsync(payload);
                        await st.FlushAsync();
                    }

                    // Enforce AWS4-HMAC-SHA256 + valid access key + matching x-amz-content-sha256
                    bool hasSig = headers.TryGetValue("authorization", out var auth) &&
                                  auth.StartsWith("AWS4-HMAC-SHA256 Credential=AK_TEST_123/");
                    bool hasHash = headers.TryGetValue("x-amz-content-sha256", out var hVal) &&
                                   string.Equals(hVal, S3SigV4Signer.Sha256Hex(body), StringComparison.OrdinalIgnoreCase);
                    if (!hasSig || !hasHash)
                    {
                        await Send(403, "Forbidden", System.Text.Encoding.UTF8.GetBytes("<Error><Code>SignatureDoesNotMatch</Code></Error>"));
                        return;
                    }

                    if (method == "GET" && query.Contains("list-type=2"))
                    {
                        await Send(200, "OK", System.Text.Encoding.UTF8.GetBytes("<ListBucketResult/>"));
                    }
                    else if (method == "PUT")
                    {
                        s3Objects[path] = body;
                        string etag = $"\"{S3SigV4Signer.Sha256Hex(body)[..16]}\"";
                        await Send(200, "OK", null, etag);
                    }
                    else if (method == "DELETE")
                    {
                        s3Objects.TryRemove(path, out _);
                        await Send(204, "No Content");
                    }
                    else if (method == "GET" || method == "HEAD")
                    {
                        if (s3Objects.TryGetValue(path, out var data))
                        {
                            string etag = $"\"{S3SigV4Signer.Sha256Hex(data)[..16]}\"";
                            await Send(200, "OK", data, etag);
                        }
                        else
                        {
                            await Send(404, "Not Found");
                        }
                    }
                    else
                    {
                        await Send(405, "Method Not Allowed");
                    }
                }
            });
        }
    });

    try
    {
        byte[] MakeS3Png(System.Drawing.Color c)
        {
            using var b = new System.Drawing.Bitmap(40, 40);
            using var g = System.Drawing.Graphics.FromImage(b);
            g.Clear(c);
            g.FillEllipse(System.Drawing.Brushes.White, 8, 8, 24, 24);
            return ScreenCaptureHelper.BitmapToPngBytes(b);
        }

        var libA = new StickerLibraryService(tmpS3A);
        var setA = new SettingsService(tmpS3A);
        libA.ImportBytesAsync(MakeS3Png(System.Drawing.Color.DeepSkyBlue), StickerSource.DragDropImport, "S3表情A").GetAwaiter().GetResult();

        var libB = new StickerLibraryService(tmpS3B);
        var setB = new SettingsService(tmpS3B);
        libB.ImportBytesAsync(MakeS3Png(System.Drawing.Color.Gold), StickerSource.DragDropImport, "S3表情B").GetAwaiter().GetResult();

        var s3A = new S3SyncService(libA, setA);
        var s3B = new S3SyncService(libB, setB);

        var goodS3 = new S3Config($"http://127.0.0.1:{s3Port}", "wq-bucket", "auto", "WQStickerBridge", "AK_TEST_123", "SK_SECRET_XYZ", ForcePathStyle: true);
        var badS3 = goodS3 with { AccessKeyId = "WRONG_AK" };

        var badRes = s3A.TestConnectionAsync(badS3).GetAwaiter().GetResult();
        Assert(!badRes.Success && badRes.Message.Contains("SignatureDoesNotMatch"), $"S3 rejects invalid key cleanly ({badRes.Message})");

        var okRes = s3A.TestConnectionAsync(goodS3).GetAwaiter().GetResult();
        Assert(okRes.Success, $"S3 TestConnection succeeds with SigV4 ({okRes.Message})");

        var rA1 = s3A.SyncBidirectionalAsync(goodS3).GetAwaiter().GetResult();
        var rB1 = s3B.SyncBidirectionalAsync(goodS3).GetAwaiter().GetResult();
        var rA2 = s3A.SyncBidirectionalAsync(goodS3).GetAwaiter().GetResult();
        Assert(rA1.Success && rA1.Uploaded == 1 && rB1.Downloaded == 1 && rB1.Uploaded == 1 && rA2.Downloaded == 1 && libA.GetSnapshotOrdered().Count == 2 && libB.GetSnapshotOrdered().Count == 2,
            $"S3 bidirectional sync merges both devices cleanly (A={libA.GetSnapshotOrdered().Count}, B={libB.GetSnapshotOrdered().Count})");

        var delItem = libA.GetSnapshotOrdered().First(x => x.DisplayName == "S3表情A");
        libA.Delete(delItem);
        var rDelA = s3A.SyncBidirectionalAsync(goodS3).GetAwaiter().GetResult();
        var rDelB = s3B.SyncBidirectionalAsync(goodS3).GetAwaiter().GetResult();
        Assert(rDelA.Success && rDelB.Success && libA.GetSnapshotOrdered().Count == 1 && libB.GetSnapshotOrdered().Count == 1,
            $"S3 LWW deletion tombstone propagates A -> S3 -> B cleanly");

        string s3Qr = S3SyncService.BuildConfigQrPayload(goodS3);
        Assert(s3Qr.Contains("\"type\":\"s3\"") && s3Qr.Contains("wq-bucket") && s3Qr.Contains("SK_SECRET_XYZ"),
            "S3SyncService.BuildConfigQrPayload encodes type=s3 cleanly");
    }
    finally
    {
        s3Cts.Cancel();
        try { s3Listener.Stop(); } catch { }
        try { Directory.Delete(tmpS3A, recursive: true); } catch { }
        try { Directory.Delete(tmpS3B, recursive: true); } catch { }
    }
}

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
