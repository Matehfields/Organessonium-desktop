using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    private readonly object _uploadQueueSync = new();
    private UploadQueueResources? _uploadQueueResources;

    private UploadQueueLease AcquireUploadQueue(AppSettings settings)
    {
        lock (_uploadQueueSync)
        {
            var queue = _uploadQueueResources ??= new UploadQueueResources(settings);
            queue.Users++;
            return new UploadQueueLease(this, queue);
        }
    }

    private sealed class UploadQueueResources : IDisposable
    {
        internal readonly SemaphoreSlim OriginalFiles;
        internal readonly SemaphoreSlim SmallOriginals = new(DiscordLimits.MaxActiveSharedOriginalFiles, DiscordLimits.MaxActiveSharedOriginalFiles);
        internal readonly SemaphoreSlim PendingFiles = new(DiscordLimits.MaxPendingUploadFiles, DiscordLimits.MaxPendingUploadFiles);
        internal readonly AdaptiveUploadGate Network;
        internal readonly UploadMemoryCoordinator Memory;
        private readonly IDisposable _liveNetwork;
        internal int Users;
        internal int Publishing;

        internal UploadQueueResources(AppSettings settings)
        {
            var files = Math.Clamp(settings.MaxParallelUploads, 1, DiscordLimits.MaxPendingUploadFiles);
            OriginalFiles = new SemaphoreSlim(files, files);
            Network = new AdaptiveUploadGate(settings.EffectiveUploadThreads, adaptive: !settings.ForceUploadParallelism);
            _liveNetwork = UploadConcurrencyRegistry.Register(Network);
            Memory = new UploadMemoryCoordinator(settings.EffectiveUploadThreads, forceParallelism: settings.ForceUploadParallelism);
        }

        public void Dispose()
        {
            _liveNetwork.Dispose();
            Network.Dispose();
            Memory.Dispose();
            OriginalFiles.Dispose();
            SmallOriginals.Dispose();
            PendingFiles.Dispose();
        }
    }

    private sealed class UploadQueueLease(AppController owner, UploadQueueResources queue) : IDisposable
    {
        private int _disposed;
        internal UploadQueueResources Queue => queue;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (owner._uploadQueueSync)
            {
                if (--queue.Users != 0) return;
                owner._uploadQueueResources = null;
                queue.Dispose();
            }
        }
    }
}
