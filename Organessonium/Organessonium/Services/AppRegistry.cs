using System.Collections.Concurrent;
using System.IO;
using Organessonium.Models;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.Services;

public sealed record LibraryStatistics(long FileCount, long FolderCount, long TotalBytes);

public sealed partial class AppRegistry
{
    public const string RootFolderId = "root";
    public const string SynchronizedRootFolderId = "synchronized";
    public const string SynchronizedRootPath = "/@synchronized";
    public const string TrashFolderId = "trash";
    public const string TrashPath = "/@trash";

    private readonly DiscordApiClient _discord;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly MetadataService _metadata;
    private readonly SerialIndexService _serials;
    private readonly ConcurrentDictionary<string, FolderIndexMapping> _mappings;
    private readonly ConcurrentDictionary<string, FolderDescriptor> _descriptors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<List<AppEntry>>> _folderRefreshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, FolderIndexMapping> _reconciledFolderMappings = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _folderFileCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LibraryStatistics> _libraryStatistics = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _deferredFolderSerials = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _duplicateFolderRepairs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _mappingRefreshGate = new(1, 1);
    private readonly object _mappingPublicationSync = new();
    private readonly SemaphoreSlim _rootCreationGate = new(1, 1);
    private readonly SemaphoreSlim _entryMutationGate = new(1, 1);
    private readonly SemaphoreSlim _serialSynchronizationGate = new(1, 1);
    private readonly SemaphoreSlim _serverIndexRefreshGate = new(1, 1);
    private int _remoteSerialCleanupStarted;
    private volatile bool _mappingsRefreshed;
    internal SharedStorageManager SharedStorage { get; }

    public AppRegistry(DiscordApiClient discord, SettingsStore store, AppSettings settings)
    {
        _discord = discord;
        _store = store;
        _settings = settings;
        _metadata = new MetadataService(MetadataCodec.ForStore(store), discord.DownloadAttachmentBytesAsync);
        SharedStorage = new SharedStorageManager(discord, store, settings,
            journalIndex: GetStorageJournalIndexAsync,
            uploadJournalIndex: token => GetStorageJournalIndexAsync(token, uploadOnly: true));
        _serials = new SerialIndexService(discord, store, settings);
        _mappings = new ConcurrentDictionary<string, FolderIndexMapping>(
            store.LoadFolderIndexMappings(),
            StringComparer.OrdinalIgnoreCase);
        _descriptors[RootFolderId] = new FolderDescriptor(RootFolderId, RootFolderId, RootFolderId, "/");
        _descriptors[TrashFolderId] = new FolderDescriptor(TrashFolderId, RootFolderId, TrashFolderId, TrashPath);
    }

    public async Task<List<AppEntry>> LoadCachedFolderAsync(
        string folderId,
        string folderPath,
        CancellationToken cancellationToken = default,
        bool checkingUploadDuplicates = false)
    {
        var normalizedFolderId = NormalizeFolderId(folderId);
        var cached = _store.LoadCachedEntriesForFolder(normalizedFolderId);
        // Confirmed upload metadata can be newer than the serial until the batch ends.
        var reconciled = _reconciledFolderMappings.TryGetValue(normalizedFolderId, out var scanned) &&
            _mappings.TryGetValue(normalizedFolderId, out var current) && scanned == current;
        var serial = reconciled || (!checkingUploadDuplicates && Volatile.Read(ref _uploadIndexBatches) > 0) ||
            _publishingLibraryFolders.ContainsKey(normalizedFolderId) ||
            _store.HasPendingFolderSerial(normalizedFolderId) ? null
            : await _serials.LoadCachedFolderAsync(normalizedFolderId, cancellationToken);
        var entries = serial == null
            ? cached
            : _serials.MaterializeEntries(serial, cached, folderPath, MappingSnapshot()).ToList();
        NormalizeFolderEntries(entries, normalizedFolderId, folderPath);
        RecordDescriptors(entries);
        return entries;
    }

    public async Task<List<AppEntry>> LoadFavoritesAsync(
        CancellationToken cancellationToken = default, bool forceRefresh = false)
    {
        var serial = await _serials.LoadStandaloneSerialAsync(
            SerialIndexService.FavoritesSerialId,
            FolderSerialKind.Favorites,
            cancellationToken,
            forceRefresh);
        if (serial == null)
        {
            return [];
        }

        if (_mappings.TryGetValue(SerialIndexService.FavoritesSerialId, out var mapping))
        {
            var cachedHash = await _serials.CachedSerialSha256Async(
                SerialIndexService.FavoritesSerialId, cancellationToken);
            if (cachedHash == null ||
                !cachedHash.Equals(mapping.SerialSha256, StringComparison.OrdinalIgnoreCase))
            {
                await PublishFavoritesSerialAsync(serial, cancellationToken);
            }
        }

        var entries = _serials.MaterializeEntries(
                serial,
                [],
                "/",
                MappingSnapshot(),
                preserveChildParentFolderId: true)
            .Select(entry =>
            {
                if (entry.Type != "file") return entry;
                var cached = _store.LoadCachedFileEntry(entry.ParentFolderId ?? RootFolderId, entry.MetadataMessageId);
                return cached is { Favorite: true } && cached.FileId == entry.FileId &&
                    cached.Versions.Any(version => version.Payload.ThreadId == entry.ThreadId &&
                        version.Payload.Encryption?.Salt == entry.Encryption?.Salt) ? cached : entry;
            }).ToList();
        foreach (var entry in entries)
        {
            entry.Path = ResolveKnownFolderPath(entry.ParentFolderId);
        }
        var trashedFolders = await LoadTrashFolderIdsAsync(cancellationToken);
        return entries.Where(entry => !trashedFolders.Contains(NormalizeFolderId(entry.ParentFolderId))).ToList();
    }

    public async Task<List<AppEntry>> LoadSynchronizedDevicesAsync(
        CancellationToken cancellationToken = default, bool forceRefresh = false)
    {
        if (!forceRefresh &&
            await _serials.LoadCachedFolderAsync(SynchronizedRootFolderId, cancellationToken) is
                { Kind: FolderSerialKind.Folder, Children.Count: > 0 })
        {
            return await LoadSynchronizedDevicesFromSerialAsync(cancellationToken);
        }

        try
        {
            var metadataEntries = await ReadStandaloneMetadataEntriesAsync(cancellationToken);
            var rebuilt = await RebuildSynchronizedSerialsAsync(metadataEntries, cancellationToken);
            if (rebuilt != null)
            {
                return rebuilt;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (MetadataCodecException) { throw; }
        catch (Exception ex)
        {
            AppLogger.Error("Registry.RefreshSynchronized", ex);
        }

        return await LoadSynchronizedDevicesFromSerialAsync(cancellationToken, forceRefresh);
    }

    public async Task RefreshServerIndexAsync(
        bool rebuildSerials,
        CancellationToken cancellationToken = default,
        Func<string, IReadOnlyList<AppEntry>, Task>? onFolderRefreshed = null)
    {
        await _serverIndexRefreshGate.WaitAsync(cancellationToken);
        try
        {
            await RefreshMappingsAsync(cancellationToken);
            if (rebuildSerials)
            {
                await _serials.ResetAllAsync(cancellationToken);
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await RefreshMappedTreeAsync(
                RootFolderId,
                "/",
                visited,
                cancellationToken,
                onFolderRefreshed,
                readOnly: !rebuildSerials);

            if (_mappings.ContainsKey(SynchronizedRootFolderId) && !visited.Contains(SynchronizedRootFolderId))
            {
                await RefreshMappedTreeAsync(SynchronizedRootFolderId, SynchronizedRootPath, visited, cancellationToken, onFolderRefreshed, readOnly: !rebuildSerials);
            }

            if (_mappings.ContainsKey(TrashFolderId))
            {
                await RefreshMappedTreeAsync(TrashFolderId, TrashPath, visited, cancellationToken, onFolderRefreshed, readOnly: !rebuildSerials);
            }

            if (rebuildSerials)
            {
                var metadataEntries = await ReadStandaloneMetadataEntriesAsync(cancellationToken);
                await RebuildSynchronizedSerialsAsync(metadataEntries, cancellationToken);
                await RebuildFavoritesSerialAsync(metadataEntries, cancellationToken);
            }
        }
        finally
        {
            _serverIndexRefreshGate.Release();
        }
    }

    public async Task<AppEntry> LoadFileDetailsAsync(AppEntry entry, CancellationToken cancellationToken = default,
        bool forceRefresh = false, bool cacheDetails = true, bool checkingUploadDuplicate = false)
    {
        if (entry.Type != "file" || (!forceRefresh && entry.LogicalChunkCount > 0) ||
            string.IsNullOrWhiteSpace(entry.MetadataMessageId))
        {
            return entry;
        }

        if (!forceRefresh && !string.IsNullOrEmpty(entry.Encryption?.Salt))
        {
            var known = _store.LoadCachedFileEntry(NormalizeFolderId(entry.ParentFolderId), entry.MetadataMessageId);
            if (known != null && known.FileId == entry.FileId && known.ThreadId == entry.ThreadId &&
                known.Encryption?.Salt == entry.Encryption.Salt && known.PreviewMessageId == entry.PreviewMessageId &&
                known.LogicalChunkCount > 0)
            { known.Path = entry.Path; return known; }
        }
        var channels = new List<string>();
        if (_mappings.TryGetValue(NormalizeFolderId(entry.ParentFolderId), out var mapping) &&
            !channels.Contains(mapping.ThreadId, StringComparer.Ordinal))
        {
            channels.Add(mapping.ThreadId);
        }
        if (!channels.Contains(_settings.NamesChannelId, StringComparer.Ordinal)) channels.Add(_settings.NamesChannelId);

        foreach (var channelId in channels.Where(id => !string.IsNullOrWhiteSpace(id)))
        {
            try
            {
                var message = await _discord.GetMessageAsync(channelId, entry.MetadataMessageId, cancellationToken);
                var envelope = await _metadata.ReadEnvelopeAsync(message, cancellationToken);
                var detailed = envelope == null ? null : _metadata.ToAppEntry(envelope);
                if (detailed?.Type == "file" &&
                    detailed.FileId.Equals(entry.FileId, StringComparison.OrdinalIgnoreCase) &&
                    (checkingUploadDuplicate
                        ? NormalizeFolderId(detailed.ParentFolderId) == NormalizeFolderId(entry.ParentFolderId)
                        : detailed.ThreadId.Equals(entry.ThreadId, StringComparison.Ordinal)))
                {
                    detailed.Path = entry.Path;
                    detailed.ParentFolderId = entry.ParentFolderId;
                    if (cacheDetails)
                    {
                        _store.CacheFileDetails(detailed);
                    }
                    return detailed;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (MetadataCodecException) { throw; }
            catch (DiscordApiException ex) when ((int)ex.StatusCode == 404) { }
            catch (Exception ex)
            {
                AppLogger.Error("Registry.LoadFileDetails", ex, entry.MetadataMessageId);
            }
        }

        if (forceRefresh)
            throw new InvalidDataException("Não foi possível ler os metadados atuais do arquivo no servidor.");
        return entry;
    }

    internal async Task<List<AppEntry>> LoadSynchronizedDevicesFromSerialAsync(
        CancellationToken cancellationToken,
        bool forceRefresh = false,
        bool allowMetadataFallback = true)
    {
        var serial = await _serials.LoadStandaloneSerialAsync(
            SynchronizedRootFolderId,
            FolderSerialKind.Folder,
            cancellationToken,
            forceRefresh);
        if (serial == null && _mappings.TryGetValue(SynchronizedRootFolderId, out var mapping))
        {
            serial = await _serials.LoadFolderAsync(mapping, cancellationToken);
        }

        if (serial == null)
        {
            if (!allowMetadataFallback)
                return _store.LoadCachedEntriesForFolder(SynchronizedRootFolderId).Where(entry => entry.Type == "folder").ToList();
            if (!_mappings.TryGetValue(SynchronizedRootFolderId, out var folderMapping))
            {
                return [];
            }

            var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
            var messages = await _discord.GetMessagesInParallelAsync(
                folderMapping.ThreadId, workers, cancellationToken);
            var envelopes = await _metadata.ReadEnvelopesInParallelAsync(messages, workers, cancellationToken);
            return _metadata.ToFolderEntries(
                    envelopes, SynchronizedRootFolderId, SynchronizedRootPath, MappingSnapshot())
                .Where(entry => entry.Type == "folder")
                .ToList();
        }

        return _serials.MaterializeEntries(
                serial,
                _store.LoadCachedEntriesForFolder(SynchronizedRootFolderId),
                SynchronizedRootPath,
                MappingSnapshot())
            .Where(entry => entry.Type == "folder")
            .ToList();
    }

    private async Task<IReadOnlyList<AppEntry>> ReadStandaloneMetadataEntriesAsync(
        CancellationToken cancellationToken)
    {
        var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
        var messages = await _discord.GetMessagesInParallelAsync(
            _settings.NamesChannelId,
            workers,
            cancellationToken);
        var envelopes = await _metadata.ReadEnvelopesInParallelAsync(messages, workers, cancellationToken);
        return envelopes
            .Select(_metadata.ToAppEntry)
            .Where(entry => entry != null)
            .Cast<AppEntry>()
            .GroupBy(EntryIdentity, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(entry => Snowflake(entry.MetadataMessageId))
                .First())
            .ToList();
    }

    private async Task<List<AppEntry>?> RebuildSynchronizedSerialsAsync(
        IReadOnlyList<AppEntry> metadataEntries,
        CancellationToken cancellationToken)
    {
        var directChildrenExist = metadataEntries.Any(entry =>
            NormalizeFolderId(entry.ParentFolderId)
                .Equals(SynchronizedRootFolderId, StringComparison.OrdinalIgnoreCase));
        if (!directChildrenExist)
        {
            return null;
        }

        var byParent = metadataEntries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ParentFolderId))
            .GroupBy(entry => NormalizeFolderId(entry.ParentFolderId), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        var foldersById = metadataEntries
            .Where(entry => entry.Type == "folder" && !string.IsNullOrWhiteSpace(entry.FolderId))
            .GroupBy(entry => entry.FolderId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string FolderId, string Path)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        queue.Enqueue((SynchronizedRootFolderId, SynchronizedRootPath));
        List<AppEntry> devices = [];

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            if (!visited.Add(current.FolderId))
            {
                continue;
            }

            var children = byParent.TryGetValue(current.FolderId, out var found)
                ? found
                : [];
            if (_mappings.TryGetValue(current.FolderId, out var indexed))
            {
                var indexedMessages = await _discord.GetMessagesInParallelAsync(indexed.ThreadId, _settings.SearchWorkers, cancellationToken);
                var indexedMetadata = await _metadata.ReadEnvelopesInParallelAsync(indexedMessages, _settings.SearchWorkers, cancellationToken);
                children = children.Concat(_metadata.ToFolderEntries(indexedMetadata, current.FolderId, current.Path, MappingSnapshot()))
                    .GroupBy(EntryIdentity, StringComparer.OrdinalIgnoreCase).Select(group => group.Last()).ToList();
            }
            foreach (var child in children)
            {
                child.Path = current.Path;
                child.ParentFolderId = current.FolderId;
                child.Normalize();
            }

            _store.CacheFolderEntries(current.FolderId, children);
            RecordDescriptors(children);
            var descriptor = foldersById.GetValueOrDefault(current.FolderId);
            var parentFolderId = descriptor == null
                ? RootFolderId
                : NormalizeFolderId(descriptor.ParentFolderId);
            var folderName = descriptor?.Name ?? current.FolderId;
            var serial = _serials.BuildFolderSerial(
                current.FolderId,
                parentFolderId,
                folderName,
                children,
                MappingSnapshot());
            if (_mappings.ContainsKey(current.FolderId))
            {
                await SynchronizeFolderSerialAsync(current.FolderId, current.Path, children, cancellationToken);
            }
            else
            {
                await _serials.SaveStandaloneSerialAsync(serial, cancellationToken);
            }

            if (current.FolderId.Equals(SynchronizedRootFolderId, StringComparison.OrdinalIgnoreCase))
            {
                devices = children.Where(entry => entry.Type == "folder").ToList();
            }

            foreach (var folder in children.Where(entry =>
                         entry.Type == "folder" && !string.IsNullOrWhiteSpace(entry.FolderId)))
            {
                queue.Enqueue((folder.FolderId, PathRules.ChildPath(folder)));
            }
        }

        return devices;
    }

    private async Task RefreshMappedTreeAsync(
        string folderId,
        string folderPath,
        HashSet<string> visited,
        CancellationToken cancellationToken,
        Func<string, IReadOnlyList<AppEntry>, Task>? onFolderRefreshed = null,
        bool readOnly = false)
    {
        if (!visited.Add(folderId))
        {
            return;
        }

        if (readOnly && !_mappings.ContainsKey(folderId)) return;
        var entries = readOnly
            ? await RefreshFolderCoreAsync(folderId, folderPath, cancellationToken, readOnly: true)
            : await RefreshFolderAsync(folderId, folderPath, cancellationToken);
        if (onFolderRefreshed != null)
        {
            await onFolderRefreshed(folderId, entries);
        }
        foreach (var folder in entries.Where(entry =>
                     entry.Type == "folder" &&
                     !string.IsNullOrWhiteSpace(entry.FolderId) &&
                     _mappings.ContainsKey(entry.FolderId)))
        {
            await RefreshMappedTreeAsync(
                folder.FolderId,
                PathRules.ChildPath(folder),
                visited,
                cancellationToken,
                onFolderRefreshed,
                readOnly);
        }
    }

    public async Task SetFavoriteAsync(
        AppEntry entry,
        bool favorite,
        CancellationToken cancellationToken = default)
    {
        var parentFolderId = NormalizeFolderId(entry.ParentFolderId);
        if (string.IsNullOrWhiteSpace(entry.MetadataMessageId))
        {
            throw new InvalidOperationException("O item não possui mensagem de metadados.");
        }

        MetadataEnvelope? envelope = null;
        try
        {
            var message = await _discord.GetMessageAsync(
                _settings.NamesChannelId,
                entry.MetadataMessageId,
                cancellationToken);
            envelope = await _metadata.ReadEnvelopeAsync(message, cancellationToken);
        }
        catch (DiscordApiException ex) when ((int)ex.StatusCode == 404)
        {
            // Desktop-native entries keep metadata in the parent folder index.
        }

        var authoritative = envelope == null ? null : _metadata.ToAppEntry(envelope);
        if (authoritative != null && SameEntryIdentity(authoritative, entry))
        {
            authoritative.Path = entry.Path;
            authoritative.Favorite = favorite;
            await _metadata.UpsertEntryAsync(
                _discord,
                _settings.NamesChannelId,
                authoritative,
                cancellationToken);
            CopyEntryState(authoritative, entry);
            await UpdateStandaloneFavoriteAsync(entry, cancellationToken);
            return;
        }

        if (_mappings.ContainsKey(parentFolderId))
        {
            if (entry.Type == "file")
            {
                var detailed = await LoadFileDetailsAsync(entry, cancellationToken, forceRefresh: true);
                CopyEntryState(detailed, entry);
            }
            entry.Favorite = favorite;
            await UpdateEntryAsync(entry, cancellationToken);
            return;
        }

        throw new InvalidOperationException("Os metadados do item não puderam ser carregados.");
    }

    private async Task UpdateStandaloneFavoriteAsync(AppEntry entry, CancellationToken cancellationToken)
    {
        var parentFolderId = NormalizeFolderId(entry.ParentFolderId);
        var parent = await _serials.LoadStandaloneSerialAsync(
            parentFolderId,
            FolderSerialKind.Folder,
            cancellationToken);
        if (parent != null)
        {
            var id = entry.Type == "folder" ? entry.FolderId : entry.FileId;
            var entryFound = false;
            var children = parent.Children
                .Select(child =>
                {
                    if (!child.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    {
                        return child;
                    }

                    entryFound = true;
                    return CopySerialEntry(child, entry);
                })
                .ToList();
            if (!entryFound)
            {
                children.Add(_serials.BuildFolderSerial(
                    parentFolderId,
                    parent.FolderName,
                    parent.ParentFolderId,
                    [entry],
                    MappingSnapshot()).Children.Single());
            }
            if (_mappings.ContainsKey(parentFolderId))
            {
                var path = ResolveKnownFolderPath(parentFolderId);
                var updatedEntries = _serials.MaterializeEntries(
                    CopySerial(parent, children),
                    _store.LoadCachedEntriesForFolder(parentFolderId),
                    path,
                    MappingSnapshot()).ToList();
                await _entryMutationGate.WaitAsync(cancellationToken);
                try
                {
                    if (_store.HasPendingFolderSerial(parentFolderId))
                        updatedEntries = _store.LoadCachedEntriesForFolder(parentFolderId);
                    ReplaceEntry(updatedEntries, entry);
                    _store.CacheFolderEntries(parentFolderId, updatedEntries, serialChanged: true);
                }
                finally { _entryMutationGate.Release(); }
                await SynchronizeFolderSerialAsync(parentFolderId, path, updatedEntries, cancellationToken);
            }
            else
            {
                await _serials.SaveStandaloneSerialAsync(CopySerial(parent, children), cancellationToken);
            }
        }

        var favorites = await _serials.LoadStandaloneSerialAsync(
            SerialIndexService.FavoritesSerialId,
            FolderSerialKind.Favorites,
            cancellationToken);
        var current = favorites?.Children.ToList() ?? [];
        var entryId = entry.Type == "folder" ? entry.FolderId : entry.FileId;
        current.RemoveAll(child => child.Id.Equals(entryId, StringComparison.OrdinalIgnoreCase));
        if (entry.Favorite)
        {
            var single = _serials.BuildFolderSerial(
                parentFolderId,
                parentFolderId,
                parentFolderId,
                [entry],
                MappingSnapshot());
            current.Add(single.Children.Single());
        }

        var materialized = current.Select(child => new AppEntry
        {
            Name = child.Name,
            ThreadId = child.ThreadId,
            UploadedAt = child.UploadedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            MetadataMessageId = child.NamesMessageId,
            FileId = child.IsFolder ? "" : child.Id,
            FolderId = child.IsFolder ? child.Id : "",
            ParentFolderId = child.ParentFolderId,
            FolderColor = child.FolderColor,
            DeviceType = child.DeviceType,
            Favorite = true,
            Type = child.IsFolder ? "folder" : "file",
            MimeType = child.MimeType,
            PreviewMessageId = child.PreviewMessageId,
            Encryption = child.Encryption?.Clone()
        }).ToList();
        var built = _serials.BuildFolderSerial(
            SerialIndexService.FavoritesSerialId,
            RootFolderId,
            SerialIndexService.FavoritesSerialId,
            materialized,
            MappingSnapshot());
        await PublishFavoritesSerialAsync(new FolderSerial
        {
            FolderId = built.FolderId,
            ParentFolderId = built.ParentFolderId,
            FolderName = built.FolderName,
            GeneratedAt = built.GeneratedAt,
            Aggregate = built.Aggregate,
            Children = built.Children,
            Kind = FolderSerialKind.Favorites
        }, cancellationToken);
    }

    public Task<List<AppEntry>> RefreshFolderAsync(
        string folderId,
        string folderPath,
        CancellationToken cancellationToken = default)
    {
        var normalizedFolderId = NormalizeFolderId(folderId);
        if (_publishingLibraryFolders.ContainsKey(normalizedFolderId))
            return LoadCachedFolderAsync(normalizedFolderId, folderPath, cancellationToken);
        return _folderRefreshes.GetOrAdd(
            normalizedFolderId,
            _ => RefreshFolderCoreAsync(normalizedFolderId, folderPath, cancellationToken));
    }

    public async Task<string?> ResolveFolderIdByPathAsync(
        string folderPath,
        CancellationToken cancellationToken = default)
    {
        var normalizedPath = PathRules.Normalize(folderPath);
        if (normalizedPath == "/")
        {
            return RootFolderId;
        }

        var currentFolderId = RootFolderId;
        var currentPath = "/";
        foreach (var segment in normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var entries = await LoadCachedFolderAsync(currentFolderId, currentPath, cancellationToken);
            var folder = entries
                .Where(entry => entry.Type == "folder" &&
                                entry.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                .OrderBy(entry => entry.MetadataMessageId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (folder == null || string.IsNullOrWhiteSpace(folder.FolderId))
            {
                entries = await RefreshFolderAsync(currentFolderId, currentPath, cancellationToken);
                folder = entries
                    .Where(entry => entry.Type == "folder" &&
                                    entry.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(entry => entry.MetadataMessageId, StringComparer.Ordinal)
                    .FirstOrDefault();
            }

            if (folder == null || string.IsNullOrWhiteSpace(folder.FolderId))
            {
                return null;
            }

            currentFolderId = folder.FolderId;
            currentPath = PathRules.ChildPath(folder);
        }

        return currentFolderId;
    }

    public async Task<long?> GetFolderFileCountAsync(
        string folderId,
        CancellationToken cancellationToken = default)
    {
        var normalizedFolderId = NormalizeFolderId(folderId);
        if (_folderFileCounts.TryGetValue(normalizedFolderId, out var cached))
        {
            return cached;
        }

        var count = await CountFolderFilesAsync(
            normalizedFolderId,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            cancellationToken);
        if (count.HasValue)
        {
            _folderFileCounts[normalizedFolderId] = count.Value;
        }

        return count;
    }

    public async Task<LibraryStatistics?> GetCachedLibraryStatisticsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await ReadLibraryTotalsAsync(RootFolderId, cancellationToken, cachedOnly: true);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { AppLogger.Error("Registry.CachedStatistics", ex); return null; }
    }

    public async Task<LibraryStatistics?> GetLibraryStatisticsAsync(
        string folderId,
        CancellationToken cancellationToken = default)
    {
        var normalizedFolderId = NormalizeFolderId(folderId);
        if (_libraryStatistics.TryGetValue(normalizedFolderId, out var cached))
        {
            return cached;
        }

        var statistics = await ReadLibraryTotalsAsync(normalizedFolderId, cancellationToken);
        if (statistics != null)
        {
            _folderFileCounts[normalizedFolderId] = statistics.FileCount;
            _libraryStatistics[normalizedFolderId] = statistics;
        }

        return statistics;
    }

    public async Task RefreshMappingsAsync(CancellationToken cancellationToken = default)
    {
        await _mappingRefreshGate.WaitAsync(cancellationToken);
        try
        {
            var before = _mappings.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
            var messages = await _discord.GetMessagesInParallelAsync(
                _settings.NamesChannelId,
                workers,
                cancellationToken);
            var mappings = await _metadata.ReadFolderIndexMappingsInParallelAsync(messages, workers, cancellationToken);
            var canonical = mappings
                .Where(mapping => !string.IsNullOrWhiteSpace(mapping.FolderId) && !string.IsNullOrWhiteSpace(mapping.ThreadId))
                .GroupBy(mapping => mapping.FolderId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group
                    .OrderByDescending(mapping => Snowflake(mapping.NamesMessageId))
                    .First())
                .ToList();

            if (canonical.Count == 0 && before.Count > 0)
            {
                throw new InvalidOperationException("A leitura dos mappings retornou vazia; o índice local foi preservado.");
            }
            foreach (var mapping in canonical)
            {
                if (before.TryGetValue(mapping.FolderId, out var previous) &&
                    _mappings.TryGetValue(mapping.FolderId, out var current) && current == previous &&
                    (previous.SerialMessageId != mapping.SerialMessageId || previous.SerialSha256 != mapping.SerialSha256))
                    _serials.ForgetCachedValidation(mapping.FolderId);
            }
            var currentIds = canonical.Select(mapping => mapping.FolderId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (_mappingPublicationSync)
            {
                // A remote snapshot cannot replace or remove a mapping published after its read began.
                foreach (var mapping in canonical)
                    if (before.TryGetValue(mapping.FolderId, out var previous))
                        _mappings.TryUpdate(mapping.FolderId, mapping, previous);
                    else _mappings.TryAdd(mapping.FolderId, mapping);
                foreach (var previous in before.Where(pair => !currentIds.Contains(pair.Key)))
                    ((ICollection<KeyValuePair<string, FolderIndexMapping>>)_mappings).Remove(previous);
                _store.ReplaceFolderIndexMappings(_mappings.Values.ToList());
            }
            _mappingsRefreshed = true;
            _folderFileCounts.Clear();
            _libraryStatistics.Clear();
        }
        finally
        {
            _mappingRefreshGate.Release();
        }
    }

    public async Task<int> ArchiveActiveFolderThreadsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DiscordChannelDto> active;
        try
        {
            active = await _discord.GetActiveThreadsAsync(_settings.FoldersForumId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Registry.ArchiveActiveFolderThreads", ex, _settings.FoldersForumId);
            return 0;
        }

        var targets = active
            .Where(thread => !string.IsNullOrWhiteSpace(thread.Id))
            .ToList();
        if (targets.Count == 0)
        {
            return 0;
        }

        var archived = 0;
        var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = workers
            },
            async (thread, token) =>
            {
                if (await ArchiveFolderThreadAsync(thread.Id, token))
                {
                    Interlocked.Increment(ref archived);
                }
            });
        return archived;
    }

    public async Task<List<AppEntry>> LoadFolderTreeAsync(
        AppEntry folder,
        bool allowOrphanThread = false,
        CancellationToken cancellationToken = default,
        Action<AppEntry, string>? onVerifiedEntry = null)
    {
        if (folder.Type != "folder" || string.IsNullOrWhiteSpace(folder.FolderId))
        {
            return [];
        }

        var result = new List<AppEntry>();
        async Task VisitAsync(AppEntry current)
        {
            var path = PathRules.ChildPath(current);
            var children = await LoadFolderTreeChildrenAsync(current, path, allowOrphanThread, cancellationToken, onVerifiedEntry);
            foreach (var child in children)
            {
                result.Add(child);
            }

            foreach (var child in children.Where(child => child.Type == "folder" && !string.IsNullOrWhiteSpace(child.FolderId)))
            {
                await VisitAsync(child);
            }
        }

        await VisitAsync(folder);
        return result;
    }

    private async Task<List<AppEntry>> LoadFolderTreeChildrenAsync(
        AppEntry folder,
        string folderPath,
        bool allowOrphanThread,
        CancellationToken cancellationToken,
        Action<AppEntry, string>? onVerifiedEntry)
    {
        try
        {
            await GetMappingAsync(folder.FolderId, cancellationToken);
            return onVerifiedEntry == null ? await RefreshFolderAsync(folder.FolderId, folderPath, cancellationToken) :
                await RefreshFolderCoreAsync(folder.FolderId, folderPath, cancellationToken, readOnly: true, onVerifiedEntry);
        }
        catch (InvalidOperationException ex) when (
            allowOrphanThread &&
            TryGetFolderIndexThreadId(folder, out var threadId))
        {
            // A folder metadata still carries its index thread when its names mapping was lost.
            // Use that thread only for deletion so the visible orphan can be removed safely.
            AppLogger.Error("Registry.DeleteOrphanFolder", ex, folder.FolderId);
            var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
            var messages = await _discord.GetMessagesInParallelAsync(threadId, workers, cancellationToken);
            var envelopes = await _metadata.ReadEnvelopesInParallelAsync(messages, workers, cancellationToken);
            var entries = _metadata.ToFolderEntries(envelopes, folder.FolderId, folderPath, MappingSnapshot());
            NormalizeFolderEntries(entries, folder.FolderId, folderPath);
            RecordDescriptors(entries);
            _store.CacheFolderEntries(folder.FolderId, entries);
            return entries;
        }
    }

    public Task<string> AddEntryAsync(
        AppEntry entry,
        CancellationToken cancellationToken = default,
        Func<TimeSpan, Task>? onRateLimitWait = null,
        bool synchronizeSerials = true,
        bool uploadFolder = false) =>
        PublishEntryAsync(entry, cancellationToken, onRateLimitWait, synchronizeSerials, uploadFolder);

    internal async Task<AppEntry> AddNewUploadEntryAsync(AppEntry entry, CancellationToken token,
        Func<TimeSpan, Task>? onRateLimitWait, ulong? previousPayloadId = null, string? knownMetadataId = null)
    {
        if (entry.Type != "file" ||
            !Guid.TryParseExact(entry.FileId, "N", out _) || !Guid.TryParseExact(entry.VersionId, "N", out _) ||
            !string.IsNullOrEmpty(entry.MetadataMessageId) || entry.Versions.Count > 0 || Volatile.Read(ref _uploadIndexBatches) == 0)
            throw new InvalidOperationException("A publicação inicial exige uma identidade de envio nova.");
        await using var priority = SharedStorage.PrioritizeMutations();
        return await AddUploadFileEntryAsync(entry, token, onRateLimitWait, initialUpload: true,
            previousPayloadId, knownMetadataId);
    }

    private async Task<string> PublishEntryAsync(AppEntry entry, CancellationToken cancellationToken,
        Func<TimeSpan, Task>? onRateLimitWait, bool synchronizeSerials, bool uploadFolder)
    {
        await using var priority = SharedStorage.PrioritizeMutations();
        await using var mutation = await SharedStorage.AcquireMetadataMutationAsync(entry, cancellationToken);
        string messageId;
        if (entry.Type == "file" && !synchronizeSerials && Volatile.Read(ref _uploadIndexBatches) > 0)
        {
            messageId = (await AddUploadFileEntryAsync(entry, cancellationToken, onRateLimitWait)).MetadataMessageId;
        }
        else
        {
            await _entryMutationGate.WaitAsync(cancellationToken);
            try { messageId = await AddEntryCoreAsync(entry, cancellationToken, onRateLimitWait, synchronizeSerials, uploadFolder: uploadFolder); }
            finally { _entryMutationGate.Release(); }
        }
        if (entry.Type == "file")
            await SharedStorage.PublishFileReferenceAsync(entry, (await GetMappingAsync(NormalizeFolderId(entry.ParentFolderId), cancellationToken)).ThreadId, cancellationToken);
        return messageId;
    }

    public async Task SynchronizeFolderSerialsAsync(
        IEnumerable<string?> folderIds,
        CancellationToken cancellationToken = default,
        bool uploadOnly = false)
    {
        var distinctFolderIds = folderIds
            .Select(NormalizeFolderId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var folderId in distinctFolderIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_mappings.ContainsKey(folderId))
            {
                _deferredFolderSerials.TryRemove(folderId, out _);
                continue;
            }

            try
            {
                var descriptor = ResolveFolderDescriptor(folderId, "/");
                var entries = _store.LoadCachedEntriesForFolder(folderId);
                await SynchronizeFolderSerialAsync(folderId, descriptor.Path, entries, cancellationToken, uploadOnly: uploadOnly);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (MetadataCodecException) { throw; }
            catch (Exception ex)
            {
                AppLogger.Error("Registry.BatchSerial", ex, folderId);
            }
            finally
            {
                if (!_store.HasPendingFolderSerial(folderId)) _deferredFolderSerials.TryRemove(folderId, out _);
            }
        }
    }

    public async Task CleanupSupersededRemoteSerialsAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _remoteSerialCleanupStarted, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await SharedStorage.ReconcileAsync(cancellationToken);
            await _serials.CleanupSupersededRemoteSerialsAsync(
                MappingSnapshot(),
                _settings.SearchWorkers,
                DeleteSupersededSerialIfCurrentAsync,
                cancellationToken);
        }
        catch
        {
            Volatile.Write(ref _remoteSerialCleanupStarted, 0);
            throw;
        }
    }

    private async Task<string> AddEntryCoreAsync(
        AppEntry entry,
        CancellationToken cancellationToken,
        Func<TimeSpan, Task>? onRateLimitWait,
        bool synchronizeSerials,
        FolderCreationCheckpoint? creation = null,
        bool recoveringCreation = false,
        Action? checkpoint = null,
        bool uploadFolder = false)
    {
        entry.Normalize();
        var parentFolderId = NormalizeFolderId(entry.ParentFolderId);
        entry.ParentFolderId = parentFolderId;
        var parent = uploadFolder ? GetCachedUploadMapping(parentFolderId) : await GetMappingAsync(parentFolderId, cancellationToken);
        await VerifyFolderDestinationAsync(parent, parentFolderId, cancellationToken, uploadFolder);
        await using var parentWrite = !synchronizeSerials && _uploadIndexBatches > 0
            ? null : await _discord.AcquireThreadWriteAsync(parent.ThreadId, cancellationToken);
        await OpenEntryIndexAsync(parent.ThreadId, synchronizeSerials, cancellationToken, onRateLimitWait);
        if (entry.Type == "folder")
        {
            var existing = creation == null
                ? await FindExistingFolderAsync(entry, parentFolderId, cancellationToken, uploadFolder)
                : await FindQueuedFolderAsync(entry, parent, cancellationToken);
            if (existing != null)
            {
                var existingMapping = uploadFolder ? GetCachedUploadMapping(existing.FolderId)
                    : await GetMappingAsync(existing.FolderId, cancellationToken);
                entry.FolderId = existing.FolderId;
                entry.ThreadId = existingMapping.ThreadId;
                entry.MetadataMessageId = existing.MetadataMessageId;
                entry.UploadedAt = existing.UploadedAt;
                entry.Path = existing.Path;
                entry.ParentFolderId = existing.ParentFolderId;
                entry.FolderColor = existing.FolderColor;
                return entry.MetadataMessageId;
            }

            if (recoveringCreation && !_mappings.ContainsKey(entry.FolderId))
                creation!.ThreadId = await RecoverFolderIndexThreadAsync(entry, creation, cancellationToken);
            var created = await EnsureFolderIndexAsync(entry, cancellationToken, synchronizeSerials, creation, checkpoint);
            entry.ThreadId = created.ThreadId;
        }

        try
        {
            await SendFolderEntryAsync(parent, entry, cancellationToken, onRateLimitWait,
                replayUnknownResult: creation == null, uploadOnly: uploadFolder);
            var siblings = _store.LoadCachedEntriesForFolder(parentFolderId);
            ReplaceEntry(siblings, entry);
            _store.CacheFolderEntries(parentFolderId, siblings, serialChanged: true);
            RecordDescriptors(siblings);
            if (synchronizeSerials)
            {
                await SynchronizeFolderSerialAsync(parentFolderId, entry.Path, siblings, cancellationToken);
                if (entry.Type == "folder" && string.IsNullOrWhiteSpace(_mappings[entry.FolderId].SerialMessageId))
                {
                    await SynchronizeFolderSerialAsync(entry.FolderId, PathRules.ChildPath(entry), [], cancellationToken);
                }
            }
        }
        finally
        {
            await ArchiveFolderThreadAsync(parent.ThreadId, cancellationToken);
        }

        return entry.MetadataMessageId;
    }

    private async Task<AppEntry?> FindExistingFolderAsync(
        AppEntry folder,
        string parentFolderId,
        CancellationToken cancellationToken,
        bool uploadFolder)
    {
        var cached = _store.LoadCachedEntriesForFolder(parentFolderId);
        var cachedExisting = cached.FirstOrDefault(candidate => IsSameFolderIdentity(candidate, folder));
        if (cachedExisting != null) return cachedExisting;
        if (uploadFolder || _deferredFolderSerials.ContainsKey(parentFolderId))
        {
            // A pending write can coexist with a partially populated local folder.
            var serial = await _serials.LoadCachedFolderAsync(parentFolderId, cancellationToken);
            var child = serial?.Children.FirstOrDefault(item => item.IsFolder &&
                item.Name.Equals(folder.Name, StringComparison.OrdinalIgnoreCase));
            if (child == null || cached.Any(item => item.FolderId == child.Id)) return null;
            return _serials.MaterializeEntries(serial!, cached, folder.Path, MappingSnapshot())
                .FirstOrDefault(item => item.FolderId == child.Id);
        }

        var siblings = await RefreshFolderAsync(parentFolderId, folder.Path, cancellationToken);
        return siblings.FirstOrDefault(candidate => IsSameFolderIdentity(candidate, folder));
    }

    public async Task UpdateEntryAsync(
        AppEntry entry,
        CancellationToken cancellationToken = default,
        Func<TimeSpan, Task>? onRateLimitWait = null,
        FileMetadata? expectedPayload = null,
        string? pendingOperation = null,
        bool uploadPublication = false)
    {
        await using var priority = SharedStorage.PrioritizeMutations();
        if (entry.Type == "file" && entry.LogicalChunkCount == 0)
        {
            var details = await LoadFileDetailsAsync(entry, cancellationToken);
            CopyFilePayload(details, entry);
        }
        entry.Normalize();
        await using var mutation = await SharedStorage.AcquireMetadataMutationAsync(entry, cancellationToken, pendingOperation, uploadPublication);
        var alreadyPublished = false;
        if (uploadPublication)
        {
            var previous = _metadata.ToAppEntry(new MetadataEnvelope(entry.MetadataMessageId, expectedPayload!))!;
            previous.Path = entry.Path;
            var current = await LoadFileDetailsAsync(previous, cancellationToken, forceRefresh: true,
                cacheDetails: false, checkingUploadDuplicate: true);
            alreadyPublished = current.VersionId == entry.VersionId;
            if (!alreadyPublished)
            {
                if (current.VersionId != previous.VersionId || current.BatchId != previous.BatchId ||
                    current.ThreadId != previous.ThreadId || current.LogicalChunkCount != previous.LogicalChunkCount)
                    throw new SharedStorageManager.MetadataMutationConflictException();
                FileVersioning.PreservePrevious(current, entry, entry.VersionUploadedAt);
            }
            else
            {
                CopyEntryState(current, entry);
                entry.Trash = current.Trash;
                entry.Sync = current.Sync;
            }
        }
        else if (entry.Type == "file" && (entry.Storage?.Shared == true || expectedPayload?.Storage?.Shared == true))
        {
            var basis = expectedPayload == null ? entry : _metadata.ToAppEntry(new MetadataEnvelope(entry.MetadataMessageId, expectedPayload))!;
            basis.Path = entry.Path;
            var current = await LoadFileDetailsAsync(basis, cancellationToken, forceRefresh: true);
            if (expectedPayload == null) CopyFilePayload(current, entry);
            else
            {
                if (current.VersionId != (expectedPayload.VersionId ?? "") || current.BatchId != expectedPayload.BatchId)
                    throw new IOException("O conteúdo remoto mudou antes da publicação. As versões existentes foram preservadas.");
                entry.Favorite = current.Favorite;
                if (entry.Sync?.RevisionId == current.Sync?.RevisionId)
                { entry.Name = current.Name; entry.Trash = current.Trash; entry.Sync = current.Sync; }
            }
        }
        var parentFolderId = NormalizeFolderId(entry.ParentFolderId);
        entry.ParentFolderId = parentFolderId;
        var parent = uploadPublication ? GetCachedUploadMapping(parentFolderId) : await GetMappingAsync(parentFolderId, cancellationToken);
        if (!alreadyPublished) await _discord.UnarchiveThreadAsync(parent.ThreadId, cancellationToken, onRateLimitWait);
        try
        {
            if (!alreadyPublished) await UpsertFolderEntryAsync(parent, entry, cancellationToken, onRateLimitWait, uploadPublication);
            List<AppEntry> siblings;
            await _entryMutationGate.WaitAsync(cancellationToken);
            try
            {
                siblings = _store.LoadCachedEntriesForFolder(parentFolderId);
                ReplaceEntry(siblings, entry);
                _store.CacheFolderEntries(parentFolderId, siblings, serialChanged: true);
                if (entry.Type == "folder" && _mappings.ContainsKey(entry.FolderId))
                    _store.MarkFolderSerialPending(entry.FolderId);
                RecordDescriptors(siblings);
            }
            finally { _entryMutationGate.Release(); }
            await SynchronizeFolderSerialAsync(parentFolderId, entry.Path, siblings, cancellationToken, uploadOnly: uploadPublication);

            if (entry.Type == "folder")
            {
                var mapping = await GetMappingAsync(entry.FolderId, cancellationToken);
                await RenameVerifiedIndexAsync(mapping, entry.Name, cancellationToken, onRateLimitWait);
                var children = _store.LoadCachedEntriesForFolder(entry.FolderId);
                await SynchronizeFolderSerialAsync(entry.FolderId, PathRules.ChildPath(entry), children, cancellationToken);
            }
        }
        finally
        {
            if (!alreadyPublished) await ArchiveFolderThreadAsync(parent.ThreadId, cancellationToken);
        }

        if (entry.Type == "file" && expectedPayload != null)
            await SharedStorage.PublishFileReferenceAsync(entry, parent.ThreadId, cancellationToken);
        if (!uploadPublication) await RebuildFavoritesSerialAsync(cancellationToken);
        else if (entry.Favorite) await UpdateUploadedFavoriteAsync(entry, cancellationToken);
        mutation?.MarkApplied();
    }

    public async Task MoveEntryAsync(
        AppEntry entry,
        string targetFolderId,
        string targetPath,
        CancellationToken cancellationToken = default,
        Func<TimeSpan, Task>? onRateLimitWait = null,
        bool synchronizeSerials = true)
    {
        if (entry.Type == "file")
        {
            var details = await LoadFileDetailsAsync(entry, cancellationToken, forceRefresh: true);
            CopyFilePayload(details, entry);
        }
        entry.ModifiedAt = TransferState.Now();
        entry.Normalize();
        var sourceFolderId = NormalizeFolderId(entry.ParentFolderId);
        var destinationFolderId = NormalizeFolderId(targetFolderId);
        if (sourceFolderId.Equals(destinationFolderId, StringComparison.OrdinalIgnoreCase))
        {
            entry.Path = PathRules.Normalize(targetPath);
            await UpdateEntryAsync(entry, cancellationToken, onRateLimitWait);
            return;
        }
        await using var mutation = await SharedStorage.AcquireMetadataMutationAsync(entry, cancellationToken);
        if (entry.Type == "file" && entry.Storage?.Shared == true)
            CopyFilePayload(await LoadFileDetailsAsync(entry, cancellationToken, forceRefresh: true), entry);

        var source = await GetMappingAsync(sourceFolderId, cancellationToken);
        await _discord.UnarchiveThreadAsync(source.ThreadId, cancellationToken, onRateLimitWait);
        try
        {
            await _metadata.DeleteEntryAsync(_discord, source.ThreadId, entry, cancellationToken);
            var sourceChildren = _store.LoadCachedEntriesForFolder(sourceFolderId);
            RemoveEntry(sourceChildren, entry);
            _store.CacheFolderEntries(sourceFolderId, sourceChildren, serialChanged: true);
            if (synchronizeSerials)
            {
                await SynchronizeFolderSerialAsync(sourceFolderId, entry.Path, sourceChildren, cancellationToken);
            }
        }
        finally
        {
            await ArchiveFolderThreadAsync(source.ThreadId, cancellationToken);
        }

        entry.ParentFolderId = destinationFolderId;
        entry.Path = PathRules.Normalize(targetPath);
        entry.MetadataMessageId = "";
        var destination = await GetMappingAsync(destinationFolderId, cancellationToken);
        await _discord.UnarchiveThreadAsync(destination.ThreadId, cancellationToken, onRateLimitWait);
        try
        {
            await SendFolderEntryAsync(destination, entry, cancellationToken, onRateLimitWait);
            var destinationChildren = _store.LoadCachedEntriesForFolder(destinationFolderId);
            ReplaceEntry(destinationChildren, entry);
            _store.CacheFolderEntries(destinationFolderId, destinationChildren, serialChanged: true);
            if (entry.Type == "folder" && _mappings.ContainsKey(entry.FolderId))
                _store.MarkFolderSerialPending(entry.FolderId);
            RecordDescriptors(destinationChildren);
            if (synchronizeSerials)
            {
                await SynchronizeFolderSerialAsync(destinationFolderId, entry.Path, destinationChildren, cancellationToken);
            }
        }
        finally
        {
            await ArchiveFolderThreadAsync(destination.ThreadId, cancellationToken);
        }

        if (synchronizeSerials && entry.Type == "folder")
        {
            var children = _store.LoadCachedEntriesForFolder(entry.FolderId);
            await SynchronizeFolderSerialAsync(entry.FolderId, PathRules.ChildPath(entry), children, cancellationToken);
        }

        if (synchronizeSerials)
        {
            await RebuildFavoritesSerialAsync(cancellationToken);
        }
    }

    public async Task DeleteEntryAsync(
        AppEntry entry,
        CancellationToken cancellationToken = default,
        bool synchronizeSerials = true,
        bool allowMissing = false)
    {
        await using var priority = SharedStorage.PrioritizeMutations();
        var folderMapping = entry.Type == "folder" && !string.IsNullOrWhiteSpace(entry.FolderId)
            ? await GetFolderMappingForDeletionAsync(entry.FolderId, entry, cancellationToken)
            : null;

        var parentFolderId = NormalizeFolderId(entry.ParentFolderId);
        var parent = await GetFolderMappingForDeletionAsync(parentFolderId, null, cancellationToken);
        var metadataChannel = entry.Type == "file" ? await SharedStorage.LocateMetadataAsync(entry, cancellationToken) : parent.ThreadId;
        await using (await _discord.AcquireThreadWriteAsync(parent.ThreadId, cancellationToken))
        {
            try { await _metadata.DeleteEntryAsync(_discord, metadataChannel, entry, cancellationToken); }
            catch (DiscordApiException error) when (allowMissing && (int)error.StatusCode == 404) { }
            List<AppEntry> siblings;
            await _entryMutationGate.WaitAsync(cancellationToken);
            try
            {
                siblings = _store.LoadCachedEntriesForFolder(parentFolderId);
                RemoveEntry(siblings, entry);
                _store.CacheFolderEntries(parentFolderId, siblings, serialChanged: true);
            }
            finally { _entryMutationGate.Release(); }
            if (synchronizeSerials)
            {
                await SynchronizeFolderSerialAsync(parentFolderId, entry.Path, siblings, cancellationToken);
            }
        }

        if (entry.Type != "folder" || string.IsNullOrWhiteSpace(entry.FolderId))
        {
            if (synchronizeSerials)
            {
                await RebuildFavoritesSerialAsync(cancellationToken);
            }
            return;
        }

        if (folderMapping != null)
        {
            await _serials.DeleteFolderAsync(folderMapping, cancellationToken);
            if (!string.IsNullOrWhiteSpace(folderMapping.NamesMessageId))
            {
                try { await _discord.DeleteMessageAsync(_settings.NamesChannelId, folderMapping.NamesMessageId, cancellationToken); }
                catch (DiscordApiException error) when (allowMissing && (int)error.StatusCode == 404) { }
            }

            if (!string.IsNullOrWhiteSpace(folderMapping.ThreadId))
            {
                try { await _discord.DeleteChannelAsync(folderMapping.ThreadId, cancellationToken); }
                catch (DiscordApiException error) when (allowMissing && (int)error.StatusCode == 404) { }
            }

            lock (_mappingPublicationSync)
            {
                _mappings.TryRemove(entry.FolderId, out _);
                _store.DeleteFolderIndexMapping(entry.FolderId);
            }
            _descriptors.TryRemove(entry.FolderId, out _);
            _store.CacheFolderEntries(entry.FolderId, []);
        }

        if (synchronizeSerials)
        {
            await RebuildFavoritesSerialAsync(cancellationToken);
        }
    }

    private Task RebuildFavoritesSerialAsync(CancellationToken cancellationToken)
    {
        return RebuildFavoritesSerialAsync([], cancellationToken);
    }

    private async Task RebuildFavoritesSerialAsync(
        IEnumerable<AppEntry> additionalEntries,
        CancellationToken cancellationToken,
        bool preserveRemoteSerials = false)
    {
        if (DeferFavoritesSerial(additionalEntries)) return;
        // Serial publications replace the cache and the remote message before the mapping.
        // Rebuilds must not observe that transient state, so share the publication gate.
        await _serialSynchronizationGate.WaitAsync(cancellationToken);
        try
        {
            await RebuildFavoritesSerialCoreAsync(additionalEntries, cancellationToken, preserveRemoteSerials);
        }
        finally
        {
            _serialSynchronizationGate.Release();
        }
    }

    private async Task RebuildFavoritesSerialCoreAsync(
        IEnumerable<AppEntry> additionalEntries,
        CancellationToken cancellationToken,
        bool preserveRemoteSerials)
    {
        var favorites = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        var mappings = MappingSnapshot();
        var trashedFolders = await LoadTrashFolderIdsAsync(cancellationToken);
        foreach (var mapping in mappings.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mapping.FolderId.Equals(SerialIndexService.FavoritesSerialId, StringComparison.OrdinalIgnoreCase)) continue;
            if (trashedFolders.Contains(mapping.FolderId)) continue;
            var serial = await _serials.LoadFolderAsync(mapping, cancellationToken);
            if (serial == null)
            {
                continue;
            }

            var descriptor = ResolveFolderDescriptor(mapping.FolderId, "/");
            var entries = _serials.MaterializeEntries(
                serial,
                _store.LoadCachedEntriesForFolder(mapping.FolderId),
                descriptor.Path,
                mappings);
            foreach (var favorite in entries.Where(entry => entry.Favorite))
            {
                favorites[EntryIdentity(favorite)] = favorite;
            }
        }

        foreach (var favorite in additionalEntries.Where(entry => entry.Favorite &&
                     !trashedFolders.Contains(NormalizeFolderId(entry.ParentFolderId))))
        {
            favorites[EntryIdentity(favorite)] = favorite;
        }

        var built = _serials.BuildFolderSerial(
            SerialIndexService.FavoritesSerialId,
            RootFolderId,
            SerialIndexService.FavoritesSerialId,
            favorites.Values,
            mappings);
        var result = new FolderSerial
        {
            FolderId = built.FolderId,
            ParentFolderId = built.ParentFolderId,
            FolderName = built.FolderName,
            GeneratedAt = built.GeneratedAt,
            Aggregate = built.Aggregate,
            Children = built.Children,
            Kind = FolderSerialKind.Favorites
        };
        await PublishFavoritesSerialAsync(result, cancellationToken, preserveRemoteSerials);
    }

    private async Task PublishFavoritesSerialAsync(FolderSerial serial, CancellationToken cancellationToken,
        bool preserveRemoteSerials = false)
    {
        _mappings.TryGetValue(SerialIndexService.FavoritesSerialId, out var mapping);
        var published = await _serials.SaveStandaloneSerialAsync(
            serial, cancellationToken, mapping?.SerialMessageId ?? "", preserveRemoteSerials);
        if (published == null || mapping == null ||
            (mapping.SerialMessageId == published.Value.MessageId &&
             mapping.SerialSha256.Equals(published.Value.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var updated = mapping with
        {
            SerialMessageId = published.Value.MessageId,
            SerialSha256 = published.Value.Sha256
        };
        var message = await _discord.UpdateMessageAsync(
            _settings.NamesChannelId, mapping.NamesMessageId,
            _metadata.SerializeFolderIndex(updated), cancellationToken);
        updated = updated with { NamesMessageId = message.Id };
        lock (_mappingPublicationSync)
        {
            _mappings[updated.FolderId] = updated;
            _store.UpsertFolderIndexMapping(updated);
        }
    }

    private async Task UpdateUploadedFavoriteAsync(AppEntry entry, CancellationToken token)
    {
        await _serialSynchronizationGate.WaitAsync(token);
        try
        {
            const string id = SerialIndexService.FavoritesSerialId;
            var previous = await _serials.LoadCachedFolderAsync(id, token);
            if (previous?.Kind != FolderSerialKind.Favorites ||
                !previous.Children.Any(child => !child.IsFolder && child.Id == entry.FileId)) return;
            var registered = _mappings.GetValueOrDefault(id);
            var messageId = registered?.SerialMessageId ?? _serials.KnownSerialMessageId(id);
            if (string.IsNullOrEmpty(messageId)) return;
            if (registered != null && !await _serials.HasMatchingCacheAsync(registered, token)) return;
            var mapping = registered ?? new FolderIndexMapping(id, "", "", messageId,
                await _serials.CachedSerialSha256Async(id, token) ?? "");
            var mappings = MappingSnapshot();
            var entries = _serials.MaterializeEntries(previous, [], "/", mappings, preserveChildParentFolderId: true)
                .Select(item => item.Type == "file" && item.FileId == entry.FileId ? entry : item).ToList();
            var size = TotalAfterUploads(previous, entries);
            if (!size.HasValue) return;
            var built = _serials.BuildFolderSerial(id, previous.ParentFolderId, previous.FolderName, entries, mappings, size);
            var updated = await _serials.SaveFolderAsync(new FolderSerial
            {
                FolderId = built.FolderId, FolderName = built.FolderName, ParentFolderId = built.ParentFolderId,
                GeneratedAt = built.GeneratedAt, Children = built.Children, Aggregate = built.Aggregate, Kind = FolderSerialKind.Favorites
            }, mapping, token, uploadOnly: true);
            if (registered == null || updated == registered) return;
            await _discord.UpdateMessageAsync(_settings.NamesChannelId, updated.NamesMessageId, _metadata.SerializeFolderIndex(updated), token);
            lock (_mappingPublicationSync)
            {
                _mappings[id] = updated;
                _store.UpsertFolderIndexMapping(updated);
            }
        }
        finally { _serialSynchronizationGate.Release(); }
    }

    private async Task<List<AppEntry>> RefreshFolderCoreAsync(
        string folderId,
        string folderPath,
        CancellationToken cancellationToken,
        bool readOnly = false,
        Action<AppEntry, string>? onVerifiedEntry = null)
    {
        var revision = Volatile.Read(ref _libraryPublicationRevision);
        try
        {
            if (_store.HasPendingFolderSerial(folderId))
                return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
            if (!_mappings.ContainsKey(folderId))
            {
                var directSerial = await _serials.LoadStandaloneSerialAsync(
                    folderId,
                    FolderSerialKind.Folder,
                    cancellationToken);
                if (directSerial != null)
                {
                    var directEntries = _serials.MaterializeEntries(
                            directSerial,
                            _store.LoadCachedEntriesForFolder(folderId),
                            folderPath,
                            MappingSnapshot())
                        .ToList();
                    NormalizeFolderEntries(directEntries, folderId, folderPath);
                    RecordDescriptors(directEntries);
                    if (!_store.CacheFolderEntriesFromIndex(folderId, directEntries))
                        return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
                    return directEntries;
                }
            }

            FolderIndexMapping mapping;
            if (readOnly)
            {
                if (!_mappings.TryGetValue(folderId, out var currentMapping))
                    return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
                mapping = currentMapping;
            }
            else mapping = await GetMappingAsync(folderId, cancellationToken);
            var workers = Math.Clamp(_settings.SearchWorkers, 1, 8);
            var messages = await _discord.GetMessagesInParallelAsync(mapping.ThreadId, workers, cancellationToken);
            var envelopes = await _metadata.ReadEnvelopesInParallelAsync(messages, workers, cancellationToken);
            var headers = envelopes.Select(envelope => envelope.Entry).OfType<FolderIndexHeaderMetadata>().ToArray();
            if (headers.Length > 1 || headers.Any(header =>
                    !header.FolderId.Equals(folderId, StringComparison.OrdinalIgnoreCase)))
            {
                var error = IndexDestinationMismatch();
                if (!readOnly) throw error;
                return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
            }
            if (messages.Count > 0 && envelopes.Count == 0 && _store.LoadCachedEntriesForFolder(folderId).Count > 0)
            {
                throw new InvalidOperationException("A leitura do índice da pasta não retornou metadados válidos; o cache foi preservado.");
            }
            var entries = _metadata.ToFolderEntries(envelopes, folderId, folderPath, MappingSnapshot());
            NormalizeFolderEntries(entries, folderId, folderPath);
            RecordDescriptors(entries);
            if (!readOnly && !folderId.Equals(TrashFolderId, StringComparison.OrdinalIgnoreCase))
                await ConsolidateDuplicateFolderEntriesAsync(folderId, entries, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != Volatile.Read(ref _libraryPublicationRevision) || _publishingLibraryFolders.ContainsKey(folderId) ||
                _store.HasPendingFolderSerial(folderId))
                return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
            if (entries.Count == 0 && mapping.SerialMessageId.Length > 0 &&
                await _serials.LoadFolderAsync(mapping, cancellationToken) is { Children.Count: > 0 })
            {
                // Another device may have completed a deletion and published an empty serial.
                await RefreshMappingsAsync(cancellationToken);
                if (!_mappings.TryGetValue(folderId, out var refreshed) || refreshed.ThreadId != mapping.ThreadId)
                    return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
                mapping = refreshed;
                if (await _serials.LoadFolderAsync(mapping, cancellationToken) is { Children.Count: > 0 } previous)
                {
                    // An unexplained empty index cannot replace the last known locator for intact payloads.
                    var moved = await VerifyMovedSerialFilesAsync(mapping, previous, cancellationToken);
                    Diagnostics.DevelopmentDiagnostics.Current?.Record("index.empty_with_serial", "maintenance",
                        new { files = previous.Children.Count, moved });
                    if (!moved)
                    {
                        _reconciledFolderMappings.TryRemove(folderId, out _);
                        return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
                    }
                }
                if (revision != Volatile.Read(ref _libraryPublicationRevision) || !_mappings.TryGetValue(folderId, out var current) ||
                    current != mapping || _publishingLibraryFolders.ContainsKey(folderId))
                    return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
            }
            if (!_store.CacheFolderEntriesFromIndex(folderId, entries, mapping))
                return await LoadCachedFolderAsync(folderId, folderPath, cancellationToken);
            if (readOnly)
            {
                _reconciledFolderMappings[folderId] = mapping;
                if (onVerifiedEntry != null)
                    foreach (var entry in entries) onVerifiedEntry(entry, mapping.ThreadId);
            }
            else
            {
                await SynchronizeFolderSerialAsync(folderId, folderPath, entries, cancellationToken);
                await ArchiveFolderThreadAsync(mapping.ThreadId, cancellationToken);
            }
            return entries;
        }
        finally
        {
            if (!readOnly) _folderRefreshes.TryRemove(folderId, out _);
        }
    }

    private async Task ConsolidateDuplicateFolderEntriesAsync(
        string parentFolderId,
        List<AppEntry> parentEntries,
        CancellationToken cancellationToken)
    {
        var groups = parentEntries
            .Where(entry => entry.Type == "folder" && !string.IsNullOrWhiteSpace(entry.FolderId) &&
                            entry.Sync == null && entry.SyncDevice == null)
            .GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToList();
        if (groups.Count == 0 || !_duplicateFolderRepairs.TryAdd(parentFolderId, 0))
        {
            return;
        }

        try
        {
            foreach (var group in groups)
            {
                var canonical = group
                    .OrderBy(entry =>
                    {
                        var messageId = Snowflake(entry.MetadataMessageId);
                        return messageId == 0 ? ulong.MaxValue : messageId;
                    })
                    .ThenBy(entry => entry.FolderId, StringComparer.Ordinal)
                    .First();
                if (!_mappings.ContainsKey(canonical.FolderId))
                {
                    AppLogger.Error(
                        "Registry.DuplicateFolder",
                        new InvalidOperationException("A pasta canônica não possui mapping em names."),
                        canonical.FolderId);
                    continue;
                }

                var canonicalPath = PathRules.ChildPath(canonical);
                var canonicalMapping = await GetMappingAsync(canonical.FolderId, cancellationToken);
                var serialFolderIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    canonical.FolderId
                };
                await RefreshFolderAsync(canonical.FolderId, canonicalPath, cancellationToken);
                foreach (var duplicate in group.Where(entry => !entry.FolderId.Equals(canonical.FolderId, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!_mappings.ContainsKey(duplicate.FolderId))
                    {
                        AppLogger.Error(
                            "Registry.DuplicateFolder",
                            new InvalidOperationException("A pasta duplicada não possui mapping em names."),
                            duplicate.FolderId);
                        continue;
                    }

                    try
                    {
                        var duplicateMapping = await GetMappingAsync(duplicate.FolderId, cancellationToken);
                        var children = await RefreshFolderAsync(
                            duplicate.FolderId,
                            PathRules.ChildPath(duplicate),
                            cancellationToken);
                        await _discord.UnarchiveThreadAsync(canonicalMapping.ThreadId, cancellationToken);
                        await _discord.UnarchiveThreadAsync(duplicateMapping.ThreadId, cancellationToken);
                        try
                        {
                            foreach (var child in children)
                            {
                                if (child.Type == "folder" && !string.IsNullOrWhiteSpace(child.FolderId))
                                {
                                    serialFolderIds.Add(child.FolderId);
                                }

                                await CopyDuplicateChildAsync(
                                    child,
                                    duplicate.FolderId,
                                    duplicateMapping,
                                    canonical.FolderId,
                                    canonicalMapping,
                                    canonicalPath,
                                    cancellationToken);
                            }
                        }
                        finally
                        {
                            await ArchiveFolderThreadAsync(duplicateMapping.ThreadId, cancellationToken);
                            await ArchiveFolderThreadAsync(canonicalMapping.ThreadId, cancellationToken);
                        }

                        await DeleteEntryAsync(duplicate, cancellationToken, synchronizeSerials: false);
                        parentEntries.Remove(duplicate);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Keep the duplicate visible until all of its children can be preserved.
                        AppLogger.Error("Registry.DuplicateFolder", ex, duplicate.FolderId);
                    }
                }

                await SynchronizeFolderSerialsAsync(serialFolderIds, cancellationToken);
            }
        }
        finally
        {
            _duplicateFolderRepairs.TryRemove(parentFolderId, out _);
        }
    }

    private async Task CopyDuplicateChildAsync(
        AppEntry child,
        string sourceFolderId,
        FolderIndexMapping sourceMapping,
        string destinationFolderId,
        FolderIndexMapping destinationMapping,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var sourceMessageId = child.MetadataMessageId;
        var destinationChildren = _store.LoadCachedEntriesForFolder(destinationFolderId);
        var alreadyPresent = destinationChildren.Any(existing => SameEntryIdentity(existing, child));
        if (!alreadyPresent)
        {
            var sourceParentFolderId = child.ParentFolderId;
            var sourcePath = child.Path;
            child.ParentFolderId = destinationFolderId;
            child.Path = destinationPath;
            child.MetadataMessageId = "";
            try
            {
                await SendFolderEntryAsync(destinationMapping, child, cancellationToken);
            }
            catch
            {
                child.ParentFolderId = sourceParentFolderId;
                child.Path = sourcePath;
                child.MetadataMessageId = sourceMessageId;
                throw;
            }

            ReplaceEntry(destinationChildren, child);
            _store.CacheFolderEntries(destinationFolderId, destinationChildren);
            RecordDescriptors(destinationChildren);
        }

        if (string.IsNullOrWhiteSpace(sourceMessageId))
        {
            throw new InvalidOperationException("O filho da pasta duplicada não possui a mensagem de metadata.");
        }

        await _discord.DeleteMessageAsync(sourceMapping.ThreadId, sourceMessageId, cancellationToken);
        var sourceChildren = _store.LoadCachedEntriesForFolder(sourceFolderId);
        RemoveEntry(sourceChildren, child);
        _store.CacheFolderEntries(sourceFolderId, sourceChildren);
    }

    private FolderIndexMapping GetCachedUploadMapping(string folderId) =>
        _mappings.TryGetValue(folderId, out var mapping) ? mapping :
            throw new IOException("O destino do upload ainda não consta na biblioteca carregada.");

    private async Task<FolderIndexMapping> GetMappingAsync(string folderId, CancellationToken cancellationToken)
    {
        var normalizedFolderId = NormalizeFolderId(folderId);
        if (_mappings.TryGetValue(normalizedFolderId, out var cached))
        {
            return cached;
        }

        await RefreshMappingsAsync(cancellationToken);
        if (_mappings.TryGetValue(normalizedFolderId, out var refreshed))
        {
            return refreshed;
        }

        if (normalizedFolderId.Equals(RootFolderId, StringComparison.OrdinalIgnoreCase))
        {
            return await EnsureRootIndexAsync(cancellationToken);
        }

        throw new InvalidOperationException($"O índice da pasta {normalizedFolderId} não está registrado no canal names.");
    }

    private async Task<FolderIndexMapping> GetFolderMappingForDeletionAsync(
        string folderId,
        AppEntry? fallbackFolder,
        CancellationToken cancellationToken)
    {
        var normalizedFolderId = NormalizeFolderId(folderId);
        try
        {
            return await GetMappingAsync(normalizedFolderId, cancellationToken);
        }
        catch (InvalidOperationException) when (
            TryGetFolderIndexThreadId(
                fallbackFolder ?? _store.LoadCachedFolderEntry(normalizedFolderId),
                out var threadId))
        {
            return new FolderIndexMapping(normalizedFolderId, threadId, "");
        }
    }

    private static bool TryGetFolderIndexThreadId(AppEntry? folder, out string threadId)
    {
        threadId = folder?.ThreadId ?? "";
        return folder?.Type == "folder" &&
               !string.IsNullOrWhiteSpace(threadId) &&
               !threadId.StartsWith("folder_", StringComparison.Ordinal);
    }

    private async Task<FolderIndexMapping> EnsureRootIndexAsync(CancellationToken cancellationToken)
    {
        await _rootCreationGate.WaitAsync(cancellationToken);
        try
        {
            if (_mappings.TryGetValue(RootFolderId, out var existing))
            {
                return existing;
            }

            if (_mappings.Count > 0)
            {
                throw new InvalidOperationException("O canal names possui índices de pasta, mas não possui o índice root.");
            }

            var root = await CreateFolderIndexAsync(RootFolderId, RootFolderId, RootFolderId, "/", cancellationToken);
            return root;
        }
        finally
        {
            _rootCreationGate.Release();
        }
    }

    private async Task<FolderIndexMapping> EnsureFolderIndexAsync(
        AppEntry folder,
        CancellationToken cancellationToken,
        bool synchronizeSerials = true,
        FolderCreationCheckpoint? creation = null,
        Action? checkpoint = null)
    {
        if (_mappings.TryGetValue(folder.FolderId, out var existing))
        {
            return existing;
        }

        return await CreateFolderIndexAsync(
            folder.FolderId,
            NormalizeFolderId(folder.ParentFolderId),
            folder.Name,
            PathRules.ChildPath(folder),
            cancellationToken,
            synchronizeSerials,
            creation,
            checkpoint);
    }

    private async Task<FolderIndexMapping> CreateFolderIndexAsync(
        string folderId,
        string parentFolderId,
        string name,
        string folderPath,
        CancellationToken cancellationToken,
        bool synchronizeSerials = true,
        FolderCreationCheckpoint? creation = null,
        Action? checkpoint = null)
    {
        var threadId = creation?.ThreadId;
        if (string.IsNullOrWhiteSpace(threadId))
        {
            var header = _metadata.SerializeFolderIndexHeader(folderId, parentFolderId, name);
            var post = await _discord.CreateForumPostAsync(_settings.FoldersForumId,
                creation?.PostTitle ?? FolderThreadTitle(name, folderId), header, cancellationToken,
                replayUnknownResult: creation == null);
            threadId = post.ThreadId;
            _verifiedIndexFolders[threadId] = folderId;
            if (creation != null)
            {
                creation.ThreadId = threadId;
                checkpoint!();
            }
        }
        var draft = new FolderIndexMapping(folderId, threadId, "");
        var message = await _discord.CreateMessageAsync(
            _settings.NamesChannelId,
            _metadata.SerializeFolderIndex(draft),
            cancellationToken,
            replayUnknownResult: creation == null);
        var mapping = draft with { NamesMessageId = message.Id };
        lock (_mappingPublicationSync)
        {
            _mappings[folderId] = mapping;
            _store.UpsertFolderIndexMapping(mapping);
        }
        _descriptors[folderId] = new FolderDescriptor(folderId, parentFolderId, name, folderPath);
        if (folderId != StorageJournalFolderId) _store.MarkFolderSerialPending(folderId);
        if (synchronizeSerials)
        {
            await SynchronizeFolderSerialAsync(folderId, folderPath, [], cancellationToken);
        }
        else
        {
            _deferredFolderSerials[folderId] = 0;
        }
        await ArchiveFolderThreadAsync(threadId, cancellationToken);
        return _mappings[folderId];
    }

    private async Task SynchronizeFolderSerialAsync(
        string folderId,
        string folderPath,
        IEnumerable<AppEntry> entries,
        CancellationToken cancellationToken,
        bool publishImmediately = false,
        bool preserveRemoteSerials = false,
        FolderIndexMapping? auditedMapping = null,
        FolderDescriptor? auditedDescriptor = null,
        bool uploadOnly = false)
    {
        if (auditedMapping == null && !publishImmediately && DeferFolderSerial(folderId, uploadOnly)) return;
        await _serialSynchronizationGate.WaitAsync(cancellationToken);
        try
        {
            _folderFileCounts.Clear();
            _libraryStatistics.Clear();
            var normalizedFolderId = NormalizeFolderId(folderId);
            if (!_mappings.TryGetValue(normalizedFolderId, out var mapping))
            {
                return;
            }

            if (auditedMapping != null && (mapping != auditedMapping || IsFolderBusyForAudit(mapping))) return;
            var descriptor = auditedDescriptor ?? ResolveFolderDescriptor(normalizedFolderId, folderPath);
            var pending = _store.ReadPendingFolderSerial(normalizedFolderId);
            if (uploadOnly && pending == null) return;
            if (pending != null)
            {
                if (!string.Equals(pending.BaseSha256, mapping.SerialSha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (uploadOnly) return;
                    var currentEntries = await ReadChangedFolderIndexAsync(mapping, descriptor.Path, pending.Entries, cancellationToken);
                    if (!_mappings.TryGetValue(normalizedFolderId, out var current) || current != mapping ||
                        !_store.ReconcilePendingFolderSerial(normalizedFolderId, pending.Revision, mapping.SerialSha256, currentEntries))
                        return;
                    entries = currentEntries;
                }
                else entries = pending.Entries;
            }
            var children = entries as IReadOnlyList<AppEntry> ?? entries.ToList();
            var verifiedStorageBytes = uploadOnly
                ? await ResolveUploadSerialStorageBytesAsync(mapping, children, cancellationToken)
                : auditedMapping == null
                ? await ResolveSerialStorageBytesAsync(mapping, descriptor.Path, children, cancellationToken)
                : null;
            if (uploadOnly && !verifiedStorageBytes.HasValue) return;
            if (!_mappings.TryGetValue(normalizedFolderId, out var latest) || latest != mapping) return;
            var serial = _serials.BuildFolderSerial(
                normalizedFolderId,
                descriptor.ParentFolderId,
                descriptor.Name,
                children,
                MappingSnapshot(),
                verifiedStorageBytes);
            // Keep the confirmed remote serial available until the audited replacement is indexed.
            var updated = await _serials.SaveFolderAsync(serial, mapping, cancellationToken,
                preserveRemoteSerials || auditedMapping != null, uploadOnly);
            if (updated == mapping)
            {
                if (pending != null && !string.IsNullOrEmpty(mapping.SerialMessageId))
                    _store.FinishFolderSerial(normalizedFolderId, pending.Revision);
                return;
            }

            DiscordMessageDto message;
            try
            {
                message = await _discord.UpdateMessageAsync(
                    _settings.NamesChannelId,
                    mapping.NamesMessageId,
                    _metadata.SerializeFolderIndex(updated),
                    cancellationToken);
            }
            catch
            {
                if (!preserveRemoteSerials)
                    await _serials.TryDeleteRemoteSerialAsync(
                        updated.SerialMessageId,
                        mapping.SerialMessageId,
                        CancellationToken.None);
                await _serials.InvalidateCachedFolderAsync(normalizedFolderId);
                throw;
            }

            var persisted = updated with { NamesMessageId = message.Id };
            lock (_mappingPublicationSync)
            {
                _mappings[normalizedFolderId] = persisted;
                _store.UpsertFolderIndexMapping(persisted);
            }
            if (pending != null && !string.IsNullOrEmpty(persisted.SerialMessageId))
                _store.FinishFolderSerial(normalizedFolderId, pending.Revision);
            if (!preserveRemoteSerials)
                await _serials.DeleteSupersededRemoteSerialAsync(
                    mapping.SerialMessageId,
                    persisted.SerialMessageId,
                    cancellationToken);
        }
        finally
        {
            _serialSynchronizationGate.Release();
        }
    }

    private async Task<long?> CountFolderFilesAsync(
        string folderId,
        HashSet<string> visitedFolderIds,
        CancellationToken cancellationToken)
    {
        if (!visitedFolderIds.Add(folderId))
        {
            return null;
        }

        var mapping = await GetMappingAsync(folderId, cancellationToken);
        var serial = await _serials.LoadFolderAsync(mapping, cancellationToken);
        if (serial != null)
        {
            long count = serial.Children.LongCount(child => !child.IsFolder);
            foreach (var child in serial.Children.Where(child => child.IsFolder))
            {
                if (string.IsNullOrWhiteSpace(child.Id))
                {
                    return null;
                }

                FolderIndexMapping childMapping;
                try
                {
                    childMapping = await GetMappingAsync(child.Id, cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    return null;
                }

                var nested = await CountFolderFilesAsync(childMapping.FolderId, visitedFolderIds, cancellationToken);
                if (!nested.HasValue)
                {
                    return null;
                }

                count += nested.Value;
            }

            return count;
        }

        var descriptor = ResolveFolderDescriptor(folderId, "/");
        var refreshedEntries = await RefreshFolderAsync(folderId, descriptor.Path, cancellationToken);
        long refreshedCount = refreshedEntries.LongCount(entry => entry.Type != "folder");
        foreach (var child in refreshedEntries.Where(entry => entry.Type == "folder"))
        {
            if (string.IsNullOrWhiteSpace(child.FolderId))
            {
                return null;
            }

            var nested = await CountFolderFilesAsync(child.FolderId, visitedFolderIds, cancellationToken);
            if (!nested.HasValue)
            {
                return null;
            }

            refreshedCount += nested.Value;
        }

        return refreshedCount;
    }

    private async Task<LibraryStatistics?> ReadLibraryTotalsAsync(string folderId, CancellationToken token, bool cachedOnly = false)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = await ReadLibraryStatisticsAsync(folderId, visited, token, cachedOnly);
        if (total == null || folderId != RootFolderId) return total;
        foreach (var extra in new[] { TrashFolderId, SynchronizedRootFolderId })
        {
            if (visited.Contains(extra) || (!_mappings.ContainsKey(extra) && !_serials.HasCachedFolder(extra))) continue;
            var nested = await ReadLibraryStatisticsAsync(extra, visited, token, cachedOnly);
            if (nested == null) return null;
            total = new LibraryStatistics(total.FileCount + nested.FileCount, total.FolderCount + nested.FolderCount,
                total.TotalBytes + nested.TotalBytes);
        }
        return total;
    }

    private async Task<LibraryStatistics?> ReadLibraryStatisticsAsync(
        string folderId,
        HashSet<string> visitedFolderIds,
        CancellationToken cancellationToken,
        bool cachedOnly = false)
    {
        if (!visitedFolderIds.Add(folderId))
        {
            return null;
        }

        var serial = cachedOnly || (folderId == SynchronizedRootFolderId && !_mappings.ContainsKey(folderId))
            ? await _serials.LoadCachedFolderAsync(folderId, cancellationToken, retainInMemory: false)
            : await _serials.LoadFolderAsync(await GetMappingAsync(folderId, cancellationToken), cancellationToken, retainInMemory: false);
        if (serial != null)
        {
            long fileCount = serial.Children.LongCount(child => !child.IsFolder);
            long folderCount = 0;
            long totalBytes = Math.Max(0, serial.Aggregate.TotalBytes);
            foreach (var child in serial.Children.Where(child => child.IsFolder && !IsLibraryRootId(child.Id)))
            {
                folderCount++;
                if (string.IsNullOrWhiteSpace(child.Id))
                {
                    return null;
                }

                var childFolderId = child.Id;
                if (!cachedOnly)
                {
                    try { childFolderId = (await GetMappingAsync(child.Id, cancellationToken)).FolderId; }
                    catch (InvalidOperationException) { return null; }
                }
                var nested = await ReadLibraryStatisticsAsync(
                    childFolderId,
                    visitedFolderIds,
                    cancellationToken, cachedOnly);
                if (nested == null)
                {
                    return null;
                }

                fileCount += nested.FileCount;
                folderCount += nested.FolderCount;
                totalBytes += nested.TotalBytes;
            }

            return new LibraryStatistics(fileCount, folderCount, totalBytes);
        }

        var cachedEntries = cachedOnly
            ? _store.LoadCachedEntriesForFolder(folderId)
            : await RefreshFolderCoreAsync(folderId, ResolveKnownFolderPath(folderId), cancellationToken, readOnly: true);
        if (cachedOnly && cachedEntries.Count == 0) return null;
        long cachedFileCount = cachedEntries.LongCount(entry => entry.Type != "folder");
        long cachedFolderCount = 0;
        long cachedTotalBytes = cachedEntries
            .Where(entry => entry.Type != "folder")
            .Sum(FileVersioning.StorageBytes);
        foreach (var child in cachedEntries.Where(entry => entry.Type == "folder" && !IsLibraryRootId(entry.FolderId)))
        {
            cachedFolderCount++;
            if (string.IsNullOrWhiteSpace(child.FolderId))
            {
                return null;
            }

            var nested = await ReadLibraryStatisticsAsync(
                child.FolderId,
                visitedFolderIds,
                cancellationToken, cachedOnly);
            if (nested == null)
            {
                return null;
            }

            cachedFileCount += nested.FileCount;
            cachedFolderCount += nested.FolderCount;
            cachedTotalBytes += nested.TotalBytes;
        }

        return new LibraryStatistics(cachedFileCount, cachedFolderCount, cachedTotalBytes);
    }

    private async Task<bool> ArchiveFolderThreadAsync(
        string threadId,
        CancellationToken cancellationToken,
        Func<TimeSpan, Task>? onRateLimitWait = null)
    {
        if (string.IsNullOrWhiteSpace(threadId) || _uploadIndexThreads.ContainsKey(threadId))
        {
            return false;
        }

        try
        {
            await _discord.ArchiveThreadAsync(threadId, cancellationToken, onRateLimitWait);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (DiscordApiException ex) when ((int)ex.StatusCode is 403 or 404)
        {
            AppLogger.Error("Registry.ArchiveFolderThread", ex, threadId);
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Registry.ArchiveFolderThread", ex, threadId);
            return false;
        }
    }

    private async Task<bool> DeleteSupersededSerialIfCurrentAsync(
        string folderId,
        string expectedCurrentMessageId,
        string staleMessageId,
        CancellationToken cancellationToken)
    {
        await _serialSynchronizationGate.WaitAsync(cancellationToken);
        try
        {
            if (!_mappings.TryGetValue(folderId, out var current) ||
                !current.SerialMessageId.Equals(expectedCurrentMessageId, StringComparison.Ordinal))
            {
                return false;
            }

            await _serials.TryDeleteRemoteSerialAsync(
                staleMessageId,
                expectedCurrentMessageId,
                cancellationToken);
            return true;
        }
        finally
        {
            _serialSynchronizationGate.Release();
        }
    }

    private FolderDescriptor ResolveFolderDescriptor(string folderId, string folderPath)
    {
        if (_descriptors.TryGetValue(folderId, out var known))
        {
            return known;
        }

        var cached = _store.LoadCachedFolderEntry(folderId);
        if (cached != null)
        {
            var descriptor = new FolderDescriptor(
                folderId,
                NormalizeFolderId(cached.ParentFolderId),
                cached.Name,
                PathRules.ChildPath(cached));
            _descriptors[folderId] = descriptor;
            return descriptor;
        }

        var name = folderId.Equals(RootFolderId, StringComparison.OrdinalIgnoreCase)
            ? RootFolderId
            : Path.GetFileName(PathRules.Normalize(folderPath));
        var fallback = new FolderDescriptor(folderId, RootFolderId, name, PathRules.Normalize(folderPath));
        _descriptors[folderId] = fallback;
        return fallback;
    }

    private string ResolveKnownFolderPath(string? folderId)
    {
        var normalized = NormalizeFolderId(folderId);
        if (normalized.Equals(RootFolderId, StringComparison.OrdinalIgnoreCase))
        {
            return "/";
        }
        if (normalized.Equals(SynchronizedRootFolderId, StringComparison.OrdinalIgnoreCase))
        {
            return SynchronizedRootPath;
        }
        if (_descriptors.TryGetValue(normalized, out var descriptor))
        {
            return descriptor.Path;
        }

        var cached = _store.LoadCachedFolderEntry(normalized);
        return cached == null ? "/" : PathRules.ChildPath(cached);
    }

    private IReadOnlyDictionary<string, FolderIndexMapping> MappingSnapshot()
    {
        return new Dictionary<string, FolderIndexMapping>(_mappings, StringComparer.OrdinalIgnoreCase);
    }

    private void RecordDescriptors(IEnumerable<AppEntry> entries)
    {
        foreach (var entry in entries.Where(entry => entry.Type == "folder" && !string.IsNullOrWhiteSpace(entry.FolderId)))
        {
            _descriptors[entry.FolderId] = new FolderDescriptor(
                entry.FolderId,
                NormalizeFolderId(entry.ParentFolderId),
                entry.Name,
                PathRules.ChildPath(entry));
        }
    }

    private static void NormalizeFolderEntries(List<AppEntry> entries, string folderId, string folderPath)
    {
        foreach (var entry in entries)
        {
            entry.ParentFolderId = NormalizeFolderId(entry.ParentFolderId);
            entry.Path = PathRules.Normalize(folderPath);
            entry.Normalize();
        }
    }

    private static void ReplaceEntry(List<AppEntry> entries, AppEntry replacement)
    {
        RemoveEntry(entries, replacement);
        entries.Add(replacement);
    }

    private static bool SameEntryIdentity(AppEntry left, AppEntry right)
    {
        return (!string.IsNullOrWhiteSpace(left.FileId) &&
                left.FileId.Equals(right.FileId, StringComparison.OrdinalIgnoreCase)) ||
               (!string.IsNullOrWhiteSpace(left.FolderId) &&
                left.FolderId.Equals(right.FolderId, StringComparison.OrdinalIgnoreCase));
    }

    private static string EntryIdentity(AppEntry entry)
    {
        return entry.Type == "folder" ? "folder:" + entry.FolderId : "file:" + entry.FileId;
    }

    private static void CopyEntryState(AppEntry source, AppEntry target)
    {
        target.Name = source.Name;
        target.ThreadId = source.ThreadId;
        target.UploadedAt = source.UploadedAt;
        target.SizeBytes = source.SizeBytes;
        target.MetadataMessageId = source.MetadataMessageId;
        target.FileId = source.FileId;
        target.Storage = source.Storage;
        target.ThumbnailRef = source.ThumbnailRef;
        target.FolderId = source.FolderId;
        target.ParentFolderId = source.ParentFolderId;
        target.FolderColor = source.FolderColor;
        target.DeviceType = source.DeviceType;
        target.Favorite = source.Favorite;
        target.Type = source.Type;
        target.MimeType = source.MimeType;
        target.ChunkMessageIds = source.ChunkMessageIds.ToList();
        target.ChunkReferences = source.ChunkReferences?.ToList();
        target.Checksums = source.Checksums;
        target.ChunkCount = source.ChunkCount;
        target.BatchId = source.BatchId;
        target.VideoPreviewChunkMessageIds = source.VideoPreviewChunkMessageIds.ToList();
        target.VideoPreviewChunkReferences = source.VideoPreviewChunkReferences?.ToList();
        target.VideoPreviewMessageId = source.VideoPreviewMessageId;
        target.VideoPreviewSizeBytes = source.VideoPreviewSizeBytes;
        target.PreviewMessageId = source.PreviewMessageId;
        target.Encryption = source.Encryption?.Clone();
        target.ModifiedAt = source.ModifiedAt;
        target.VersionId = source.VersionId;
        target.VersionUploadedAt = source.VersionUploadedAt;
        target.Versions = source.Versions;
    }

    private static void CopyFilePayload(AppEntry source, AppEntry target)
    {
        target.Checksums = source.Checksums;
        target.Storage = source.Storage;
        target.ThumbnailRef = source.ThumbnailRef;
        if (source.LogicalChunkCount == 0)
            throw new InvalidDataException("Os metadados completos do arquivo não puderam ser carregados.");
        target.ChunkMessageIds = source.ChunkMessageIds.ToList();
        target.ChunkReferences = source.ChunkReferences?.ToList();
        target.ChunkCount = source.ChunkCount;
        target.BatchId = source.BatchId;
        target.PreviewMessageId = source.PreviewMessageId;
        target.VideoPreviewMessageId = source.VideoPreviewMessageId;
        target.VideoPreviewChunkMessageIds = source.VideoPreviewChunkMessageIds.ToList();
        target.VideoPreviewChunkReferences = source.VideoPreviewChunkReferences?.ToList();
        target.VideoPreviewSizeBytes = source.VideoPreviewSizeBytes;
        target.Encryption = source.Encryption?.Clone();
        target.Versions = source.Versions;
        target.VersionId = source.VersionId;
        target.VersionUploadedAt = source.VersionUploadedAt;
        target.UploadedAt = source.UploadedAt;
        if (string.IsNullOrEmpty(target.ModifiedAt)) target.ModifiedAt = source.ModifiedAt;
        target.SizeBytes = source.SizeBytes;
        if (string.IsNullOrEmpty(target.MimeType)) target.MimeType = source.MimeType;
    }

    private static FolderSerial CopySerial(FolderSerial source, IReadOnlyList<FolderSerialEntry> children)
    {
        return new FolderSerial
        {
            FolderId = source.FolderId,
            ParentFolderId = source.ParentFolderId,
            FolderName = source.FolderName,
            GeneratedAt = DateTimeOffset.UtcNow,
            Aggregate = source.Aggregate,
            Children = children,
            Kind = source.Kind
        };
    }

    private static FolderSerialEntry CopySerialEntry(FolderSerialEntry source, AppEntry entry)
    {
        return new FolderSerialEntry
        {
            Id = source.Id,
            NamesMessageId = entry.MetadataMessageId,
            ParentFolderId = NormalizeFolderId(entry.ParentFolderId),
            Name = entry.Name,
            ThreadId = entry.ThreadId,
            IsFolder = source.IsFolder,
            MimeType = source.MimeType,
            UploadedAt = source.UploadedAt,
            SizeBytes = source.SizeBytes,
            PreviewMessageId = source.PreviewMessageId,
            Encryption = source.Encryption?.Clone(),
            FolderColor = source.FolderColor,
            DeviceType = source.DeviceType,
            Favorite = entry.Favorite
        };
    }

    private static bool IsSameFolderIdentity(AppEntry candidate, AppEntry folder)
    {
        return candidate.Type == "folder" &&
               ((!string.IsNullOrWhiteSpace(folder.FolderId) &&
                 candidate.FolderId.Equals(folder.FolderId, StringComparison.OrdinalIgnoreCase)) ||
                candidate.Name.Equals(folder.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static void RemoveEntry(List<AppEntry> entries, AppEntry target)
    {
        entries.RemoveAll(entry =>
            (!string.IsNullOrWhiteSpace(target.MetadataMessageId) && entry.MetadataMessageId == target.MetadataMessageId) ||
            (!string.IsNullOrWhiteSpace(target.FileId) && entry.FileId == target.FileId) ||
            (!string.IsNullOrWhiteSpace(target.FolderId) && entry.FolderId == target.FolderId));
    }

    private static string NormalizeFolderId(string? folderId)
    {
        return string.IsNullOrWhiteSpace(folderId) ? RootFolderId : folderId;
    }

    private static ulong Snowflake(string id)
    {
        return ulong.TryParse(id, out var parsed) ? parsed : 0;
    }

    internal static string FolderThreadTitle(string name, string folderId)
    {
        var label = string.Concat(name.Select(character => char.IsControl(character) ? ' ' : character)).Trim();
        if (label.Length == 0) label = "Pasta";
        var suffix = " [" + folderId[..Math.Min(folderId.Length, 50)] + "]";
        var limit = DiscordLimits.ThreadNameCharacters - suffix.Length;
        if (label.Length > limit)
        {
            if (char.IsHighSurrogate(label[limit - 1])) limit--;
            label = label[..limit].TrimEnd();
        }
        return label + suffix;
    }

    private sealed record FolderDescriptor(string FolderId, string ParentFolderId, string Name, string Path);
}
