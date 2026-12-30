using System.IO;
using System.Threading.Channels;
using Organessonium.Models;

namespace Organessonium.Services;

public sealed partial class ForumDownloader
{
    private sealed class PartDiscoveryException(Exception error) : IOException("Não foi possível localizar as partes do arquivo.", error);
    private sealed class LiveDownloadChangedException() : IOException("O arquivo parcial mudou durante a retomada.");

    private sealed class PartDiscovery : IAsyncDisposable
    {
        private readonly Channel<IReadOnlyList<Part>> _batches = Channel.CreateBounded<IReadOnlyList<Part>>(
            new BoundedChannelOptions(1) { SingleReader = true, SingleWriter = true });
        private readonly CancellationTokenSource _lifetime;
        private readonly Task _producer;
        internal IReadOnlyList<Part> References { get; }

        internal PartDiscovery(ForumDownloader owner, string threadId, IReadOnlyList<string> messageIds,
            string batchId, IReadOnlyList<ChunkReference>? references, CancellationToken token, bool verification = false,
            IReadOnlyList<TransferChunkState>? verifiedPrefix = null)
        {
            References = references == null
                ? messageIds.Select((id, index) => new Part(index, "", "", 0, id, batchId)).ToArray()
                : ChunkReference.Validate(references, messageIds).Select(reference => new Part(reference.Index,
                    "", "", 0, reference.MessageId, batchId, AttachmentId: reference.AttachmentId)).ToArray();
            var localParts = new List<Part>();
            if (verifiedPrefix != null)
            {
                foreach (var chunk in verifiedPrefix)
                {
                    if (chunk.Index != localParts.Count || chunk.Index >= References.Count || chunk.SizeBytes <= 0)
                        throw new LiveDownloadChangedException();
                    var reference = References[chunk.Index];
                    if (reference.MessageId != chunk.MessageId || reference.AttachmentId != (chunk.AttachmentId ?? ""))
                        throw new LiveDownloadChangedException();
                    localParts.Add(reference with { Size = chunk.SizeBytes });
                }
            }
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            _producer = ProduceAsync(owner, threadId, verification, localParts);
        }

        private async Task ProduceAsync(ForumDownloader owner, string threadId, bool verification, IReadOnlyList<Part> localParts)
        {
            var token = _lifetime.Token;
            try
            {
                if (localParts.Count > 0) await _batches.Writer.WriteAsync(localParts, token);
                for (var start = localParts.Count; start < References.Count;)
                {
                    var window = References.Skip(start).Take(start == localParts.Count ? 10 : 100).ToArray();
                    IReadOnlyDictionary<string, DiscordMessageDto> messages;
                    try
                    {
                        messages = await owner._discord.ResolvePayloadMessagesAsync(threadId,
                            window.Select(reference => reference.MessageId), token);
                    }
                    catch (DiscordApiException error) when (verification && error.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        var located = new Dictionary<string, DiscordMessageDto>(StringComparer.Ordinal);
                        foreach (var reference in window)
                        {
                            if (located.ContainsKey(reference.MessageId)) continue;
                            try { located[reference.MessageId] = await owner._discord.ResolvePayloadMessageAsync(threadId, reference.MessageId, token); }
                            catch (DiscordApiException missing) when (missing.StatusCode == System.Net.HttpStatusCode.NotFound)
                            { throw new FileIntegrityChunkException(reference.Index, missing); }
                        }
                        messages = located;
                    }
                    foreach (var message in messages.Values) owner.DecodeReference(message);
                    var parts = new List<Part>(window.Length);
                    foreach (var reference in window)
                    {
                        if (!messages.TryGetValue(reference.MessageId, out var message))
                        {
                            var error = new InvalidDataException("A mensagem referenciada pelo chunk não foi encontrada.");
                            throw verification ? new FileIntegrityChunkException(reference.Index, error) : error;
                        }
                        var matches = string.IsNullOrEmpty(reference.AttachmentId)
                            ? message.Attachments.Take(1).ToArray()
                            : message.Attachments.Where(attachment => attachment.Id == reference.AttachmentId).ToArray();
                        if (matches.Length != 1 || matches[0].Size <= 0)
                        {
                            var error = new InvalidDataException("O attachment referenciado pelo chunk não existe ou está inválido.");
                            throw verification ? new FileIntegrityChunkException(reference.Index, error) : error;
                        }
                        var attachment = matches[0];
                        parts.Add(reference with { Url = attachment.Url, Name = attachment.FileName,
                            Size = attachment.Size, ProxyUrl = attachment.ProxyUrl,
                            AttachmentId = verification ? attachment.Id : reference.AttachmentId });
                    }
                    await _batches.Writer.WriteAsync(parts, token);
                    start += window.Length;
                }
                _batches.Writer.TryComplete();
            }
            catch (OperationCanceledException error) { _batches.Writer.TryComplete(error); }
            catch (FileIntegrityChunkException error) { _batches.Writer.TryComplete(error); }
            catch (InvalidDataException error) { _batches.Writer.TryComplete(error); }
            catch (Exception error) { _batches.Writer.TryComplete(new PartDiscoveryException(error)); }
        }

        internal async Task<IReadOnlyList<Part>?> NextAsync(CancellationToken token)
        {
            while (await _batches.Reader.WaitToReadAsync(token))
                if (_batches.Reader.TryRead(out var parts)) return parts;
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            _lifetime.Cancel();
            await _producer;
            _lifetime.Dispose();
        }
    }
}
