using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Organessonium.Models;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.Services;

internal sealed partial class SharedStorageManager
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> OwnerGates = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, MaintenancePriority> OwnerMaintenance = new(StringComparer.Ordinal);
    private static readonly object OwnerIdentityGate = new();
    private readonly DiscordApiClient _api;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly MetadataService _metadata;
    private readonly SemaphoreSlim _gate;
    private readonly MaintenancePriority _maintenance;
    private readonly Dictionary<string, StorageThreadRecord> _catalog = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StorageThreadRecord> _confirmedUploadPools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StorageReferenceRecord> _references = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StorageCleanupRecord> _cleanups = new(StringComparer.Ordinal);
    private readonly HashSet<string> _appliedCleanups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StorageBatchPlan> _plans = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _legacyCatalogIds = new(StringComparer.Ordinal);
    private readonly Func<CancellationToken, Task<FolderIndexMapping>> _journalIndex;
    private readonly Func<CancellationToken, Task<FolderIndexMapping>> _uploadJournalIndex;
    private readonly SemaphoreSlim _journalIndexGate = new(1, 1);
    private string? _journalThreadId;
    private ulong _frontier;
    private bool _initialized;
    internal string OwnerId { get; }
    internal SharedPayloadBatcher Batcher { get; }

    internal SharedStorageManager(DiscordApiClient api, SettingsStore store, AppSettings settings, string? ownerId = null,
        Func<CancellationToken, Task<FolderIndexMapping>>? journalIndex = null,
        Func<CancellationToken, Task<FolderIndexMapping>>? uploadJournalIndex = null)
    {
        _api = api; _store = store; _settings = settings.Clone();
        _metadata = new MetadataService(MetadataCodec.ForStore(store), api.DownloadAttachmentBytesAsync);
        _journalIndex = journalIndex ?? (token => new AppRegistry(api, store, settings).GetStorageJournalIndexAsync(token));
        _uploadJournalIndex = uploadJournalIndex ?? _journalIndex;
        OwnerId = ownerId ?? ResolveOwner(store);
        var ownerKey = OwnerId + ":" + settings.NamesChannelId + ":" + settings.AppsForumId;
        _gate = OwnerGates.GetOrAdd(ownerKey, _ => new SemaphoreSlim(1, 1));
        _maintenance = OwnerMaintenance.GetOrAdd(ownerKey, _ => new MaintenancePriority());
        Batcher = new SharedPayloadBatcher(api, _metadata);
    }

    private static string ResolveOwner(SettingsStore store)
    {
        lock (OwnerIdentityGate)
        {
            var identity = Environment.MachineName + ":" + Environment.UserName;
            if (OperatingSystem.IsWindows())
            {
                using var machine = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                using var user = WindowsIdentity.GetCurrent();
                identity = (machine?.GetValue("MachineGuid") as string ?? Environment.MachineName) + ":" + user.User?.Value;
            }
            var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
            var secrets = (IEncryptionSecretStore)store;
            var key = "sharedStorageWriter:" + binding;
            var id = secrets.ReadEncryptionSecret(key);
            if (!Guid.TryParseExact(id, "N", out _))
            {
                id = Guid.NewGuid().ToString("N");
                secrets.WriteEncryptionSecret(key, id);
            }
            return id;
        }
    }

    internal async Task<IReadOnlyDictionary<string, SharedStorageReservation>> ReserveManyAsync(
        IReadOnlyList<(string FileId, string VersionId)> files, CancellationToken token, bool onePoolOnly = false,
        bool uploadOnly = false)
    {
        if (files.Count == 0) return new Dictionary<string, SharedStorageReservation>();
        await _gate.WaitAsync(token);
        try
        {
            if (!uploadOnly)
            {
                await LoadJournalSnapshotAsync(token);
                if (!_initialized) UseReservationHints();
                await RecoverCreationsAsync(token);
            }
            var result = new Dictionary<string, SharedStorageReservation>(StringComparer.Ordinal);
            var remaining = files.Distinct().ToList();
            while (remaining.Count > 0)
            {
                var first = remaining[0];
                var available = _catalog.Values.Where(row => row.OwnerId == OwnerId && row.State == "open" &&
                    (!uploadOnly || ReferenceEquals(_confirmedUploadPools.GetValueOrDefault(row.StorageId), row)));
                var selected = available.FirstOrDefault(row => row.Members.Any(member => member.FileId == first.FileId))
                    ?? available.FirstOrDefault(row => row.Members.Count < DiscordLimits.MaxFilesPerSharedThread);
                try
                {
                    if (selected == null) selected = await CreateStorageAsync(token);
                    else if (!uploadOnly)
                    {
                        await _api.GetChannelAsync(selected.ThreadId, token);
                        selected = await ReloadCatalogAsync(selected, token);
                    }
                }
                catch (DiscordApiException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound && selected != null)
                {
                    await RetireMissingPoolAsync(selected, token);
                    continue;
                }
                if (selected.State != "open" || selected.Members.Count >= DiscordLimits.MaxFilesPerSharedThread &&
                    !selected.Members.Any(member => member.FileId == first.FileId)) continue;
                var assigned = new List<(string FileId, string VersionId)>();
                foreach (var file in remaining)
                {
                    if (string.IsNullOrWhiteSpace(file.FileId) || string.IsNullOrEmpty(file.VersionId))
                        throw new InvalidDataException("A reserva exige fileId e versão persistentes.");
                    var member = selected.Members.FirstOrDefault(member => member.FileId == file.FileId);
                    if (member == null)
                    {
                        if (selected.Members.Count == DiscordLimits.MaxFilesPerSharedThread) continue;
                        member = new StorageMember { FileId = file.FileId }; selected.Members.Add(member);
                    }
                    if (!member.PendingVersions.Contains(file.VersionId, StringComparer.Ordinal)) member.PendingVersions.Add(file.VersionId);
                    assigned.Add(file);
                    result[file.VersionId] = new(file.FileId, file.VersionId, selected.ThreadId,
                        new StorageLayout { StorageId = selected.StorageId });
                }
                await SaveCatalogAsync(selected, token);
                if (uploadOnly) _confirmedUploadPools[selected.StorageId] = selected;
                foreach (var assignedFile in assigned) remaining.Remove(assignedFile);
                if (onePoolOnly) break;
            }
            return result;
        }
        finally { _gate.Release(); }
    }

    internal async Task<SharedStorageReservation> ReserveAsync(string fileId, string versionId, CancellationToken token,
        bool uploadOnly = false) =>
        (await ReserveManyAsync([(fileId, versionId)], token, uploadOnly: uploadOnly))[versionId];

    internal async Task<bool> ValidateUploadPoolAsync(IReadOnlyList<TransferState> transfers, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            var first = transfers[0];
            await LoadJournalSnapshotAsync(token);
            if (!_catalog.ContainsKey(first.Storage!.StorageId!)) UseReservationHints();
            _catalog.TryGetValue(first.Storage.StorageId!, out var row);
            if (row != null && (row.ThreadId != first.ThreadId || row.OwnerId != OwnerId))
                throw new IOException("A identidade do destino remoto mudou; o checkpoint foi preservado.");
            if (row != null && ReferenceEquals(_confirmedUploadPools.GetValueOrDefault(row.StorageId), row) &&
                transfers.All(state => row.Members.Any(member => member.FileId == state.FileId))) return true;
            var missingThread = false;
            try { await _api.UnarchiveThreadAsync(first.ThreadId, token); }
            catch (DiscordApiException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound) { missingThread = true; }
            if (!missingThread)
            {
                if (row != null) row = await ReloadCatalogAsync(row, token, allowHistoryLookup: false);
                if (row == null || row.OwnerId != OwnerId || transfers.Any(state => !row.Members.Any(member => member.FileId == state.FileId)))
                    throw new IOException("A reserva remota mudou; nenhuma identidade foi substituída.");
                _confirmedUploadPools[row.StorageId] = row;
                return true;
            }
            if (transfers.Any(state => state.UploadedChunks.Count > 0 || state.ThumbnailRef != null || state.VideoPreview480pChunkRefs is { Count: > 0 }))
                throw new IOException("O destino de uma transferência com partes confirmadas foi removido. Os checkpoints foram preservados.");
            if (row != null) await RetireMissingPoolAsync(row, token);
            return false;
        }
        finally { _gate.Release(); }
    }

    private async Task RetireMissingPoolAsync(StorageThreadRecord row, CancellationToken token)
    {
        row.State = "closed";
        try { await SaveCatalogAsync(row, token); }
        catch (DiscordApiException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        { _catalog.Remove(row.StorageId); SaveCatalogHints(); }
    }

    internal async Task<IAsyncDisposable> HoldJournalWriteAsync(CancellationToken token) =>
        await _api.AcquireThreadWriteAsync(await GetJournalThreadAsync(token, uploadOnly: true), token, withoutRead: true);

    internal async Task VerifyReservationAsync(SharedStorageReservation reservation, CancellationToken token, bool uploadOnly = false)
    {
        await _gate.WaitAsync(token);
        try
        {
            await LoadJournalSnapshotAsync(token);
            if (!_catalog.ContainsKey(reservation.Layout.StorageId!)) UseReservationHints();
            var record = _catalog.TryGetValue(reservation.Layout.StorageId!, out var stored)
                ? await ReloadCatalogAsync(stored, token, allowHistoryLookup: !uploadOnly)
                : uploadOnly ? null : await FindRecentUploadCatalogAsync(reservation.Layout.StorageId!, reservation.ThreadId, token);
            if (record == null || record.OwnerId != OwnerId || !record.Members.Any(member => member.FileId == reservation.FileId))
                throw new IOException("Essa transferência deve ser retomada pela instalação que reservou o armazenamento.");
        }
        finally { _gate.Release(); }
    }

    private async Task<StorageThreadRecord> CreateStorageAsync(CancellationToken token)
    {
        var row = new StorageThreadRecord { OwnerId = OwnerId };
        // Persist the creation intent before Discord; a lost reply can be reconciled by storageId.
        StoreCreation(row);
        var content = _metadata.EncodeJson(JsonSerializer.Serialize(new
        { schemaVersion = 1, entryType = "storageControl", layoutVersion = 2, storageId = row.StorageId, ownerId = OwnerId }, JsonOptions.Web));
        var created = await _api.CreateForumPostAsync(_settings.AppsForumId, "storage-" + row.StorageId, content, token, replayUnknownResult: false);
        row.ThreadId = created.ThreadId; row.ControlMessageId = created.MessageId;
        StoreCreation(row);
        _api.RegisterSharedThread(row.ThreadId);
        var message = await WriteRecordAsync(row, null, token);
        row.CatalogMessageId = message.Id; _catalog[row.StorageId] = row;
        StoreCreation(row, remove: true);
        return row;
    }

    private async Task<StorageThreadRecord> ReloadCatalogAsync(StorageThreadRecord row, CancellationToken token, bool allowHistoryLookup = true)
    {
        var channel = string.IsNullOrEmpty(row.CatalogChannelId) ? await GetJournalThreadAsync(token) : row.CatalogChannelId;
        DiscordMessageDto message;
        try { message = await _api.GetMessageAsync(channel, row.CatalogMessageId, token); }
        catch (DiscordApiException error) when (allowHistoryLookup && error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return await FindRecentUploadCatalogAsync(row.StorageId, row.ThreadId, token)
                ?? throw new IOException("O localizador do pool não está mais disponível. Os checkpoints foram preservados.", error);
        }
        using var document = await _metadata.ReadJsonAsync(message, token)
            ?? throw new IOException("O catálogo remoto está incompleto.");
        var current = document.RootElement.Deserialize<StorageThreadRecord>(JsonOptions.Web) ?? throw new InvalidDataException("Catálogo inválido.");
        ValidateCatalog(current);
        if (current.StorageId != row.StorageId || current.OwnerId != OwnerId || current.ThreadId != row.ThreadId)
            throw new IOException("A identidade do catálogo mudou; nenhuma reserva foi sobrescrita.");
        current.CatalogMessageId = row.CatalogMessageId; current.CatalogChannelId = channel; _catalog[current.StorageId] = current;
        return current;
    }

    private async Task<StorageThreadRecord?> FindRecentUploadCatalogAsync(string storageId, string threadId, CancellationToken token)
    {
        var technical = await GetJournalThreadAsync(token);
        StorageThreadRecord? latest = null;
        foreach (var channel in new[] { technical, _settings.NamesChannelId }.Distinct())
        {
            foreach (var message in await _api.GetMessagesAsync(channel, DiscordLimits.MessagesPerPage, token))
            {
                using var document = await _metadata.ReadJsonAsync(message, token);
                if (document?.RootElement.TryGetProperty("entryType", out var kind) != true ||
                    kind.GetString() != "storageThread" ||
                    document.RootElement.GetProperty("storageId").GetString() != storageId) continue;
                var found = document.RootElement.Deserialize<StorageThreadRecord>(JsonOptions.Web)!;
                ValidateCatalog(found);
                if (found.OwnerId != OwnerId || found.ThreadId != threadId)
                    throw new IOException("A identidade do catálogo não corresponde ao destino da transferência.");
                if (latest != null && latest.Revision >= found.Revision) continue;
                found.CatalogMessageId = message.Id;
                found.CatalogChannelId = channel;
                latest = found;
            }
        }
        if (latest != null)
        {
            _catalog[latest.StorageId] = latest;
            _api.RegisterSharedThread(latest.ThreadId);
        }
        return latest;
    }

    private async Task SaveCatalogAsync(StorageThreadRecord row, CancellationToken token)
    {
        _confirmedUploadPools.Remove(row.StorageId);
        ValidateCatalog(row);
        row.Revision++;
        var updated = await WriteRecordAsync(row,
            row.CatalogChannelId == _settings.NamesChannelId ? null : row.CatalogMessageId, token);
        row.CatalogMessageId = updated.Id; row.CatalogChannelId = await GetJournalThreadAsync(token); _catalog[row.StorageId] = row;
        SaveCatalogHints();
    }

    private static void ValidateCatalog(StorageThreadRecord row)
    {
        if (row.SchemaVersion != 1 || row.EntryType != "storageThread" || row.LayoutVersion != 2 ||
            !Guid.TryParseExact(row.StorageId, "N", out _) || string.IsNullOrEmpty(row.OwnerId) ||
            string.IsNullOrEmpty(row.ThreadId) || string.IsNullOrEmpty(row.ControlMessageId) || row.State is not ("open" or "closed") ||
            row.Members == null || row.Members.Any(member => member == null || string.IsNullOrWhiteSpace(member.FileId) ||
                member.PendingVersions == null || member.PendingVersions.Any(string.IsNullOrWhiteSpace)) ||
            row.Members.Count > DiscordLimits.MaxFilesPerSharedThread || row.Members.Select(member => member.FileId).Distinct().Count() != row.Members.Count)
            throw new InvalidDataException("O catálogo compartilhado está inválido ou possui uma versão não suportada.");
    }

    internal async Task<DiscordMessageDto> WriteRecordAsync<T>(T record, string? messageId, CancellationToken token)
    {
        var channel = await GetJournalThreadAsync(token);
        await using var lease = await _api.AcquireThreadWriteAsync(channel, token);
        return await _api.WriteEncodedDocumentAsync(channel,
            _metadata.EncodeJson(JsonSerializer.Serialize(record, JsonOptions.Web)), messageId, token, serializeRoute: false);
    }

    private async Task RefreshJournalAsync(CancellationToken token)
    {
        await LoadJournalSnapshotAsync(token);
        var messages = await ReadJournalMessagesAsync(_initialized ? 100 : null, token);
        if (_initialized && messages.Any(message => Snowflake(message.Id) > _frontier && JournalOrder(message) <= _frontier))
        {
            // A newly copied event can have an older logical order. Replay the complete journal, not a stale tail.
            messages = await ReadJournalMessagesAsync(null, token);
            _catalog.Clear(); _references.Clear(); _cleanups.Clear(); _appliedCleanups.Clear(); _plans.Clear();
            _mutations.Clear(); _deletionFences.Clear(); _initialized = false; _frontier = 0;
        }
        await ApplyJournalMessagesAsync(messages, token);
        await SaveJournalSnapshotAsync(token);
    }

    private async Task ApplyJournalMessagesAsync(List<DiscordMessageDto> messages, CancellationToken token)
    {
        if (!_initialized)
        {
            _catalog.Clear(); _references.Clear(); _cleanups.Clear(); _appliedCleanups.Clear(); _plans.Clear();
            _mutations.Clear(); _deletionFences.Clear(); _frontier = 0;
        }
        foreach (var message in messages.Where(message => !_initialized || Snowflake(message.Id) > _frontier)
                     .OrderBy(JournalOrder).ThenBy(message => Snowflake(message.Id)))
        {
            using var document = await _metadata.ReadJsonAsync(message, token);
            if (document == null || !document.RootElement.TryGetProperty("entryType", out var type)) continue;
            var root = document.RootElement;
            var kind = type.GetString();
            if (kind?.StartsWith("storage", StringComparison.Ordinal) != true) continue;
            if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
                throw new InvalidDataException("Versão do catálogo de armazenamento não suportada.");
            switch (kind)
            {
                case "storageThread":
                    var row = root.Deserialize<StorageThreadRecord>(JsonOptions.Web)!; ValidateCatalog(row);
                    row.CatalogMessageId = message.Id;
                    row.CatalogChannelId = _legacyCatalogIds.ContainsKey(message.Id) ? _settings.NamesChannelId : await GetJournalThreadAsync(token);
                    _catalog[row.StorageId] = row; _api.RegisterSharedThread(row.ThreadId); break;
                case "storageReference":
                    var reference = root.Deserialize<StorageReferenceRecord>(JsonOptions.Web)!;
                    if (reference.State is not ("live" or "released") || string.IsNullOrEmpty(reference.Scope)) throw new InvalidDataException("Referência remota inválida.");
                    _references[reference.Scope] = reference; break;
                case "storageCleanup":
                    var cleanup = root.Deserialize<StorageCleanupRecord>(JsonOptions.Web)!; _cleanups[cleanup.OperationId] = cleanup;
                    if (cleanup.Scope == "file:" + cleanup.FileId) _deletionFences.Add(cleanup.FileId);
                    break;
                case "storageCleanupApplied": _appliedCleanups.Add(root.GetProperty("operationId").GetString()!); break;
                case "storageBatchPlan":
                    var plan = root.Deserialize<StorageBatchPlan>(JsonOptions.Web)!;
                    _plans[plan.BatchId] = plan;
                    while (_plans.Count > DiscordLimits.SharedPlanCacheEntries) _plans.Remove(_plans.Keys.First());
                    break;
                case "storageBatchReceipt": break;
                case "storageMutation":
                    var state = root.GetProperty("state").GetString();
                    if (state is not ("pending" or "completed")) throw new InvalidDataException("Estado de alteração remota inválido.");
                    var operation = root.GetProperty("operationId").GetString()!;
                    if (state == "completed") _mutations.Remove(operation);
                    else _mutations[operation] = (root.GetProperty("fileId").GetString()!, root.GetProperty("ownerId").GetString()!, true,
                        _mutations.TryGetValue(operation, out var priorClaim) ? Math.Min(priorClaim.ClaimId, JournalOrder(message)) : JournalOrder(message));
                    break;
                default: throw new InvalidDataException("Registro de armazenamento ainda não suportado.");
            }
        }
        if (messages.Count > 0) _frontier = Math.Max(_frontier, messages.Max(message => Snowflake(message.Id)));
        _initialized = true;
        SaveCatalogHints();
        await RecoverCreationsAsync(token);
    }

    internal async Task PublishFileReferenceAsync(AppEntry entry, string metadataThread, CancellationToken token)
    {
        if (entry.Type != "file") return;
        var payloads = Payloads(MetadataService.CreateFileMetadata(entry));
        if (!payloads.Any(payload => payload.Storage?.Shared == true)) return;
        await PublishReferenceAsync("file:" + entry.FileId, entry.FileId, payloads,
            metadataThread, entry.MetadataMessageId, token);
    }

    internal async Task PublishReferenceAsync(string scope, string fileId, List<StoragePayloadVersion> payloads,
        string metadataThread, string metadataMessage, CancellationToken token)
    {
        var record = new StorageReferenceRecord
        {
            Scope = scope,
            FileId = fileId,
            Payloads = payloads,
            OwnerId = OwnerId,
            MetadataThreadId = metadataThread,
            MetadataMessageId = metadataMessage
        };
        await WriteRecordAsync(record, null, token);
    }

    internal Task ReleaseReferenceAsync(string scope, string fileId, CancellationToken token) =>
        WriteRecordAsync(new StorageReferenceRecord { Scope = scope, FileId = fileId, State = "released", OwnerId = OwnerId }, null, token);

    internal async Task AuditPendingIndexOperationsAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            Diagnostics.DevelopmentDiagnostics.Current?.Record("index.journal_pending", "maintenance", new
            {
                cleanups = _cleanups.Keys.Count(id => !_appliedCleanups.Contains(id)),
                mutations = _mutations.Values.Count(mutation => mutation.Pending),
                reservations = _catalog.Values.Sum(row => row.Members.Sum(member => member.PendingVersions.Count)),
                creations = PendingCreations().Count
            });
        }
        finally { _gate.Release(); }
    }

    internal async Task ReconcileReservationsAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            await RefreshJournalAsync(token);
            var committed = _references.Values.Where(reference => reference.State == "live")
                .SelectMany(reference => reference.Payloads).Select(payload => payload.VersionId).ToHashSet(StringComparer.Ordinal);
            foreach (var known in _catalog.Values.Where(row => row.OwnerId == OwnerId).ToArray())
            {
                var row = await ReloadCatalogAsync(known, token);
                var changed = false;
                foreach (var member in row.Members) changed |= member.PendingVersions.RemoveAll(committed.Contains) > 0;
                if (changed) await SaveCatalogAsync(row, token);
            }
        }
        finally { _gate.Release(); }
    }

    internal async Task CompletePublishedReservationsAsync(IEnumerable<AppEntry> entries, CancellationToken token)
    {
        var pools = entries.Where(entry => entry.Storage?.Shared == true && entry.MetadataMessageId.Length > 0)
            .GroupBy(entry => entry.Storage!.StorageId!).ToArray();
        if (pools.Length == 0) return;
        await _gate.WaitAsync(token);
        try
        {
            foreach (var pool in pools)
            {
                if (!_catalog.TryGetValue(pool.Key, out var row) ||
                    !ReferenceEquals(_confirmedUploadPools.GetValueOrDefault(pool.Key), row)) continue;
                var published = pool.Select(entry => (entry.FileId, entry.VersionId)).ToHashSet();
                var changed = false;
                foreach (var member in row.Members)
                    changed |= member.PendingVersions.RemoveAll(version => published.Contains((member.FileId, version))) > 0;
                if (changed)
                {
                    await SaveCatalogAsync(row, token);
                    _confirmedUploadPools[row.StorageId] = row;
                }
            }
        }
        finally { _gate.Release(); }
    }

    internal async Task<IAsyncDisposable> HoldWritesAsync(IEnumerable<string> threads, CancellationToken token)
    {
        var leases = new List<IAsyncDisposable>();
        try
        {
            var targets = threads.Distinct(StringComparer.Ordinal).ToList();
            if (targets.Count > 0) targets.Add(await GetJournalThreadAsync(token));
            foreach (var thread in targets.Distinct(StringComparer.Ordinal)) leases.Add(await _api.AcquireThreadWriteAsync(thread, token));
            return new WriteLeaseGroup(leases);
        }
        catch { foreach (var lease in leases) await lease.DisposeAsync(); throw; }
    }

    private sealed class WriteLeaseGroup(List<IAsyncDisposable> leases) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { foreach (var lease in leases) await lease.DisposeAsync(); }
    }

    internal static List<StoragePayloadVersion> Payloads(FileMetadata metadata)
    {
        var result = new List<StoragePayloadVersion>();
        foreach (var file in new[] { metadata }.Concat(metadata.Versions?.Select(version => version.Payload) ?? []))
        {
            var attachments = (file.ChunkRefs ?? []).Select(reference => new AttachmentReference
            { MessageId = reference.MessageId, AttachmentId = reference.AttachmentId }).ToList();
            if (file.Preview?.ThumbnailRef != null) attachments.Add(file.Preview.ThumbnailRef);
            attachments.AddRange((file.Preview?.Video480p?.ChunkRefs ?? []).Select(reference => new AttachmentReference
            { MessageId = reference.MessageId, AttachmentId = reference.AttachmentId }));
            result.Add(new StoragePayloadVersion
            {
                FileId = file.FileId,
                VersionId = file.VersionId ?? "",
                ThreadId = file.ThreadId,
                Storage = file.Storage,
                Attachments = attachments.Distinct().ToList()
            });
        }
        return result;
    }

    private static ulong Snowflake(string id) => ulong.TryParse(id, out var value) ? value : throw new InvalidDataException("ID remoto inválido.");
}
