using System.IO;
using System.Net;
using System.Text.Json;
using Organessonium.Models;

namespace Organessonium.Services;

internal sealed partial class SharedStorageManager
{
    internal async Task<StorageCleanupRecord> BeginCleanupAsync(AppEntry entry, CancellationToken token, string? verifiedChannelId = null)
    {
        var request = new StorageCleanupRecord
        {
            FileId = entry.FileId,
            Scope = "file:" + entry.FileId,
            Payloads = Payloads(MetadataService.CreateFileMetadata(entry)),
            MetadataMessageId = entry.MetadataMessageId,
            MetadataThreadId = verifiedChannelId ?? await LocateMetadataAsync(entry, token)
        };
        await WriteRecordAsync(request, null, token);
        TrackRequestedCleanup(request.OperationId);
        return request;
    }

    internal async Task<bool> CompleteCleanupAsync(StorageCleanupRecord request, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            await RefreshJournalAsync(token);
            if (NeedsCleanupRelease(request))
            {
                await ReleaseReferenceAsync(request.Scope, request.FileId, token);
                await RefreshJournalAsync(token);
            }
            return await CleanAsync(request, token);
        }
        finally { _gate.Release(); }
    }

    internal async Task CompleteCleanupBatchAsync(IReadOnlyList<StorageCleanupRecord> requests,
        Func<StorageCleanupRecord, bool, Task> onCompleted, CancellationToken token)
    {
        if (requests.Count == 0) return;
        await _gate.WaitAsync(token);
        try
        {
            await RefreshJournalAsync(token);
            var releases = requests.Where(NeedsCleanupRelease).DistinctBy(request => request.Scope).ToArray();
            await Parallel.ForEachAsync(releases,
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
                async (request, cancellation) => await ReleaseReferenceAsync(request.Scope, request.FileId, cancellation));
            if (releases.Length > 0) await RefreshJournalAsync(token);
            await CleanBatchAsync(requests, onCompleted, token);
        }
        finally { _gate.Release(); }
    }

    private bool NeedsCleanupRelease(StorageCleanupRecord request) =>
        !_appliedCleanups.Contains(request.OperationId) &&
        (!_references.TryGetValue(request.Scope, out var reference) || reference.State != "released" ||
         reference.FileId != request.FileId);

    private async Task CleanBatchAsync(IReadOnlyList<StorageCleanupRecord> requests,
        Func<StorageCleanupRecord, bool, Task> onCompleted, CancellationToken token, bool continueOnFailure = true)
    {
        if (requests.Count == 0) return;
        await using var writes = await HoldWritesAsync(requests.SelectMany(request => request.Payloads)
            .Where(payload => payload.Storage?.Shared == true && _catalog.Values.Any(row => row.ThreadId == payload.ThreadId && row.OwnerId == OwnerId))
            .Select(payload => payload.ThreadId), token);
        // Keep the owner gate for one fresh reference proof shared by this batch.
        // CleanAsync still requires a durable release (or verifies that metadata was removed).
        var metadataIds = requests.Where(request => NeedsCleanupRelease(request) &&
                !request.Scope.StartsWith("upload:", StringComparison.Ordinal) && request.MetadataThreadId.Length > 0)
            .GroupBy(request => request.MetadataThreadId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(request => request.MetadataMessageId).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var presentMetadata = new System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void RememberMetadata(string thread, IReadOnlyList<DiscordMessageDto> messages)
        {
            // An empty list can mean the bot lacks access to history. It cannot prove deletion by itself.
            if (messages.Count > 0 && metadataIds.TryGetValue(thread, out var ids))
                presentMetadata[thread] = messages.Select(message => message.Id).Where(ids.Contains).ToHashSet(StringComparer.Ordinal);
        }
        StoragePayloadVersion[] live;
        using (Diagnostics.DevelopmentDiagnostics.Begin("maintenance", "cleanup.reference-proof"))
            live = await ReadCleanupReferencesAsync(token, RememberMetadata);
        var removedThreads = new HashSet<string>(StringComparer.Ordinal);
        var unreadableThreads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (channel, ids) in metadataIds)
        {
            if (ids.Count < 4 || presentMetadata.ContainsKey(channel)) continue;
            try { RememberMetadata(channel, await _api.GetMessagesAsync(channel, null, token)); }
            catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { removedThreads.Add(channel); }
            catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.Forbidden) { unreadableThreads.Add(channel); }
        }
        bool? MetadataRemoved(StorageCleanupRecord request) => removedThreads.Contains(request.MetadataThreadId) ? true :
            unreadableThreads.Contains(request.MetadataThreadId) ? false :
            presentMetadata.TryGetValue(request.MetadataThreadId, out var present) ? !present.Contains(request.MetadataMessageId) : null;
        var journal = requests.Any(request => request.Payloads.Any(payload => payload.Storage?.Shared == true))
            ? await ReadJournalMessagesAsync(null, token) : null;
        var pools = new Dictionary<string, IReadOnlyList<DiscordMessageDto>>(StringComparer.Ordinal);
        async Task<IReadOnlyList<DiscordMessageDto>> ReadPool(string thread)
        {
            if (pools.TryGetValue(thread, out var messages)) return messages;
            messages = await _api.GetMessagesAsync(thread, null, token);
            if (pools.Count == 4) pools.Remove(pools.Keys.First());
            return pools[thread] = messages;
        }
        var catalogs = new Dictionary<string, StorageThreadRecord>(StringComparer.Ordinal);
        async Task<StorageThreadRecord> ReadCatalog(StorageThreadRecord row) => catalogs.TryGetValue(row.ThreadId, out var current)
            ? current : catalogs[row.ThreadId] = await ReloadCatalogAsync(row, token);
        var proof = new CleanupBatchProof(live, journal, ReadPool, MetadataRemoved, ProtectedAttachments(live), ReadCatalog);
        foreach (var request in requests)
        {
            var cleaned = false;
            try { cleaned = await CleanAsync(request, token, proof); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (continueOnFailure)
            {
                foreach (var payload in request.Payloads) catalogs.Remove(payload.ThreadId);
                AppLogger.Error("SharedStorage.BatchCleanup", error);
            }
            Diagnostics.DevelopmentDiagnostics.Current?.Record("cleanup.result", "maintenance", new { cleaned });
            await onCompleted(request, cleaned);
        }
    }

    internal async Task ReconcileAsync(CancellationToken token = default, bool requestedOnly = false)
    {
        var deferUntilNextAction = false;
        var cancelledPools = new HashSet<string>(StringComparer.Ordinal);
        CancellationTokenSource lifetime;
        lock (_maintenance)
        {
            if (_maintenance.Uploads > 0 || _maintenance.Cleanup != null)
            {
                _maintenance.Pending = true;
                return;
            }
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            _maintenance.Cleanup = lifetime;
            _maintenance.Pending = false;
        }
        try
        {
            await _gate.WaitAsync(lifetime.Token);
            try
            {
                await RefreshJournalAsync(lifetime.Token);
                if (await ImportCancelledUploadsAsync(lifetime.Token)) await RefreshJournalAsync(lifetime.Token);
                var keys = requestedOnly ? RequestedCleanupKeys() : null;
                var requested = _cleanups.Values.Where(request => keys == null || keys.Contains(CleanupKey(request.OperationId))).ToArray();
                foreach (var applied in requested.Where(request => _appliedCleanups.Contains(request.OperationId)))
                {
                    TrackRequestedCleanup(applied.OperationId, completed: true);
                    NotifyCleanup(new(Completed: applied.OperationId));
                }
                var pending = requested.Where(request => !_appliedCleanups.Contains(request.OperationId)).ToArray();
                var requestedFiles = requestedOnly ? pending.Select(request => request.FileId).ToHashSet(StringComparer.Ordinal) : null;
                await RecoverOwnedMutationsAsync(lifetime.Token, requestedFiles: requestedFiles);
                await RecoverOwnedReadsAsync(lifetime.Token, requestedFiles);
                Diagnostics.DevelopmentDiagnostics.Current?.Record("cleanup.pending", "maintenance", new { count = pending.Length });
                if (pending.Length > 0) NotifyCleanup(new(Pending: pending.Select(request => request.OperationId).ToArray()));
                await CleanBatchAsync(pending, (request, cleaned) =>
                {
                    if (cleaned && request.Scope.StartsWith("upload:", StringComparison.Ordinal))
                        foreach (var payload in request.Payloads.Where(payload => payload.Storage?.Shared == true))
                            cancelledPools.Add(payload.ThreadId);
                    var interested = NotifyCleanup(cleaned ? new(Completed: request.OperationId) :
                        new(Waiting: true, WaitingFor: request.OperationId));
                    deferUntilNextAction |= !cleaned && interested;
                    return Task.CompletedTask;
                }, lifetime.Token, continueOnFailure: false);
            }
            finally { _gate.Release(); }
            if (cancelledPools.Count > 0) await AuditOrphansAsync(cancelledPools, lifetime.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && lifetime.IsCancellationRequested)
        {
            NotifyCleanup(new(Waiting: true));
            lock (_maintenance) _maintenance.Pending = true;
        }
        catch
        {
            deferUntilNextAction = NotifyCleanup(new(Waiting: true));
            throw;
        }
        finally
        {
            lock (_maintenance) { _maintenance.Cleanup = null; lifetime.Dispose(); }
            if (deferUntilNextAction) { lock (_maintenance) _maintenance.Pending = true; }
            else if (!token.IsCancellationRequested) ResumeDeferredMaintenance();
        }
    }

    private sealed record CleanupBatchProof(StoragePayloadVersion[] Live, IReadOnlyList<DiscordMessageDto>? Journal,
        Func<string, Task<IReadOnlyList<DiscordMessageDto>>> ReadPool, Func<StorageCleanupRecord, bool?> MetadataRemoved,
        HashSet<(string ThreadId, string MessageId, string AttachmentId)> Protected, Func<StorageThreadRecord, Task<StorageThreadRecord>> ReadCatalog);

    private static HashSet<(string ThreadId, string MessageId, string AttachmentId)> ProtectedAttachments(IEnumerable<StoragePayloadVersion> live) =>
        live.SelectMany(payload => payload.Attachments.Select(attachment =>
            (payload.ThreadId, attachment.MessageId, attachment.AttachmentId))).ToHashSet();

    private async Task<bool> CleanAsync(StorageCleanupRecord request, CancellationToken token, CleanupBatchProof? batch = null)
    {
        if (_appliedCleanups.Contains(request.OperationId)) return true;
        if (_mutations.Values.Any(mutation => mutation.Pending && mutation.FileId == request.FileId)) return false;
        // Deletion is authorized only by a durable release, never by a missing local cache entry.
        if (!_references.TryGetValue(request.Scope, out var subject) || subject.State != "released")
        {
            if (!request.Scope.StartsWith("upload:", StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(request.MetadataThreadId) || string.IsNullOrWhiteSpace(request.MetadataMessageId)) return false;
                var removed = batch?.MetadataRemoved(request);
                if (removed == false) return false;
                if (removed == null)
                {
                    try { await _api.GetMessageAsync(request.MetadataThreadId, request.MetadataMessageId, token); return false; }
                    catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { }
                }
            }
            await ReleaseReferenceAsync(request.Scope, request.FileId, token);
            _references[request.Scope] = new StorageReferenceRecord { Scope = request.Scope, FileId = request.FileId, State = "released" };
        }
        foreach (var payload in request.Payloads.Where(payload => payload.Storage?.Shared == true && payload.VersionId.Length > 0))
        {
            var recovered = await RecoverPayloadReferencesAsync(payload.FileId, payload.VersionId, payload.ThreadId, token,
                batch?.Journal, batch != null ? await batch.ReadPool(payload.ThreadId) : null);
            payload.Attachments = payload.Attachments.Concat(recovered.Select(item => new AttachmentReference
            { MessageId = item.Reference.MessageId, AttachmentId = item.Reference.AttachmentId })).Distinct().ToList();
        }
        var live = batch?.Live ?? await ReadCleanupReferencesAsync(token);
        var protectedAttachments = batch?.Protected ?? ProtectedAttachments(live);
        foreach (var threadGroup in request.Payloads.GroupBy(payload => payload.ThreadId, StringComparer.Ordinal))
        {
            var shared = _catalog.Values.FirstOrDefault(row => row.ThreadId == threadGroup.Key);
            if (shared != null)
            {
                _api.RegisterSharedThread(shared.ThreadId);
                if (shared.OwnerId != OwnerId) return false; // Another device records intent, not a destructive PATCH.
                shared = batch == null ? await ReloadCatalogAsync(shared, token) : await batch.ReadCatalog(shared);
                var completedVersions = _references.Values.Where(reference => reference.State == "live" &&
                        reference.Scope.StartsWith("file:", StringComparison.Ordinal))
                    .SelectMany(reference => reference.Payloads).Concat(live)
                    .Where(payload => payload.FileId == request.FileId && payload.ThreadId == shared.ThreadId)
                    .Select(payload => payload.VersionId).ToHashSet(StringComparer.Ordinal);
                var member = shared.Members.FirstOrDefault(member => member.FileId == request.FileId);
                if (member != null && member.PendingVersions.Any(version => !completedVersions.Contains(version) &&
                    !request.Payloads.Any(payload => payload.VersionId == version))) return false;
                if (threadGroup.Any(payload => payload.Storage?.Shared != true)) return false;
                if (threadGroup.All(payload => payload.Attachments.Count == 0) && _plans.Values.Any(plan =>
                    plan.Parts.Any(part => part.FileId == request.FileId && threadGroup.Any(payload => payload.VersionId == part.VersionId)))) return false;
                await using var lease = await _api.AcquireThreadWriteAsync(shared.ThreadId, token);
                foreach (var messages in threadGroup.SelectMany(payload => payload.Attachments).Distinct().GroupBy(reference => reference.MessageId))
                {
                    if (messages.Key == shared.ControlMessageId) throw new InvalidDataException("A mensagem de controle não pode ser removida.");
                    var remove = messages.Where(reference => !protectedAttachments.Contains((shared.ThreadId, reference.MessageId, reference.AttachmentId)))
                        .Select(reference => reference.AttachmentId).ToHashSet(StringComparer.Ordinal);
                    if (messages.Any(reference => protectedAttachments.Contains((shared.ThreadId, reference.MessageId, reference.AttachmentId)))) return false;
                    try
                    {
                        if (await _api.RemoveMessageAttachmentsAsync(shared.ThreadId, messages.Key, remove, token))
                            await _api.DeleteMessageAsync(shared.ThreadId, messages.Key, token);
                    }
                    catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { }
                }
                var changed = member?.PendingVersions.RemoveAll(version => request.Payloads.Any(payload => payload.VersionId == version)) > 0;
                if (!live.Any(payload => payload.ThreadId == shared.ThreadId && payload.FileId == request.FileId))
                {
                    changed |= shared.Members.RemoveAll(member => member.FileId == request.FileId) > 0;
                }
                if (changed) await SaveCatalogAsync(shared, token);
            }
            else
            {
                // Explicitly shared metadata without a readable catalogue is not a legacy dedicated thread.
                if (threadGroup.Any(payload => payload.Storage?.Shared == true) || _api.IsSharedThread(threadGroup.Key)) return false;
                if (live.Any(payload => payload.ThreadId == threadGroup.Key)) return false;
                try { await _api.DeleteChannelAsync(threadGroup.Key, token); }
                catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { }
            }
        }
        await WriteRecordAsync(new { schemaVersion = 1, entryType = "storageCleanupApplied", operationId = request.OperationId }, null, token);
        _appliedCleanups.Add(request.OperationId);
        TrackRequestedCleanup(request.OperationId, completed: true);
        return true;
    }

    private async Task<StoragePayloadVersion[]> ReadCleanupReferencesAsync(CancellationToken token,
        Action<string, IReadOnlyList<DiscordMessageDto>>? onIndexRead = null)
    {
        var live = (await ReadRemoteReferencesAsync(token, onIndexRead)).Concat(_references.Values
            .Where(reference => reference.State == "live" && (reference.Scope.StartsWith("upload:", StringComparison.Ordinal) ||
                reference.Scope.StartsWith("download:", StringComparison.Ordinal) || reference.Scope.StartsWith("preview:", StringComparison.Ordinal)))
            .SelectMany(reference => reference.Payloads)).Concat(_maintenance.ActiveReads.Values.SelectMany(payloads => payloads)).ToList();
        foreach (var active in await new TransferStateRepository(_store.TransfersDirectory).LoadRecoverableAsync(token))
            if (active.TransferType == TransferTypes.Download && active.DownloadMetadata != null)
                live.AddRange(Payloads(active.DownloadMetadata));
        return live.ToArray();
    }

    internal async Task CancelReservationAsync(TransferState transfer, CancellationToken token, bool deferCleanup = false)
    {
        if (deferCleanup) { await EnqueueCancelledUploadAsync(transfer); return; }
        if (transfer.Storage?.Shared != true) return;
        await _gate.WaitAsync(token);
        try
        {
            await RefreshJournalAsync(token);
            if (!_catalog.TryGetValue(transfer.Storage.StorageId!, out var row) || row.OwnerId != OwnerId) return;
            row = await ReloadCatalogAsync(row, token);
            var member = row.Members.FirstOrDefault(member => member.FileId == transfer.FileId);
            member?.PendingVersions.Remove(transfer.TransferId);
            await SaveCatalogAsync(row, token);
        }
        finally { _gate.Release(); }
        var payload = new StoragePayloadVersion
        {
            FileId = transfer.FileId,
            VersionId = transfer.TransferId,
            ThreadId = transfer.ThreadId,
            Storage = transfer.Storage,
            Attachments = transfer.UploadedChunks.Select(chunk => new AttachmentReference
            { MessageId = chunk.MessageId, AttachmentId = chunk.AttachmentId ?? throw new InvalidDataException("Checkpoint sem attachmentId.") }).ToList()
        };
        if (transfer.ThumbnailRef != null) payload.Attachments.Add(transfer.ThumbnailRef);
        payload.Attachments.AddRange((transfer.VideoPreview480pChunkRefs ?? []).Select(reference => new AttachmentReference
        { MessageId = reference.MessageId, AttachmentId = reference.AttachmentId }));
        var request = new StorageCleanupRecord { FileId = transfer.FileId, Scope = "upload:" + transfer.TransferId, Payloads = [payload] };
        await WriteRecordAsync(request, null, token);
        TrackRequestedCleanup(request.OperationId);
        await CompleteCleanupAsync(request, token);
    }
}
