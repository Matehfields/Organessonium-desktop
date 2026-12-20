using Microsoft.Data.Sqlite;
using Organessonium.Models;
using System.IO;

namespace Organessonium.Services;

public sealed class SettingsStore : IEncryptionSecretStore
{
    private const string DataFolderName = "OrganessoniumData";
    private const string DataPointerFileName = "OrganessoniumData.path";
    private const string WebViewDataFolderName = "WebView";
    private const string PreviewCacheMigrationMarker = ".encrypted-cache-v1";
    private const string LogsFolderName = "Logs";
    private const string PreferenceDefaultsVersion = "2";
    internal const string BotTokenSetting = "botToken";
    internal const string ProtectedBotTokenSetting = "botTokenProtectedV1";
    internal const string ProxyPasswordSetting = "proxyPassword";
    internal const string ProtectedProxyPasswordSetting = "proxyPasswordProtectedV1";
    private readonly object _lock = new();
    internal DownloadConcurrencyRegistry DownloadConcurrency { get; } = new();
    private readonly bool _cleanupDefaultData;
    private readonly string? _legacyIniPath;

    public SettingsStore()
        : this(ResolveDataDirectory(), migrateIni: true, cleanupDefaultData: true)
    {
    }

    internal SettingsStore(DirectoryInfo dataDirectory, bool migrateIni = false, bool cleanupDefaultData = false, string? legacyIniPath = null)
    {
        using var startup = Diagnostics.DevelopmentDiagnostics.Begin("startup", "startup.settings");
        _cleanupDefaultData = cleanupDefaultData;
        var appData = cleanupDefaultData ? DesktopPaths.DataParent() : "";
        _legacyIniPath = legacyIniPath ?? (string.IsNullOrWhiteSpace(appData)
            ? null : Path.Combine(appData, "Organessonium", "config.ini"));
        DataDirectory = dataDirectory;
        AppLogger.Configure(DataDirectory);
        PreviewCacheDirectory = Directory.CreateDirectory(System.IO.Path.Combine(DataDirectory.FullName, "Previews"));
        SerialCacheDirectory = Directory.CreateDirectory(System.IO.Path.Combine(DataDirectory.FullName, "Serials"));
        ThumbnailCache.Configure(PreviewCacheDirectory);
        WebViewDataDirectory = Directory.CreateDirectory(System.IO.Path.Combine(DataDirectory.FullName, WebViewDataFolderName));
        TransfersDirectory = Directory.CreateDirectory(System.IO.Path.Combine(DataDirectory.FullName, "Transfers"));
        DatabasePath = System.IO.Path.Combine(DataDirectory.FullName, "organessonium.db");
        Directory.CreateDirectory(DataDirectory.FullName);
        InitializeDatabase();
        if (migrateIni) MigrateIniIfNeeded();
    }

    public DirectoryInfo DataDirectory { get; }
    public DirectoryInfo PreviewCacheDirectory { get; }
    public DirectoryInfo SerialCacheDirectory { get; }
    public DirectoryInfo WebViewDataDirectory { get; }
    public DirectoryInfo TransfersDirectory { get; }
    public string DatabasePath { get; }

    internal LibraryStatistics? LoadLibraryStatistics()
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM settings WHERE key = 'libraryStatistics'";
            var value = command.ExecuteScalar() as string;
            try { return value == null ? null : System.Text.Json.JsonSerializer.Deserialize<LibraryStatistics>(value); }
            catch (System.Text.Json.JsonException) { return null; }
        }
    }

    internal void SaveLibraryStatistics(LibraryStatistics statistics)
    {
        lock (_lock)
        {
            using var connection = Open();
            Upsert(connection, "libraryStatistics", System.Text.Json.JsonSerializer.Serialize(statistics));
        }
    }

    internal List<LibraryMutation> LoadLibraryMutations(string key)
    {
        var value = ReadSettingValue(key);
        return value.Length == 0 ? [] : System.Text.Json.JsonSerializer.Deserialize<List<LibraryMutation>>(value, JsonOptions.Web) ?? [];
    }

    internal VideoPlayerPreferences LoadVideoPlayerPreferences()
    {
        var value = ReadSettingValue("videoPlayerPreferences");
        try
        {
            return value.Length == 0 ? new() :
                System.Text.Json.JsonSerializer.Deserialize<VideoPlayerPreferences>(value, JsonOptions.Web)?.Normalize() ?? new();
        }
        catch (System.Text.Json.JsonException) { return new(); }
    }

    internal void SaveVideoPlayerPreferences(VideoPlayerPreferences preferences)
    {
        lock (_lock)
        {
            using var connection = Open();
            Upsert(connection, "videoPlayerPreferences",
                System.Text.Json.JsonSerializer.Serialize(preferences.Normalize() with { Initialized = true }, JsonOptions.Web));
        }
    }

    internal void SaveLibraryMutations(string key, IReadOnlyList<LibraryMutation> mutations)
    {
        lock (_lock)
        {
            using var connection = Open();
            Upsert(connection, key, System.Text.Json.JsonSerializer.Serialize(mutations, JsonOptions.Web));
        }
    }

    public string PrepareDataDirectoryForNextStartup(string selectedPath)
    {
        var targetPath = NormalizeDataDirectorySelection(selectedPath);
        var target = Directory.CreateDirectory(targetPath);
        if (!SamePath(DataDirectory.FullName, target.FullName))
        {
            if (SamePath(ReadDataDirectoryPointer(), target.FullName))
            {
                CopyCriticalDataFilesBestEffort(DataDirectory, target);
            }
            else
            {
                CopyDataDirectoryBestEffort(DataDirectory, target);
            }
        }
        if (SamePath(target.FullName, DefaultDataDirectoryPath()))
        {
            ClearDataDirectoryPointer();
        }
        else
        {
            WriteDataDirectoryPointer(target.FullName);
        }
        return target.FullName;
    }

    public void ClearLocalDataForLogout()
    {
        lock (_lock)
        {
            foreach (var ini in LegacyIniPaths())
                ProtectIniToken(ini, null, removeAll: true);
            ThumbnailCache.Clear();
            var writerIdentities = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var connection = Open())
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT key, value FROM settings WHERE key LIKE 'sharedStorageWriter:%'";
                using (var reader = command.ExecuteReader())
                    while (reader.Read())
                        if (Guid.TryParseExact(reader.GetString(1), "N", out _))
                            writerIdentities[reader.GetString(0)] = reader.GetString(1);
                ClearDatabaseContentsForLogout(connection);
            }
            SqliteConnection.ClearAllPools();
            var failures = ClearDataDirectoryContents(DataDirectory);
            var defaultDirectory = new DirectoryInfo(DefaultDataDirectoryPath());
            if (_cleanupDefaultData && !SamePath(DataDirectory.FullName, defaultDirectory.FullName) && defaultDirectory.Exists)
                failures = failures.Concat(ClearDataDirectoryContents(defaultDirectory)).ToList();
            // Installation identity is operational state, independent of the account, token and caches.
            if (writerIdentities.Count > 0)
            {
                using var connection = Open();
                foreach (var identity in writerIdentities) Upsert(connection, identity.Key, identity.Value);
            }
            if (failures.Count > 0)
            {
                AppLogger.Error(
                    "Settings.ClearOnLogout",
                    new IOException("Não foi possível remover todos os arquivos locais."),
                    string.Join(Environment.NewLine, failures));
                throw new IOException("Não foi possível remover todos os dados locais. Tente sair novamente.");
            }
        }
    }

    internal static void ClearDatabaseContentsForLogout(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA secure_delete = ON; DELETE FROM settings; DELETE FROM app_entries; DELETE FROM folder_index_map;";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    internal static IReadOnlyList<string> ClearDataDirectoryContents(DirectoryInfo dataDirectory)
    {
        var failures = new List<string>();
        dataDirectory.Create();

        foreach (var file in dataDirectory.EnumerateFiles().ToArray())
        {
            if (!TryDeleteForLogout(file))
            {
                failures.Add(file.FullName);
            }
        }

        foreach (var directory in dataDirectory.EnumerateDirectories().ToArray())
        {
            if (directory.Name.Equals(WebViewDataFolderName, StringComparison.OrdinalIgnoreCase) ||
                directory.Name.Equals(LogsFolderName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryDeleteForLogout(directory))
            {
                failures.Add(directory.FullName);
            }
        }

        EnsureRetainedDirectory(dataDirectory, WebViewDataFolderName, failures);
        EnsureRetainedDirectory(dataDirectory, LogsFolderName, failures);
        return failures;
    }

    public static string NormalizeDataDirectorySelection(string selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return DefaultDataDirectoryPath();
        }

        var expanded = Environment.ExpandEnvironmentVariables(selectedPath.Trim().Trim('"'));
        var full = Path.GetFullPath(expanded);
        var leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return leaf.Equals(DataFolderName, StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.Combine(full, DataFolderName);
    }
    public AppSettings Load()
    {
        lock (_lock)
        {
            var settings = new AppSettings();
            using var connection = Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM settings";
            using var reader = cmd.ExecuteReader();
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
            {
                values[reader.GetString(0)] = reader.GetString(1);
            }

            reader.Dispose();
            var secrets = LoadSecrets(connection, values);
            settings.SyncPaused = GetBool(values, "syncPaused", false);
            settings.BotToken = secrets.BotToken;
            settings.StartWithWindows = GetBool(values, "startWithWindows", false);
            settings.CloseToTray = GetBool(values, "closeToTray", false);
            settings.NamesChannelId = Get(values, "namesChannelId", settings.NamesChannelId);
            settings.FoldersForumId = Get(values, "foldersForumId", settings.FoldersForumId);
            settings.AppsForumId = Get(values, "appsForumId", settings.AppsForumId);
            settings.SerialChannelId = Get(values, "serialChannelId", settings.SerialChannelId);
            settings.Theme = Get(values, "theme", settings.Theme);
            settings.AccentColorMode = WindowsAccentService.NormalizeMode(Get(values, "accentColorMode", settings.AccentColorMode));
            settings.AccentColor = WindowsAccentService.NormalizeColor(Get(values, "accentColor", settings.AccentColor));
            settings.CardSize = Get(values, "cardSize", settings.CardSize);
            settings.Language = Get(values, "language", settings.Language);
            settings.DownloadThreads = Math.Clamp(GetInt(values, "downloadThreads", settings.DownloadThreads), 1, 16);

            settings.UploadThreads = Math.Clamp(GetInt(values, "uploadThreads", settings.UploadThreads), 1, 16);
            settings.ForceUploadParallelism = GetBool(values, "forceUploadParallelism", false);
            settings.ForceDownloadParallelism = GetBool(values, "forceDownloadParallelism", false);
            settings.PreviewThreads = Math.Clamp(GetInt(values, "previewThreads", settings.PreviewThreads), 1, AppSettings.MaximumPreviewThreads);
            settings.VideoPrefetchChunks = Math.Clamp(GetInt(values, "videoPrefetchChunks", 1), 0, VideoStreamSession.MaximumPrefetchChunks);
            settings.DownloadPath = WindowsDownloadsFolder.Resolve(Get(values, "downloadPath", settings.DownloadPath));
            settings.DataPath = DataDirectory.FullName;
            settings.PreviewEnabled = GetBool(values, "previewEnabled", settings.PreviewEnabled);
            settings.GenerateVideoPreviews = GetBool(values, "generateVideoPreviews", settings.GenerateVideoPreviews);
            settings.VideoPreviewQuality = NormalizeVideoPreviewQuality(Get(values, "videoPreviewQuality", settings.VideoPreviewQuality));
            settings.AnimationsEnabled = GetBool(values, "animationsEnabled", settings.AnimationsEnabled);
            settings.HardwareAcceleration = GetBool(values, "hardwareAcceleration", settings.HardwareAcceleration);
            settings.AutoResumeTransfers = GetBool(values, "autoResumeTransfers", settings.AutoResumeTransfers);
            settings.KeepTransferHistory = GetBool(values, "keepTransferHistory", settings.KeepTransferHistory);
            settings.CleanupTempOnCancel = GetBool(values, "cleanupTempOnCancel", settings.CleanupTempOnCancel);
            settings.MaxParallelUploads = Math.Clamp(GetInt(values, "maxParallelUploads", settings.MaxParallelUploads), 1, DiscordLimits.MaxPendingUploadFiles);
            settings.MaxParallelDownloads = Math.Clamp(GetInt(values, "maxParallelDownloads", settings.MaxParallelDownloads), 1, 16);
            settings.SearchWorkers = Math.Clamp(GetInt(values, "searchWorkers", settings.SearchWorkers), 1, 8);
            settings.EncryptionMode = EncryptionModes.Normalize(Get(values, "encryptionMode", settings.EncryptionMode));
            settings.CustomKeyAvailable = !string.IsNullOrWhiteSpace(Get(values, EncryptionSettingKeys.ProtectedMasterKey, ""));
            settings.Proxy.Mode = NormalizeProxyMode(Get(values, "proxyMode", ProxyModeLabel(settings.Proxy.Mode)));
            settings.Proxy.Host = Get(values, "proxyHost", settings.Proxy.Host);
            settings.Proxy.Port = Math.Clamp(GetInt(values, "proxyPort", settings.Proxy.Port), 0, 65535);
            settings.Proxy.Protocol = NormalizeProxyProtocol(Get(values, "proxyProtocol", ProxyProtocolLabel(settings.Proxy.Protocol)));
            settings.Proxy.AuthenticationEnabled = GetBool(values, "proxyAuthEnabled", settings.Proxy.AuthenticationEnabled);
            settings.Proxy.Username = Get(values, "proxyUsername", settings.Proxy.Username);
            settings.Proxy.Password = secrets.ProxyPassword;
            NormalizePreferenceDefaults(values, connection, settings);
            return settings;
        }
    }

    private static (string BotToken, string ProxyPassword) LoadSecrets(
        SqliteConnection connection,
        IReadOnlyDictionary<string, string> values)
    {
        return (
            ReadSecret(connection, values, ProtectedBotTokenSetting, BotTokenSetting),
            ReadSecret(connection, values, ProtectedProxyPasswordSetting, ProxyPasswordSetting));
    }

    private static string ReadSecret(
        SqliteConnection connection,
        IReadOnlyDictionary<string, string> values,
        string protectedKey,
        string legacyKey)
    {
        values.TryGetValue(protectedKey, out var protectedValue);
        var hasProtectedValue = !string.IsNullOrWhiteSpace(protectedValue);
        if (hasProtectedValue && LocalSecretProtector.TryUnprotect(protectedValue, out var protectedSecret))
        {
            if (values.ContainsKey(legacyKey))
            {
                DeleteSetting(connection, legacyKey);
            }

            return protectedSecret;
        }

        if (hasProtectedValue)
        {
            AppLogger.Error("Settings.SecretProtection", new System.Security.Cryptography.CryptographicException(
                "O material protegido da configuração não pôde ser aberto neste usuário."));
            // An unreadable protected value may be newer than a leftover plaintext entry.
            // Preserve both until the user explicitly supplies a replacement.
            return "";
        }

        if (values.TryGetValue(legacyKey, out var legacyValue) && !string.IsNullOrWhiteSpace(legacyValue))
        {
            try
            {
                // The protected value is written first. If the process stops before the delete,
                // the next load sees the protected value and removes the plaintext leftover.
                Upsert(connection, protectedKey, LocalSecretProtector.Protect(legacyValue));
                DeleteSetting(connection, legacyKey);
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or InvalidOperationException)
            {
                AppLogger.Error("Settings.SecretMigration", ex);
            }

            return legacyValue;
        }

        return "";
    }

    private static void SaveSecret(SqliteConnection connection, string protectedKey, string legacyKey, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            using var read = connection.CreateCommand();
            read.CommandText = "SELECT value FROM settings WHERE key = $key";
            read.Parameters.AddWithValue("$key", protectedKey);
            if (read.ExecuteScalar() is string stored && !string.IsNullOrWhiteSpace(stored) &&
                !LocalSecretProtector.TryUnprotect(stored, out _))
            {
                return;
            }
            DeleteSetting(connection, protectedKey);
            DeleteSetting(connection, legacyKey);
            return;
        }

        Upsert(connection, protectedKey, LocalSecretProtector.Protect(value));
        DeleteSetting(connection, legacyKey);
    }

    private static void DeleteSetting(SqliteConnection connection, string key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON; DELETE FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }

    public void Save(AppSettings settings)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            Upsert(connection, "syncPaused", settings.SyncPaused ? "true" : "false");
            SaveSecret(connection, ProtectedBotTokenSetting, BotTokenSetting, settings.BotToken);
            Upsert(connection, "startWithWindows", settings.StartWithWindows ? "true" : "false");
            Upsert(connection, "closeToTray", settings.CloseToTray ? "true" : "false");
            Upsert(connection, "namesChannelId", settings.NamesChannelId);
            Upsert(connection, "foldersForumId", settings.FoldersForumId);
            Upsert(connection, "appsForumId", settings.AppsForumId);
            Upsert(connection, "serialChannelId", settings.SerialChannelId);
            Upsert(connection, "theme", settings.Theme);
            Upsert(connection, "accentColorMode", WindowsAccentService.NormalizeMode(settings.AccentColorMode));
            Upsert(connection, "accentColor", WindowsAccentService.NormalizeColor(settings.AccentColor));
            Upsert(connection, "cardSize", settings.CardSize);
            Upsert(connection, "language", settings.Language);
            Upsert(connection, "downloadThreads", Math.Clamp(settings.DownloadThreads, 1, 16).ToString());
            Upsert(connection, "uploadThreads", Math.Clamp(settings.UploadThreads, 1, 16).ToString());
            Upsert(connection, "forceUploadParallelism", settings.ForceUploadParallelism.ToString());
            Upsert(connection, "forceDownloadParallelism", settings.ForceDownloadParallelism.ToString());
            Upsert(connection, "previewThreads", Math.Clamp(settings.PreviewThreads, 1, AppSettings.MaximumPreviewThreads).ToString());
            Upsert(connection, "videoPrefetchChunks", Math.Clamp(settings.VideoPrefetchChunks, 0, VideoStreamSession.MaximumPrefetchChunks).ToString());
            settings.DownloadPath = WindowsDownloadsFolder.Resolve(settings.DownloadPath);
            Upsert(connection, "downloadPath", settings.DownloadPath);
            using (var retiredSetting = connection.CreateCommand())
            {
                retiredSetting.CommandText = "DELETE FROM settings WHERE key = 'tempPath'";
                retiredSetting.ExecuteNonQuery();
            }
            Upsert(connection, "dataPath", settings.DataPath);
            Upsert(connection, "previewEnabled", settings.PreviewEnabled ? "true" : "false");
            Upsert(connection, "generateVideoPreviews", settings.GenerateVideoPreviews ? "true" : "false");
            Upsert(connection, "videoPreviewQuality", NormalizeVideoPreviewQuality(settings.VideoPreviewQuality));
            Upsert(connection, "animationsEnabled", settings.AnimationsEnabled ? "true" : "false");
            Upsert(connection, "hardwareAcceleration", settings.HardwareAcceleration ? "true" : "false");
            Upsert(connection, "autoResumeTransfers", settings.AutoResumeTransfers ? "true" : "false");
            Upsert(connection, "keepTransferHistory", settings.KeepTransferHistory ? "true" : "false");
            Upsert(connection, "cleanupTempOnCancel", settings.CleanupTempOnCancel ? "true" : "false");
            Upsert(connection, "maxParallelUploads", Math.Clamp(settings.MaxParallelUploads, 1, DiscordLimits.MaxPendingUploadFiles).ToString());
            Upsert(connection, "maxParallelDownloads", Math.Clamp(settings.MaxParallelDownloads, 1, 16).ToString());
            Upsert(connection, "searchWorkers", Math.Clamp(settings.SearchWorkers, 1, 8).ToString());
            Upsert(connection, "encryptionMode", EncryptionModes.Normalize(settings.EncryptionMode));
            Upsert(connection, "proxyMode", ProxyModeLabel(settings.Proxy.Mode));
            Upsert(connection, "proxyHost", settings.Proxy.Host);
            Upsert(connection, "proxyPort", settings.Proxy.Port.ToString());
            Upsert(connection, "proxyProtocol", ProxyProtocolLabel(settings.Proxy.Protocol));
            Upsert(connection, "proxyAuthEnabled", settings.Proxy.AuthenticationEnabled ? "true" : "false");
            Upsert(connection, "proxyUsername", settings.Proxy.Username);
            SaveSecret(connection, ProtectedProxyPasswordSetting, ProxyPasswordSetting, settings.Proxy.Password);
            tx.Commit();
        }
    }

    public List<AppEntry> LoadCachedEntriesForFolder(string folderId) => LoadCachedEntriesForFolder(folderId, null);

    internal long CountCachedFolderDetails(string folderId)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM app_entries
                WHERE COALESCE(NULLIF(parent_folder_id, ''), 'root') = $folder
                AND (type <> 'file' OR size_bytes > 0 OR chunk_count > 0)
                """;
            command.Parameters.AddWithValue("$folder", folderId);
            return (long)command.ExecuteScalar()!;
        }
    }

    internal sealed record LibrarySearchResult(
        [property: System.Text.Json.Serialization.JsonPropertyName("name")] string Name,
        [property: System.Text.Json.Serialization.JsonPropertyName("type")] string Type,
        [property: System.Text.Json.Serialization.JsonPropertyName("path")] string Path,
        [property: System.Text.Json.Serialization.JsonPropertyName("folderId")] string FolderId,
        [property: System.Text.Json.Serialization.JsonPropertyName("requestId")] string RequestId,
        [property: System.Text.Json.Serialization.JsonPropertyName("sizeBytes")] long SizeBytes);

    internal List<LibrarySearchResult> SearchCachedLibrary(string query)
    {
        var results = new List<LibrarySearchResult>();
        if (string.IsNullOrWhiteSpace(query) || query.Length > 255) return results;
        lock (_lock)
        {
            using var connection = Open();
            var comparison = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
            const System.Globalization.CompareOptions options = System.Globalization.CompareOptions.IgnoreCase |
                System.Globalization.CompareOptions.IgnoreNonSpace;
            connection.CreateFunction<string, string, int>("name_position",
                (name, term) => comparison.IndexOf(name, term, options), isDeterministic: true);
            using var command = connection.CreateCommand();
            command.CommandText = """
                WITH RECURSIVE trash_tree(folder_id) AS (
                    VALUES('trash')
                    UNION
                    SELECT entry.folder_id FROM app_entries entry JOIN trash_tree
                        ON entry.parent_folder_id = trash_tree.folder_id
                    WHERE entry.type = 'folder' AND entry.folder_id <> ''
                )
                SELECT name, type, COALESCE(NULLIF(path, ''), '/'), folder_id,
                       COALESCE(NULLIF(names_message_id, ''), NULLIF(file_id, ''), thread_id), size_bytes
                FROM app_entries
                WHERE name_position(name, $term) >= 0 AND path NOT IN ('/@trash', '/@favorites')
                  AND path NOT LIKE '/@trash/%' AND type IN ('file', 'folder')
                  AND (parent_folder_id IS NULL OR parent_folder_id NOT IN (SELECT folder_id FROM trash_tree))
                ORDER BY name_position(name, $term), name COLLATE NOCASE, path, names_message_id
                LIMIT 12
                """;
            command.Parameters.AddWithValue("$term", query.Trim());
            using var reader = command.ExecuteReader();
            while (reader.Read()) results.Add(new LibrarySearchResult(reader.GetString(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt64(5)));
        }
        return results;
    }

    internal AppEntry? LoadCachedFileEntry(string folderId, string metadataMessageId) =>
        LoadCachedEntriesForFolder(folderId, metadataMessageId).FirstOrDefault();

    internal AppEntry? LoadCachedFileByRequestId(string id, string? outsideFolderId = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COALESCE(parent_folder_id, ''), names_message_id FROM app_entries
                WHERE type = 'file' AND (names_message_id = $id OR file_id = $id)
                  AND ($outside IS NULL OR COALESCE(NULLIF(parent_folder_id, ''), 'root') <> $outside COLLATE NOCASE)
                LIMIT 1
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$outside", (object?)outsideFolderId ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            var folderId = reader.GetString(0);
            var messageId = reader.GetString(1);
            reader.Close();
            return LoadCachedFileEntry(folderId, messageId);
        }
    }

    private List<AppEntry> LoadCachedEntriesForFolder(string folderId, string? metadataMessageId)
    {
        var normalizedFolderId = string.IsNullOrWhiteSpace(folderId) ? "root" : folderId;
        lock (_lock)
        {
            var entries = new List<AppEntry>();
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT names_message_id, name, thread_id, uploaded_at, size_bytes, path, folder_color, type,
                       mime_type, chunk_message_ids, chunk_count, batch_id, preview_message_id,
                       video_preview_message_id, video_preview_chunk_message_ids, video_preview_size_bytes,
                       file_id, folder_id, COALESCE(parent_folder_id, ''), encryption_version,
                       encryption_mode, encryption_salt, favorite, device_type, sync_json, sync_device_json,
                       chunk_refs_json, video_preview_chunk_refs_json, modified_at, version_id, version_uploaded_at, versions_json, storage_json, thumbnail_ref_json, checksums_json
                FROM app_entries
                WHERE COALESCE(NULLIF(parent_folder_id, ''), 'root') = $folderId
                """;
            command.CommandText += metadataMessageId == null ? " ORDER BY rowid" : " AND names_message_id = $messageId LIMIT 1";
            if (metadataMessageId != null) command.Parameters.AddWithValue("$messageId", metadataMessageId);
            command.Parameters.AddWithValue("$folderId", normalizedFolderId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var entry = ReadCachedEntry(reader);
                if (entry != null)
                {
                    entries.Add(entry);
                }
            }

            return entries;
        }
    }

    public AppEntry? LoadCachedFolderEntry(string folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId) || folderId.Equals("root", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT names_message_id, name, thread_id, uploaded_at, size_bytes, path, folder_color, type,
                       mime_type, chunk_message_ids, chunk_count, batch_id, preview_message_id,
                       video_preview_message_id, video_preview_chunk_message_ids, video_preview_size_bytes,
                       file_id, folder_id, COALESCE(parent_folder_id, ''), encryption_version,
                       encryption_mode, encryption_salt, favorite, device_type, sync_json, sync_device_json,
                       chunk_refs_json, video_preview_chunk_refs_json, modified_at, version_id, version_uploaded_at, versions_json, storage_json, thumbnail_ref_json, checksums_json
                FROM app_entries
                WHERE folder_id = $folderId AND type = 'folder'
                LIMIT 1
                """;
            command.Parameters.AddWithValue("$folderId", folderId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadCachedEntry(reader) : null;
        }
    }

    public HashSet<string> LoadCachedFileThreadIds()
    {
        lock (_lock)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT thread_id FROM app_entries WHERE type = 'file' AND thread_id <> ''";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(reader.GetString(0));
            }

            return result;
        }
    }

    private static AppEntry? ReadCachedEntry(SqliteDataReader reader)
    {
        try
        {
            var entry = new AppEntry
            {
                MetadataMessageId = reader.GetString(0),
                Name = reader.GetString(1),
                ThreadId = reader.GetString(2),
                UploadedAt = reader.GetString(3),
                SizeBytes = Math.Max(0, reader.GetInt64(4)),
                Path = reader.GetString(5),
                FolderColor = reader.GetString(6),
                Type = reader.GetString(7),
                MimeType = reader.GetString(8),
                BatchId = reader.GetString(11),
                PreviewMessageId = reader.GetString(12),
                VideoPreviewMessageId = reader.GetString(13),
                VideoPreviewSizeBytes = Math.Max(0, reader.GetInt64(15)),
                FileId = reader.GetString(16),
                FolderId = reader.GetString(17),
                ParentFolderId = reader.GetString(18)
            };
            var encryptionVersion = reader.GetInt32(19);
            if (encryptionVersion > 0)
            {
                entry.Encryption = new EncryptionMetadata
                {
                    Version = encryptionVersion,
                    Mode = reader.GetString(20),
                    Salt = reader.GetString(21)
                };
            }
            entry.Favorite = reader.GetInt32(22) != 0;
            entry.DeviceType = reader.IsDBNull(23) ? null : reader.GetString(23);
            entry.Sync = reader.GetString(24).Length == 0 ? null :
                System.Text.Json.JsonSerializer.Deserialize<SyncMetadata>(reader.GetString(24), JsonOptions.Web);
            entry.SyncDevice = reader.GetString(25).Length == 0 ? null :
                System.Text.Json.JsonSerializer.Deserialize<SyncDeviceMetadata>(reader.GetString(25), JsonOptions.Web);
            entry.ChunkMessageIds = DeserializeCachedList(reader.GetString(9));
            entry.ChunkCount = Math.Max(reader.GetInt32(10), entry.ChunkMessageIds.Count);
            entry.VideoPreviewChunkMessageIds = DeserializeCachedList(reader.GetString(14));
            entry.ChunkReferences = reader.IsDBNull(26) ? null :
                System.Text.Json.JsonSerializer.Deserialize<List<ChunkReference>>(reader.GetString(26), JsonOptions.Web)
                ?? throw new InvalidDataException("Cache de chunkRefs inválido.");
            entry.VideoPreviewChunkReferences = reader.IsDBNull(27) ? null :
                System.Text.Json.JsonSerializer.Deserialize<List<ChunkReference>>(reader.GetString(27), JsonOptions.Web)
                ?? throw new InvalidDataException("Cache de referências da prévia inválido.");
            entry.ModifiedAt = reader.GetString(28);
            entry.VersionId = reader.GetString(29);
            entry.VersionUploadedAt = reader.GetString(30);
            entry.Versions = System.Text.Json.JsonSerializer.Deserialize<List<FileVersion>>(reader.GetString(31), JsonOptions.Web) ?? [];
            entry.Storage = reader.IsDBNull(32) ? null : System.Text.Json.JsonSerializer.Deserialize<StorageLayout>(reader.GetString(32), JsonOptions.Web);
            entry.ThumbnailRef = reader.IsDBNull(33) ? null : System.Text.Json.JsonSerializer.Deserialize<AttachmentReference>(reader.GetString(33), JsonOptions.Web);
            entry.Checksums = reader.IsDBNull(34) ? null : System.Text.Json.JsonSerializer.Deserialize<PayloadChecksums>(reader.GetString(34), JsonOptions.Web)
                ?? throw new InvalidDataException("Cache de checksums inválido.");
            if (string.IsNullOrWhiteSpace(entry.VideoPreviewMessageId))
            {
                entry.VideoPreviewMessageId = entry.VideoPreviewChunkReferences?.FirstOrDefault()?.MessageId ??
                    entry.VideoPreviewChunkMessageIds.FirstOrDefault() ?? "";
            }

            entry.Normalize();
            return entry;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Settings.LoadCachedEntry", ex);
            return null;
        }
    }

    private static List<string> DeserializeCachedList(string json)
    {
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<List<string>>(json, JsonOptions.Web) ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return [];
        }
    }
    public void ClearPreviewCache()
    {
        lock (_lock)
        {
            if (PreviewCacheDirectory.Exists)
            {
                foreach (var file in PreviewCacheDirectory.EnumerateFiles())
                {
                    TryDelete(file);
                }

                foreach (var dir in PreviewCacheDirectory.EnumerateDirectories())
                {
                    TryDelete(dir);
                }
            }

            Directory.CreateDirectory(PreviewCacheDirectory.FullName);
            ThumbnailCache.Configure(PreviewCacheDirectory);
        }
    }

    public long GetPreviewCacheSizeBytes()
    {
        lock (_lock)
        {
            return DirectorySize(PreviewCacheDirectory);
        }
    }

    public FileInfo? GetCachedPreviewFile(string threadId, string slot, string name)
    {
        lock (_lock)
        {
            var file = PreviewCacheFile(threadId, slot, name, false);
            if (file is not { Exists: true, Length: > 0 })
            {
                return null;
            }

            if (!EncryptedPreviewCache.IsEncrypted(file))
            {
                TryDelete(file);
                return null;
            }

            return file;
        }
    }

    internal Task RemovePlaintextPreviewCacheAsync() => Task.Run(() =>
    {
        try
        {
            var staleBefore = DateTime.UtcNow.AddHours(-1);
            foreach (var temporary in PreviewCacheDirectory.EnumerateFiles("*.tmp"))
                if (temporary.LastWriteTimeUtc < staleBefore) TryDelete(temporary);

            var marker = Path.Combine(PreviewCacheDirectory.FullName, PreviewCacheMigrationMarker);
            if (Directory.Exists(marker)) return;
            var complete = true;
            foreach (var file in PreviewCacheDirectory.EnumerateFiles())
            {
                if (file.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && !EncryptedPreviewCache.IsEncrypted(file))
                        file.Delete();
                }
                catch (FileNotFoundException) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    complete = false;
                    AppLogger.Error("Startup.LegacyPreviewCache", error);
                }
            }
            if (complete && PreviewCacheDirectory.Exists) Directory.CreateDirectory(marker);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { AppLogger.Error("Startup.LegacyPreviewCache", error); }
    });

    public FileInfo GetPreviewCacheFile(string threadId, string slot, string name)
    {
        lock (_lock)
        {
            return PreviewCacheFile(threadId, slot, name, true);
        }
    }

    public void RemoveFilePreviewCache(string threadId)
    {
        lock (_lock)
        {
            if (!PreviewCacheDirectory.Exists) return;
            var prefix = "file_" + SafeCachePart(threadId, "item") + "_";
            foreach (var file in PreviewCacheDirectory.EnumerateFiles().Where(file => file.Name.StartsWith(prefix, StringComparison.Ordinal)))
                TryDelete(file);
        }
    }

    public void CacheEntries(IEnumerable<AppEntry> entries)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            using (var delete = connection.CreateCommand())
            {
                delete.CommandText = "DELETE FROM app_entries";
                delete.ExecuteNonQuery();
            }

            foreach (var entry in entries)
            {
                InsertCachedEntry(connection, entry);
            }

            tx.Commit();
        }
    }

    private void InitializeDatabase()
    {
        var databaseWasMissing = !File.Exists(DatabasePath);
        using var connection = Open();
        if (!databaseWasMissing)
        {
            InitializeDatabaseSchema(connection);
        }
    }

    private void InitializeDatabaseSchema(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS app_entries (
                names_message_id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                thread_id TEXT NOT NULL,
                uploaded_at TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                path TEXT NOT NULL,
                folder_color TEXT NOT NULL,
                type TEXT NOT NULL,
                mime_type TEXT NOT NULL DEFAULT '',
                chunk_message_ids TEXT NOT NULL DEFAULT '[]',
                chunk_count INTEGER NOT NULL DEFAULT 0,
                batch_id TEXT NOT NULL DEFAULT '',
                preview_message_id TEXT NOT NULL DEFAULT '',
                video_preview_message_id TEXT NOT NULL DEFAULT '',
                video_preview_chunk_message_ids TEXT NOT NULL DEFAULT '[]',
                video_preview_size_bytes INTEGER NOT NULL DEFAULT 0,
                file_id TEXT NOT NULL DEFAULT '',
                folder_id TEXT NOT NULL DEFAULT '',
                parent_folder_id TEXT,
                encryption_version INTEGER NOT NULL DEFAULT 0,
                encryption_mode TEXT NOT NULL DEFAULT '',
                encryption_salt TEXT NOT NULL DEFAULT '',
                favorite INTEGER NOT NULL DEFAULT 0,
                device_type TEXT
            );

            CREATE TABLE IF NOT EXISTS folder_index_map (
                folder_id TEXT PRIMARY KEY,
                thread_id TEXT NOT NULL,
                names_message_id TEXT NOT NULL,
                serial_message_id TEXT NOT NULL DEFAULT '',
                serial_sha256 TEXT NOT NULL DEFAULT '',
                updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS pending_folder_serials (
                folder_id TEXT PRIMARY KEY COLLATE NOCASE,
                revision TEXT NOT NULL,
                base_sha256 TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        EnsureColumn(connection, "settings", "updated_at", "TEXT NOT NULL DEFAULT ''");
        using (var repairSettings = connection.CreateCommand())
        {
            repairSettings.CommandText = "UPDATE settings SET updated_at = CURRENT_TIMESTAMP WHERE updated_at = ''";
            repairSettings.ExecuteNonQuery();
        }

        EnsureColumn(connection, "app_entries", "mime_type", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "chunk_message_ids", "TEXT NOT NULL DEFAULT '[]'");
        EnsureColumn(connection, "app_entries", "chunk_count", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "app_entries", "batch_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "preview_message_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "video_preview_message_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "video_preview_chunk_message_ids", "TEXT NOT NULL DEFAULT '[]'");
        EnsureColumn(connection, "app_entries", "video_preview_size_bytes", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "app_entries", "file_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "folder_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "parent_folder_id", "TEXT");
        EnsureColumn(connection, "app_entries", "encryption_version", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "app_entries", "encryption_mode", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "encryption_salt", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "favorite", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "app_entries", "device_type", "TEXT");
        EnsureColumn(connection, "app_entries", "sync_json", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "sync_device_json", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "chunk_refs_json", "TEXT");
        EnsureColumn(connection, "app_entries", "video_preview_chunk_refs_json", "TEXT");
        EnsureColumn(connection, "app_entries", "modified_at", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "version_id", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "version_uploaded_at", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(connection, "app_entries", "versions_json", "TEXT NOT NULL DEFAULT '[]'");
        EnsureColumn(connection, "app_entries", "storage_json", "TEXT");
        EnsureColumn(connection, "app_entries", "checksums_json", "TEXT");
        EnsureColumn(connection, "app_entries", "thumbnail_ref_json", "TEXT");
    }

    private void MigrateIniIfNeeded()
    {
        var settings = Load();
        try
        {
            ImportLegacyIni(settings);
            // Only a token read back from DPAPI can replace the matching legacy value.
            LocalSecretProtector.TryUnprotect(ReadSettingValue(ProtectedBotTokenSetting), out var savedToken);
            foreach (var ini in LegacyIniPaths())
                ProtectIniToken(ini, savedToken);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            AppLogger.Error("Settings.IniMigration", error);
        }
    }

    private IEnumerable<string> LegacyIniPaths()
    {
        var local = Path.Combine(DataDirectory.FullName, "config.ini");
        yield return local;
        if (_legacyIniPath != null && !SamePath(local, _legacyIniPath)) yield return _legacyIniPath;
    }

    private void ImportLegacyIni(AppSettings settings)
    {
        if (settings.IsConfigured ||
            (string.IsNullOrEmpty(settings.BotToken) && !string.IsNullOrEmpty(ReadSettingValue(ProtectedBotTokenSetting))))
        {
            return;
        }

        var ini = LegacyIniPaths().FirstOrDefault(File.Exists);
        if (ini == null)
        {
            return;
        }

        if ((File.GetAttributes(ini) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A configuração legada não pode ser um link.");
        var values = ReadIni(ini);
        if (string.IsNullOrEmpty(settings.BotToken))
        {
            settings.BotToken = Get(values, BotTokenSetting, "");
            if (string.IsNullOrEmpty(settings.BotToken) &&
                LocalSecretProtector.TryUnprotect(Get(values, ProtectedBotTokenSetting, ""), out var protectedToken))
                settings.BotToken = protectedToken;
        }
        settings.NamesChannelId = Get(values, "namesChannelId", settings.NamesChannelId);
        settings.FoldersForumId = Get(values, "foldersForumId", settings.FoldersForumId);
        settings.AppsForumId = Get(values, "appsForumId", settings.AppsForumId);
        settings.SerialChannelId = Get(values, "serialChannelId", settings.SerialChannelId);
        settings.Theme = Get(values, "theme", settings.Theme);
        settings.CardSize = Get(values, "cardSize", settings.CardSize);
        settings.Language = Get(values, "language", settings.Language);
        settings.DownloadThreads = Math.Clamp(GetInt(values, "downloadThreads", settings.DownloadThreads), 1, 16);

        settings.UploadThreads = Math.Clamp(GetInt(values, "uploadThreads", settings.UploadThreads), 1, 16);
        settings.ForceUploadParallelism = GetBool(values, "forceUploadParallelism", false);
        settings.ForceDownloadParallelism = GetBool(values, "forceDownloadParallelism", false);
        settings.PreviewThreads = Math.Clamp(GetInt(values, "previewThreads", settings.PreviewThreads), 1, AppSettings.MaximumPreviewThreads);
        settings.DownloadPath = WindowsDownloadsFolder.Resolve(Get(values, "downloadPath", settings.DownloadPath));
        settings.DataPath = DataDirectory.FullName;
        settings.PreviewEnabled = GetBool(values, "previewEnabled", settings.PreviewEnabled);
        settings.GenerateVideoPreviews = GetBool(values, "generateVideoPreviews", settings.GenerateVideoPreviews);
        settings.VideoPreviewQuality = NormalizeVideoPreviewQuality(Get(values, "videoPreviewQuality", settings.VideoPreviewQuality));
        settings.AnimationsEnabled = GetBool(values, "animationsEnabled", settings.AnimationsEnabled);
        settings.HardwareAcceleration = GetBool(values, "hardwareAcceleration", settings.HardwareAcceleration);
        settings.AutoResumeTransfers = GetBool(values, "autoResumeTransfers", settings.AutoResumeTransfers);
        settings.KeepTransferHistory = GetBool(values, "keepTransferHistory", settings.KeepTransferHistory);
        settings.CleanupTempOnCancel = GetBool(values, "cleanupTempOnCancel", settings.CleanupTempOnCancel);
        settings.MaxParallelUploads = Math.Clamp(GetInt(values, "maxParallelUploads", settings.MaxParallelUploads), 1, DiscordLimits.MaxPendingUploadFiles);
        settings.MaxParallelDownloads = Math.Clamp(GetInt(values, "maxParallelDownloads", settings.MaxParallelDownloads), 1, 16);
        Save(settings);
    }

    private static void ProtectIniToken(string path, string? savedToken, bool removeAll = false)
    {
        string[] lines;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A configuração legada não pode ser um link.");
            lines = File.ReadAllLines(path);
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }

        var changed = false;
        var safeLines = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var separator = line.IndexOf('=');
            var key = separator > 0 ? line[..separator].Trim() : "";
            var plaintext = key.Equals(BotTokenSetting, StringComparison.OrdinalIgnoreCase);
            var protectedEntry = key.Equals(ProtectedBotTokenSetting, StringComparison.OrdinalIgnoreCase);
            if (!plaintext && !protectedEntry)
            {
                safeLines.Add(line);
                continue;
            }
            var value = line[(separator + 1)..].Trim();
            if (removeAll || (savedToken is { Length: > 0 } &&
                (plaintext ? value == savedToken :
                    LocalSecretProtector.TryUnprotect(value, out var oldToken) && oldToken == savedToken)))
            {
                changed = true;
                continue;
            }
            if (plaintext)
            {
                safeLines.Add(ProtectedBotTokenSetting + "=" + LocalSecretProtector.Protect(value));
                changed = true;
            }
            else safeLines.Add(line);
        }
        if (!changed) return;

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, safeLines);
            File.Replace(temporary, path, null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    string IEncryptionSecretStore.ReadEncryptionSecret(string key) => ReadSettingValue(key);

    private string ReadSettingValue(string key)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM settings WHERE key = $key LIMIT 1";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string ?? "";
        }
    }

    public void CacheFolderEntries(string folderId, IEnumerable<AppEntry> entries, bool serialChanged = false)
    {
        var normalizedFolderId = string.IsNullOrWhiteSpace(folderId) ? "root" : folderId;
        var list = entries.ToList();
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            ReplaceCachedFolderEntries(connection, normalizedFolderId, list);
            if (serialChanged) MarkFolderSerialPending(connection, normalizedFolderId);
            tx.Commit();
        }
    }

    internal bool CacheFolderEntriesFromIndex(string folderId, IEnumerable<AppEntry> entries, FolderIndexMapping? source = null)
    {
        lock (_lock)
        {
            if (HasPendingFolderSerial(folderId)) return false;
            if (source != null)
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT 1 FROM folder_index_map WHERE folder_id = $folder AND thread_id = $thread
                      AND names_message_id = $mapping AND serial_message_id = $serial AND serial_sha256 = $hash
                    """;
                command.Parameters.AddWithValue("$folder", folderId);
                command.Parameters.AddWithValue("$thread", source.ThreadId);
                command.Parameters.AddWithValue("$mapping", source.NamesMessageId);
                command.Parameters.AddWithValue("$serial", source.SerialMessageId);
                command.Parameters.AddWithValue("$hash", source.SerialSha256);
                if (command.ExecuteScalar() == null) return false;
            }
            CacheFolderEntries(folderId, entries);
            return true;
        }
    }

    private static void ReplaceCachedFolderEntries(SqliteConnection connection, string folderId, IEnumerable<AppEntry> entries)
    {
        using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM app_entries WHERE COALESCE(NULLIF(parent_folder_id, ''), 'root') = $folderId";
        delete.Parameters.AddWithValue("$folderId", folderId);
        delete.ExecuteNonQuery();
        foreach (var entry in entries)
        {
            entry.Normalize();
            InsertCachedEntry(connection, entry);
        }
    }

    internal sealed record PendingFolderSerial(string Revision, string BaseSha256, List<AppEntry> Entries);

    internal string[] PendingFolderSerialIds()
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT folder_id FROM pending_folder_serials ORDER BY rowid";
            using var reader = command.ExecuteReader();
            var folders = new List<string>();
            while (reader.Read()) folders.Add(reader.GetString(0));
            return folders.ToArray();
        }
    }

    internal bool HasPendingFolderSerial(string folderId)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM pending_folder_serials WHERE folder_id = $folder";
            command.Parameters.AddWithValue("$folder", folderId);
            return command.ExecuteScalar() != null;
        }
    }

    internal PendingFolderSerial? ReadPendingFolderSerial(string folderId)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT revision, base_sha256 FROM pending_folder_serials WHERE folder_id = $folder";
            command.Parameters.AddWithValue("$folder", folderId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            var revision = reader.GetString(0);
            var hash = reader.GetString(1);
            reader.Close();
            return new PendingFolderSerial(revision, hash, LoadCachedEntriesForFolder(folderId));
        }
    }

    internal void MarkFolderSerialPending(string folderId)
    {
        lock (_lock)
        {
            using var connection = Open();
            MarkFolderSerialPending(connection, folderId);
        }
    }

    private static void MarkFolderSerialPending(SqliteConnection connection, string folderId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO pending_folder_serials (folder_id, revision, base_sha256)
            VALUES ($folder, lower(hex(randomblob(16))),
                    COALESCE((SELECT serial_sha256 FROM folder_index_map WHERE folder_id = $folder), ''))
            ON CONFLICT(folder_id) DO UPDATE SET revision = excluded.revision
            """;
        command.Parameters.AddWithValue("$folder", string.IsNullOrWhiteSpace(folderId) ? "root" : folderId);
        command.ExecuteNonQuery();
    }

    internal bool ReconcilePendingFolderSerial(string folderId, string revision, string baseSha256, List<AppEntry> entries)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE pending_folder_serials SET base_sha256 = $hash WHERE folder_id = $folder AND revision = $rev";
            command.Parameters.AddWithValue("$hash", baseSha256);
            command.Parameters.AddWithValue("$folder", folderId);
            command.Parameters.AddWithValue("$rev", revision);
            if (command.ExecuteNonQuery() != 1) return false;
            ReplaceCachedFolderEntries(connection, folderId, entries);
            transaction.Commit();
            return true;
        }
    }

    internal void FinishFolderSerial(string folderId, string revision)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM pending_folder_serials WHERE folder_id = $folder AND revision = $rev";
            command.Parameters.AddWithValue("$folder", folderId);
            command.Parameters.AddWithValue("$rev", revision);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteCachedEntry(string metadataMessageId)
    {
        if (string.IsNullOrWhiteSpace(metadataMessageId))
        {
            return;
        }

        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM app_entries WHERE names_message_id = $messageId";
            command.Parameters.AddWithValue("$messageId", metadataMessageId);
            command.ExecuteNonQuery();
        }
    }

    internal void DeleteCachedFolderFile(string folderId, string metadataMessageId)
    {
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM app_entries WHERE names_message_id = $messageId AND type = 'file'
                    AND COALESCE(NULLIF(parent_folder_id, ''), 'root') = $folderId
                """;
            command.Parameters.AddWithValue("$messageId", metadataMessageId);
            command.Parameters.AddWithValue("$folderId", folderId);
            if (command.ExecuteNonQuery() > 0) MarkFolderSerialPending(connection, folderId);
            tx.Commit();
        }
    }

    internal void CacheUploadedEntry(AppEntry entry)
    {
        entry.Normalize();
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            if (InsertCachedEntry(connection, entry, allowExistingMessage: true) == 0)
                ReplaceCachedFileDetails(connection, entry, matchUpload: true);
            MarkFolderSerialPending(connection, entry.ParentFolderId ?? "root");
            tx.Commit();
        }
    }

    internal void CacheFileDetails(AppEntry entry)
    {
        entry.Normalize();
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            ReplaceCachedFileDetails(connection, entry);
            tx.Commit();
        }
    }

    private static void ReplaceCachedFileDetails(SqliteConnection connection, AppEntry entry, bool matchUpload = false)
    {
        using var delete = connection.CreateCommand();
        delete.CommandText = "DELETE FROM app_entries WHERE names_message_id = $messageId";
        delete.Parameters.AddWithValue("$messageId", entry.MetadataMessageId);
        if (matchUpload)
        {
            delete.CommandText += " " + """
                AND type = 'file' AND file_id = $fileId AND thread_id = $threadId
                AND COALESCE(NULLIF(parent_folder_id, ''), 'root') = $parent COLLATE NOCASE
                AND (COALESCE(version_id, '') = '' OR version_id = $versionId)
                """;
            delete.Parameters.AddWithValue("$fileId", entry.FileId);
            delete.Parameters.AddWithValue("$threadId", entry.ThreadId);
            delete.Parameters.AddWithValue("$parent", string.IsNullOrEmpty(entry.ParentFolderId) ? "root" : entry.ParentFolderId);
            delete.Parameters.AddWithValue("$versionId", entry.VersionId);
        }
        if (delete.ExecuteNonQuery() != 1 && matchUpload)
            throw new InvalidDataException("A confirmação do upload veio com uma identidade diferente da mensagem em cache.");
        InsertCachedEntry(connection, entry);
    }

    private static int InsertCachedEntry(SqliteConnection connection, AppEntry entry, bool allowExistingMessage = false)
    {
        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO app_entries
            (name, thread_id, uploaded_at, size_bytes, names_message_id, path, folder_color, type,
             mime_type, chunk_message_ids, chunk_count, batch_id, preview_message_id, video_preview_message_id,
             video_preview_chunk_message_ids, video_preview_size_bytes, file_id, folder_id, parent_folder_id,
             encryption_version, encryption_mode, encryption_salt, favorite, device_type, sync_json, sync_device_json,
             chunk_refs_json, video_preview_chunk_refs_json, modified_at, version_id, version_uploaded_at, versions_json, storage_json, thumbnail_ref_json, checksums_json)
            VALUES ($name, $threadId, $uploadedAt, $sizeBytes, $metadataMessageId, $path, $folderColor, $type,
             $mimeType, $chunkMessageIds, $chunkCount, $batchId, $previewMessageId, $videoPreviewMessageId,
             $videoPreviewChunkMessageIds, $videoPreviewSizeBytes, $filedd, $folderdd, $parentFolderId,
             $encryptionVersion, $encryptionMode, $encryptionSalt, $favorite, $deviceType, $syncJson, $syncDeviceJson,
             $chunkRefs, $videoChunkRefs, $modifiedAt, $versionId, $versionUploadedAt, $versions, $storage, $thumbnailRef, $checksums)
            """;
        if (allowExistingMessage) insert.CommandText += " ON CONFLICT(names_message_id) DO NOTHING";
        insert.Parameters.AddWithValue("$name", entry.Name);
        insert.Parameters.AddWithValue("$threadId", entry.ThreadId);
        insert.Parameters.AddWithValue("$uploadedAt", entry.UploadedAt);
        insert.Parameters.AddWithValue("$sizeBytes", entry.SizeBytes);
        insert.Parameters.AddWithValue("$metadataMessageId", entry.MetadataMessageId);
        insert.Parameters.AddWithValue("$path", entry.Path);
        insert.Parameters.AddWithValue("$folderColor", entry.FolderColor);
        insert.Parameters.AddWithValue("$type", entry.Type);
        insert.Parameters.AddWithValue("$mimeType", entry.MimeType);
        insert.Parameters.AddWithValue("$chunkMessageIds", System.Text.Json.JsonSerializer.Serialize(entry.ChunkMessageIds, JsonOptions.Web));
        insert.Parameters.AddWithValue("$chunkCount", entry.ChunkCount);
        insert.Parameters.AddWithValue("$batchId", entry.BatchId);
        insert.Parameters.AddWithValue("$previewMessageId", entry.PreviewMessageId);
        insert.Parameters.AddWithValue("$videoPreviewMessageId", entry.VideoPreviewMessageId);
        insert.Parameters.AddWithValue("$videoPreviewChunkMessageIds", System.Text.Json.JsonSerializer.Serialize(entry.VideoPreviewChunkMessageIds, JsonOptions.Web));
        insert.Parameters.AddWithValue("$videoPreviewSizeBytes", entry.VideoPreviewSizeBytes);
        insert.Parameters.AddWithValue("$filedd", entry.FileId);
        insert.Parameters.AddWithValue("$folderdd", entry.FolderId);
        insert.Parameters.AddWithValue("$parentFolderId", (object?)entry.ParentFolderId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$encryptionVersion", entry.Encryption?.Version ?? 0);
        insert.Parameters.AddWithValue("$encryptionMode", entry.Encryption?.Mode ?? "");
        insert.Parameters.AddWithValue("$encryptionSalt", entry.Encryption?.Salt ?? "");
        insert.Parameters.AddWithValue("$favorite", entry.Favorite ? 1 : 0);
        insert.Parameters.AddWithValue("$deviceType", (object?)entry.DeviceType ?? DBNull.Value);
        insert.Parameters.AddWithValue("$syncJson", entry.Sync == null ? "" : System.Text.Json.JsonSerializer.Serialize(entry.Sync, JsonOptions.Web));
        insert.Parameters.AddWithValue("$syncDeviceJson", entry.SyncDevice == null ? "" : System.Text.Json.JsonSerializer.Serialize(entry.SyncDevice, JsonOptions.Web));
        insert.Parameters.AddWithValue("$chunkRefs", entry.ChunkReferences == null ? DBNull.Value :
            (object)System.Text.Json.JsonSerializer.Serialize(entry.ChunkReferences, JsonOptions.Web));
        insert.Parameters.AddWithValue("$videoChunkRefs", entry.VideoPreviewChunkReferences == null ? DBNull.Value :
            (object)System.Text.Json.JsonSerializer.Serialize(entry.VideoPreviewChunkReferences, JsonOptions.Web));
        insert.Parameters.AddWithValue("$modifiedAt", entry.ModifiedAt);
        insert.Parameters.AddWithValue("$versionId", entry.VersionId);
        insert.Parameters.AddWithValue("$versionUploadedAt", entry.VersionUploadedAt);
        insert.Parameters.AddWithValue("$versions", System.Text.Json.JsonSerializer.Serialize(entry.Versions, JsonOptions.Web));
        insert.Parameters.AddWithValue("$storage", entry.Storage == null ? DBNull.Value : (object)System.Text.Json.JsonSerializer.Serialize(entry.Storage, JsonOptions.Web));
        insert.Parameters.AddWithValue("$thumbnailRef", entry.ThumbnailRef == null ? DBNull.Value : (object)System.Text.Json.JsonSerializer.Serialize(entry.ThumbnailRef, JsonOptions.Web));
        insert.Parameters.AddWithValue("$checksums", entry.Checksums == null ? DBNull.Value : (object)System.Text.Json.JsonSerializer.Serialize(entry.Checksums, JsonOptions.Web));
        return insert.ExecuteNonQuery();
    }

    public IReadOnlyDictionary<string, FolderIndexMapping> LoadFolderIndexMappings()
    {
        lock (_lock)
        {
            var result = new Dictionary<string, FolderIndexMapping>(StringComparer.OrdinalIgnoreCase);
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT folder_id, thread_id, names_message_id, serial_message_id, serial_sha256
                FROM folder_index_map
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var folderId = reader.GetString(0);
                var threadId = reader.GetString(1);
                var namesMessageId = reader.GetString(2);
                if (string.IsNullOrWhiteSpace(folderId) || string.IsNullOrWhiteSpace(threadId) || string.IsNullOrWhiteSpace(namesMessageId))
                {
                    continue;
                }

                result[folderId] = new FolderIndexMapping(
                    folderId,
                    threadId,
                    namesMessageId,
                    reader.GetString(3),
                    reader.GetString(4));
            }

            return result;
        }
    }

    public void ReplaceFolderIndexMappings(IEnumerable<FolderIndexMapping> mappings)
    {
        var list = mappings
            .Where(mapping => !string.IsNullOrWhiteSpace(mapping.FolderId) &&
                              !string.IsNullOrWhiteSpace(mapping.ThreadId) &&
                              !string.IsNullOrWhiteSpace(mapping.NamesMessageId))
            .GroupBy(mapping => mapping.FolderId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        lock (_lock)
        {
            using var connection = Open();
            using var tx = connection.BeginTransaction();
            using (var delete = connection.CreateCommand())
            {
                delete.CommandText = "DELETE FROM folder_index_map";
                delete.ExecuteNonQuery();
            }

            foreach (var mapping in list)
            {
                InsertFolderIndexMapping(connection, mapping);
            }

            tx.Commit();
        }
    }

    public void UpsertFolderIndexMapping(FolderIndexMapping mapping)
    {
        if (string.IsNullOrWhiteSpace(mapping.FolderId) ||
            string.IsNullOrWhiteSpace(mapping.ThreadId) ||
            string.IsNullOrWhiteSpace(mapping.NamesMessageId))
        {
            throw new ArgumentException("Mapeamento de índice de pasta inválido.", nameof(mapping));
        }

        lock (_lock)
        {
            using var connection = Open();
            InsertFolderIndexMapping(connection, mapping);
        }
    }

    public void DeleteFolderIndexMapping(string folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId))
        {
            return;
        }

        lock (_lock)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM folder_index_map WHERE folder_id = $folderId;
                DELETE FROM pending_folder_serials WHERE folder_id = $folderId;
                """;
            command.Parameters.AddWithValue("$folderId", folderId);
            command.ExecuteNonQuery();
        }
    }

    private static void InsertFolderIndexMapping(SqliteConnection connection, FolderIndexMapping mapping)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO folder_index_map
            (folder_id, thread_id, names_message_id, serial_message_id, serial_sha256, updated_at)
            VALUES ($folderId, $threadId, $namesMessageId, $serialMessageId, $serialSha256, CURRENT_TIMESTAMP)
            ON CONFLICT(folder_id) DO UPDATE SET
                thread_id = excluded.thread_id,
                names_message_id = excluded.names_message_id,
                serial_message_id = excluded.serial_message_id,
                serial_sha256 = excluded.serial_sha256,
                updated_at = excluded.updated_at
            """;
        command.Parameters.AddWithValue("$folderId", mapping.FolderId);
        command.Parameters.AddWithValue("$threadId", mapping.ThreadId);
        command.Parameters.AddWithValue("$namesMessageId", mapping.NamesMessageId);
        command.Parameters.AddWithValue("$serialMessageId", mapping.SerialMessageId ?? "");
        command.Parameters.AddWithValue("$serialSha256", mapping.SerialSha256 ?? "");
        command.ExecuteNonQuery();
    }

    void IEncryptionSecretStore.WriteEncryptionSecret(string key, string value)
    {
        lock (_lock)
        {
            using var connection = Open();
            Upsert(connection, key, value);
        }
    }

    private SqliteConnection Open()
    {
        var databaseWasMissing = !File.Exists(DatabasePath);
        var connection = new SqliteConnection($"Data Source={DatabasePath}");
        connection.Open();
        if (databaseWasMissing)
        {
            InitializeDatabaseSchema(connection);
        }

        return connection;
    }

    private static DirectoryInfo ResolveDataDirectory()
    {
        var configured = ReadDataDirectoryPointer();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            try
            {
                var configuredPath = NormalizeDataDirectorySelection(configured);
                if (Directory.Exists(configuredPath))
                {
                    return new DirectoryInfo(configuredPath);
                }

                ClearDataDirectoryPointer();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Settings.DataPath", ex, configured);
                ClearDataDirectoryPointer();
            }
        }

        return Directory.CreateDirectory(DefaultDataDirectoryPath());
    }
    private static string DefaultDataDirectoryPath() => Path.Combine(DesktopPaths.DataParent(), DataFolderName);

    private static string DataPointerPath() => Path.Combine(DesktopPaths.DataParent(), DataPointerFileName);

    private static string ReadDataDirectoryPointer()
    {
        try
        {
            var path = DataPointerPath();
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    private static void WriteDataDirectoryPointer(string dataPath)
    {
        var pointer = DataPointerPath();
        Directory.CreateDirectory(Path.GetDirectoryName(pointer) ?? ".");
        File.WriteAllText(pointer, dataPath.Trim());
    }

    private static void ClearDataDirectoryPointer()
    {
        try { File.Delete(DataPointerPath()); } catch { }
    }
    private static Dictionary<string, string> ReadIni(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('['))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }

        return values;
    }

    private static void Upsert(SqliteConnection connection, string key, string value)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value, updated_at)
            VALUES ($key, $value, CURRENT_TIMESTAMP)
            ON CONFLICT(key) DO UPDATE SET
                value = excluded.value,
                updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value ?? "");
        cmd.ExecuteNonQuery();
    }

    private static void EnsureColumn(SqliteConnection connection, string table, string column, string definition)
    {
        if (!IsSqlIdentifier(table) || !IsSqlIdentifier(column))
        {
            throw new InvalidOperationException("Identificador SQLite invÃ¡lido.");
        }

        using (var exists = connection.CreateCommand())
        {
            exists.CommandText = $"PRAGMA table_info({table})";
            using var reader = exists.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    private static bool IsSqlIdentifier(string value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
               value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');
    }

    private static void NormalizePreferenceDefaults(
        IReadOnlyDictionary<string, string> values,
        SqliteConnection connection,
        AppSettings settings)
    {
        settings.Theme = NormalizeTheme(settings.Theme);
        settings.Language = NormalizeLanguage(settings.Language);

        if (!values.TryGetValue("preferenceDefaultsVersion", out var version) ||
            !version.Equals(PreferenceDefaultsVersion, StringComparison.Ordinal))
        {
            if (settings.Theme == "dark" && settings.Language == "pt-BR")
            {
                settings.Theme = "system";
                settings.Language = "system";
                Upsert(connection, "theme", settings.Theme);
                Upsert(connection, "language", settings.Language);
            }

            Upsert(connection, "preferenceDefaultsVersion", PreferenceDefaultsVersion);
        }
    }

    private static string NormalizeTheme(string value)
    {
        return value.Equals("dark", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("light", StringComparison.OrdinalIgnoreCase)
            ? value.ToLowerInvariant()
            : "system";
    }

    private static string NormalizeLanguage(string value)
    {
        if (value.Equals("pt-BR", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("pt", StringComparison.OrdinalIgnoreCase))
        {
            return "pt-BR";
        }

        return value.Equals("en", StringComparison.OrdinalIgnoreCase) ? "en" : "system";
    }

    private static string NormalizeVideoPreviewQuality(string value)
    {
        return string.Equals(value, "low", StringComparison.OrdinalIgnoreCase) ? "low" : "original";
    }

    internal static string ProxyModeLabel(ProxyMode mode)
    {
        return mode switch
        {
            ProxyMode.Disabled => "disabled",
            ProxyMode.Manual => "manual",
            _ => "automatic"
        };
    }

    internal static ProxyMode NormalizeProxyMode(string value)
    {
        if (value.Equals("disabled", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyMode.Disabled;
        }

        if (value.Equals("manual", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyMode.Manual;
        }

        return ProxyMode.Automatic;
    }

    internal static string ProxyProtocolLabel(ProxyProtocol protocol)
    {
        return protocol switch
        {
            ProxyProtocol.Http => "http",
            ProxyProtocol.Https => "https",
            ProxyProtocol.Socks5 => "socks5",
            ProxyProtocol.Socks4a => "socks4a",
            ProxyProtocol.Socks4 => "socks4",
            _ => "auto"
        };
    }

    internal static ProxyProtocol NormalizeProxyProtocol(string value)
    {
        if (value.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyProtocol.Http;
        }

        if (value.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyProtocol.Https;
        }

        if (value.Equals("socks5", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyProtocol.Socks5;
        }

        if (value.Equals("socks4a", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyProtocol.Socks4a;
        }

        if (value.Equals("socks4", StringComparison.OrdinalIgnoreCase))
        {
            return ProxyProtocol.Socks4;
        }

        return ProxyProtocol.Auto;
    }

    private static string Get(IReadOnlyDictionary<string, string> values, string key, string fallback)
    {
        return values.TryGetValue(key, out var value) ? value : fallback;
    }

    private static int GetInt(IReadOnlyDictionary<string, string> values, string key, int fallback)
    {
        return values.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) ? parsed : fallback;
    }

    private static bool GetBool(IReadOnlyDictionary<string, string> values, string key, bool fallback)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return fallback;
        }

        return !value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }


    private static void CopyDataDirectoryBestEffort(DirectoryInfo source, DirectoryInfo target)
    {
        source.Refresh();
        if (!source.Exists || SamePath(source.FullName, target.FullName))
        {
            return;
        }

        var sourceRoot = EnsureTrailingSeparator(source.FullName);
        var targetRoot = EnsureTrailingSeparator(target.FullName);
        if (targetRoot.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Escolha uma pasta de dados fora da pasta atual do OrganessoniumData.");
        }

        target.Create();
        foreach (var file in source.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source.FullName, file.FullName);
            if (relative.StartsWith("WebView" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("WebView", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destination = new FileInfo(Path.Combine(target.FullName, relative));
            CopyFileBestEffort(file, destination);
        }
    }


    private static void CopyCriticalDataFilesBestEffort(DirectoryInfo source, DirectoryInfo target)
    {
        source.Refresh();
        if (!source.Exists || SamePath(source.FullName, target.FullName))
        {
            return;
        }

        target.Create();
        foreach (var file in source.EnumerateFiles())
        {
            CopyFileBestEffort(file, new FileInfo(Path.Combine(target.FullName, file.Name)));
        }

        var transfers = new DirectoryInfo(Path.Combine(source.FullName, "Transfers"));
        if (!transfers.Exists)
        {
            return;
        }

        foreach (var file in transfers.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source.FullName, file.FullName);
            CopyFileBestEffort(file, new FileInfo(Path.Combine(target.FullName, relative)));
        }
    }
    private static void CopyFileBestEffort(FileInfo source, FileInfo destination)
    {
        try
        {
            destination.Directory?.Create();
            using var input = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var output = new FileStream(destination.FullName, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Settings.CopyDataFile", ex, source.FullName);
        }
    }

    private static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            DesktopPaths.Comparison);
    }

    private static string EnsureTrailingSeparator(string path)
    {
        path = Path.GetFullPath(path);
        return path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
    }
    private static void TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch
        {
            // Cache cleanup should never block the app.
        }
    }

    private static void TryDelete(DirectoryInfo dir)
    {
        try
        {
            dir.Delete(true);
        }
        catch
        {
            // Cache cleanup should never block the app.
        }
    }

    private static bool TryDeleteForLogout(FileInfo file)
    {
        try
        {
            if (file.Exists)
            {
                file.Delete();
            }

            file.Refresh();
            return !file.Exists;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeleteForLogout(DirectoryInfo directory)
    {
        try
        {
            if (directory.Exists)
            {
                directory.Delete(true);
            }

            directory.Refresh();
            return !directory.Exists;
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureRetainedDirectory(DirectoryInfo dataDirectory, string name, ICollection<string> failures)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(dataDirectory.FullName, name));
        }
        catch
        {
            failures.Add(Path.Combine(dataDirectory.FullName, name));
        }
    }

    private FileInfo PreviewCacheFile(string threadId, string slot, string name, bool createDirectory)
    {
        if (createDirectory)
        {
            PreviewCacheDirectory.Create();
        }

        var safeThread = SafeCachePart(threadId, "item");
        var safeSlot = SafeCachePart(slot, "preview");
        var safeName = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name ?? ""))).ToLowerInvariant() + ".cache";
        return new FileInfo(System.IO.Path.Combine(PreviewCacheDirectory.FullName, "file_" + safeThread + "_" + safeSlot + "_" + safeName));
    }

    private static string SafeCachePart(string value, string fallback)
    {
        var safe = string.Concat((string.IsNullOrWhiteSpace(value) ? fallback : value)
            .Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));
        return string.IsNullOrWhiteSpace(safe) ? fallback : safe[..Math.Min(64, safe.Length)];
    }

    private static long DirectorySize(DirectoryInfo dir)
    {
        if (!dir.Exists)
        {
            return 0;
        }

        var total = 0L;
        try
        {
            foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try
                {
                    total += Math.Max(0, file.Length);
                }
                catch
                {
                    // Ignore inaccessible cache files.
                }
            }
        }
        catch
        {
            return total;
        }

        return total;
    }
}



