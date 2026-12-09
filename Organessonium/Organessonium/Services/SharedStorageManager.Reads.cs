using System.IO;
using Organessonium.Models;

namespace Organessonium.Services;

public sealed class StorageReadContext
{
    internal SharedStorageManager Manager { get; }
    internal StorageReadContext(SharedStorageManager manager) => Manager = manager;
}

internal sealed partial class SharedStorageManager
{
    internal async Task<StorageReadLease> BeginReadAsync(string scope, List<StoragePayloadVersion> payloads, CancellationToken token)
    {
        await using var priority = PrioritizeUploads();
        await _gate.WaitAsync(token);
        try
        {
            if (!_maintenance.ActiveReads.TryAdd(scope, payloads))
                throw new IOException("Já existe uma leitura ativa para esta transferência.");
            return new StorageReadLease(this, scope);
        }
        finally { _gate.Release(); }
    }

    private async Task RecoverOwnedReadsAsync(CancellationToken token, IReadOnlySet<string>? requestedFiles)
    {
        var references = _references.Values.Where(reference => reference.OwnerId == OwnerId && reference.State == "live" &&
            (requestedFiles == null || requestedFiles.Contains(reference.FileId)) &&
            (reference.Scope.StartsWith("preview:", StringComparison.Ordinal) || reference.Scope.StartsWith("download:", StringComparison.Ordinal) ||
                reference.Scope.StartsWith("upload:", StringComparison.Ordinal)) &&
            !_maintenance.ActiveReads.ContainsKey(reference.Scope)).ToArray();
        if (references.Length == 0) return;
        var transfers = (await new TransferStateRepository(_store.TransfersDirectory).LoadActiveAsync(token))
            .Where(state => TransferStatuses.IsRecoverable(state.Status))
            .Select(state => (state.TransferType == TransferTypes.Download ? "download:" : "upload:") + state.TransferId).ToHashSet(StringComparer.Ordinal);
        foreach (var reference in references.Where(reference => !transfers.Contains(reference.Scope)))
        {
            await ReleaseReferenceAsync(reference.Scope, reference.FileId, token);
            reference.State = "released";
        }
    }

    internal sealed class StorageReadLease(SharedStorageManager manager, string scope) : IAsyncDisposable
    {
        private int _disposed;
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                manager._maintenance.ActiveReads.TryRemove(scope, out _);
                manager.ResumeDeferredMaintenance();
            }
            return ValueTask.CompletedTask;
        }
    }
}
