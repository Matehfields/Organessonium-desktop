namespace Organessonium.Services;

internal static class DownloadConcurrencyRegistry
{
    private static readonly object Sync = new();
    private static readonly HashSet<AdaptiveUploadGate> Active = [];
    private static int? _configuredWorkers;

    internal static IDisposable Register(AdaptiveUploadGate gate)
    {
        lock (Sync)
        {
            if (_configuredWorkers is int workers) gate.Reconfigure(workers, adaptive: false);
            Active.Add(gate);
        }
        return new Registration(gate);
    }

    internal static void Apply(int workers)
    {
        lock (Sync)
        {
            if (_configuredWorkers == workers) return;
            _configuredWorkers = workers;
            foreach (var gate in Active) gate.Reconfigure(workers, adaptive: false);
        }
    }

    private sealed class Registration(AdaptiveUploadGate gate) : IDisposable
    {
        public void Dispose()
        {
            lock (Sync) Active.Remove(gate);
        }
    }
}
