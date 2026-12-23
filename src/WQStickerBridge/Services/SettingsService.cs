using System;
using System.IO;
using System.Text.Json;
using WQStickerBridge.Models;

namespace WQStickerBridge.Services;

public sealed class SettingsService
{
    private readonly string _settingsPath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AppSettings Current { get; private set; }

    public SettingsService(string? customSettingsDir = null)
    {
        string dir = string.IsNullOrWhiteSpace(customSettingsDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WQStickerBridge")
            : customSettingsDir;
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    loaded.WatchedFolders ??= new();
                    loaded.RecentEmojis ??= new();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to defaults
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string tmp = _settingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOptions));
            File.Move(tmp, _settingsPath, overwrite: true);
        }
        catch
        {
            // Ignore transient IO failures
        }
    }
}
