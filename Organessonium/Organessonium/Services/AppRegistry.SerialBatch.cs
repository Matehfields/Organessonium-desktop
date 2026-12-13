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

    internal IAsyncDisposable BeginSerialBatch()
    {
        lock (_serialBatchSync)
        {
            var batch = _serialBatch ??= new SerialBatch();
            batch.Users++;
            return new SerialBatchLease(this, batch);
        }
    }

    private bool DeferFolderSerial(string folderId)
    {
        lock (_serialBatchSync)
        {
            if (_serialBatch == null) return false;
            _serialBatch.Folders[NormalizeFolderId(folderId)] = 0;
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
        await SynchronizeFolderSerialsAsync(batch.Folders.Keys, CancellationToken.None);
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
        internal readonly ConcurrentDictionary<string, byte> Folders = new(StringComparer.OrdinalIgnoreCase);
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
