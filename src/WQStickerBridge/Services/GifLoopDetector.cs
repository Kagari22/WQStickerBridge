using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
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

public sealed class LoopCandidate
{
    public int Rank { get; set; }
    public string Label { get; init; } = string.Empty;
    public string Strategy { get; init; } = string.Empty; // "Periodic" | "FromStart" | "ActionLead" | "CompleteAction" | "Fallback"
    public int StartIndex { get; init; }
    public int EndIndex { get; init; } // Inclusive
    public int FrameCount => EndIndex - StartIndex + 1;
    public double DurationSec { get; init; }
    public double SeamMatchPercent { get; init; }
    public double ActionCoveragePercent { get; init; }
    public double CompositeScore { get; init; } // Higher is better [0..100]
    public string Description { get; init; } = string.Empty;
}

public sealed class LoopDetectionResult
{
    public int StartIndex { get; init; }
    public int EndIndex { get; init; } // Inclusive
    public double MatchScorePercent { get; init; }
    public bool FoundCleanLoop { get; init; }
    public string Summary { get; init; } = string.Empty;
    public List<LoopCandidate> Candidates { get; init; } = new();
}

/// <summary>
/// Activity-weighted, multi-event, multi-candidate GIF loop detector (v3).
/// Handles:
/// - Sparse localized events in noisy scenes (e.g. falling snow + brief breath puff)
/// - Multi-event cycles (Action A -> pause -> Action B -> pause) via burst clustering
/// - Full-screen motion / pans without noise-floor collapse
/// - Ultra-brief micro-blinks without normalization collapse
/// - Short/fast loops (3-5 frames) and dropped-frame jitter (+/-1 elastic lag)
/// - Anti-2x-harmonic suppression, IoU deduplication, and useful phase options (from frame 1 / action-lead)
/// </summary>
public static class GifLoopDetector
{
    private const int GridPixels = 32;     // 32x32 resized image
    private const int BlockDim = 8;        // 8x8 spatial blocks (4x4 px each -> smooths 1px snow/dither)
    private const int BlockCount = BlockDim * BlockDim; // 64 blocks
    private const int MaxCandidates = 5;

    private sealed record ActionBurst(int Start, int End, int PeakIdx, double PeakSalience);

    public static LoopDetectionResult DetectBestLoop(IReadOnlyList<CapturedGifFrame> frames)
    {
        int n = frames.Count;
        if (n <= 1)
        {
            var single = new LoopCandidate
            {
                Rank = 1,
                Label = "静态单帧",
                Strategy = "Fallback",
                StartIndex = 0,
                EndIndex = Math.Max(0, n - 1),
                DurationSec = n == 1 ? frames[0].DelayMs / 1000.0 : 0,
                SeamMatchPercent = 100,
                ActionCoveragePercent = 100,
                CompositeScore = 100,
                Description = "仅录制到 1 帧"
            };
            return new LoopDetectionResult
            {
                StartIndex = 0,
                EndIndex = Math.Max(0, n - 1),
                MatchScorePercent = 100,
                FoundCleanLoop = false,
                Summary = "仅录制到 1 帧（静态图）",
                Candidates = new List<LoopCandidate> { single }
            };
        }

        // 1. Extract 8x8 spatial block RGB means per frame using HighQualityBilinear & a single reused scratch bitmap
        var blockFeatures = ExtractAllBlockFeatures(frames);

        // 2. Compute per-block temporal mean, std, range, and high-frequency temporal jitter residual
        var meanBlock = new float[BlockCount * 3];
        for (int i = 0; i < n; i++)
        {
            var f = blockFeatures[i];
            for (int k = 0; k < meanBlock.Length; k++)
                meanBlock[k] += f[k];
        }
        for (int k = 0; k < meanBlock.Length; k++)
            meanBlock[k] /= n;

        var blockStd = new double[BlockCount];
        var blockRange = new double[BlockCount];
        var blockCoherence = new double[BlockCount];

        for (int b = 0; b < BlockCount; b++)
        {
            double v0 = 0, v1 = 0, v2 = 0;
            float min0 = 255, min1 = 255, min2 = 255;
            float max0 = 0, max1 = 0, max2 = 0;
            int idx = b * 3;

            for (int i = 0; i < n; i++)
            {
                var f = blockFeatures[i];
                float c0 = f[idx], c1 = f[idx + 1], c2 = f[idx + 2];
                double d0 = c0 - meanBlock[idx];
                double d1 = c1 - meanBlock[idx + 1];
                double d2 = c2 - meanBlock[idx + 2];
                v0 += d0 * d0;
                v1 += d1 * d1;
                v2 += d2 * d2;

                if (c0 < min0) min0 = c0; if (c0 > max0) max0 = c0;
                if (c1 < min1) min1 = c1; if (c1 > max1) max1 = c1;
                if (c2 < min2) min2 = c2; if (c2 > max2) max2 = c2;
            }

            blockStd[b] = Math.Sqrt((v0 + v1 + v2) / (3.0 * n));
            blockRange[b] = ((max0 - min0) + (max1 - min1) + (max2 - min2)) / 3.0;

            // High-pass residual detects uncorrelated snow flicker vs coherent temporal motion
            if (n >= 3)
            {
                double hpEnergy = 0;
                for (int i = 1; i < n - 1; i++)
                {
                    var fm = blockFeatures[i - 1];
                    var fc = blockFeatures[i];
                    var fp = blockFeatures[i + 1];
                    double r0 = fc[idx] - 0.5 * (fm[idx] + fp[idx]);
                    double r1 = fc[idx + 1] - 0.5 * (fm[idx + 1] + fp[idx + 1]);
                    double r2 = fc[idx + 2] - 0.5 * (fm[idx + 2] + fp[idx + 2]);
                    hpEnergy += (r0 * r0 + r1 * r1 + r2 * r2) / 3.0;
                }
                double hpStd = Math.Sqrt(hpEnergy / (n - 2));
                // Coherent motion has blockStd >> hpStd; random snow noise has hpStd ~= blockStd
                blockCoherence[b] = blockStd[b] > 0.3
                    ? Math.Clamp(1.0 - 0.55 * (hpStd / (blockStd[b] + 0.5)), 0.35, 1.0)
                    : 0.35;
            }
            else
            {
                blockCoherence[b] = 1.0;
            }
        }

        double maxBlockStd = blockStd.Max();
        double maxBlockRange = blockRange.Max();
        // Guard against ultra-brief micro-blinks (low std over 200 frames, but real range >= 8!)
        if (maxBlockStd < 1.2 && maxBlockRange < 8.0)
        {
            var staticCand = new LoopCandidate
            {
                Rank = 1,
                Label = "静态画面",
                Strategy = "Fallback",
                StartIndex = 0,
                EndIndex = 0,
                DurationSec = frames[0].DelayMs / 1000.0,
                SeamMatchPercent = 100,
                ActionCoveragePercent = 100,
                CompositeScore = 50,
                Description = "画面几乎无变化"
            };
            return new LoopDetectionResult
            {
                StartIndex = 0,
                EndIndex = 0,
                MatchScorePercent = 100,
                FoundCleanLoop = false,
                Summary = "画面几乎无变化，建议保存为静图或重新录制",
                Candidates = new List<LoopCandidate> { staticCand }
            };
        }

        // 3. Adaptive activity weights: cap noiseFloor so full-screen pans/animations are NEVER suppressed!
        var sortedStd = (double[])blockStd.Clone();
        Array.Sort(sortedStd);
        double noiseFloor = Math.Min(sortedStd[BlockCount / 4], 5.5);

        var blockWeights = new double[BlockCount];
        double weightSum = 0;
        for (int b = 0; b < BlockCount; b++)
        {
            // Combine std and range (helps micro-blinks that only fire for 2 frames out of 150)
            double activity = Math.Max(blockStd[b], blockRange[b] * 0.22);
            double excess = Math.Max(0.0, activity - noiseFloor * 0.85);
            double w = Math.Pow(excess, 1.1) * blockCoherence[b];
            blockWeights[b] = w;
            weightSum += w;
        }
        if (weightSum < 1e-6)
        {
            for (int b = 0; b < BlockCount; b++) blockWeights[b] = 1.0 / BlockCount;
        }
        else
        {
            for (int b = 0; b < BlockCount; b++) blockWeights[b] /= weightSum;
        }

        // 4. Compute resting pose frame & per-frame salience curve [0..1]
        int restingFrameIdx = 0;
        double minMeanDist = double.MaxValue;
        for (int i = 0; i < n; i++)
        {
            double d = ComputeSalientBlockDistance(blockFeatures[i], meanBlock, blockWeights);
            if (d < minMeanDist)
            {
                minMeanDist = d;
                restingFrameIdx = i;
            }
        }

        var salience = new double[n];
        double maxSalience = 0;
        for (int i = 0; i < n; i++)
        {
            double s = ComputeSalientBlockDistance(blockFeatures[i], blockFeatures[restingFrameIdx], blockWeights);
            salience[i] = s;
            if (s > maxSalience) maxSalience = s;
        }
        if (maxSalience > 1e-6)
        {
            for (int i = 0; i < n; i++) salience[i] /= maxSalience;
        }

        // 5. Pairwise activity-weighted distance matrix & scale-safe normalization
        var dist = new double[n, n];
        var allPairDists = new List<double>(n * (n - 1) / 2);
        double maxPairDist = 0;
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                double d = ComputeSalientBlockDistance(blockFeatures[i], blockFeatures[j], blockWeights);
                dist[i, j] = d;
                dist[j, i] = d;
                allPairDists.Add(d);
                if (d > maxPairDist) maxPairDist = d;
            }
        }

        allPairDists.Sort();
        double p95Scale = allPairDists.Count > 0
            ? allPairDists[(int)Math.Min(allPairDists.Count - 1, allPairDists.Count * 0.95)]
            : 1.0;

        // Blend P95 with 0.45 * maxPairDist so ultra-sparse 2-frame blinks never collapse normScale!
        double normScale = Math.Max(Math.Max(p95Scale, 0.45 * maxPairDist), 3.0);

        var dNorm = new double[n, n];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
                dNorm[i, j] = dist[i, j] / normScale;
        }

        // 6. Extract ALL significant action bursts & cluster into Cycle-1 required bursts vs Cycle-2 repetitions!
        var allBursts = ExtractActionBursts(salience);
        var (requiredBursts, cycle2StartIdx) = IdentifySingleCycleBursts(allBursts, dNorm);

        var rawCandidates = new List<LoopCandidate>();
        int bestFundamentalPeriod = -1;
        double bestFundamentalPerScore = double.MaxValue;

        // =========================================================================
        // GENERATOR A: Multi-frame Periodic Autocorrelation
        // Supports short loops (P>=3), dropped-frame +/-1 elastic lag (P>=12),
        // bidirectional harmonic rejection, and strict Min-overlap action repetition proof!
        // =========================================================================
        int minP = Math.Min(3, n - 1);
        int maxP = n - 2;
        if (maxP >= minP)
        {
            var pScore = new double[maxP + 1];
            var pValid = new bool[maxP + 1];

            for (int p = minP; p <= maxP; p++)
            {
                int overlap = n - p;
                int minReqOverlap = Math.Max(2, Math.Min(4, p));
                if (overlap < minReqOverlap) continue;

                // Proof that the key action actually repeats in BOTH halves of the overlap!
                double overlapMaxA = 0, overlapMaxB = 0;
                for (int t = 0; t < overlap; t++)
                {
                    if (salience[t] > overlapMaxA) overlapMaxA = salience[t];
                    if (salience[t + p] > overlapMaxB) overlapMaxB = salience[t + p];
                }
                if (Math.Min(overlapMaxA, overlapMaxB) < 0.45)
                    continue;

                var lagErrors = new double[overlap];
                double sumErr = 0;
                double salWeightedSum = 0;
                double salWeightTotal = 0;
                bool allowElastic = p >= 12;

                for (int t = 0; t < overlap; t++)
                {
                    double err = dNorm[t, t + p];
                    // Mild +/-1 frame elastic tolerance for occasional dropped capture frames in long loops
                    if (allowElastic)
                    {
                        if (t + p - 1 >= 0) err = Math.Min(err, dNorm[t, t + p - 1] + 0.045);
                        if (t + p + 1 < n) err = Math.Min(err, dNorm[t, t + p + 1] + 0.045);
                    }

                    lagErrors[t] = err;
                    sumErr += err;

                    double sw = 0.12 + Math.Max(salience[t], salience[t + p]);
                    salWeightedSum += err * sw;
                    salWeightTotal += sw;
                }

                Array.Sort(lagErrors);
                double meanErr = sumErr / overlap;
                double p90Err = lagErrors[(int)Math.Min(overlap - 1, overlap * 0.90)];
                double salErr = salWeightTotal > 0 ? salWeightedSum / salWeightTotal : meanErr;

                double overlapRatio = Math.Min(1.0, (double)overlap / Math.Max(3, p * 0.35));
                double thinOverlapPenalty = (1.0 - overlapRatio) * 0.10;

                pScore[p] = 0.25 * meanErr + 0.35 * p90Err + 0.40 * salErr + thinOverlapPenalty;
                pValid[p] = true;
            }

            // Collect local minima of pScore[p]
            var periodicPeaks = new List<(int Period, double Score)>();
            for (int p = minP; p <= maxP; p++)
            {
                if (!pValid[p]) continue;
                bool isLocalMin =
                    (p == minP || !pValid[p - 1] || pScore[p] <= pScore[p - 1]) &&
                    (p == maxP || !pValid[p + 1] || pScore[p] <= pScore[p + 1]);

                // Stricter acceptance for ultra-short loops (p <= 5) so noise never fakes a 3-frame loop
                double acceptCap = p <= 5 ? 0.18 : 0.34;
                if (isLocalMin && pScore[p] < acceptCap)
                {
                    periodicPeaks.Add((p, pScore[p]));
                }
            }

            // Bidirectional fundamental-first filtering:
            // Reject any period cand ≈ k * f (k >= 2) if a smaller valid fundamental peak f has comparable score!
            var fundamentals = new List<(int Period, double Score)>();
            foreach (var cand in periodicPeaks.OrderBy(x => x.Period))
            {
                bool hasSmallerFundamental = periodicPeaks.Any(f =>
                    f.Period < cand.Period &&
                    cand.Period >= f.Period * 2 - 2 &&
                    IsNearMultiple(cand.Period, f.Period) &&
                    f.Score <= Math.Max(cand.Score * 1.30, cand.Score + 0.065));

                if (!hasSmallerFundamental)
                    fundamentals.Add(cand);
            }

            fundamentals.Sort((a, b) => a.Score.CompareTo(b.Score));

            var acceptedPeriods = new List<(int Period, double Score)>();
            foreach (var cand in fundamentals)
            {
                bool tooClose = acceptedPeriods.Any(prev => Math.Abs(cand.Period - prev.Period) <= Math.Max(2, (int)(prev.Period * 0.08)));
                if (!tooClose)
                {
                    acceptedPeriods.Add(cand);
                    if (acceptedPeriods.Count >= 3) break;
                }
            }

            if (acceptedPeriods.Count > 0)
            {
                bestFundamentalPeriod = acceptedPeriods[0].Period;
                bestFundamentalPerScore = acceptedPeriods[0].Score;
            }

            foreach (var (period, perScore) in acceptedPeriods)
            {
                int maxS = n - 1 - period;
                if (maxS < 0) continue;

                // Evaluate all candidate start indices s in [0..maxS]
                int bestS = 0;
                double bestStartCost = double.MaxValue;
                double s0Cost = double.MaxValue;

                for (int s = 0; s <= maxS; s++)
                {
                    int e = s + period - 1;
                    var seam = EvaluateSeam(dNorm, salience, s, e, n);
                    double cov = ComputeMultiBurstCoverage(salience, requiredBursts, s, e);
                    double covPenalty = cov < 0.88 ? (0.88 - cov) * 1.2 : 0.0;
                    double earlyBias = 0.0005 * s;

                    double cost = seam.TotalError + covPenalty + earlyBias;
                    if (s == 0) s0Cost = cost;
                    if (cost < bestStartCost)
                    {
                        bestStartCost = cost;
                        bestS = s;
                    }
                }

                // Prefer starting cleanly from Frame 1 (s=0) when it is calm & nearly as seamless as bestS!
                double cov0 = ComputeMultiBurstCoverage(salience, requiredBursts, 0, period - 1);
                if (bestS > 0 && salience[0] < 0.22 && cov0 >= 0.90 && s0Cost <= bestStartCost + 0.04)
                {
                    bestS = 0;
                }

                // Add primary periodic candidate
                AddPeriodicPhaseCandidate(rawCandidates, frames, dNorm, salience, requiredBursts,
                    bestS, period, perScore, "Periodic", "周期无缝");

                // Offer useful alternative phase choices for the #1 fundamental period:
                if (period == bestFundamentalPeriod)
                {
                    // Option A: Explicit "从第1帧起" if primary didn't start near frame 1
                    if (bestS >= 4 && period <= n - 1)
                    {
                        var seam0 = EvaluateSeam(dNorm, salience, 0, period - 1, n);
                        if (seam0.SeamPercent >= 62.0)
                        {
                            AddPeriodicPhaseCandidate(rawCandidates, frames, dNorm, salience, requiredBursts,
                                0, period, perScore + 0.015, "FromStart", "从第1帧起");
                        }
                    }

                    // Option B: "动作前置" (starts ~3 frames before first burst) if primary has leading idle
                    if (requiredBursts.Count > 0)
                    {
                        int leadS = Math.Clamp(requiredBursts[0].Start - 3, 0, maxS);
                        if (Math.Abs(leadS - bestS) >= 5 && leadS != 0)
                        {
                            var seamLead = EvaluateSeam(dNorm, salience, leadS, leadS + period - 1, n);
                            if (seamLead.SeamPercent >= 62.0)
                            {
                                AddPeriodicPhaseCandidate(rawCandidates, frames, dNorm, salience, requiredBursts,
                                    leadS, period, perScore + 0.02, "ActionLead", "动作前置");
                            }
                        }
                    }

                    // Option C: Alternate shifted phase (calmest start near +1/3 period) if few phase variants exist
                    if (bestS + period / 2 <= maxS)
                    {
                        int centerAlt = Math.Clamp(bestS + Math.Max(6, period / 3), 0, maxS);
                        int altS = centerAlt;
                        double bestCalm = double.MaxValue;
                        for (int k = Math.Max(0, centerAlt - 3); k <= Math.Min(maxS, centerAlt + 3); k++)
                        {
                            if (salience[k] < bestCalm)
                            {
                                bestCalm = salience[k];
                                altS = k;
                            }
                        }

                        if (Math.Abs(altS - bestS) >= 5 && altS != 0)
                        {
                            var seamAlt = EvaluateSeam(dNorm, salience, altS, altS + period - 1, n);
                            if (seamAlt.SeamPercent >= 75.0)
                            {
                                AddPeriodicPhaseCandidate(rawCandidates, frames, dNorm, salience, requiredBursts,
                                    altS, period, perScore + 0.025, "AltPhase", "备选相位");
                            }
                        }
                    }
                }
            }
        }

        // =========================================================================
        // GENERATOR B: Complete-Action Envelope Seam Search
        // Encloses ALL distinct bursts of Cycle 1, strictly capped BEFORE Cycle 2 repeats!
        // =========================================================================
        if (requiredBursts.Count > 0)
        {
            int actStart = requiredBursts[0].Start;
            int actEnd = requiredBursts[^1].End;

            // Cap end search BEFORE Cycle 2 repetition starts (prevents 2x double-loop pollution!)
            int eMax = cycle2StartIdx > actEnd ? Math.Min(n - 1, cycle2StartIdx - 1) : n - 1;
            int maxAllowedLen = (bestFundamentalPeriod > 0 && bestFundamentalPerScore < 0.25)
                ? (int)Math.Round(bestFundamentalPeriod * 1.25)
                : eMax + 1;

            int minSpan = Math.Min(3, n - 1);
            var seamTop = new List<(int S, int E, double SeamPct, double CovPct, double Score)>();

            for (int s = 0; s <= actStart; s++)
            {
                int eStart = Math.Max(actEnd, s + minSpan);
                int eLimit = Math.Min(eMax, s + maxAllowedLen - 1);

                for (int e = eStart; e <= eLimit; e++)
                {
                    int len = e - s + 1;
                    var seam = EvaluateSeam(dNorm, salience, s, e, n);
                    double covPct = ComputeMultiBurstCoverage(salience, requiredBursts, s, e) * 100.0;

                    int actionSpan = actEnd - actStart + 1;
                    double idleRatio = Math.Max(0, len - actionSpan) / (double)Math.Max(1, n);
                    // Unified [0..100] score: slightly below proven periodic matches so a short burst cutout
                    // complements (rather than overrides) a verified repeating full-cycle period!
                    double periodicDiscount = (bestFundamentalPeriod > 0 && bestFundamentalPerScore < 0.28) ? 7.5 : 0.0;
                    double score = 0.55 * seam.SeamPercent + 0.45 * covPct - 4.0 * idleRatio - periodicDiscount;

                    seamTop.Add((s, e, seam.SeamPercent, covPct, score));
                }
            }

            seamTop.Sort((a, b) => b.Score.CompareTo(a.Score));

            int added = 0;
            foreach (var c in seamTop)
            {
                if (c.SeamPct < 55.0 && rawCandidates.Count > 0)
                    continue;

                bool tooClose = rawCandidates.Any(ex => ComputeIntervalIoU(ex.StartIndex, ex.EndIndex, c.S, c.E) > 0.78);
                if (tooClose) continue;

                rawCandidates.Add(new LoopCandidate
                {
                    Strategy = "CompleteAction",
                    StartIndex = c.S,
                    EndIndex = c.E,
                    DurationSec = ComputeDurationSec(frames, c.S, c.E),
                    SeamMatchPercent = Math.Round(c.SeamPct, 1),
                    ActionCoveragePercent = Math.Round(c.CovPct, 1),
                    CompositeScore = Math.Round(c.Score, 2),
                    Description = $"完整动作 · 第 {c.S + 1}→{c.E + 1} 帧 ({c.E - c.S + 1}帧 · 衔接 {c.SeamPct:F0}% · 动作 {c.CovPct:F0}%)"
                });

                added++;
                if (added >= 3) break;
            }
        }

        // =========================================================================
        // GENERATOR C: Guaranteed Fallback (e.g. very short recordings)
        // =========================================================================
        if (rawCandidates.Count == 0)
        {
            var fullSeam = EvaluateSeam(dNorm, salience, 0, n - 1, n);
            rawCandidates.Add(new LoopCandidate
            {
                Strategy = "Fallback",
                StartIndex = 0,
                EndIndex = n - 1,
                DurationSec = ComputeDurationSec(frames, 0, n - 1),
                SeamMatchPercent = Math.Round(fullSeam.SeamPercent, 1),
                ActionCoveragePercent = 100.0,
                CompositeScore = Math.Round(0.55 * fullSeam.SeamPercent + 45.0, 2),
                Description = $"全部录制帧 · 第 1→{n} 帧 ({n}帧)"
            });
        }

        // Final ranking, IoU deduplication, cross-generator 2x-harmonic suppression, and quality floor
        var ranked = SelectDiverseTopCandidates(rawCandidates, MaxCandidates);
        for (int i = 0; i < ranked.Count; i++)
        {
            var c = ranked[i];
            string prefix = i == 0 ? "★ 推荐" : $"方案 {i + 1}";
            string tag = c.Strategy switch
            {
                "Periodic" => "周期无缝",
                "FromStart" => "从第1帧起",
                "ActionLead" => "动作前置",
                "AltPhase" => "备选相位",
                "CompleteAction" => "完整动作",
                _ => "全长"
            };

            ranked[i] = new LoopCandidate
            {
                Rank = i + 1,
                Label = $"{prefix} · {tag} ({c.StartIndex + 1}→{c.EndIndex + 1}帧 · {c.DurationSec:F2}s)",
                Strategy = c.Strategy,
                StartIndex = c.StartIndex,
                EndIndex = c.EndIndex,
                DurationSec = c.DurationSec,
                SeamMatchPercent = c.SeamMatchPercent,
                ActionCoveragePercent = c.ActionCoveragePercent,
                CompositeScore = c.CompositeScore,
                Description = $"{tag} · 第 {c.StartIndex + 1}→{c.EndIndex + 1} 帧 ({c.FrameCount}帧 · {c.DurationSec:F2}s · 衔接 {c.SeamMatchPercent:F0}% · 动作 {c.ActionCoveragePercent:F0}%)"
            };
        }

        var best = ranked[0];
        bool clean = best.SeamMatchPercent >= 70.0 && best.ActionCoveragePercent >= 80.0;

        string summary = clean
            ? $"已算出 {ranked.Count} 个高质量候选循环 · 首选第 {best.StartIndex + 1}→{best.EndIndex + 1} 帧（{best.FrameCount}帧 · {best.DurationSec:F2}秒 · 衔接 {best.SeamMatchPercent:F0}% · 动作完整度 {best.ActionCoveragePercent:F0}%）"
            : $"已算出 {ranked.Count} 个最可能循环，可点击下方候选方案对比预览或微调起止帧";

        return new LoopDetectionResult
        {
            StartIndex = best.StartIndex,
            EndIndex = best.EndIndex,
            MatchScorePercent = best.SeamMatchPercent,
            FoundCleanLoop = clean,
            Summary = summary,
            Candidates = ranked
        };
    }

    private static void AddPeriodicPhaseCandidate(
        List<LoopCandidate> target,
        IReadOnlyList<CapturedGifFrame> frames,
        double[,] dNorm,
        double[] salience,
        List<ActionBurst> requiredBursts,
        int startIdx,
        int period,
        double perScore,
        string strategy,
        string tag)
    {
        int n = frames.Count;
        int endIdx = startIdx + period - 1;
        if (endIdx >= n) return;

        var seam = EvaluateSeam(dNorm, salience, startIdx, endIdx, n);
        double covPct = ComputeMultiBurstCoverage(salience, requiredBursts, startIdx, endIdx) * 100.0;
        double periodFitPct = Math.Clamp((1.0 - perScore * 1.15) * 100.0, 10.0, 99.5);

        // Unified [0..100] score: proven repeating period gets full priority over unverified single-seam cuts
        double composite = Math.Min(99.8, 0.42 * periodFitPct + 0.33 * seam.SeamPercent + 0.25 * covPct + 2.0);

        target.Add(new LoopCandidate
        {
            Strategy = strategy,
            StartIndex = startIdx,
            EndIndex = endIdx,
            DurationSec = ComputeDurationSec(frames, startIdx, endIdx),
            SeamMatchPercent = Math.Round(seam.SeamPercent, 1),
            ActionCoveragePercent = Math.Round(covPct, 1),
            CompositeScore = Math.Round(composite, 2),
            Description = $"{tag} · 第 {startIdx + 1}→{endIdx + 1} 帧 ({period}帧 · 衔接 {seam.SeamPercent:F0}% · 动作 {covPct:F0}%)"
        });
    }

    /// <summary>
    /// Unified seam evaluation used by BOTH Generator A and Generator B so scores and percentages are directly comparable.
    /// </summary>
    private static (double TotalError, double SeamPercent) EvaluateSeam(double[,] dNorm, double[] salience, int s, int e, int n)
    {
        double seamErr;
        if (e + 1 < n)
        {
            // True phase continuation: frame (e+1) should match frame s, and (e+2) should match (s+1)
            double d0 = dNorm[s, e + 1];
            double d1 = (e + 2 < n && s + 1 <= e) ? dNorm[s + 1, e + 2] : d0;
            seamErr = 0.65 * d0 + 0.35 * d1;
        }
        else
        {
            // End-of-buffer boundary: compare F[e] with predecessor of F[s] (or F[s] with mild uncertainty penalty)
            double dDirect = dNorm[s, e];
            double dStep = (s + 1 <= e) ? dNorm[s + 1, e] : dDirect;
            seamErr = 0.70 * dDirect + 0.30 * dStep + 0.04; // Slight penalty since true continuation e+1 isn't observed
        }

        // Velocity continuity: wrap jump F[e]->F[s] shouldn't hugely exceed normal single-frame step
        double wrapJump = dNorm[e, s];
        double normalStep = (s + 1 <= e) ? dNorm[s, s + 1] : 0.1;
        double jumpPenalty = Math.Max(0.0, wrapJump - Math.Max(normalStep * 2.2, 0.22)) * 0.40;

        // Mild preference for slicing on calm/resting frames rather than right in the middle of an action peak
        double boundaryAction = 0.10 * (salience[s] + salience[e]) * 0.5;

        double totalErr = seamErr + jumpPenalty + boundaryAction;
        double seamPct = Math.Clamp((1.0 - totalErr * 1.15) * 100.0, 10.0, 99.5);
        return (totalErr, seamPct);
    }

    /// <summary>
    /// Extracts all contiguous high-salience action bursts (merging tiny <=2 frame dips).
    /// </summary>
    private static List<ActionBurst> ExtractActionBursts(double[] salience)
    {
        int n = salience.Length;
        const double activeThresh = 0.16;
        var rawSpans = new List<(int Start, int End)>();

        int i = 0;
        while (i < n)
        {
            if (salience[i] >= activeThresh)
            {
                int start = i;
                while (i < n && salience[i] >= activeThresh) i++;
                int end = i - 1;
                rawSpans.Add((start, end));
            }
            else
            {
                i++;
            }
        }

        // Merge bursts separated by tiny <= 2 frame dips
        var merged = new List<(int Start, int End)>();
        foreach (var sp in rawSpans)
        {
            if (merged.Count > 0 && sp.Start - merged[^1].End <= 3)
            {
                merged[^1] = (merged[^1].Start, sp.End);
            }
            else
            {
                merged.Add(sp);
            }
        }

        // Keep all genuine action bursts (including secondary actions like hand-raise before main breath!)
        var bursts = new List<ActionBurst>();
        foreach (var (s, e) in merged)
        {
            int peakIdx = s;
            for (int k = s + 1; k <= e; k++)
                if (salience[k] > salience[peakIdx]) peakIdx = k;

            if (salience[peakIdx] >= 0.22)
            {
                bursts.Add(new ActionBurst(
                    Math.Max(0, s - 1),
                    Math.Min(n - 1, e + 1),
                    peakIdx,
                    salience[peakIdx]));
            }
        }

        return bursts;
    }

    /// <summary>
    /// Separates Cycle-1 distinct action bursts from Cycle-2 visual repetitions!
    /// Example: [ActionA, ActionB, ActionA_repeat, ActionB_repeat] -> returns ([ActionA, ActionB], ActionA_repeat.Start).
    /// </summary>
    private static (List<ActionBurst> RequiredBursts, int Cycle2StartIdx) IdentifySingleCycleBursts(
        List<ActionBurst> allBursts,
        double[,] dNorm)
    {
        if (allBursts.Count == 0)
            return (new List<ActionBurst>(), -1);

        var cycle1 = new List<ActionBurst> { allBursts[0] };
        int cycle2Start = -1;

        for (int i = 1; i < allBursts.Count; i++)
        {
            var cur = allBursts[i];
            // Does this burst visually match an earlier burst in Cycle 1?
            bool repeatsCycle1 = false;
            foreach (var prev in cycle1)
            {
                // Require at least 4 frames separation and close visual similarity at peak
                if (cur.PeakIdx - prev.PeakIdx >= 4 && dNorm[cur.PeakIdx, prev.PeakIdx] < 0.32)
                {
                    repeatsCycle1 = true;
                    break;
                }
            }

            if (repeatsCycle1)
            {
                // Guard against double minor gestures before the main climax (e.g. Blink1 -> Blink2 -> BigLaugh):
                // Only end Cycle 1 if Cycle 1 already captured a major peak OR no stronger peak remains ahead!
                bool hasMajorPeakInCycle1 = cycle1.Any(b => b.PeakSalience >= 0.70);
                bool strongerPeakAhead = false;
                for (int j = i + 1; j < allBursts.Count; j++)
                {
                    if (allBursts[j].PeakSalience >= 0.85)
                    {
                        strongerPeakAhead = true;
                        break;
                    }
                }

                if (hasMajorPeakInCycle1 || !strongerPeakAhead)
                {
                    cycle2Start = cur.Start;
                    break;
                }
            }

            cycle1.Add(cur);
        }

        return (cycle1, cycle2Start);
    }

    /// <summary>
    /// Measures how completely [start..end] covers ALL required bursts of a single cycle [0..1],
    /// and penalizes slicing right through the middle of an active burst!
    /// </summary>
    private static double ComputeMultiBurstCoverage(double[] salience, List<ActionBurst> requiredBursts, int start, int end)
    {
        int n = salience.Length;
        if (n == 0 || start > end) return 0;

        // If a burst spans > 70% of the entire recording (continuous motion like rotating ball / ping-pong / scrolling),
        // there are no discrete idle-separated bursts — coverage is proportional to distinct motion range covered!
        bool hasContinuousBurst = requiredBursts.Count == 1 &&
            (requiredBursts[0].End - requiredBursts[0].Start + 1) >= (int)(n * 0.70);
        if (requiredBursts.Count == 0 || hasContinuousBurst)
        {
            double maxIn = 0;
            double minIn = 1.0;
            for (int i = start; i <= end && i < n; i++)
            {
                if (salience[i] > maxIn) maxIn = salience[i];
                if (salience[i] < minIn) minIn = salience[i];
            }
            double spanCoverage = Math.Clamp((maxIn - minIn) / Math.Max(0.4, 1.0 - minIn), 0.0, 1.0);
            return Math.Clamp(0.65 * maxIn + 0.35 * spanCoverage, 0.0, 1.0);
        }

        // If the candidate starts AFTER Cycle 1 (e.g. a later clean cycle), shift comparison to the bursts inside [start..end]
        // while requiring the SAME number of distinct burst types as Cycle 1!
        double totalEnergy = 0;
        double coveredEnergy = 0;

        foreach (var b in requiredBursts)
        {
            for (int i = b.Start; i <= b.End; i++)
            {
                double e = Math.Max(0, salience[i] - 0.10);
                totalEnergy += e;
                if (i >= start && i <= end)
                    coveredEnergy += e;
            }
        }

        double cycle1Cov = totalEnergy > 1e-6 ? coveredEnergy / totalEnergy : 1.0;

        // Also check if [start..end] covers a LATER shifted copy of the full cycle (when start > requiredBursts[0].Start)
        double shiftedCov = cycle1Cov;
        if (start > requiredBursts[0].Start && requiredBursts.Count > 0)
        {
            // Compare total salience energy inside [start..end] against single-cycle required energy
            double energyInWindow = 0;
            double maxInWindow = 0;
            for (int i = start; i <= end && i < n; i++)
            {
                double e = Math.Max(0, salience[i] - 0.10);
                energyInWindow += e;
                if (salience[i] > maxInWindow) maxInWindow = salience[i];
            }
            if (totalEnergy > 1e-6)
            {
                double ratio = Math.Min(1.0, energyInWindow / totalEnergy);
                shiftedCov = Math.Max(cycle1Cov, 0.45 * maxInWindow + 0.55 * ratio);
            }
        }

        // Only penalize cutting inside an action peak when the video actually HAS resting/idle frames
        // (for continuous motion like rotating/ping-pong/panning stickers, every frame is active!)
        int idleFrames = 0;
        for (int i = 0; i < n; i++)
            if (salience[i] < 0.20) idleFrames++;
        bool hasIdleBaseline = idleFrames >= Math.Max(3, (int)(n * 0.20));

        double cutPenalty = 0;
        if (hasIdleBaseline)
        {
            if (start > 0 && salience[start] > 0.32 && salience[start - 1] > 0.32)
                cutPenalty += 0.12;
            if (end < n - 1 && salience[end] > 0.32 && salience[end + 1] > 0.32)
                cutPenalty += 0.12;
        }

        return Math.Clamp(shiftedCov - cutPenalty, 0.0, 1.0);
    }

    private static List<LoopCandidate> SelectDiverseTopCandidates(List<LoopCandidate> raw, int maxCount)
    {
        var sorted = raw
            .OrderByDescending(c => c.CompositeScore)
            .ThenByDescending(c => c.ActionCoveragePercent)
            .ThenByDescending(c => c.SeamMatchPercent)
            .ToList();

        if (sorted.Count == 0) return sorted;

        var best = sorted[0];
        bool bestIsHighQuality = best.SeamMatchPercent >= 78.0 && best.ActionCoveragePercent >= 85.0;

        var selected = new List<LoopCandidate>();
        foreach (var cand in sorted)
        {
            if (selected.Count > 0)
            {
                // 1. Adaptive quality floor: don't pad Top-K with broken seams when #1 is clean
                bool isPhaseVariant = cand.Strategy is "FromStart" or "ActionLead" or "AltPhase";
                double minSeamFloor = isPhaseVariant ? 62.0 : 65.0;
                if (bestIsHighQuality &&
                    (cand.SeamMatchPercent < minSeamFloor || cand.CompositeScore < best.CompositeScore - 22.0))
                {
                    continue;
                }

                // 2. Interval IoU deduplication (allows distinct phase shifts like FromStart/ActionLead/AltPhase)
                double iouCap = isPhaseVariant ? 0.90 : 0.78;
                if (selected.Any(s => ComputeIntervalIoU(s.StartIndex, s.EndIndex, cand.StartIndex, cand.EndIndex) > iouCap))
                {
                    continue;
                }

                // 3. Cross-generator 2x/3x harmonic suppression: reject multi-cycle clones of a clean single cycle!
                bool isMultiCycleHarmonic = selected.Any(s =>
                    s.SeamMatchPercent >= 75.0 &&
                    s.ActionCoveragePercent >= 85.0 &&
                    cand.FrameCount >= s.FrameCount * 2 - 3 &&
                    IsNearMultiple(cand.FrameCount, s.FrameCount));

                if (isMultiCycleHarmonic)
                {
                    continue;
                }
            }

            selected.Add(cand);
            if (selected.Count >= maxCount)
                break;
        }

        return selected;
    }

    private static bool IsNearMultiple(int larger, int smaller)
    {
        if (smaller <= 0) return false;
        int minDiff = smaller <= 6 ? 1 : 2;
        if (larger < smaller * 2 - minDiff) return false;

        double mult = Math.Round((double)larger / smaller);
        if (mult < 2.0) return false;
        double tol = smaller <= 6 ? 1.0 : Math.Max(2.5, 0.08 * mult * smaller);
        return Math.Abs(larger - mult * smaller) <= tol;
    }

    private static double ComputeIntervalIoU(int s1, int e1, int s2, int e2)
    {
        int interStart = Math.Max(s1, s2);
        int interEnd = Math.Min(e1, e2);
        int inter = Math.Max(0, interEnd - interStart + 1);
        int union = (e1 - s1 + 1) + (e2 - s2 + 1) - inter;
        return union > 0 ? (double)inter / union : 0;
    }

    private static double ComputeDurationSec(IReadOnlyList<CapturedGifFrame> frames, int start, int end)
    {
        int totalMs = 0;
        for (int i = start; i <= end && i < frames.Count; i++)
            totalMs += frames[i].DelayMs;
        return totalMs / 1000.0;
    }

    private static float[][] ExtractAllBlockFeatures(IReadOnlyList<CapturedGifFrame> frames)
    {
        int n = frames.Count;
        var all = new float[n][];
        int cellPx = GridPixels / BlockDim; // 4
        float invCount = 1f / (cellPx * cellPx);

        using var scratch = new Bitmap(GridPixels, GridPixels, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(scratch);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighSpeed;

        var lockRect = new Rectangle(0, 0, GridPixels, GridPixels);
        byte[]? rawBuf = null;

        for (int i = 0; i < n; i++)
        {
            g.Clear(Color.Black); // Prevent alpha ghosting across reused scratch bitmap on transparent frames!
            g.DrawImage(frames[i].Bitmap, 0, 0, GridPixels, GridPixels);

            var data = scratch.LockBits(lockRect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                int needed = stride * GridPixels;
                if (rawBuf == null || rawBuf.Length < needed)
                    rawBuf = new byte[needed];
                Marshal.Copy(data.Scan0, rawBuf, 0, needed);

                var blocks = new float[BlockCount * 3];
                for (int by = 0; by < BlockDim; by++)
                {
                    for (int bx = 0; bx < BlockDim; bx++)
                    {
                        float sumB = 0, sumG = 0, sumR = 0;
                        int y0 = by * cellPx;
                        int x0 = bx * cellPx;
                        for (int dy = 0; dy < cellPx; dy++)
                        {
                            int row = (y0 + dy) * stride;
                            for (int dx = 0; dx < cellPx; dx++)
                            {
                                int idx = row + (x0 + dx) * 3;
                                sumB += rawBuf[idx];
                                sumG += rawBuf[idx + 1];
                                sumR += rawBuf[idx + 2];
                            }
                        }

                        int bIdx = (by * BlockDim + bx) * 3;
                        blocks[bIdx] = sumB * invCount;
                        blocks[bIdx + 1] = sumG * invCount;
                        blocks[bIdx + 2] = sumR * invCount;
                    }
                }
                all[i] = blocks;
            }
            finally
            {
                scratch.UnlockBits(data);
            }
        }

        return all;
    }

    private static double ComputeSalientBlockDistance(float[] a, float[] b, double[] weights)
    {
        double weightedSum = 0;
        Span<double> blockDiffs = stackalloc double[BlockCount];

        for (int i = 0; i < BlockCount; i++)
        {
            int idx = i * 3;
            double d = (Math.Abs(a[idx] - b[idx]) +
                        Math.Abs(a[idx + 1] - b[idx + 1]) +
                        Math.Abs(a[idx + 2] - b[idx + 2])) / 3.0;
            blockDiffs[i] = d;
            weightedSum += d * weights[i];
        }

        const int topK = 6;
        Span<double> top = stackalloc double[topK];
        for (int i = 0; i < BlockCount; i++)
        {
            double v = blockDiffs[i];
            if (v > top[topK - 1])
            {
                int pos = topK - 1;
                while (pos > 0 && v > top[pos - 1])
                {
                    top[pos] = top[pos - 1];
                    pos--;
                }
                top[pos] = v;
            }
        }
        double topMean = 0;
        for (int k = 0; k < topK; k++) topMean += top[k];
        topMean /= topK;

        return 0.65 * weightedSum + 0.35 * topMean;
    }
}
