using System.Diagnostics;

namespace Organessonium.Services;

internal static class RamUploadBudget
{
    internal const int MaxResidentChunks = 20;
    internal static readonly UploadChunkBufferPool Pool = new();
    internal static readonly SemaphoreSlim Batches = new(16, 16);
    internal static readonly SemaphoreSlim PendingMessages = new(DiscordLimits.MaxPendingUploadMessages, DiscordLimits.MaxPendingUploadMessages);
    internal static readonly SemaphoreSlim Chunks = new(16 * DiscordLimits.AttachmentsPerMessage, 16 * DiscordLimits.AttachmentsPerMessage);
    internal static readonly SemaphoreSlim Preparation = new(2, 2);
    private const long ManagedAdmissionBytes = 448L * 1024 * 1024;
    internal static readonly long NormalTransferBytes = HardwareDefaults.Current.TransferMemoryBytes;
    internal const long ForcedTransferBytes = 1024L * 1024 * 1024;
    private const long ScratchAndPoolBytes = 2L * DiscordLimits.AttachmentBytes + UploadChunkBufferPool.FreeBufferLimit + 16L * 1024 * 1024;
    // Leave room for deferred bodies and retries, even if forced mode is turned off while prefetched chunks are held.
    internal static long NormalPayloadBytes => NormalTransferBytes - ScratchAndPoolBytes;
    private static readonly long PrefetchLimit = NormalPayloadBytes - 2L * DiscordLimits.AttachmentBytes;
    private static readonly object Sync = new();
    private static long _reserved;
    private static long _prefetched;
    private static long _transferLimit = NormalTransferBytes;
    private static TaskCompletionSource _transferCapacityChanged = NewCapacitySignal();
    private static long _externalNativeReserved, _externalManagedReserved;
    private static int _priorityWaiters;
    private static long _lastCollection;
    private const long DrainAdmissionBytes = AppMemoryBudget.LimitBytes - AppMemoryBudget.NativeHeadroomBytes;

    private static TaskCompletionSource NewCapacitySignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static void SetForcedTransferMode(bool forced)
    {
        lock (Sync)
        {
            var limit = forced ? ForcedTransferBytes : NormalTransferBytes;
            if (limit == _transferLimit) return;
            _transferLimit = limit;
            NotifyTransferCapacityChanged();
        }
    }

    private static void NotifyTransferCapacityChanged()
    {
        var waiting = _transferCapacityChanged;
        _transferCapacityChanged = NewCapacitySignal();
        waiting.TrySetResult();
    }

    internal static int PipelineBatchChunks(int partBytes)
    {
        lock (Sync)
        {
            var chunks = (_transferLimit - ScratchAndPoolBytes) / (2L * Math.Max(1, partBytes));
            return (int)Math.Clamp(chunks, 1, Math.Min(MaxResidentChunks / 2, DiscordLimits.AttachmentsPerMessage));
        }
    }

    internal static Task<IDisposable> ReserveAsync(int chunks, CancellationToken token) =>
        ReserveBytesAsync(checked((long)chunks * DiscordLimits.AttachmentBytes), token);

    internal static async Task<IDisposable> ReserveBytesAsync(long bytes, CancellationToken token)
    {
        await ReserveTransferBytesAsync(bytes, prefetched: false, token).ConfigureAwait(false);
        return new Reservation(bytes, bytes, external: false);
    }

    internal static async Task<IDisposable?[]> ReservePrefetchedPartsAsync(IReadOnlyList<PreparedUploadPart> parts, CancellationToken token)
    {
        // Reserve the group atomically, then return each attachment's capacity as its body drains.
        var bytes = parts.Sum(part => part.Length);
        await ReserveTransferBytesAsync(bytes, prefetched: true, token).ConfigureAwait(false);
        return parts.Select(part => (IDisposable?)new Reservation(part.Length, part.Length, external: false, prefetched: true)).ToArray();
    }

    private static async Task ReserveTransferBytesAsync(long bytes, bool prefetched, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task changed;
            lock (Sync)
            {
                var available = _transferLimit - ScratchAndPoolBytes;
                if (bytes > available || (prefetched && bytes > PrefetchLimit)) throw new TransferMemoryPressureException();
                if (bytes <= available - _reserved && (!prefetched || bytes <= PrefetchLimit - _prefetched))
                {
                    _reserved += bytes;
                    if (prefetched) _prefetched += bytes;
                    return;
                }
                changed = _transferCapacityChanged.Task;
            }
            await changed.WaitAsync(token).ConfigureAwait(false);
        }
    }

    internal static Task<IDisposable> ReserveExternalBytesAsync(long nativeBytes, long managedBytes, CancellationToken token,
        bool priority = false) => ReserveExternalCoreAsync(nativeBytes, managedBytes, priority, token);

    private static async Task<IDisposable> ReserveExternalCoreAsync(long bytes, long managedBytes, bool priority, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        if (managedBytes < 0 || managedBytes > bytes) throw new ArgumentOutOfRangeException(nameof(managedBytes));
        if (priority) Interlocked.Increment(ref _priorityWaiters);
        try { return await WaitForExternalReservationAsync(bytes, managedBytes, priority, token).ConfigureAwait(false); }
        finally { if (priority) Interlocked.Decrement(ref _priorityWaiters); }
    }

    private static async Task<IDisposable> WaitForExternalReservationAsync(long bytes, long managedBytes,
        bool priority, CancellationToken token)
    {
        var waiting = Stopwatch.StartNew();
        long emptySince = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            lock (Sync)
            {
                var pool = Pool.AllocatedBytes;
                var nativeExternal = _externalNativeReserved + bytes;
                var managedExternal = _externalManagedReserved + managedBytes;
                var nativeBaseline = Math.Max(0, AppMemoryBudget.CommittedBytes() - pool);
                var managedBaseline = Math.Max(0, GC.GetTotalMemory(false) - pool);
                // Preview admission retains its own headroom. Transfer buffers have a separate limit.
                var admission = waiting.Elapsed >= TimeSpan.FromSeconds(2) ? DrainAdmissionBytes : AppMemoryBudget.AdmissionBytes;
                if ((priority || Volatile.Read(ref _priorityWaiters) == 0) &&
                    nativeBaseline + nativeExternal <= admission &&
                    managedBaseline + managedExternal <= ManagedAdmissionBytes)
                {
                    _externalNativeReserved += bytes;
                    _externalManagedReserved += managedBytes;
                    return new Reservation(bytes, managedBytes, external: true);
                }
                if (_reserved == 0 && _externalNativeReserved == 0 && _externalManagedReserved == 0)
                {
                    Pool.TrimFreeBuffers();
                    if (emptySince == 0) emptySince = Environment.TickCount64;
                    if (Environment.TickCount64 - emptySince >= 30_000)
                        throw new TransferMemoryPressureException();
                }
                else emptySince = 0;
            }
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _lastCollection);
            if (now - last >= 5000 && Interlocked.CompareExchange(ref _lastCollection, now, last) == last)
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            await Task.Delay(200, token).ConfigureAwait(false);
        }
    }

    private sealed class Reservation(long bytes, long managedBytes, bool external, bool prefetched = false) : IDisposable
    {
        private long _bytes = bytes;
        public void Dispose()
        {
            var release = Interlocked.Exchange(ref _bytes, 0);
            if (release == 0) return;
            lock (Sync)
            {
                if (external)
                {
                    _externalNativeReserved -= release;
                    _externalManagedReserved -= managedBytes;
                }
                else
                {
                    _reserved -= release;
                    if (prefetched) _prefetched -= release;
                    NotifyTransferCapacityChanged();
                }
            }
        }
    }
}

internal sealed class TransferMemoryPressureException() : System.IO.IOException(
    "Esta etapa excede a memória disponível no limite configurado. Ajuste o modo de transferência e retome.")
{
    internal static TransferMemoryPressureException? Find(Exception error)
    {
        for (var current = error; current != null; current = current.InnerException)
            if (current is TransferMemoryPressureException pressure) return pressure;
        return null;
    }
}
