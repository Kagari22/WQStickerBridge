using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WQStickerBridge.Services;

public sealed record AppReleaseInfo(
    string TagName,
    string VersionNumber,
    string ReleaseNotes,
    string HtmlUrl,
    string? DesktopExeUrl,
    long DesktopExeSize,
    string? AndroidApkUrl,
    long AndroidApkSize);

/// <summary>
/// Checks GitHub Releases API for newer versions of WQStickerBridge with clean SemVer comparison.
/// </summary>
public static class AppUpdateService
{
    public const string CurrentVersion = "1.7.1";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/Kagari22/WQStickerBridge/releases/latest";

    public static async Task<AppReleaseInfo?> CheckLatestReleaseAsync(CancellationToken ct = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WQStickerBridge/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        try
        {
            using var resp = await client.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? string.Empty).Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            string ver = NormalizeVersion(tag);
            string body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? string.Empty) : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var htmlEl)
                ? (htmlEl.GetString() ?? "https://github.com/Kagari22/WQStickerBridge/releases/latest")
                : "https://github.com/Kagari22/WQStickerBridge/releases/latest";

            string? exeUrl = null;
            long exeSize = 0;
            string? apkUrl = null;
            long apkSize = 0;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty;
                    string dl = asset.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? string.Empty) : string.Empty;
                    long sz = asset.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out long sVal) ? sVal : 0;

                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = dl;
                        exeSize = sz;
                    }
                    else if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    {
                        apkUrl = dl;
                        apkSize = sz;
                    }
                }
            }

            return new AppReleaseInfo(tag, ver, body, htmlUrl, exeUrl, exeSize, apkUrl, apkSize);
        }
        catch
        {
            return null;
        }
    }

    public static string NormalizeVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[1..];
        int dash = trimmed.IndexOf('-');
        if (dash > 0) trimmed = trimmed[..dash];
        return trimmed.Trim();
    }

    public static bool IsNewerVersion(string remoteTagOrVer, string currentVer = CurrentVersion)
    {
        var rParts = ParseVersionParts(remoteTagOrVer);
        var cParts = ParseVersionParts(currentVer);
        int maxLen = Math.Max(rParts.Count, cParts.Count);
        for (int i = 0; i < maxLen; i++)
        {
            int rv = i < rParts.Count ? rParts[i] : 0;
            int cv = i < cParts.Count ? cParts[i] : 0;
            if (rv != cv) return rv > cv;
        }
        return false;
    }

    private static List<int> ParseVersionParts(string raw)
    {
        var result = new List<int>();
        foreach (var seg in NormalizeVersion(raw).Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(seg, out int n))
                result.Add(n);
            else
                result.Add(0);
        }
        return result;
    }
}
