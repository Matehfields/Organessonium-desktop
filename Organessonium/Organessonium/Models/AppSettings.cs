using System.Text.Json.Serialization;
using Organessonium.Services;

namespace Organessonium.Models;

public sealed class AppSettings
{
    [JsonPropertyName("startWithWindows")]
    public bool StartWithWindows { get; set; }

    [JsonPropertyName("closeToTray")]
    public bool CloseToTray { get; set; }
    [JsonPropertyName("syncPaused")]
    public bool SyncPaused { get; set; }
    [JsonPropertyName("botToken")]
    public string BotToken { get; set; } = "";

    [JsonPropertyName("namesChannelId")]
    public string NamesChannelId { get; set; } = "";

    [JsonPropertyName("foldersForumId")]
    public string FoldersForumId { get; set; } = "";

    [JsonPropertyName("appsForumId")]
    public string AppsForumId { get; set; } = "";

    [JsonPropertyName("serialChannelId")]
    public string SerialChannelId { get; set; } = "";

    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "system";

    [JsonPropertyName("accentColorMode")]
    public string AccentColorMode { get; set; } = "system";

    [JsonPropertyName("accentColor")]
    public string AccentColor { get; set; } = "#0078D4";

    [JsonPropertyName("cardSize")]
    public string CardSize { get; set; } = "medium";

    [JsonPropertyName("language")]
    public string Language { get; set; } = "system";

    [JsonPropertyName("downloadThreads")]
    public int DownloadThreads { get; set; } = HardwareDefaults.Current.Workers;
    public bool ForceDownloadParallelism { get; set; }
    public int EffectiveDownloadThreads => ForceDownloadParallelism ? 16 : Math.Clamp(DownloadThreads, 1, 16);

    [JsonPropertyName("uploadThreads")]
    public int UploadThreads { get; set; } = HardwareDefaults.Current.Workers;

    [JsonPropertyName("forceUploadParallelism")]
    public bool ForceUploadParallelism { get; set; }

    [JsonIgnore]
    public int EffectiveUploadThreads => ForceUploadParallelism ? 16 : Math.Clamp(UploadThreads, 1, 16);

    [JsonPropertyName("previewThreads")]
    public int PreviewThreads { get; set; } = HardwareDefaults.Current.Workers;
    internal const int MaximumPreviewThreads = 16;

    [JsonPropertyName("videoPrefetchChunks")]
    public int VideoPrefetchChunks { get; set; } = 1;

    [JsonPropertyName("downloadPath")]
    public string DownloadPath { get; set; } = WindowsDownloadsFolder.DefaultPath;

    [JsonPropertyName("dataPath")]
    public string DataPath { get; set; } = "";

    [JsonPropertyName("previewEnabled")]
    public bool PreviewEnabled { get; set; } = true;

    [JsonPropertyName("generateVideoPreviews")]
    public bool GenerateVideoPreviews { get; set; }

    [JsonPropertyName("videoPreviewQuality")]
    public string VideoPreviewQuality { get; set; } = "original";

    [JsonPropertyName("animationsEnabled")]
    public bool AnimationsEnabled { get; set; } = true;

    [JsonPropertyName("hardwareAcceleration")]
    public bool HardwareAcceleration { get; set; } = true;

    [JsonPropertyName("autoResumeTransfers")]
    public bool AutoResumeTransfers { get; set; }

    [JsonPropertyName("keepTransferHistory")]
    public bool KeepTransferHistory { get; set; }

    [JsonPropertyName("cleanupTempOnCancel")]
    public bool CleanupTempOnCancel { get; set; } = true;

    [JsonPropertyName("maxParallelUploads")]
    public int MaxParallelUploads { get; set; } = HardwareDefaults.Current.ParallelUploads;

[JsonPropertyName("maxParallelDownloads")]
    public int MaxParallelDownloads { get; set; } = 4;

    [JsonPropertyName("searchWorkers")]
    public int SearchWorkers { get; set; } = HardwareDefaults.Current.Workers;

    [JsonPropertyName("encryptionMode")]
    public string EncryptionMode { get; set; } = EncryptionModes.Standard;

    [JsonPropertyName("customKeyAvailable")]
    public bool CustomKeyAvailable { get; set; }

    [JsonPropertyName("proxy")]
    public ProxySettings Proxy { get; set; } = new();

    [JsonIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BotToken) &&
        !string.IsNullOrWhiteSpace(NamesChannelId) &&
        !string.IsNullOrWhiteSpace(FoldersForumId) &&
        !string.IsNullOrWhiteSpace(AppsForumId) &&
        !string.IsNullOrWhiteSpace(SerialChannelId);

    public AppSettings Clone()
    {
        return new AppSettings
        {
            StartWithWindows = StartWithWindows,
            CloseToTray = CloseToTray,
            SyncPaused = SyncPaused,
            BotToken = BotToken,
            NamesChannelId = NamesChannelId,
            FoldersForumId = FoldersForumId,
            AppsForumId = AppsForumId,
            SerialChannelId = SerialChannelId,
            Theme = Theme,
            AccentColorMode = AccentColorMode,
            AccentColor = AccentColor,
            CardSize = CardSize,
            Language = Language,
            DownloadThreads = DownloadThreads,
            ForceDownloadParallelism = ForceDownloadParallelism,
            UploadThreads = UploadThreads,
            ForceUploadParallelism = ForceUploadParallelism,
            PreviewThreads = PreviewThreads,
            VideoPrefetchChunks = VideoPrefetchChunks,
            DownloadPath = DownloadPath,
            DataPath = DataPath,
            PreviewEnabled = PreviewEnabled,
            GenerateVideoPreviews = GenerateVideoPreviews,
            VideoPreviewQuality = VideoPreviewQuality,
            AnimationsEnabled = AnimationsEnabled,
            HardwareAcceleration = HardwareAcceleration,
            AutoResumeTransfers = AutoResumeTransfers,
            KeepTransferHistory = KeepTransferHistory,
            CleanupTempOnCancel = CleanupTempOnCancel,
MaxParallelUploads = MaxParallelUploads,
            MaxParallelDownloads = MaxParallelDownloads,
            SearchWorkers = SearchWorkers,
            EncryptionMode = EncryptionMode,
            CustomKeyAvailable = CustomKeyAvailable,
            Proxy = Proxy?.Clone() ?? new ProxySettings()
        };
    }
}

