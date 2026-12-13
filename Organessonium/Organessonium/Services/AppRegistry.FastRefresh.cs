using Organessonium.Models;

namespace Organessonium.Services;

public sealed partial class AppRegistry
{
    internal async Task<List<AppEntry>> LoadFolderSerialAsync(string folderId, string path, CancellationToken token = default,
        bool allowMetadataFallback = true)
    {
        folderId = NormalizeFolderId(folderId);
        var revision = Volatile.Read(ref _libraryPublicationRevision);
        if (_publishingLibraryFolders.ContainsKey(folderId) || _store.HasPendingFolderSerial(folderId))
            return await LoadCachedFolderAsync(folderId, path, token);
        if (!allowMetadataFallback && !_mappings.ContainsKey(NormalizeFolderId(folderId)))
            return await LoadCachedFolderAsync(folderId, path, token);
        var mapping = await GetMappingAsync(folderId, token);
        if (allowMetadataFallback && _reconciledFolderMappings.TryGetValue(mapping.FolderId, out var scanned) && scanned == mapping)
            return await LoadCachedFolderAsync(folderId, path, token);
        var serial = await _serials.LoadFolderAsync(mapping, token);
        if (serial == null) return allowMetadataFallback ? await RefreshFolderAsync(folderId, path, token) : await LoadCachedFolderAsync(folderId, path, token);
        await _entryMutationGate.WaitAsync(token);
        try
        {
            if (_publishingLibraryFolders.ContainsKey(folderId) || revision != Volatile.Read(ref _libraryPublicationRevision) ||
                _store.HasPendingFolderSerial(folderId) || !_mappings.TryGetValue(folderId, out var current) || current != mapping)
                return await LoadCachedFolderAsync(folderId, path, token);
            var cached = _store.LoadCachedEntriesForFolder(folderId);
            var entries = _serials.MaterializeEntries(serial, cached, path, MappingSnapshot()).ToList();
            // An open upload index can contain confirmed messages newer than its serial.
            if (Volatile.Read(ref _uploadIndexBatches) > 0)
            {
                var known = entries.Select(EntryIdentity).ToHashSet(StringComparer.OrdinalIgnoreCase);
                entries.AddRange(cached.Where(entry => known.Add(EntryIdentity(entry))));
            }
            NormalizeFolderEntries(entries, folderId, path);
            RecordDescriptors(entries);
            if (!_store.CacheFolderEntriesFromIndex(folderId, entries, mapping))
                return await LoadCachedFolderAsync(folderId, path, token);
            return entries;
        }
        finally { _entryMutationGate.Release(); }
    }

}
