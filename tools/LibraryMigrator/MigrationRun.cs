using System.Net;
using System.Net.Http;
using System.Text.Json;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.LibraryMigrator;

internal sealed class MigrationRun : IDisposable
{
    private readonly MigrationCheckpoint _checkpoint;
    private readonly AppRegistry _registry;
    private readonly DiscordApiClient _discord;
    private readonly IMetadataCodec _codec;
    private readonly MetadataService _metadata;
    private readonly SharedStorageManager _storage;
    private readonly MigrationPayloads _payloads;
    private readonly int _workers;
    private readonly string _payloadForum;
    private readonly string _writeMode;
    private readonly SemaphoreSlim _large = new(1, 1);
    private readonly object _progress = new();
    private long _lastProgress;
    private int _total;

    internal MigrationRun(MigrationCheckpoint checkpoint, AppRegistry registry, DiscordApiClient discord,
        AppSettings settings, EncryptionService encryption, IMetadataCodec codec, int workers, Func<HttpClient>? attachmentClient = null)
    {
        _checkpoint = checkpoint;
        _registry = registry;
        _discord = discord;
        _codec = codec;
        _metadata = new MetadataService(codec, discord.DownloadAttachmentBytesAsync);
        _storage = registry.SharedStorage;
        _payloads = new MigrationPayloads(discord, settings, encryption, _storage, codec, checkpoint.Transfers, attachmentClient);
        _workers = workers;
        _payloadForum = settings.AppsForumId;
        _writeMode = settings.EncryptionMode;
    }

    internal async Task<bool> RunAsync(bool cleanup, CancellationToken token)
    {
        if (cleanup && _checkpoint.Manifest?.IndexesVerified != true)
            throw new MigrationException("Conclua a migração e confirme os seriais antes de executar --limpar.");
        var inventory = await _registry.ReadMigrationInventoryAsync((done, total) =>
        {
            if (done % 20 == 0 || done == total) Console.WriteLine($"Inventário de pastas {done}/{total}");
        }, token);
        if (EncryptionModes.Normalize(_writeMode) != EncryptionModes.Custom &&
            inventory.Files.Any(file => file.Entry.Encryption?.Mode == EncryptionModes.Custom ||
                file.Entry.Versions.Any(version => version.Payload.Encryption?.Mode == EncryptionModes.Custom)))
            throw new MigrationException("Ative a chave personalizada no Desktop antes de migrar uma biblioteca que já a utiliza.");
        _checkpoint.Initialize(inventory);
        var manifest = _checkpoint.Manifest!;
        var work = inventory.Files.Select(file => new WorkItem(file, _checkpoint.Get(file)))
            .OrderBy(item => item.Checkpoint.Size).ToArray();
        _total = work.Length;
        manifest.Verified = work.Count(item => item.Checkpoint.OriginalSha256 != null);
        manifest.Staged = work.Count(item => item.Checkpoint.StagedMetadata != null);
        manifest.Published = work.Count(item => item.Checkpoint.Published);
        manifest.Cleaned = work.Count(item => item.Checkpoint.Cleaned);
        RecordProgress(force: true);

        var folders = work.Select(item => item.File.Entry.ParentFolderId ?? AppRegistry.RootFolderId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (cleanup)
                return await CleanupAsync(inventory, work, folders, token);
            if (work.Length == 0) return true;

            await ProcessParallelAsync(work.Where(item => !item.Checkpoint.Published), StageAsync, token);
            if (work.Any(item => item.Checkpoint.StagedMetadata == null))
                throw new InvalidDataException("O inventário contém arquivos cujo reenvio ainda não foi confirmado.");
            foreach (var item in work)
            {
                token.ThrowIfCancellationRequested();
                if (item.Checkpoint.Published) VerifyPublished(item.File.Entry, item.Checkpoint);
                else await PublishAsync(item, token);
            }

            if (!manifest.IndexesVerified)
            {
                Program.EnsureDesktopClosed();
                var latest = await _registry.ReadMigrationInventoryAsync((_, _) => { }, token);
                _checkpoint.Initialize(latest);
                foreach (var file in latest.Files) VerifyPublished(file.Entry, _checkpoint.Get(file));
                await _registry.PublishMigrationSerialsAsync(latest, folders, token);
                var confirmed = latest with { Mappings = await _registry.ReadMigrationMappingsAsync(token) };
                await _registry.VerifyMigrationSerialsAsync(confirmed, folders, token);
                manifest.IndexesVerified = true;
                _checkpoint.Save();
            }
            Console.WriteLine("Migração concluída. Cópias antigas e backup local preservados.");
            return true;
        }
        finally { RecordProgress(force: true); }
    }

    private async Task StageAsync(WorkItem work, CancellationToken token)
    {
        var (file, item) = work;
        if (file.Entry.VersionId == item.TargetVersion)
        {
            VerifyPublished(file.Entry, item);
            return;
        }
        CheckSource(file.Entry, item);
        var backup = _checkpoint.BackupFor(item);
        if (item.StagedMetadata != null)
        {
            await MigrationPayloads.VerifyBackupAsync(item, backup, token);
            return;
        }

        var freshVerification = item.OriginalSha256 == null;
        await _payloads.VerifyOriginalAsync(file.Entry, item, backup, token);
        _checkpoint.SaveBackupIndex(backup, file.Entry, Encode(MetadataService.CreateFileMetadata(file.Entry, preserveFileTimestamps: true)));
        _checkpoint.Save(item);
        await _payloads.CompleteDownloadAsync(item);
        if (freshVerification) RecordProgress(verified: 1);
        var payload = await _payloads.UploadAsync(file.Entry, item, backup, token);
        var staged = _metadata.ToAppEntry(new MetadataEnvelope(item.MetadataMessage, payload))
            ?? throw new InvalidDataException("Os metadados do reenvio são inválidos.");
        await _payloads.VerifyRemoteAsync(staged, item, backup, token);
        item.StagedMetadata = Encode(payload);
        _checkpoint.Save(item);
        await _payloads.CompleteUploadAsync(item);
        RecordProgress(staged: 1);
    }

    private async Task PublishAsync(WorkItem work, CancellationToken token)
    {
        Program.EnsureDesktopClosed();
        var (file, item) = work;
        var current = await _registry.ReadMigrationFileAsync(item.MetadataThread, item.MetadataMessage, token);
        current.Path = file.Entry.Path;
        var target = ReadTarget(item);
        if (current.VersionId != item.TargetVersion)
        {
            CheckSource(current, item);
            await using var mutation = await _storage.AcquireMetadataMutationAsync(current, token);
            var checkedSource = await _registry.ReadMigrationFileAsync(item.MetadataThread, item.MetadataMessage, token);
            CheckSource(checkedSource, item);
            var next = _metadata.ToAppEntry(new MetadataEnvelope(item.MetadataMessage, target))!;
            FileVersioning.PreservePrevious(current, next, DateTime.UtcNow.ToString("O"), preserveFileTimestamps: true);
            next.ModifiedAt = current.ModifiedAt;
            next.VersionUploadedAt = current.VersionUploadedAt;
            next.LibraryOperationId = current.LibraryOperationId;
            var archived = next.Versions.SingleOrDefault(version => current.Versions.All(existing => existing.VersionId != version.VersionId));
            if (archived != null)
            {
                item.ArchiveVersion = archived.VersionId;
                item.ArchiveFingerprint = ArchiveFingerprint(archived);
                _checkpoint.Save(item);
            }
            await _registry.WriteMigrationFileAsync(item.MetadataThread, next, token);
            current = await _registry.ReadMigrationFileAsync(item.MetadataThread, item.MetadataMessage, token);
            VerifyPublished(current, item);
            await _storage.PublishFileReferenceAsync(current, item.MetadataThread, token);
            mutation?.MarkApplied();
        }
        else
        {
            VerifyPublished(current, item);
            await _storage.PublishFileReferenceAsync(current, item.MetadataThread, token);
        }
        item.Published = true;
        _checkpoint.Save(item);
        RecordProgress(published: 1);
    }

    private async Task<bool> CleanupAsync(MigrationInventory inventory, WorkItem[] work, IReadOnlySet<string> folders,
        CancellationToken token)
    {
        if (work.Any(item => !item.Checkpoint.Published))
            throw new MigrationException("Há arquivos sem confirmação da publicação. Nenhuma limpeza foi iniciada.");
        var checkedCount = 0;
        await ProcessParallelAsync(work, async (item, cancellation) =>
        {
            VerifyPublished(item.File.Entry, item.Checkpoint);
            var backup = _checkpoint.BackupFor(item.Checkpoint);
            await MigrationPayloads.VerifyBackupAsync(item.Checkpoint, backup, cancellation);
            await _payloads.VerifyRemoteAsync(item.File.Entry, item.Checkpoint, backup, cancellation);
            var done = Interlocked.Increment(ref checkedCount);
            if (done % 20 == 0 || done == _total) Console.WriteLine($"Revalidação para limpeza {done}/{_total}");
        }, token);
        await _registry.VerifyMigrationSerialsAsync(inventory, folders, token);

        var pending = new List<StorageCleanupRecord>();
        var byOperation = new Dictionary<string, MigrationItem>(StringComparer.Ordinal);
        var preserved = 0;
        foreach (var (file, item) in work)
        {
            token.ThrowIfCancellationRequested();
            if (item.Cleaned) continue;
            Program.EnsureDesktopClosed();
            var current = await _registry.ReadMigrationFileAsync(item.MetadataThread, item.MetadataMessage, token);
            VerifyPublished(current, item);
            var archived = current.Versions.SingleOrDefault(version => version.VersionId == item.ArchiveVersion);
            if (archived != null)
            {
                if (ArchiveFingerprint(archived) != item.ArchiveFingerprint)
                    throw new InvalidDataException("A versão arquivada mudou. A limpeza foi interrompida.");
                if (!await CanRetireAsync(archived.Payload, token))
                {
                    preserved++;
                    continue;
                }
                item.Cleanup ??= await _storage.BeginPayloadCleanupAsync("migration:" + item.TargetVersion,
                    current.FileId, SharedStorageManager.Payloads(archived.Payload), token);
                _checkpoint.Save(item);
                await using var mutation = await _storage.AcquireMetadataMutationAsync(current, token);
                current = await _registry.ReadMigrationFileAsync(item.MetadataThread, item.MetadataMessage, token);
                VerifyPublished(current, item);
                if (current.Versions.SingleOrDefault(version => version.VersionId == item.ArchiveVersion) is not { } toRemove ||
                    ArchiveFingerprint(toRemove) != item.ArchiveFingerprint)
                    throw new InvalidDataException("A versão arquivada mudou antes da limpeza.");
                current.Versions.Remove(toRemove);
                await _registry.WriteMigrationFileAsync(item.MetadataThread, current, token);
                var confirmed = await _registry.ReadMigrationFileAsync(item.MetadataThread, item.MetadataMessage, token);
                VerifyPublished(confirmed, item);
                if (confirmed.Versions.Any(version => version.VersionId == item.ArchiveVersion))
                    throw new InvalidDataException("A atualização do histórico não foi confirmada.");
                await _storage.PublishFileReferenceAsync(confirmed, item.MetadataThread, token);
                mutation?.MarkApplied();
            }
            if (item.Cleanup == null)
            {
                preserved++;
                continue;
            }
            pending.Add(item.Cleanup);
            byOperation.Add(item.Cleanup.OperationId, item);
        }
        Program.EnsureDesktopClosed();
        await _storage.CompleteCleanupBatchAsync(pending, (record, done) =>
        {
            if (done)
            {
                var item = byOperation[record.OperationId];
                item.Cleaned = true;
                _checkpoint.Save(item);
                RecordProgress(cleaned: 1);
            }
            else preserved++;
            return Task.CompletedTask;
        }, token);

        var latest = await _registry.ReadMigrationInventoryAsync((_, _) => { }, token);
        _checkpoint.Initialize(latest);
        await _registry.PublishMigrationSerialsAsync(latest, folders, token);
        var confirmedIndexes = latest with { Mappings = await _registry.ReadMigrationMappingsAsync(token) };
        await _registry.VerifyMigrationSerialsAsync(confirmedIndexes, folders, token);
        var serialsPreserved = 0;
        foreach (var id in folders)
        {
            if (!_checkpoint.Manifest!.PreviousSerials.TryGetValue(id, out var old)) continue;
            if (!await _registry.RemoveMigrationSerialAsync(id, old, confirmedIndexes.Mappings[id].SerialMessageId, token))
                serialsPreserved++;
        }
        Console.WriteLine($"Limpeza encerrada. Cópias antigas preservadas ou pendentes {preserved}. Seriais sem prova suficiente {serialsPreserved}.");
        return serialsPreserved == 0 && work.All(item => item.Checkpoint.Cleanup == null || item.Checkpoint.Cleaned);
    }

    private async Task<bool> CanRetireAsync(FileMetadata payload, CancellationToken token)
    {
        if (payload.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
            payload.MimeType.Equals("text/markdown", StringComparison.OrdinalIgnoreCase))
            return false;
        if (payload.Storage?.Shared == true)
            return payload.ChunkRefs is { Count: > 0 };
        // A dedicated thread can contain auxiliary attachments outside the index, including Markdown images.
        // The normal storage reference proof runs again immediately before the physical delete.
        var referenced = SharedStorageManager.Payloads(payload).Single().Attachments
            .Select(reference => (reference.MessageId, reference.AttachmentId)).ToHashSet();
        var legacy = (payload.Chunks ?? []).Concat(payload.Preview?.Video480p?.Chunks ?? [])
            .Append(payload.Preview?.ThumbnailMessageId ?? "").Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (referenced.Count == 0 && legacy.Count == 0) return false;
        try
        {
            var channel = await _discord.GetChannelAsync(payload.ThreadId, token);
            if (channel.ParentId != _payloadForum || channel.Type is not (11 or 12)) return false;
            var messages = await _discord.GetMessagesAsync(payload.ThreadId, null, token);
            var bot = await _discord.GetAuthenticatedUserIdAsync(token);
            return messages.Count > 0 && messages.All(message => message.Author?.Id == bot && message.Attachments.All(attachment =>
                referenced.Contains((message.Id, attachment.Id)) || (legacy.Contains(message.Id) && message.Attachments.Count == 1)));
        }
        catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { return false; }
    }

    private async Task ProcessParallelAsync(IEnumerable<WorkItem> work, Func<WorkItem, CancellationToken, Task> step,
        CancellationToken token)
    {
        await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = token },
            async (item, cancellation) =>
            {
                var large = item.Checkpoint.Size > DiscordLimits.DedicatedThreadThresholdBytes;
                if (large) await _large.WaitAsync(cancellation);
                try
                {
                    Program.EnsureDesktopClosed();
                    await step(item, cancellation);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Console.Error.WriteLine($"Falha no item {item.Checkpoint.Key[..12]} ({error.GetType().Name}).");
                    throw;
                }
                finally { if (large) _large.Release(); }
            });
    }

    private void RecordProgress(int verified = 0, int staged = 0, int published = 0, int cleaned = 0, bool force = false)
    {
        lock (_progress)
        {
            var manifest = _checkpoint.Manifest!;
            manifest.Verified += verified;
            manifest.Staged += staged;
            manifest.Published += published;
            manifest.Cleaned += cleaned;
            var now = Environment.TickCount64;
            if (!force && _lastProgress != 0 && now - _lastProgress < 1500) return;
            _lastProgress = now;
            _checkpoint.Save();
            var percent = _total == 0 ? 100 : 100.0 * manifest.Verified / _total;
            Console.WriteLine($"Verificados {manifest.Verified}/{_total} ({percent:F1}%) | Reenvios confirmados {manifest.Staged}/{_total} | " +
                $"Publicados {manifest.Published}/{_total} | Limpos {manifest.Cleaned}/{_total}");
        }
    }

    private static void CheckSource(AppEntry entry, MigrationItem item)
    {
        if (MigrationCheckpoint.Fingerprint(entry) != item.SourceFingerprint)
            throw new InvalidDataException("Os metadados da origem mudaram desde o inventário.");
    }

    private void VerifyPublished(AppEntry current, MigrationItem item)
    {
        var target = ReadTarget(item);
        var actual = MetadataService.CreateFileMetadata(current, preserveFileTimestamps: true);
        if (current.VersionId != item.TargetVersion || actual.FileId != target.FileId || actual.ThreadId != target.ThreadId ||
            current.MetadataMessageId != item.MetadataMessage || actual.ParentFolderId != target.ParentFolderId ||
            actual.SizeBytes != item.Size || actual.Checksums?.Sha256 != item.OriginalSha256 ||
            actual.UploadedAt != target.UploadedAt || actual.ModifiedAt != target.ModifiedAt ||
            actual.VersionUploadedAt != target.VersionUploadedAt ||
            JsonSerializer.Serialize(actual.ChunkRefs, JsonOptions.Web) != JsonSerializer.Serialize(target.ChunkRefs, JsonOptions.Web) ||
            JsonSerializer.Serialize(actual.Preview, JsonOptions.Web) != JsonSerializer.Serialize(target.Preview, JsonOptions.Web) ||
            JsonSerializer.Serialize(actual.Encryption, JsonOptions.Web) != JsonSerializer.Serialize(target.Encryption, JsonOptions.Web))
            throw new InvalidDataException("O registro publicado não corresponde ao reenvio verificado.");
    }

    private FileMetadata ReadTarget(MigrationItem item) =>
        JsonSerializer.Deserialize<FileMetadata>(_metadata.DecodeJson(item.StagedMetadata ??
            throw new InvalidDataException("O reenvio ainda não foi confirmado.")), JsonOptions.Web)
        ?? throw new InvalidDataException("O estado do reenvio está inválido.");

    private string Encode(FileMetadata payload) => _codec.Encode(JsonSerializer.Serialize(payload, JsonOptions.Web));
    private static string ArchiveFingerprint(FileVersion version) =>
        MigrationCheckpoint.Key(JsonSerializer.Serialize(version.Payload, JsonOptions.Web));

    public void Dispose()
    {
        _payloads.Dispose();
        _large.Dispose();
    }

    private sealed record WorkItem(MigrationFile File, MigrationItem Checkpoint);
}
