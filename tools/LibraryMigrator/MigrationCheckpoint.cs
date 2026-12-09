using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.LibraryMigrator;

internal sealed class MigrationCheckpoint
{
    private static readonly JsonSerializerOptions Json = new(JsonOptions.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly string _records;
    private readonly string _account;
    internal string Backup { get; }
    internal string Transfers { get; }
    internal MigrationManifest? Manifest { get; private set; }

    internal MigrationCheckpoint(string executableDirectory, string backup, string account)
    {
        _path = Path.Combine(executableDirectory, "migracao-progresso.json");
        _records = Path.Combine(executableDirectory, "MigracaoEstado", "arquivos");
        Transfers = Path.Combine(executableDirectory, "MigracaoEstado", "transferencias");
        Backup = backup;
        _account = account;
        Manifest = Read<MigrationManifest>(_path);
        if (Manifest != null && (Manifest.SchemaVersion != 1 || Manifest.Account != _account ||
            !string.Equals(Manifest.Backup, Backup, StringComparison.OrdinalIgnoreCase)))
            throw new MigrationException("O progresso existente pertence a outra biblioteca ou pasta de backup.");
    }

    internal void Initialize(MigrationInventory inventory)
    {
        var ids = inventory.Files.Select(file => Key(file.Entry.FileId)).Order(StringComparer.Ordinal).ToArray();
        if (Manifest != null)
        {
            if (!Manifest.Files.SequenceEqual(ids, StringComparer.Ordinal))
                throw new MigrationException("A lista de arquivos mudou desde o início. Os dados antigos foram preservados. Retome com a mesma biblioteca sem alterações.");
            return;
        }
        Manifest = new MigrationManifest
        {
            Account = _account, Backup = Backup, Files = ids,
            PreviousSerials = inventory.Mappings.Values.Where(mapping => mapping.SerialMessageId.Length > 0)
                .ToDictionary(mapping => mapping.FolderId, mapping => mapping.SerialMessageId, StringComparer.OrdinalIgnoreCase)
        };
        Save();
    }

    internal MigrationItem Get(MigrationFile file)
    {
        var key = Key(file.Entry.FileId);
        var item = Read<MigrationItem>(Path.Combine(_records, key + ".json"));
        if (item == null)
        {
            item = new MigrationItem
            {
                Key = key, MetadataThread = file.MetadataThread, MetadataMessage = file.Entry.MetadataMessageId,
                SourceFingerprint = Fingerprint(file.Entry), Size = file.Entry.SizeBytes,
                UsedOriginalChecksum = file.Entry.Checksums != null
            };
            Save(item);
        }
        if (item.Key != key || item.MetadataThread != file.MetadataThread || item.MetadataMessage != file.Entry.MetadataMessageId ||
            !Guid.TryParseExact(item.TargetVersion, "N", out _) || item.Size != file.Entry.SizeBytes)
            throw new MigrationException("O registro de um arquivo deixou de corresponder ao progresso salvo.");
        return item;
    }

    internal DirectoryInfo BackupFor(MigrationItem item) =>
        Directory.CreateDirectory(Path.Combine(Backup, item.Key[..2], item.Key));

    internal void Save() => Write(_path, Manifest!);
    internal void Save(MigrationItem item) => Write(Path.Combine(_records, item.Key + ".json"), item);
    internal void SaveBackupIndex(DirectoryInfo backup, AppEntry source, string metadata) =>
        Write(Path.Combine(backup.FullName, "origem.json"), new { source.Name, source.Path, source.SizeBytes, metadata });

    internal static string Fingerprint(AppEntry entry) =>
        Key(JsonSerializer.Serialize(MetadataService.CreateFileMetadata(entry, preserveFileTimestamps: true), JsonOptions.Web));

    internal static string Key(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static T? Read<T>(string path)
    {
        if (!File.Exists(path)) return default;
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, Json) ??
                throw new MigrationException("Um JSON de progresso está vazio ou inválido. Preserve os arquivos de retomada.");
        }
        catch (JsonException)
        {
            throw new MigrationException("Um JSON de progresso está corrompido. Preserve os arquivos de retomada.");
        }
    }

    private static void Write<T>(string path, T data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, data, Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}

internal sealed class MigrationManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Account { get; set; } = "";
    public string Backup { get; set; } = "";
    public string[] Files { get; set; } = [];
    public Dictionary<string, string> PreviousSerials { get; set; } = [];
    public bool IndexesVerified { get; set; }
    public int Verified { get; set; }
    public int Staged { get; set; }
    public int Published { get; set; }
    public int Cleaned { get; set; }
}

internal sealed class MigrationItem
{
    public string Key { get; set; } = "";
    public string MetadataThread { get; set; } = "";
    public string MetadataMessage { get; set; } = "";
    public string SourceFingerprint { get; set; } = "";
    public long Size { get; set; }
    public bool UsedOriginalChecksum { get; set; }
    public string TargetVersion { get; set; } = Guid.NewGuid().ToString("N");
    public string? OriginalSha256 { get; set; }
    public string? ThumbnailSha256 { get; set; }
    public string? VideoSha256 { get; set; }
    public string? StagedMetadata { get; set; }
    public string? ArchiveVersion { get; set; }
    public string? ArchiveFingerprint { get; set; }
    public bool Published { get; set; }
    public bool Cleaned { get; set; }
    public StorageCleanupRecord? Cleanup { get; set; }
}
