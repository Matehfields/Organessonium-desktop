using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.IO;

namespace Organessonium.Services;

internal static class NetworkRetryPolicy
{
    private static readonly AsyncLocal<int> TransferDepth = new();
    private static readonly AsyncLocal<CancellationToken> TransferCancellation = new();
    private static readonly AsyncLocal<TransferNetworkStatus?> NetworkStatus = new();
    private static readonly AsyncLocal<RequestIdleTimeout?> RequestTimeout = new();
    internal const string WaitingMessage = "Aguardando rede...";
    internal static bool WaitingForTransferConnection => TransferDepth.Value > 0 && !TransferCancellation.Value.IsCancellationRequested;
    internal static bool IsWaitingForNetwork => NetworkStatus.Value?.Waiting == true;
    internal static TransferNetworkStatus? CaptureStatus() => NetworkStatus.Value;
    internal static IDisposable TransferScope(CancellationToken cancellationToken = default, Action? onNetworkWait = null,
        Action? onNetworkRestored = null, bool inheritNetworkStatus = true, bool forwardStatus = false)
    {
        var previous = TransferCancellation.Value;
        var previousWait = NetworkStatus.Value;
        if (cancellationToken.CanBeCanceled) TransferCancellation.Value = cancellationToken;
        if (onNetworkWait != null) NetworkStatus.Value = new(TransferCancellation.Value, onNetworkWait, onNetworkRestored, forwardStatus);
        else if (!inheritNetworkStatus) NetworkStatus.Value = null;
        TransferDepth.Value++;
        return new TransferWaitScope(previous, previousWait);
    }
    private sealed class TransferWaitScope(CancellationToken previous, TransferNetworkStatus? previousWait) : IDisposable
    {
        public void Dispose()
        {
            TransferDepth.Value = Math.Max(0, TransferDepth.Value - 1);
            TransferCancellation.Value = previous;
            NetworkStatus.Value = previousWait;
        }
    }

    internal sealed class TransferNetworkStatus(CancellationToken token, Action onWait, Action? onRestored, bool forwardStatus)
    {
        private readonly object _sync = new();
        private bool _waiting;
        internal bool Waiting { get { lock (_sync) return _waiting; } }
        internal bool Report(bool waiting)
        {
            lock (_sync)
            {
                if (token.IsCancellationRequested) return false;
                if (_waiting == waiting && !forwardStatus) return true;
                _waiting = waiting;
                if (waiting) onWait(); else onRestored?.Invoke();
                return true;
            }
        }
    }
    public static bool IsTransient(Exception exception)
    {
        if (TransferMemoryPressureException.Find(exception) != null) return false;
        if (exception is AggregateException aggregate)
            return aggregate.InnerExceptions.Count > 0 && aggregate.Flatten().InnerExceptions.All(IsTransient);
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is TimeoutException or OperationCanceledException) return true;
            if (current is DiscordApiException api && api.StatusCode != HttpStatusCode.TooManyRequests && IsTransientStatus(api.StatusCode)) return true;
            if (current is SocketException || current is HttpRequestException http &&
                (http.StatusCode == null || IsTransientStatus(http.StatusCode)))
            {
                return true;
            }

            if (string.Equals(current.GetType().Name, "HttpIOException", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsTransientStatus(HttpStatusCode? statusCode)
    {
        if (!statusCode.HasValue)
        {
            return false;
        }

        var status = (int)statusCode.Value;
        return status is 408 or 429 or 500 or 502 or 503 or 504 or 520;
    }

    public static Task DelayAsync(int attempt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReportNetworkWait();
        var exponent = Math.Min(Math.Max(0, attempt - 1), 5);
        var delayMs = Math.Min(15000, 500 * Math.Pow(2, exponent));
        return Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken);
    }

    internal static bool ReportNetworkWait() => !TransferCancellation.Value.IsCancellationRequested && NetworkStatus.Value?.Report(true) == true;
    internal static void ReportNetworkRestored()
    {
        if (!TransferCancellation.Value.IsCancellationRequested) NetworkStatus.Value?.Report(false);
    }

    internal static async Task<HttpResponseMessage> SendRestAsync(HttpClient client, HttpRequestMessage request,
        TimeSpan inactivity, CancellationToken token)
    {
        using var timeout = new RequestIdleTimeout(inactivity, token);
        var previous = RequestTimeout.Value;
        RequestTimeout.Value = timeout;
        try { return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        { throw new HttpRequestException("A conexão com o Discord ficou sem resposta.", new TimeoutException("Inatividade na requisição.", error)); }
        finally { RequestTimeout.Value = previous; }
    }

    // A slow source or memory admission is local work, not a network timeout.
    internal static IDisposable? SuspendRequestTimeout() => RequestTimeout.Value?.Suspend();
    internal static void ReportUploadWrite()
    {
        if (RequestTimeout.Value is { } timeout)
        {
            timeout.Touch();
            if (IsWaitingForNetwork) ReportNetworkRestored();
        }
    }

    private sealed class RequestIdleTimeout : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private readonly TimeSpan _interval;
        private readonly object _sync = new();
        private int _suspended;
        private bool _disposed;

        internal RequestIdleTimeout(TimeSpan interval, CancellationToken token)
        {
            _interval = interval;
            _source = CancellationTokenSource.CreateLinkedTokenSource(token);
            _source.CancelAfter(interval);
        }

        internal CancellationToken Token => _source.Token;
        internal void Touch()
        {
            lock (_sync) { if (!_disposed && _suspended == 0) _source.CancelAfter(_interval); }
        }

        internal IDisposable Suspend()
        {
            lock (_sync)
            {
                if (!_disposed && _suspended++ == 0) _source.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            return new Suspension(this);
        }

        private void Resume()
        {
            lock (_sync) { if (!_disposed && --_suspended == 0) _source.CancelAfter(_interval); }
        }

        private sealed class Suspension(RequestIdleTimeout owner) : IDisposable
        {
            public void Dispose() => owner.Resume();
        }

        public void Dispose()
        {
            lock (_sync) { _disposed = true; _source.Dispose(); }
        }
    }

    internal static async Task<HttpResponseMessage> SendDownloadAsync(HttpClient client, HttpRequestMessage request,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) ReportNetworkRestored();
            return response;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        { throw new TimeoutException("A conexão não respondeu durante o download.", error); }
    }

    internal static async ValueTask<int> ReadDownloadAsync(Stream input, Memory<byte> buffer, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read > 0) ReportNetworkRestored();
            return read;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        { throw new TimeoutException("A conexão deixou de receber dados durante o download.", error); }
    }
}
