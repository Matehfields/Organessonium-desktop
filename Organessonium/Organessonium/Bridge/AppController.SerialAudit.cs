using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    private readonly SemaphoreSlim _serialSummaryGate = new(1, 1);
    private int _libraryAuditRunning;

    private async Task RefreshSerialSummaryAsync(AppRegistry registry, CancellationToken token)
    {
        await _serialSummaryGate.WaitAsync(token);
        Task? delivery = null;
        void Report(LibrarySerialProgress progress)
        {
            if (!_loggingOut && ReferenceEquals(registry, _registry))
                delivery = _bridge.CallAsync("_onLibrarySerialProgress", progress);
        }

        async Task ReadAsync(bool localOnly)
        {
            var revision = Interlocked.Read(ref _localStatisticsRevision);
            var totals = await Task.Run(() => registry.ReadLibrarySerialStatisticsAsync(localOnly, Report, token), token);
            if (delivery != null) await delivery;
            if (totals != null) await PublishCurrentLibraryStatisticsAsync(registry, totals, revision);
        }

        try
        {
            await ReadAsync(localOnly: true);
            Report(new LibrarySerialProgress("remote", 0, 0, 0, 0));
            await registry.RefreshMappingsAsync(token);
            await ReadAsync(localOnly: false);
        }
        finally
        {
            try
            {
                if (delivery != null) await delivery;
                if (!_loggingOut && ReferenceEquals(registry, _registry))
                    await _bridge.CallAsync("_onLibrarySerialProgress", (object?)null);
            }
            finally { _serialSummaryGate.Release(); }
        }
    }

    private async Task RunLibraryAuditAsync(AppRegistry registry, CancellationToken token, bool refreshMappings = false)
    {
        if (Interlocked.CompareExchange(ref _libraryAuditRunning, 1, 0) != 0) return;
        var last = new LibraryAuditProgress("reading", 0, 0, 0, 0, 0);
        Task? delivery = null;
        void Report(LibraryAuditProgress progress)
        {
            last = progress;
            if (!_loggingOut && ReferenceEquals(registry, _registry) && progress.Phase != "done")
                delivery = _bridge.CallAsync("_onLibraryAuditProgress", progress);
        }

        try
        {
            Report(last);
            if (refreshMappings) await registry.RefreshMappingsAsync(token);
            var report = await Task.Run(() => registry.ReconcileLibrarySerialsAsync(Report, token), token);
            if (delivery != null) await delivery;
            if (!_loggingOut && ReferenceEquals(registry, _registry))
            {
                if (report.Repaired > 0 || _store.LoadLibraryStatistics() == null)
                {
                    var revision = Interlocked.Read(ref _localStatisticsRevision);
                    var totals = await Task.Run(() => registry.ReadLibrarySerialStatisticsAsync(true, null, token), token);
                    if (totals != null) await PublishCurrentLibraryStatisticsAsync(registry, totals, revision);
                    if (report.Repaired > 0) await RefreshVisibleLibrarySerialsAsync(registry, token);
                }
                await _bridge.CallAsync("_onLibraryAuditProgress", report);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            AppLogger.Error("Registry.SerialAudit", error);
            if (!_loggingOut && ReferenceEquals(registry, _registry))
                await _bridge.CallAsync("_onLibraryAuditProgress", last with { Phase = "error" });
        }
        finally { Interlocked.Exchange(ref _libraryAuditRunning, 0); }
    }

    private async Task RefreshVisibleLibrarySerialsAsync(AppRegistry registry, CancellationToken token,
        bool loadRoot = false)
    {
        if (_loggingOut || !ReferenceEquals(registry, _registry)) return;
        var path = _currentPath;
        var folders = path == AppRegistry.TrashPath ? [AppRegistry.TrashFolderId] : FindLoadedFolderIdsAtPath(path);
        if (path == "/" || loadRoot)
        {
            var root = await registry.LoadFolderSerialAsync(AppRegistry.RootFolderId, "/", token,
                allowMetadataFallback: loadRoot);
            if (_loggingOut || !ReferenceEquals(registry, _registry)) return;
            ReplaceLoadedFolder(AppRegistry.RootFolderId, root);
        }
        if (path != "/")
        {
            foreach (var folderId in folders)
            {
                var entries = await registry.LoadFolderSerialAsync(folderId, path, token, allowMetadataFallback: false);
                if (_loggingOut || !ReferenceEquals(registry, _registry)) return;
                ReplaceLoadedFolder(folderId, entries);
            }
        }
        await _bridge.CallAsync("_onAppsLoaded", _loadedApps);
    }
}
