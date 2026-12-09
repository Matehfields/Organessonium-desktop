using System.IO;
using System.Net;
using Organessonium.Models;

namespace Organessonium.Services;

internal sealed record MigrationFile(string MetadataThread, AppEntry Entry);

internal sealed record MigrationInventory(
    IReadOnlyList<MigrationFile> Files,
    IReadOnlyDictionary<string, FolderIndexMapping> Mappings,
    IReadOnlyDictionary<string, List<AppEntry>> Folders,
    IReadOnlyList<AppEntry> Standalone);

public sealed partial class AppRegistry
{
    internal async Task<IReadOnlyDictionary<string, FolderIndexMapping>> ReadMigrationMappingsAsync(CancellationToken token)
    {
        await RefreshMappingsAsync(token);
        return MappingSnapshot();
    }

    internal async Task<MigrationInventory> ReadMigrationInventoryAsync(Action<int, int> progress, CancellationToken token)
    {
        await RefreshMappingsAsync(token);
        var mappings = MappingSnapshot();
        var indexes = mappings.Values.Where(mapping => mapping.FolderId != StorageJournalFolderId).ToArray();
        if (indexes.DistinctBy(mapping => mapping.ThreadId).Count() != indexes.Length)
            throw new InvalidDataException("Mais de uma pasta aponta para a mesma thread de índice.");

        async Task<List<AppEntry>> ReadAsync(string thread)
        {
            var messages = await _discord.GetMessagesAsync(thread, null, token);
            var entries = new List<AppEntry>();
            foreach (var message in messages)
            {
                token.ThrowIfCancellationRequested();
                if (message.Author?.Bot != true) continue;
                var envelope = await _metadata.ReadEnvelopeAsync(message, token);
                if (envelope != null)
                {
                    if (_metadata.ToAppEntry(envelope) is { } entry)
                    {
                        NormalizeMigrationDates(entry);
                        entries.Add(entry);
                    }
                    continue;
                }

                if (message.Content?.Contains("\"fileId\"", StringComparison.Ordinal) == true ||
                    message.Attachments.Any(attachment => attachment.FileName == MetadataService.FileName))
                {
                    using var json = await _metadata.ReadJsonAsync(message, token);
                    if (json?.RootElement.TryGetProperty("entryType", out var type) != true ||
                        type.GetString() is "file" or "folder")
                        throw new InvalidDataException("Existe um registro de arquivo ou pasta que o leitor atual não conseguiu validar.");
                }
            }
            return entries;
        }

        var standalone = await ReadAsync(_settings.NamesChannelId);
        var folders = new System.Collections.Concurrent.ConcurrentDictionary<string, List<AppEntry>>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        await Parallel.ForEachAsync(indexes, new ParallelOptions
        {
            MaxDegreeOfParallelism = 4, CancellationToken = token
        }, async (mapping, _) =>
        {
            var children = await ReadAsync(mapping.ThreadId);
            if (children.Any(entry => !NormalizeFolderId(entry.ParentFolderId)
                    .Equals(mapping.FolderId, StringComparison.OrdinalIgnoreCase)))
                throw IndexDestinationMismatch();
            folders[mapping.FolderId] = children;
            progress(Interlocked.Increment(ref done), indexes.Length);
        });

        var descriptors = standalone.Concat(folders.Values.SelectMany(entries => entries))
            .Where(entry => entry.Type == "folder").GroupBy(entry => entry.FolderId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        string ResolvePath(string id)
        {
            var names = new Stack<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (descriptors.TryGetValue(id, out var descriptor))
            {
                if (!seen.Add(id)) throw new InvalidDataException("A árvore de pastas contém um ciclo.");
                names.Push(descriptor.Name);
                id = NormalizeFolderId(descriptor.ParentFolderId);
            }
            var root = id switch { TrashFolderId => TrashPath, SynchronizedRootFolderId => SynchronizedRootPath, _ => "/" };
            return PathRules.Normalize(root.TrimEnd('/') + "/" + string.Join("/", names));
        }

        foreach (var entry in standalone.Concat(folders.Values.SelectMany(entries => entries)))
            entry.Path = ResolvePath(NormalizeFolderId(entry.ParentFolderId));
        RecordDescriptors(descriptors.Values);

        var files = standalone.Select(entry => new MigrationFile(_settings.NamesChannelId, entry))
            .Concat(indexes.SelectMany(mapping => folders[mapping.FolderId]
                .Select(entry => new MigrationFile(mapping.ThreadId, entry))))
            .Where(item => item.Entry.Type == "file").ToArray();
        if (files.Any(item => string.IsNullOrWhiteSpace(item.Entry.FileId) || string.IsNullOrWhiteSpace(item.Entry.ThreadId)) ||
            files.DistinctBy(item => item.Entry.FileId, StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new InvalidDataException("O inventário contém arquivos sem identidade ou fileIds duplicados. É preciso corrigir o índice antes de migrar.");
        return new MigrationInventory(files, mappings, folders, standalone);
    }

    internal async Task<AppEntry> ReadMigrationFileAsync(string channel, string messageId, CancellationToken token)
    {
        var message = await _discord.GetMessageAsync(channel, messageId, token);
        var envelope = await _metadata.ReadEnvelopeAsync(message, token);
        if (envelope?.Entry is not FileMetadata || _metadata.ToAppEntry(envelope) is not { } entry)
            throw new InvalidDataException("Os metadados do arquivo não puderam ser relidos.");
        NormalizeMigrationDates(entry);
        return entry;
    }

    internal async Task WriteMigrationFileAsync(string channel, AppEntry entry, CancellationToken token)
    {
        if (channel != _settings.NamesChannelId)
        {
            var folder = NormalizeFolderId(entry.ParentFolderId);
            if (!_mappings.TryGetValue(folder, out var mapping) || mapping.ThreadId != channel)
                throw IndexDestinationMismatch();
            await VerifyFolderDestinationAsync(mapping, folder, token);
        }
        await using var writer = channel == _settings.NamesChannelId ? null : await _discord.AcquireThreadWriteAsync(channel, token);
        await _metadata.UpsertEntryAsync(_discord, channel, entry, token, preserveFileTimestamps: true);
    }

    internal async Task PublishMigrationSerialsAsync(MigrationInventory inventory, IReadOnlySet<string> changedFolders,
        CancellationToken token)
    {
        foreach (var id in changedFolders)
        {
            var entries = MigrationFolderEntries(inventory, id);
            var descriptor = ResolveFolderDescriptor(id, ResolveKnownFolderPath(id));
            _store.CacheFolderEntries(id, entries);
            if (inventory.Mappings.ContainsKey(id))
                await SynchronizeFolderSerialAsync(id, descriptor.Path, entries, token, preserveRemoteSerials: true);
            else
            {
                var serial = _serials.BuildFolderSerial(id, descriptor.ParentFolderId, descriptor.Name, entries, inventory.Mappings);
                await _serials.SaveStandaloneSerialAsync(serial, token, preserveRemoteSerials: true);
            }
        }
        await RebuildFavoritesSerialAsync(inventory.Standalone, token, preserveRemoteSerials: true);
    }

    internal async Task VerifyMigrationSerialsAsync(MigrationInventory inventory, IReadOnlySet<string> changedFolders,
        CancellationToken token)
    {
        foreach (var id in changedFolders)
        {
            await _serials.InvalidateCachedFolderAsync(id);
            var remote = inventory.Mappings.TryGetValue(id, out var mapping)
                ? await _serials.LoadFolderAsync(mapping, token)
                : await _serials.LoadStandaloneSerialAsync(id, FolderSerialKind.Folder, token, forceRefresh: true);
            var descriptor = ResolveFolderDescriptor(id, ResolveKnownFolderPath(id));
            var expected = _serials.BuildFolderSerial(id, descriptor.ParentFolderId, descriptor.Name,
                MigrationFolderEntries(inventory, id), inventory.Mappings);
            var format = new FolderSerialCodec();
            var encoded = format.DecodeFolder(format.EncodeFolder(expected, FolderSerialCodec.PublishedVersion));
            if (remote == null || !FolderSerialCodec.SameContent(remote, encoded))
                throw new InvalidDataException("O serial remoto não corresponde aos metadados da pasta.");
        }
    }

    private static List<AppEntry> MigrationFolderEntries(MigrationInventory inventory, string id) =>
        (inventory.Folders.GetValueOrDefault(id) ?? [])
            .Concat(inventory.Standalone.Where(entry => NormalizeFolderId(entry.ParentFolderId)
                .Equals(id, StringComparison.OrdinalIgnoreCase) &&
                (id != RootFolderId || entry.Type != "folder" || entry.FolderId is not (SynchronizedRootFolderId or TrashFolderId))))
            .DistinctBy(EntryIdentity, StringComparer.OrdinalIgnoreCase).ToList();

    private static void NormalizeMigrationDates(AppEntry entry)
    {
        // Older folder metadata can omit dates. A stable fallback keeps serial readback reproducible.
        if (!DateTimeOffset.TryParse(entry.UploadedAt, out _))
            entry.UploadedAt = DateTimeOffset.FromUnixTimeMilliseconds(1420070400000L +
                (long)(Snowflake(entry.MetadataMessageId) >> 22)).ToString("O");
        if (!DateTimeOffset.TryParse(entry.ModifiedAt, out _))
            entry.ModifiedAt = entry.UploadedAt;
        if (!DateTimeOffset.TryParse(entry.VersionUploadedAt, out _))
            entry.VersionUploadedAt = entry.UploadedAt;
    }

    internal async Task<bool> RemoveMigrationSerialAsync(string folderId, string previous,
        string expectedCurrent, CancellationToken token)
    {
        if (previous.Length == 0 || previous == expectedCurrent) return true;
        if (!_mappings.TryGetValue(folderId, out var mapping)) return false;
        var record = await _discord.GetMessageAsync(_settings.NamesChannelId, mapping.NamesMessageId, token);
        if ((await _metadata.ReadEnvelopeAsync(record, token))?.Entry is not FolderIndexMetadata confirmed ||
            confirmed.FolderId != folderId || confirmed.SerialMessageId != expectedCurrent)
            return false;
        try
        {
            var message = await _discord.GetMessageAsync(_settings.SerialChannelId, previous, token);
            if (message.Author?.Id != await _discord.GetAuthenticatedUserIdAsync(token) ||
                !SerialMessageEnvelope.TryParse(message.Content, out var envelope) || envelope.FolderId != folderId)
                return false;
            await _discord.DeleteMessageAsync(_settings.SerialChannelId, previous, token);
        }
        catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { }
        return true;
    }
}
