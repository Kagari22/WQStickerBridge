using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace WQStickerBridge.Models;

public enum StickerSource
{
    WeChatAutoSync,
    ClipboardCapture,
    DragDropImport,
    FolderImport,
    MobileSync,
    CloudSync
}

public class StickerItem : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private bool _isFavorite;
    private int _useCount;
    private DateTime _lastUsedAt;
    private string _tags = string.Empty;

    public string Id { get; set; } = string.Empty; // SHA-256 hex (first 24 chars)
    public string FilePath { get; set; } = string.Empty;
    public string ThumbnailPath { get; set; } = string.Empty;
    public string OriginalPath { get; set; } = string.Empty;

    public string DisplayName
    {
        get => _displayName;
        set { if (_displayName != value) { _displayName = value; OnPropertyChanged(); } }
    }

    public string Format { get; set; } = "PNG"; // GIF, PNG, JPG
    public bool IsAnimated { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long FileSize { get; set; }
    public StickerSource Source { get; set; } = StickerSource.DragDropImport;
    public DateTime AddedAt { get; set; } = DateTime.Now;

    public DateTime LastUsedAt
    {
        get => _lastUsedAt;
        set { if (_lastUsedAt != value) { _lastUsedAt = value; OnPropertyChanged(); } }
    }

    public int UseCount
    {
        get => _useCount;
        set { if (_useCount != value) { _useCount = value; OnPropertyChanged(); } }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set { if (_isFavorite != value) { _isFavorite = value; OnPropertyChanged(); } }
    }

    public int SortOrder { get; set; } = -1;

    public string Tags
    {
        get => _tags;
        set { if (_tags != value) { _tags = value; OnPropertyChanged(); } }
    }

    // Visual fingerprint fields for smart perceptual deduplication (persisted in library.json)
    public bool HasVisualFingerprint { get; set; }
    public ulong PerceptualHash { get; set; }
    public ulong DifferenceHash { get; set; }
    public string ColorSignatureBase64 { get; set; } = string.Empty;
    public ulong MidPerceptualHash { get; set; }
    public string MidColorSignatureBase64 { get; set; } = string.Empty;

    [JsonIgnore]
    public string SourceBadge => Source switch
    {
        StickerSource.WeChatAutoSync => "微信同步",
        StickerSource.ClipboardCapture => "剪贴板捕获",
        StickerSource.DragDropImport => "拖入",
        StickerSource.FolderImport => "文件夹导入",
        StickerSource.MobileSync => "手机同步",
        StickerSource.CloudSync => "WebDAV云同步",
        _ => "本地"
    };

    [JsonIgnore]
    public string FileSizeText => FileSize switch
    {
        < 1024 => $"{FileSize} B",
        < 1024 * 1024 => $"{FileSize / 1024.0:F1} KB",
        _ => $"{FileSize / (1024.0 * 1024.0):F2} MB"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
