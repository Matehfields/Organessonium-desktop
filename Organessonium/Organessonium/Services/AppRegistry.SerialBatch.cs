using System.Collections.Concurrent;
using System.IO;
using Organessonium.Models;

namespace Organessonium.Services;

public sealed partial class AppRegistry
{
    private readonly object _serialBatchSync = new();
    private SerialBatch? _serialBatch;
    private int _resumingFolderSerials;

    internal async Task ResumePendingFolderSerialsAsync(CancellationToken token = default)
    {
        if (Interlocked.Exchange(ref _resumingFolderSerials, 1) != 0) return;
        try { await SynchronizeFolderSerialsAsync(_store.PendingFolderSerialIds(), token); }
        finally { Volatile.Write(ref _resumingFolderSerials, 0); }
    }

    private async Task<List<AppEntry>> ReadChangedFolderIndexAsync(FolderIndexMapping mapping, string path,
        IReadOnlyList<AppEntry> cached, CancellationToken token)
    {
        await VerifyFolderDestinationAsync(mapping, mapping.FolderId, token);
        var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
        var messages = await _discord.GetMessagesInParallelAsync(mapping.ThreadId, workers, token);
        var envelopes = await _metadata.ReadEnvelopesInParallelAsync(messages, workers, token);
        if (envelopes.Select(envelope => _metadata.ToAppEntry(envelope)).Any(entry => entry != null &&
            !string.IsNullOrWhiteSpace(entry.ParentFolderId) && !entry.ParentFolderId.Equals(mapping.FolderId, StringComparison.OrdinalIgnoreCase)))
            throw IndexDestinationMismatch();
        var readable = envelopes.Select(envelope => envelope.MessageId).ToHashSet(StringComparer.Ordinal);
        var present = messages.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
        if (cached.Any(entry => present.Contains(entry.MetadataMessageId) && !readable.Contains(entry.MetadataMessageId)))
            throw new IOException("O índice atualizado tem entradas que não puderam ser validadas.");
        var entries = _metadata.ToFolderEntries(envelopes, mapping.FolderId, path, MappingSnapshot());
        NormalizeFolderEntries(entries, mapping.FolderId, path);
        RecordDescriptors(entries);
        return entries;
    }

    private async Task<long?> ResolveSerialStorageBytesAsync(FolderIndexMapping mapping, string path,
        IReadOnlyList<AppEntry> entries, CancellationToken token)
    {
        // OSER v3 carries the aggregate but omits individual sizes and chunk references.
        var incomplete = entries.Where(entry => entry.Type == "file" && entry.SizeBytes == 0 &&
            entry.LogicalChunkCount == 0 && entry.MetadataMessageId.Length > 0).ToArray();
        if (incomplete.Length == 0) return null;

        var current = await ReadChangedFolderIndexAsync(mapping, path, incomplete, token);
        var details = current.Where(entry => entry.Type == "file")
            .GroupBy(entry => entry.MetadataMessageId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var total = entries.Where(entry => entry.Type == "file").Sum(FileVersioning.StorageBytes);
        foreach (var entry in incomplete)
        {
            var verified = details.GetValueOrDefault(entry.MetadataMessageId) ??
                await LoadFileDetailsAsync(entry, token, forceRefresh: true, cacheDetails: false);
            if (verified.FileId != entry.FileId || verified.ThreadId != entry.ThreadId ||
                verified.Encryption?.Salt != entry.Encryption?.Salt)
                throw new InvalidDataException("O tamanho de um arquivo do serial não pôde ser confirmado.");
            total = checked(total - FileVersioning.StorageBytes(entry) + FileVersioning.StorageBytes(verified));
        }
        return total;
    }

    private async Task<long?> ResolveUploadSerialStorageBytesAsync(FolderIndexMapping mapping,
        IReadOnlyList<AppEntry> entries, CancellationToken token)
    {
        if (string.IsNullOrEmpty(mapping.SerialMessageId))
            return _deferredFolderSerials.ContainsKey(mapping.FolderId) ||
                _reconciledFolderMappings.TryGetValue(mapping.FolderId, out var reconciled) && reconciled == mapping
                ? TotalAfterUploads(null, entries) : null;
        if (string.IsNullOrEmpty(mapping.SerialSha256) || !await _serials.HasMatchingCacheAsync(mapping, token)) return null;
        var previous = await _serials.LoadCachedFolderAsync(mapping.FolderId, token);
        return previous == null ? null : TotalAfterUploads(previous, entries);
    }

    internal static long? TotalAfterUploads(FolderSerial? previous, IReadOnlyList<AppEntry> entries)
    {
        var current = entries.ToDictionary(EntryIdentity, StringComparer.OrdinalIgnoreCase);
        var known = new Dictionary<string, FolderSerialEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in previous?.Children ?? [])
        {
            var identity = (child.IsFolder ? "folder:" : "file:") + child.Id;
            if (!current.ContainsKey(identity) || !known.TryAdd(identity, child)) return null;
        }

        var total = previous?.Aggregate.TotalBytes ?? 0;
        foreach (var entry in entries.Where(entry => entry.Type == "file"))
        {
            if (!known.TryGetValue(EntryIdentity(entry), out var child))
            {
                if (entry.LogicalChunkCount == 0) return null;
                total = checked(total + FileVersioning.StorageBytes(entry));
                continue;
            }
            if (entry.ThreadId == child.ThreadId && entry.Encryption?.Salt == child.Encryption?.Salt &&
                entry.PreviewMessageId == child.PreviewMessageId) continue;

            // Prior payloads are retained in the replacement metadata. Add only the bytes
            // that came after the version already counted in the authenticated serial.
            var baseline = entry.Versions.FindLastIndex(version => version.Payload.ThreadId == child.ThreadId &&
                !string.IsNullOrEmpty(child.Encryption?.Salt) &&
                version.Payload.Encryption?.Salt == child.Encryption.Salt);
            if (baseline < 0) return null;
            total = checked(total + FileVersioning.CurrentStorageBytes(entry));
            foreach (var version in entry.Versions.Skip(baseline + 1))
                total = checked(total + version.Payload.SizeBytes + (version.Payload.Preview?.Video480p?.SizeBytes ?? 0));
        }
        return total;
    }

    internal IAsyncDisposable BeginSerialBatch()
    {
        lock (_serialBatchSync)
        {
            var batch = _serialBatch ??= new SerialBatch();
            batch.Users++;
            return new SerialBatchLease(this, batch);
        }
    }

    private bool DeferFolderSerial(string folderId, bool uploadOnly)
    {
        lock (_serialBatchSync)
        {
            if (_serialBatch == null) return false;
            _serialBatch.Folders.AddOrUpdate(NormalizeFolderId(folderId), uploadOnly, (_, queued) => queued && uploadOnly);
            return true;
        }
    }

    private bool DeferFavoritesSerial(IEnumerable<AppEntry> additional)
    {
        lock (_serialBatchSync)
        {
            if (_serialBatch == null) return false;
            _serialBatch.Favorites = true;
            foreach (var entry in additional) _serialBatch.Additional[EntryIdentity(entry)] = entry;
            return true;
        }
    }

    private async Task CompleteSerialBatchAsync(SerialBatch batch)
    {
        // Reconciliations from other tasks defer too. Overlapping operations flush
        // once, after the last scope, instead of publishing intermediate snapshots.
        lock (_serialBatchSync)
        {
            if (--batch.Users > 0) return;
            _serialBatch = null;
        }
        foreach (var group in batch.Folders.GroupBy(folder => folder.Value))
            await SynchronizeFolderSerialsAsync(group.Select(folder => folder.Key), CancellationToken.None, group.Key);
        if (batch.Favorites)
        {
            var current = batch.Folders.Keys.SelectMany(_store.LoadCachedEntriesForFolder)
                .GroupBy(EntryIdentity).ToDictionary(group => group.Key, group => group.Last());
            var additional = batch.Additional.Values.Select(entry => current.GetValueOrDefault(EntryIdentity(entry), entry));
            await RebuildFavoritesSerialAsync(additional, CancellationToken.None);
        }
    }

    private sealed class SerialBatch
    {
        internal int Users;
        internal bool Favorites;
        internal readonly ConcurrentDictionary<string, bool> Folders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly ConcurrentDictionary<string, AppEntry> Additional = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class SerialBatchLease(AppRegistry? registry, SerialBatch? batch) : IAsyncDisposable
    {
        private int _disposed;
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && registry != null && batch != null)
                await registry.CompleteSerialBatchAsync(batch);
        }
    }
}
