namespace Organessonium.Services;

internal sealed class DownloadConcurrencyRegistry
{
    private readonly object _sync = new();
    private readonly HashSet<AdaptiveUploadGate> _active = [];
    private int? _configuredWorkers;

    internal IDisposable Register(AdaptiveUploadGate gate)
    {
        lock (_sync)
        {
            if (_configuredWorkers is int workers) gate.Reconfigure(workers, adaptive: false);
            _active.Add(gate);
        }
        return new Registration(this, gate);
    }

    internal void Apply(int workers)
    {
        lock (_sync)
        {
            if (_configuredWorkers == workers) return;
            _configuredWorkers = workers;
            foreach (var gate in _active) gate.Reconfigure(workers, adaptive: false);
        }
    }

    private sealed class Registration(DownloadConcurrencyRegistry owner, AdaptiveUploadGate gate) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._sync) owner._active.Remove(gate);
        }
    }
}
