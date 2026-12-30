using System.IO;
using System.Security.Cryptography;

namespace Organessonium.Services;

// The network and disk may finish regions out of order. Retain their already admitted
// plaintext buffers only until the SHA-256 prefix reaches them, then return the memory.
internal sealed class DownloadIntegrity : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<int, (ReadOnlyMemory<byte> Bytes, IDisposable Owner)> _pending = [];
    private IncrementalHash _whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private TaskCompletionSource _advanced = NewSignal();
    private int _next;

    internal int PrefixCount { get { lock (_sync) return _next; } }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void Add(int index, ReadOnlyMemory<byte> bytes, IDisposable owner)
    {
        lock (_sync)
        {
            if (index < _next || !_pending.TryAdd(index, (bytes, owner)))
                throw new InvalidDataException("O digest do download recebeu uma região duplicada.");
            Drain();
        }
    }

    // Large legacy plaintext attachments can stream directly while they own the next digest position.
    internal async Task<IncrementalHash> BeginStreamingAsync(int index, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task advanced;
            lock (_sync)
            {
                if (index == _next) return _whole.Clone();
                if (index < _next) throw new InvalidDataException("A região já pertence ao digest do download.");
                advanced = _advanced.Task;
            }
            await advanced.WaitAsync(token).ConfigureAwait(false);
        }
    }

    internal void CommitStreaming(int index, IncrementalHash candidate)
    {
        lock (_sync)
        {
            if (index != _next) throw new InvalidDataException("A região não corresponde à posição do digest do download.");
            var confirmed = candidate.Clone();
            _whole.Dispose();
            _whole = confirmed;
            _next++;
            Drain();
        }
    }

    private void Drain()
    {
        while (_pending.Remove(_next, out var region))
        {
            try { _whole.AppendData(region.Bytes.Span); }
            finally { region.Owner.Dispose(); }
            _next++;
        }
        var previous = _advanced;
        _advanced = NewSignal();
        previous.TrySetResult();
    }

    internal string Complete(int count)
    {
        lock (_sync)
        {
            if (_next != count || _pending.Count != 0)
                throw new InvalidDataException("O digest do download não contém todas as regiões.");
            return Convert.ToHexStringLower(_whole.GetCurrentHash());
        }
    }

    internal void ReleasePending()
    {
        lock (_sync)
        {
            foreach (var region in _pending.Values) region.Owner.Dispose();
            _pending.Clear();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            ReleasePending();
            _whole.Dispose();
        }
    }
}
