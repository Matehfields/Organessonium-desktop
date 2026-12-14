using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json.Serialization;
using Organessonium.Models;

namespace Organessonium.Services;

internal sealed record LibraryAuditProgress(
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("foldersRead")] int FoldersRead,
    [property: JsonPropertyName("totalFolders")] int TotalFolders,
    [property: JsonPropertyName("itemsFound")] int ItemsFound,
    [property: JsonPropertyName("repaired")] int Repaired,
    [property: JsonPropertyName("pending")] int Pending);

public sealed partial class AppRegistry
{
    internal async Task<LibraryAuditProgress> ReconcileLibrarySerialsAsync(Action<LibraryAuditProgress>? progress,
        CancellationToken token)
    {
        var mappings = MappingSnapshot();
        var targets = mappings.Values.Where(IsLibraryFolderIndex).ToArray();
        var report = new LibraryAuditProgress("reading", 0, targets.Length, 0, 0, 0);
        progress?.Invoke(report);
        var revision = Volatile.Read(ref _libraryPublicationRevision);
        var snapshots = new ConcurrentDictionary<string, AuditedFolder>(StringComparer.OrdinalIgnoreCase);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportLock = new object();
        var timer = Stopwatch.StartNew();
        var names = await ReadAuditMessagesAsync(_settings.NamesChannelId, token);
        var legacy = names.Envelopes.Select(_metadata.ToAppEntry).OfType<AppEntry>()
            .Where(entry => !IsLibraryRootEntry(entry)).ToArray();
        foreach (var entry in legacy) found.Add(EntryIdentity(entry));
        report = report with { ItemsFound = found.Count };
        var duplicatedThreads = targets.GroupBy(mapping => mapping.ThreadId, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);

        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
            async (mapping, ct) =>
            {
                AuditedFolder? folder = null;
                try
                {
                    if (duplicatedThreads.Contains(mapping.ThreadId)) throw IndexDestinationMismatch();
                    var messages = await ReadAuditMessagesAsync(mapping.ThreadId, ct);
                    var headers = messages.Envelopes.Select(envelope => envelope.Entry).OfType<FolderIndexHeaderMetadata>().ToArray();
                    if (headers.Length != 1 || !headers[0].FolderId.Equals(mapping.FolderId, StringComparison.OrdinalIgnoreCase) ||
                        messages.Envelopes.Select(_metadata.ToAppEntry).OfType<AppEntry>().Any(entry =>
                            !string.IsNullOrWhiteSpace(entry.ParentFolderId) &&
                            !mapping.FolderId.Equals(entry.ParentFolderId, StringComparison.OrdinalIgnoreCase)))
                        throw IndexDestinationMismatch();

                    var entries = _metadata.ToFolderEntries(messages.Envelopes, mapping.FolderId, "/", mappings)
                        .Where(entry => !IsLibraryRootEntry(entry))
                        .GroupBy(EntryIdentity, StringComparer.OrdinalIgnoreCase)
                        .Select(group => group.MaxBy(entry => Snowflake(entry.MetadataMessageId))!).ToList();
                    folder = new AuditedFolder(mapping, headers[0], messages.LatestId, entries);
                    snapshots[mapping.FolderId] = folder;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    AppLogger.Error("Registry.SerialAuditRead", error, mapping.FolderId);
                }

                lock (reportLock)
                {
                    if (folder != null)
                        foreach (var entry in folder.Entries) found.Add(EntryIdentity(entry));
                    report = report with
                    {
                        FoldersRead = report.FoldersRead + 1,
                        ItemsFound = found.Count,
                        Pending = report.Pending + (folder == null ? 1 : 0)
                    };
                    if (report.FoldersRead == report.TotalFolders || timer.ElapsedMilliseconds >= 125)
                    {
                        progress?.Invoke(report);
                        timer.Restart();
                    }
                }
            });

        var indexed = snapshots.Values.SelectMany(folder => folder.Entries).Select(EntryIdentity)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in legacy.Where(entry => !indexed.Contains(EntryIdentity(entry)))
                     .GroupBy(EntryIdentity, StringComparer.OrdinalIgnoreCase)
                     .Select(group => group.MaxBy(entry => Snowflake(entry.MetadataMessageId))!))
        {
            if (snapshots.TryGetValue(NormalizeFolderId(entry.ParentFolderId), out var folder)) folder.Entries.Add(entry);
        }

        var entriesByFolder = snapshots.Values.SelectMany(folder => folder.Entries)
            .GroupBy(EntryIdentity, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var descriptors = entriesByFolder.Values.Select(group => group[0]).Where(entry => entry.Type == "folder")
            .ToDictionary(entry => entry.FolderId, StringComparer.OrdinalIgnoreCase);
        report = report with { Phase = "repairing" };
        progress?.Invoke(report);
        foreach (var folder in snapshots.Values.OrderBy(folder => folder.Mapping.FolderId, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var result = await ReconcileAuditedFolderAsync(folder, descriptors, entriesByFolder,
                    mappings, revision, token);
                report = report with { Repaired = report.Repaired + (result == AuditResult.Repaired ? 1 : 0),
                    Pending = report.Pending + (result == AuditResult.Pending ? 1 : 0) };
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                report = report with { Pending = report.Pending + 1 };
                AppLogger.Error("Registry.SerialAuditRepair", error, folder.Mapping.FolderId);
            }
            if (timer.ElapsedMilliseconds >= 125)
            {
                progress?.Invoke(report);
                timer.Restart();
            }
        }

        report = report with { Phase = "done" };
        progress?.Invoke(report);
        return report;
    }

    private async Task<(IReadOnlyList<MetadataEnvelope> Envelopes, string LatestId)> ReadAuditMessagesAsync(
        string channelId, CancellationToken token)
    {
        var messages = await _discord.GetMessagesAsync(channelId, null, token);
        var envelopes = await _metadata.ReadEnvelopesInParallelAsync(messages, 2, token);
        var decoded = envelopes.Select(envelope => envelope.MessageId).ToHashSet(StringComparer.Ordinal);
        foreach (var message in messages.Where(message => !decoded.Contains(message.Id) &&
                     (message.Content?.Contains("\"fileId\"", StringComparison.Ordinal) == true ||
                      message.Content?.Contains("\"folderId\"", StringComparison.Ordinal) == true ||
                      message.Attachments.Any(attachment => attachment.FileName == MetadataService.FileName))))
        {
            using var json = await _metadata.ReadJsonAsync(message, token);
            if (json?.RootElement.TryGetProperty("entryType", out var kind) != true ||
                kind.GetString() is "file" or "folder" or "folderIndexHeader")
                throw new InvalidDataException("Há uma mensagem de metadados que não pôde ser validada.");
        }
        return (envelopes, messages.FirstOrDefault()?.Id ?? "");
    }

    private bool IsFolderBusyForAudit(FolderIndexMapping mapping) =>
        _publishingLibraryFolders.ContainsKey(mapping.FolderId) || _uploadIndexThreads.ContainsKey(mapping.ThreadId) ||
        _deferredFolderSerials.ContainsKey(mapping.FolderId) || _store.HasPendingFolderSerial(mapping.FolderId);

    private async Task<AuditResult> ReconcileAuditedFolderAsync(AuditedFolder folder,
        IReadOnlyDictionary<string, AppEntry> descriptors, IReadOnlyDictionary<string, AppEntry[]> entriesByIdentity,
        IReadOnlyDictionary<string, FolderIndexMapping> mappings, long revision, CancellationToken token)
    {
        var mapping = folder.Mapping;
        var id = mapping.FolderId;
        var missingRemoteSerial = mapping.SerialMessageId.Length == 0;
        var previous = await _serials.LoadFolderAsync(mapping, token, retainInMemory: false);
        if (previous == null && mapping.SerialMessageId.Length != 0)
        {
            // A missing local copy may be harmless, but a published serial we cannot verify
            // may contain the only surviving locator for a file.
            try
            {
                await _discord.GetMessageAsync(_settings.SerialChannelId, mapping.SerialMessageId, token);
                return AuditResult.Pending;
            }
            catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                missingRemoteSerial = true;
                previous = await _serials.LoadCachedFolderAsync(id, token, retainInMemory: false);
            }
        }

        var path = ResolveAuditedPath(id, descriptors);
        var ownEntry = descriptors.GetValueOrDefault(id);
        var descriptor = new FolderDescriptor(id,
            ownEntry?.ParentFolderId ?? previous?.ParentFolderId ?? folder.Header.ParentFolderId ?? RootFolderId,
            ownEntry?.Name ?? previous?.FolderName ?? folder.Header.Name, path);
        foreach (var entry in folder.Entries) entry.Path = path;
        var candidate = _serials.BuildFolderSerial(id, descriptor.ParentFolderId, descriptor.Name, folder.Entries, mappings);
        if (!missingRemoteSerial && previous != null && _serials.MatchesPublishedSnapshot(previous, candidate))
        {
            if (!IsFolderBusyForAudit(mapping) && revision == Volatile.Read(ref _libraryPublicationRevision) &&
                _store.CountCachedFolderDetails(id) != folder.Entries.Count)
                _store.CacheFolderEntriesFromIndex(id, folder.Entries, mapping);
            return AuditResult.Unchanged;
        }

        if (IsFolderBusyForAudit(mapping) || revision != Volatile.Read(ref _libraryPublicationRevision)) return AuditResult.Pending;
        var remaining = folder.Entries.Select(EntryIdentity).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (previous != null)
        {
            foreach (var child in previous.Children)
            {
                if (child.IsFolder && IsLibraryRootId(child.Id)) continue;
                var key = (child.IsFolder ? "folder:" : "file:") + child.Id;
                if (remaining.Contains(key)) continue;
                if (entriesByIdentity.TryGetValue(key, out var moved) &&
                    moved.Any(entry => !id.Equals(entry.ParentFolderId, StringComparison.OrdinalIgnoreCase)))
                    continue;

                // A deleted attachment may be removed from the summary. A live payload
                // with missing metadata stays indexed until a newer locator can be proved.
                if (child.ThreadId.Length == 0 || (child.IsFolder && mappings.ContainsKey(child.Id)) ||
                    !await IsAuditThreadMissingAsync(child.ThreadId, token))
                    return AuditResult.Pending;
            }
        }

        await _entryMutationGate.WaitAsync(token);
        try
        {
            if (IsFolderBusyForAudit(mapping) || revision != Volatile.Read(ref _libraryPublicationRevision) ||
                !_mappings.TryGetValue(id, out var current) || current != mapping)
                return AuditResult.Pending;

            var online = await _discord.GetMessageAsync(_settings.NamesChannelId, mapping.NamesMessageId, token);
            var onlineMappings = await _metadata.ReadFolderIndexMappingsInParallelAsync([online], 1, token);
            var latest = await _discord.GetMessagesAsync(mapping.ThreadId, 1, token);
            if (onlineMappings.Count != 1 || onlineMappings[0] != mapping ||
                (latest.FirstOrDefault()?.Id ?? "") != folder.LatestId ||
                revision != Volatile.Read(ref _libraryPublicationRevision))
                return AuditResult.Pending;

            await SynchronizeFolderSerialAsync(id, path, folder.Entries, token, auditedMapping: mapping,
                auditedDescriptor: descriptor);
            if (_mappings.TryGetValue(id, out var changed) && changed != mapping)
            {
                _store.CacheFolderEntriesFromIndex(id, folder.Entries, changed);
                RecordDescriptors(folder.Entries);
                return AuditResult.Repaired;
            }
            return AuditResult.Pending;
        }
        finally { _entryMutationGate.Release(); }
    }

    private async Task<bool> IsAuditThreadMissingAsync(string threadId, CancellationToken token)
    {
        try { await _discord.GetChannelAsync(threadId, token); return false; }
        catch (DiscordApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { return true; }
    }

    private static string ResolveAuditedPath(string id, IReadOnlyDictionary<string, AppEntry> descriptors)
    {
        var ancestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new Stack<string>();
        while (descriptors.TryGetValue(id, out var entry))
        {
            if (!ancestors.Add(id)) throw new InvalidDataException("O índice contém um ciclo de pastas.");
            names.Push(entry.Name);
            id = NormalizeFolderId(entry.ParentFolderId);
        }
        var root = id switch { TrashFolderId => TrashPath, SynchronizedRootFolderId => SynchronizedRootPath, _ => "/" };
        return PathRules.Normalize(root.TrimEnd('/') + "/" + string.Join("/", names));
    }

    private enum AuditResult { Unchanged, Repaired, Pending }

    private sealed record AuditedFolder(FolderIndexMapping Mapping, FolderIndexHeaderMetadata Header,
        string LatestId, List<AppEntry> Entries);
}
