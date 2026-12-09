using System.Collections.Concurrent;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    private readonly ConcurrentDictionary<string, byte> _pendingPhysicalCleanup = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PhysicalCleanupProgress> _visiblePhysicalCleanup = new(StringComparer.Ordinal);
    private IDisposable? _cleanupObserver;
    private SharedStorageManager? _cleanupRegistry;
    private int _cleanupGeneration;

    private sealed record PhysicalCleanupProgress(string Id, int Total)
    {
        public int Done;
        public long LastReport;
    }

    private void ObserveRegistryCleanup(AppRegistry registry)
    {
        var manager = registry.SharedStorage;
        if (ReferenceEquals(_cleanupRegistry, manager)) return;
        _cleanupObserver?.Dispose();
        _cleanupRegistry = manager;
        var generation = Volatile.Read(ref _cleanupGeneration);
        var token = RequireApi().PayloadLifetime;
        _cleanupObserver = manager.ObserveCleanup(update =>
        {
            if (_loggingOut || token.IsCancellationRequested || generation != Volatile.Read(ref _cleanupGeneration)) return false;
            if (update.Pending != null)
                foreach (var id in update.Pending) _pendingPhysicalCleanup.TryAdd(id, 0);
            if (update.Completed != null)
            {
                _pendingPhysicalCleanup.TryRemove(update.Completed, out _);
                if (_visiblePhysicalCleanup.TryRemove(update.Completed, out var progress))
                {
                    var done = Interlocked.Increment(ref progress.Done);
                    var now = Environment.TickCount64;
                    var last = Interlocked.Read(ref progress.LastReport);
                    if (done == progress.Total || (now - last >= 250 && Interlocked.CompareExchange(ref progress.LastReport, now, last) == last))
                        _ = ReportLibraryOperationAsync(progress.Id, done == progress.Total ? "done" : "cleanup", done, progress.Total);
                }
            }
            if (update.Waiting)
            {
                if (update.WaitingFor == null)
                    foreach (var pendingDisplay in _visiblePhysicalCleanup.Values.DistinctBy(display => display.Id)) ReportCleanupWaiting(pendingDisplay);
                else if (_visiblePhysicalCleanup.TryGetValue(update.WaitingFor, out var display)) ReportCleanupWaiting(display);
            }
            return !_pendingPhysicalCleanup.IsEmpty;
        }, token);
    }

    private void ReportCleanupWaiting(PhysicalCleanupProgress progress) =>
        _ = ReportLibraryOperationAsync(progress.Id, "cleanupWaiting", Volatile.Read(ref progress.Done), progress.Total);

    private async Task QueuePhysicalCleanupAsync(AppRegistry registry, string operationId, IReadOnlyList<StorageCleanupRecord> requests)
    {
        if (requests.Count == 0) return;
        ObserveRegistryCleanup(registry);
        var ids = requests.Select(request => request.OperationId).Distinct(StringComparer.Ordinal).ToArray();
        var progress = new PhysicalCleanupProgress(operationId + "-cleanup", ids.Length);
        await OpsAddAsync(progress.Id, "releaseStorage", "");
        await ReportLibraryOperationAsync(progress.Id, "cleanup", 0, progress.Total);
        foreach (var id in ids)
        {
            _pendingPhysicalCleanup.TryAdd(id, 0);
            _visiblePhysicalCleanup[id] = progress;
        }
        registry.SharedStorage.RequestCleanup();
    }

    private void ResetCleanupMonitoring()
    {
        Interlocked.Increment(ref _cleanupGeneration);
        _cleanupObserver?.Dispose(); _cleanupObserver = null; _cleanupRegistry = null;
        _pendingPhysicalCleanup.Clear();
        _visiblePhysicalCleanup.Clear();
    }
}
