using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Organessonium.Services;

public sealed partial class DiscordApiClient
{
    private readonly CancellationTokenSource _payloadLifetime = new();
    internal CancellationToken PayloadLifetime => _payloadLifetime.Token;
    private readonly ConcurrentDictionary<(string Thread, string Message), CachedPayloadMessage> _payloadMessages = new();
    private readonly object _payloadLookupSync = new();
    private static readonly ConcurrentDictionary<string, ThreadWriteState> ThreadWriters = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> AttachmentEditGates = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte> SharedThreadIds = new(StringComparer.Ordinal);

    internal void RegisterSharedThread(string threadId) => SharedThreadIds[_storageAccountKey + ":" + threadId] = 0;
    internal bool IsSharedThread(string threadId) => SharedThreadIds.ContainsKey(_storageAccountKey + ":" + threadId);
    internal bool HasThreadWriter(string threadId) => ThreadWriters.TryGetValue(_storageAccountKey + ":" + threadId, out var state) && Volatile.Read(ref state.Users) > 0;

    internal async Task<bool> DeleteEmptySharedThreadAsync(string threadId, DiscordMessageDto control, CancellationToken token)
    {
        if (!IsSharedThread(threadId)) throw new InvalidOperationException("A remoção vazia exige um pool reconhecido.");
        var state = ThreadWriters.GetOrAdd(_storageAccountKey + ":" + threadId, _ => new ThreadWriteState());
        await state.Gate.WaitAsync(token);
        try
        {
            if (state.Users != 0 || (await GetChannelAsync(threadId, token)).ThreadMetadata?.Locked == true) return false;
            var messages = await GetMessagesAsync(threadId, 2, token);
            if (messages.Count != 1 || messages[0].Id != control.Id || messages[0].Content != control.Content || messages[0].Attachments.Count != 0) return false;
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"channels/{threadId}"), token);
            return true;
        }
        finally { state.Gate.Release(); }
    }

    internal async Task<bool> ArchiveIdleThreadAsync(string threadId, CancellationToken token)
    {
        var state = ThreadWriters.GetOrAdd(_storageAccountKey + ":" + threadId, _ => new ThreadWriteState());
        await state.Gate.WaitAsync(token);
        try
        {
            if (state.Users != 0) return false;
            var channel = await GetChannelAsync(threadId, token);
            if (channel.ThreadMetadata?.Locked == true || channel.ThreadMetadata?.Archived == true) return false;
            await ArchiveThreadAsync(threadId, token);
            return true;
        }
        finally { state.Gate.Release(); }
    }

    public void InvalidatePayloadMessage(string threadId, string messageId) => _payloadMessages.TryRemove((threadId, messageId), out _);

    public async Task<DiscordMessageDto> ResolvePayloadMessageAsync(string threadId, string messageId,
        CancellationToken token = default, bool refresh = false)
    {
        token.ThrowIfCancellationRequested();
        var key = (threadId, messageId);
        CachedPayloadMessage cached;
        lock (_payloadLookupSync)
        {
            if (_payloadMessages.TryGetValue(key, out var old) && old.Message.IsValueCreated && old.Message.Value.IsCompleted &&
                (refresh || old.Created < DateTimeOffset.UtcNow.AddSeconds(-DiscordLimits.ResolvedMessageCacheSeconds))) _payloadMessages.TryRemove(key, out _);
            if (!_payloadMessages.TryGetValue(key, out cached!))
            {
                if (_payloadMessages.Count >= DiscordLimits.ResolvedMessageCacheEntries)
                    foreach (var item in _payloadMessages.Where(item => item.Value.Message.IsValueCreated && item.Value.Message.Value.IsCompleted)
                        .OrderBy(item => item.Value.Created).Take(Math.Max(1, _payloadMessages.Count / 8))) _payloadMessages.TryRemove(item.Key, out _);
                if (_payloadMessages.Count >= DiscordLimits.ResolvedMessageCacheEntries)
                    throw new IOException("A resolução de mensagens está ocupada; tente novamente após a confirmação das solicitações atuais.");
                cached = new CachedPayloadMessage(PayloadLifetime,
                    cancellation => GetMessageAsync(threadId, messageId, cancellation, waitForTransientNetwork: true));
                _payloadMessages[key] = cached;
            }
            cached.Waiters++;
        }
        var observer = NetworkRetryPolicy.CaptureStatus();
        try
        {
            cached.Subscribe(observer);
            return await cached.Message.Value.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            cached.Unsubscribe(observer);
            bool cancel;
            lock (_payloadLookupSync)
            {
                cancel = --cached.Waiters == 0 && (!cached.Message.IsValueCreated || !cached.Message.Value.IsCompleted);
                if (cancel || cached.Message.IsValueCreated && cached.Message.Value.IsCompleted && !cached.Message.Value.IsCompletedSuccessfully)
                    _payloadMessages.TryRemove(new KeyValuePair<(string, string), CachedPayloadMessage>(key, cached));
            }
            if (cancel) cached.Cancel();
        }
    }

    public async Task<IReadOnlyDictionary<string, DiscordMessageDto>> ResolvePayloadMessagesAsync(string threadId,
        IEnumerable<string> messageIds, CancellationToken token = default)
    {
        var result = new ConcurrentDictionary<string, DiscordMessageDto>(StringComparer.Ordinal);
        var pending = messageIds.Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        foreach (var id in pending.ToArray())
            if (_payloadMessages.TryGetValue((threadId, id), out var cached) &&
                cached.Created >= DateTimeOffset.UtcNow.AddSeconds(-DiscordLimits.ResolvedMessageCacheSeconds) &&
                cached.Message.IsValueCreated && cached.Message.Value.IsCompletedSuccessfully)
            { result[id] = cached.Message.Value.Result; pending.Remove(id); }
        // One page may describe hundreds of logical chunks. Preserve exact IDs and variable attachment sizes.
        while (pending.Count >= 8)
        {
            var anchor = pending.OrderBy(id => id, StringComparer.Ordinal).ElementAt(pending.Count / 2);
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get,
                $"channels/{threadId}/messages?around={anchor}&limit={DiscordLimits.MessagesPerPage}"), token, waitForTransientNetwork: true);
            var page = await ReadJsonAsync<List<DiscordMessageDto>>(response, token);
            var before = pending.Count;
            foreach (var message in page)
                if (pending.Remove(message.Id)) result[message.Id] = message;
            if (pending.Count == before) break;
        }
        await Parallel.ForEachAsync(pending,
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 },
            async (id, cancellation) => result[id] = await ResolvePayloadMessageAsync(threadId, id, cancellation));
        return result;
    }

    public async Task<DiscordMessageDto> PreserveMessageAttachmentsAsync(string threadId, string messageId,
        IReadOnlyCollection<string> attachmentIds, CancellationToken token = default,
        IReadOnlyCollection<string>? expectedAttachmentIds = null)
    {
        if (attachmentIds.Distinct(StringComparer.Ordinal).Count() != attachmentIds.Count || attachmentIds.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("A lista de attachments preservados é inválida.");
        return (await EditMessageAttachmentsAsync(threadId, messageId, before =>
        {
            if (attachmentIds.Any(id => !before.Attachments.Any(attachment => attachment.Id == id)) ||
                (expectedAttachmentIds != null && !before.Attachments.Select(attachment => attachment.Id)
                    .ToHashSet(StringComparer.Ordinal).SetEquals(expectedAttachmentIds)))
                throw new IOException("A mensagem mudou antes da limpeza; os attachments foram preservados.");
            return attachmentIds;
        }, token))!;
    }

    internal async Task<bool> RemoveMessageAttachmentsAsync(string threadId, string messageId, IReadOnlySet<string> remove,
        CancellationToken token)
    {
        var updated = await EditMessageAttachmentsAsync(threadId, messageId, before =>
        {
            var keep = before.Attachments.Where(attachment => !remove.Contains(attachment.Id)).Select(attachment => attachment.Id).ToArray();
            return keep.Length == before.Attachments.Count ? null : keep;
        }, token);
        return updated?.Attachments.Count == 0;
    }

    private async Task<DiscordMessageDto?> EditMessageAttachmentsAsync(string threadId, string messageId,
        Func<DiscordMessageDto, IReadOnlyCollection<string>?> selectAttachments, CancellationToken token)
    {
        var editGate = AttachmentEditGates.GetOrAdd(_storageAccountKey + ":" + threadId + ":" + messageId, _ => new SemaphoreSlim(1, 1));
        await editGate.WaitAsync(token);
        try
        {
            var before = await GetMessageAsync(threadId, messageId, token);
            var attachmentIds = selectAttachments(before);
            if (attachmentIds == null) return null;
            var payload = JsonSerializer.Serialize(new { attachments = attachmentIds.Select(id => new { id }).ToArray() }, JsonOptions.Web);
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Patch, $"channels/{threadId}/messages/{messageId}")
            { Content = new StringContent(payload, Encoding.UTF8, "application/json") }, token);
            var updated = await ReadJsonAsync<DiscordMessageDto>(response, token);
            InvalidatePayloadMessage(threadId, messageId);
            if (!updated.Attachments.Select(attachment => attachment.Id).ToHashSet(StringComparer.Ordinal).SetEquals(attachmentIds) ||
                updated.Content != before.Content)
                throw new IOException("A resposta da limpeza não confirmou os attachments esperados.");
            return updated;
        }
        finally { editGate.Release(); }
    }

    internal async Task<IAsyncDisposable> AcquireThreadWriteAsync(string threadId, CancellationToken token, bool withoutRead = false)
    {
        var state = ThreadWriters.GetOrAdd(_storageAccountKey + ":" + threadId, _ => new ThreadWriteState());
        await state.Gate.WaitAsync(token);
        try
        {
            if (state.Users == 0)
            {
                if (withoutRead) await UnarchiveThreadAsync(threadId, token);
                else
                {
                    var channel = await GetChannelAsync(threadId, token);
                    if (channel.ThreadMetadata?.Locked == true) throw new IOException("A thread está bloqueada; nenhum bloqueio foi removido.");
                    if (channel.ThreadMetadata?.Archived == true) await UnarchiveThreadAsync(threadId, token);
                }
            }
            state.Users++;
            return new ThreadWriteLease(this, threadId, state);
        }
        finally { state.Gate.Release(); }
    }

    private string? _authenticatedUserId;

    internal async Task<string> GetAuthenticatedUserIdAsync(CancellationToken token)
    {
        if (_authenticatedUserId is { } id) return id;
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "users/@me"), token);
        var user = await ReadJsonAsync<DiscordUserDto>(response, token);
        if (!user.Bot || string.IsNullOrEmpty(user.Id)) throw new InvalidDataException("Identidade do bot indisponível.");
        return _authenticatedUserId = user.Id;
    }

    internal async Task<DiscordMessageDto> WriteEncodedDocumentAsync(string channelId, string encoded,
        string? messageId, CancellationToken token, bool serializeRoute = true, string? marker = null, string? nonce = null,
        Func<TimeSpan, Task>? onRateLimitWait = null)
    {
        if (marker == null && encoded.Length <= DiscordLimits.MessageContentCharacters)
            return string.IsNullOrEmpty(messageId) ? await CreateMessageAsync(channelId, encoded, token, onRateLimitWait, serializeRoute: serializeRoute, nonce: nonce) :
                await UpdateMessageAsync(channelId, messageId, encoded, token, clearAttachments: true);
        var bytes = Encoding.UTF8.GetBytes(encoded);
        if (bytes.Length > DiscordLimits.AttachmentBytes) throw new InvalidDataException("O documento excede o limite de metadata.");
        using var response = await SendAsync(() =>
        {
            var fields = new Dictionary<string, object>
            {
                ["content"] = marker ?? "metadata",
                ["attachments"] = new[] { new { id = 0, filename = "metadata.json" } }
            };
            if (nonce != null)
            {
                fields["nonce"] = nonce;
                fields["enforce_nonce"] = true;
            }
            var payload = JsonSerializer.Serialize(fields, JsonOptions.Web);
            var multipart = new MultipartFormDataContent();
            multipart.Add(new StringContent(payload, Encoding.UTF8, "application/json"), "payload_json");
            multipart.Add(new StreamContent(new MemoryStream(bytes, writable: false)), "files[0]", "metadata.json");
            return new HttpRequestMessage(string.IsNullOrEmpty(messageId) ? HttpMethod.Post : HttpMethod.Patch,
                string.IsNullOrEmpty(messageId) ? $"channels/{channelId}/messages" : $"channels/{channelId}/messages/{messageId}")
            { Content = multipart };
        }, token, onRateLimitWait, serializeRoute: serializeRoute, replayResponseLoss: nonce != null);
        if (!string.IsNullOrEmpty(messageId)) InvalidatePayloadMessage(channelId, messageId);
        return await ReadJsonAsync<DiscordMessageDto>(response, token);
    }

    private sealed class CachedPayloadMessage
    {
        private readonly CancellationTokenSource _lifetime;
        private readonly object _sync = new();
        private readonly Dictionary<NetworkRetryPolicy.TransferNetworkStatus, int> _observers = [];
        private long _created = DateTime.UtcNow.Ticks;
        private bool _waiting;
        internal DateTimeOffset Created => new(Interlocked.Read(ref _created), TimeSpan.Zero);
        internal Lazy<Task<DiscordMessageDto>> Message { get; }
        internal int Waiters { get; set; }

        internal CachedPayloadMessage(CancellationToken lifetime, Func<CancellationToken, Task<DiscordMessageDto>> load)
        {
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            Message = new Lazy<Task<DiscordMessageDto>>(async () =>
            {
                try
                {
                    using var status = NetworkRetryPolicy.TransferScope(_lifetime.Token,
                        () => Report(true), () => Report(false), inheritNetworkStatus: false, forwardStatus: true);
                    return await load(_lifetime.Token).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Exchange(ref _created, DateTime.UtcNow.Ticks);
                    _lifetime.Dispose();
                }
            });
        }

        internal void Subscribe(NetworkRetryPolicy.TransferNetworkStatus? observer)
        {
            if (observer == null) return;
            lock (_sync)
            {
                _observers[observer] = _observers.GetValueOrDefault(observer) + 1;
                if (_waiting) observer.Report(true);
            }
        }

        internal void Unsubscribe(NetworkRetryPolicy.TransferNetworkStatus? observer)
        {
            if (observer == null) return;
            lock (_sync)
            {
                if (!_observers.TryGetValue(observer, out var count)) return;
                if (count == 1) _observers.Remove(observer); else _observers[observer] = count - 1;
            }
        }

        private void Report(bool waiting)
        {
            lock (_sync)
            {
                _waiting = waiting;
                foreach (var observer in _observers.Keys) observer.Report(waiting);
            }
        }

        internal void Cancel()
        {
            try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
            if (Message.IsValueCreated)
                _ = Message.Value.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
    private sealed class ThreadWriteState { internal readonly SemaphoreSlim Gate = new(1, 1); internal int Users; }
    private sealed class ThreadWriteLease(DiscordApiClient api, string threadId, ThreadWriteState state) : IAsyncDisposable
    {
        private int _disposed;
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            await state.Gate.WaitAsync();
            try
            {
                if (--state.Users == 0)
                {
                    try { await api.ArchiveThreadAsync(threadId); }
                    catch (Exception error) { AppLogger.Error("SharedStorage.Archive", error); }
                }
            }
            finally { state.Gate.Release(); }
        }
    }
}
