using System.IO;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    private string? _integrityRequest;

    private void CancelFileIntegrity(string requestId)
    {
        if (Volatile.Read(ref _integrityRequest) != requestId) return;
        if (_transferOperations.TryGetValue("integrity:" + requestId, out var source))
            try { source.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task VerifyFileIntegrityAsync(string metadataMessageId, string identity, string requestId)
    {
        if (!Guid.TryParseExact(requestId, "N", out _) || !PayloadChecksums.IsHash(identity)) return;
        if (Interlocked.CompareExchange(ref _integrityRequest, requestId, null) != null)
        {
            await _bridge.CallAsync("_onFileIntegrityResult", requestId, new { status = "busy" });
            return;
        }
        var operation = "integrity:" + requestId;
        var token = BeginTransferOperation(operation);
        object response;
        try
        {
            token.ThrowIfCancellationRequested();
            var entry = await FindDetailedFileAsync(metadataMessageId, token);
            if (entry.Type != "file" || TransferManager.DownloadIdentity(entry) != identity)
                response = new { status = "changed" };
            else
            {
                var downloader = Downloader();
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, RequireApi().PayloadLifetime);
                var result = await Task.Run(() => downloader.VerifyIntegrityAsync(entry, update =>
                {
                    if (!lifetime.IsCancellationRequested && !_loggingOut && !_closing)
                        _ = _bridge.CallAsync("_onFileIntegrityProgress", requestId, update);
                }, lifetime.Token), lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                response = new { status = result.Coverage, result.Sha256, result.Bytes, result.Chunks };
            }
        }
        catch (OperationCanceledException) { response = new { status = "cancelled" }; }
        catch (Exception error)
        {
            int? chunk = null;
            var status = "failed";
            for (Exception? cause = error; cause != null; cause = cause.InnerException)
            {
                if (cause is FileIntegrityChunkException part) { chunk = part.Index + 1; status = "chunk"; }
                else if (cause is PayloadChecksumException) status = "checksum";
                else if (cause is EncryptedPayloadException && status != "checksum") status = "authentication";
            }
            response = new { status, chunk };
        }
        finally
        {
            EndTransferOperation(operation);
            Interlocked.CompareExchange(ref _integrityRequest, null, requestId);
        }
        if (!_loggingOut && !_closing) await _bridge.CallAsync("_onFileIntegrityResult", requestId, response);
    }
}
