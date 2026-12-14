using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Serialization;
using Organessonium.Models;

namespace Organessonium.Services;

internal sealed record LibrarySerialProgress(
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("read")] int Read,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("items")] int Items,
    [property: JsonPropertyName("bytes")] long Bytes);

public sealed partial class AppRegistry
{
    private static bool IsLibraryFolderIndex(FolderIndexMapping mapping) =>
        mapping.FolderId is not (StorageJournalFolderId or SerialIndexService.FavoritesSerialId);

    private static bool IsLibraryRootId(string folderId) =>
        string.Equals(folderId, RootFolderId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(folderId, TrashFolderId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(folderId, SynchronizedRootFolderId, StringComparison.OrdinalIgnoreCase);

    private static bool IsLibraryRootEntry(AppEntry entry) => entry.Type == "folder" && IsLibraryRootId(entry.FolderId);

    internal async Task<LibraryStatistics?> ReadLibrarySerialStatisticsAsync(bool localOnly,
        Action<LibrarySerialProgress>? progress, CancellationToken token)
    {
        var mappings = MappingSnapshot();
        var roots = new[] { RootFolderId, TrashFolderId, SynchronizedRootFolderId }
            .Where(id => id == RootFolderId || mappings.ContainsKey(id) || _serials.HasCachedFolder(id)).ToArray();
        var ids = mappings.Values.Where(IsLibraryFolderIndex).Select(mapping => mapping.FolderId)
            .Concat(roots).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var serials = await ReadSerialSnapshotsAsync(ids, mappings, localOnly, progress, token);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = 0L;
        var folders = 0L;
        var bytes = 0L;
        async Task<bool> SumTreeAsync(string id)
        {
            if (!visited.Add(id)) return true;
            if (!serials.TryGetValue(id, out var serial))
            {
                // Older standalone child serials may exist without a names mapping.
                if (mappings.ContainsKey(id) || !_serials.HasCachedFolder(id)) return false;
                try { serial = await _serials.LoadCachedFolderAsync(id, token, retainInMemory: false); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    AppLogger.Error("Registry.StandaloneSerialStatistics", error, id);
                    return false;
                }
                if (serial?.Kind != FolderSerialKind.Folder) return false;
            }
            files += serial.Children.Count(child => !child.IsFolder);
            bytes = checked(bytes + Math.Max(0, serial.Aggregate.TotalBytes));
            foreach (var child in serial.Children.Where(child => child.IsFolder && !IsLibraryRootId(child.Id)))
            {
                folders++;
                if (!await SumTreeAsync(child.Id)) return false;
            }
            return true;
        }

        foreach (var root in roots)
            if (!await SumTreeAsync(root)) return null;
        // A mapping changed while these snapshots were read. Leave the previous total visible.
        if (!localOnly && visited.Any(id => mappings.GetValueOrDefault(id) != _mappings.GetValueOrDefault(id)))
            return null;
        return new LibraryStatistics(files, folders, bytes);
    }

    private async Task<IReadOnlyDictionary<string, FolderSerial>> ReadSerialSnapshotsAsync(
        IReadOnlyList<string> ids, IReadOnlyDictionary<string, FolderIndexMapping> mappings, bool localOnly,
        Action<LibrarySerialProgress>? progress, CancellationToken token)
    {
        var snapshots = new ConcurrentDictionary<string, FolderSerial>(StringComparer.OrdinalIgnoreCase);
        var update = new object();
        var changed = new ConcurrentBag<FolderIndexMapping>();
        var phase = localOnly ? "local" : "remote";
        var timer = Stopwatch.StartNew();
        int completed = 0, items = 0;
        long bytes = 0;
        progress?.Invoke(new LibrarySerialProgress(phase, 0, ids.Count, 0, 0));

        void Report(FolderSerial? serial)
        {
            lock (update)
            {
                completed++;
                if (serial != null)
                {
                    snapshots[serial.FolderId] = serial;
                    items += serial.Children.Count(child => !child.IsFolder || !IsLibraryRootId(child.Id));
                    bytes = checked(bytes + Math.Max(0, serial.Aggregate.TotalBytes));
                }
                if (completed == ids.Count || timer.ElapsedMilliseconds >= 50)
                {
                    progress?.Invoke(new LibrarySerialProgress(phase, completed, ids.Count, items, bytes));
                    timer.Restart();
                }
            }
        }

        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, async (id, ct) =>
        {
            FolderSerial? serial = null;
            try
            {
                if (mappings.TryGetValue(id, out var mapping) &&
                    !await _serials.HasMatchingCacheAsync(mapping, ct))
                {
                    if (localOnly) Report(null);
                    else changed.Add(mapping);
                    return;
                }
                serial = await _serials.LoadCachedFolderAsync(id, ct, retainInMemory: false);
                if (!localOnly && serial == null && mappings.TryGetValue(id, out var unreadable))
                {
                    changed.Add(unreadable);
                    return;
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLogger.Error("Registry.SerialStatisticsCache", error, id);
                if (!localOnly && mappings.TryGetValue(id, out var unreadable))
                {
                    changed.Add(unreadable);
                    return;
                }
            }
            Report(serial?.Kind == FolderSerialKind.Folder ? serial : null);
        });

        if (changed.IsEmpty) return snapshots;
        IReadOnlyDictionary<string, DiscordMessageDto>? listed = null;
        var messageIds = changed.Select(mapping => mapping.SerialMessageId).Where(id => id.Length > 0).ToArray();
        if (messageIds.Length >= 6 && _settings.SerialChannelId.Length > 0)
        {
            listed = await _discord.GetMessagesByIdsAsync(_settings.SerialChannelId, messageIds, token);
        }

        await Parallel.ForEachAsync(changed, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, async (mapping, ct) =>
        {
            FolderSerial? serial = null;
            try
            {
                serial = await _serials.LoadFolderAsync(mapping, ct, retainInMemory: false,
                    listedMessage: listed?.GetValueOrDefault(mapping.SerialMessageId));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                AppLogger.Error("Registry.SerialStatisticsRemote", error, mapping.FolderId);
            }
            Report(serial?.Kind == FolderSerialKind.Folder ? serial : null);
        });

        return snapshots;
    }
}
