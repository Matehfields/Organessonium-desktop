using System.Collections.Concurrent;
using System.IO;
using Organessonium.Models;

namespace Organessonium.Services;

public sealed partial class AppRegistry
{
    private async Task<AppEntry> AddUploadFileEntryAsync(AppEntry entry, CancellationToken token,
        Func<TimeSpan, Task>? onRateLimitWait, bool initialUpload = false,
        ulong? previousPayloadId = null, string? knownMetadataId = null)
    {
        entry.Normalize();
        entry.ParentFolderId = NormalizeFolderId(entry.ParentFolderId);
        var parent = initialUpload ? GetCachedUploadMapping(entry.ParentFolderId) : await GetMappingAsync(entry.ParentFolderId, token);
        await _entryMutationGate.WaitAsync(token);
        try
        {
            if (initialUpload && (previousPayloadId.HasValue || !string.IsNullOrEmpty(knownMetadataId)))
            {
                var published = await FindPublishedUploadAsync(parent, entry, previousPayloadId, knownMetadataId, token);
                if (published != null)
                {
                    _store.CacheUploadedEntry(published);
                    return published;
                }
            }
            await OpenEntryIndexAsync(parent.ThreadId, false, token, onRateLimitWait);
            // Preserve the publication/cache ordering used by folder reconciliation.
            // The journal's independent confirmations do not need this index gate.
            await SendFolderEntryAsync(parent, entry, token, onRateLimitWait, nonce: initialUpload ? entry.VersionId[..24] : null,
                uploadOnly: initialUpload);
            _store.CacheUploadedEntry(entry);
        }
        finally { _entryMutationGate.Release(); }
        return entry;
    }

    private readonly ConcurrentDictionary<string, byte> _uploadIndexThreads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ulong From, Dictionary<string, AppEntry> Entries)> _uploadRecoveryIndexes = new(StringComparer.Ordinal);
    private int _uploadIndexBatches;

    private async Task<AppEntry?> FindPublishedUploadAsync(FolderIndexMapping parent, AppEntry entry,
        ulong? previousPayloadId, string? knownMetadataId, CancellationToken token)
    {
        await VerifyFolderDestinationAsync(parent, entry.ParentFolderId, token, uploadOnly: true);
        var cached = _store.LoadCachedFileByRequestId(entry.FileId);
        if (cached != null && NormalizeFolderId(cached.ParentFolderId) != parent.FolderId)
            throw new IOException("O arquivo deste upload já consta em outra pasta. A transferência foi preservada.");
        var messageId = string.IsNullOrEmpty(knownMetadataId) ? cached?.MetadataMessageId : knownMetadataId;
        AppEntry? published;
        if (!string.IsNullOrEmpty(messageId))
        {
            var message = await _discord.GetMessageAsync(parent.ThreadId, messageId, token);
            var metadata = await _metadata.ReadEnvelopeAsync(message, token);
            published = metadata == null ? null : _metadata.ToAppEntry(metadata);
            if (published == null) throw new IOException("Não foi possível validar os metadados já confirmados.");
        }
        else
        {
            var from = previousPayloadId ?? 0;
            if (!_uploadRecoveryIndexes.TryGetValue(parent.ThreadId, out var index) || index.From > from)
            {
                var entries = new Dictionary<string, AppEntry>(StringComparer.Ordinal);
                foreach (var message in await _discord.GetMessagesAsync(parent.ThreadId, null, token, stopAtMessageId: from))
                {
                    if (ulong.TryParse(message.Id, out var id) && id <= from) break;
                    var metadata = await _metadata.ReadEnvelopeAsync(message, token);
                    if (metadata?.Entry is FileMetadata file && _metadata.ToAppEntry(metadata) is { } candidate)
                        entries.TryAdd(file.FileId, candidate);
                }
                index = (from, entries);
                _uploadRecoveryIndexes[parent.ThreadId] = index;
            }
            if (!index.Entries.TryGetValue(entry.FileId, out published)) return null;
        }
        if (published.FileId != entry.FileId || published.VersionId != entry.VersionId ||
            published.ThreadId != entry.ThreadId || NormalizeFolderId(published.ParentFolderId) != parent.FolderId ||
            published.SizeBytes != entry.SizeBytes ||
            !(published.ChunkReferences ?? []).SequenceEqual(entry.ChunkReferences ?? []))
            throw new IOException("Os metadados publicados divergem do upload pendente. Os arquivos foram preservados.");
        published.Path = entry.Path;
        return published;
    }

    internal async Task<IAsyncDisposable> BeginUploadIndexBatchAsync()
    {
        await _entryMutationGate.WaitAsync();
        try
        {
            _uploadIndexBatches++;
            return new UploadIndexBatch(this);
        }
        finally { _entryMutationGate.Release(); }
    }

    // Called under the entry mutation gate; overlapping upload batches share the open indices.
    private async Task OpenEntryIndexAsync(string threadId, bool synchronizeSerials, CancellationToken token,
        Func<TimeSpan, Task>? onRateLimitWait)
    {
        var deferred = !synchronizeSerials && _uploadIndexBatches > 0;
        if (deferred && !_uploadIndexThreads.TryAdd(threadId, 0)) return;
        try { await _discord.UnarchiveThreadAsync(threadId, token, onRateLimitWait); }
        catch
        {
            if (deferred) _uploadIndexThreads.TryRemove(threadId, out _);
            throw;
        }
    }

    private async Task EndUploadIndexBatchAsync()
    {
        await _entryMutationGate.WaitAsync();
        try
        {
            if (--_uploadIndexBatches != 0) return;
            _uploadRecoveryIndexes.Clear();
            foreach (var threadId in _uploadIndexThreads.Keys)
            {
                _uploadIndexThreads.TryRemove(threadId, out _);
                await ArchiveFolderThreadAsync(threadId, CancellationToken.None);
            }
        }
        finally { _entryMutationGate.Release(); }
    }

    private sealed class UploadIndexBatch(AppRegistry owner) : IAsyncDisposable
    {
        private AppRegistry? _owner = owner;
        public async ValueTask DisposeAsync()
        {
            var registry = Interlocked.Exchange(ref _owner, null);
            if (registry != null) await registry.EndUploadIndexBatchAsync();
        }
    }
}
