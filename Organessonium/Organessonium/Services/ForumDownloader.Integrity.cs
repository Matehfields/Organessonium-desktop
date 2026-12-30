using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Organessonium.Models;

namespace Organessonium.Services;

internal sealed record FileIntegrityResult(string Coverage, string Sha256, long Bytes, int Chunks);
internal sealed record FileIntegrityProgress(int Percent, long DownloadedBytes, long TotalBytes, int VerifiedChunks,
    int TotalChunks, long BytesPerSecond, bool Waiting);

internal sealed class FileIntegrityChunkException(int index, Exception inner)
    : IOException($"Não foi possível verificar o chunk {index + 1}.", inner)
{
    internal int Index { get; } = index;
}

public sealed partial class ForumDownloader
{
    // Verification never creates a destination, a resume checkpoint or a preview. The same
    // payload workers authenticate and hash network bytes; DownloadIntegrity drains buffers in order.
    internal async Task<FileIntegrityResult> VerifyIntegrityAsync(AppEntry entry,
        Action<FileIntegrityProgress>? progress = null, CancellationToken token = default)
    {
        if (entry.Type != "file" || entry.SizeBytes < 0)
            throw new InvalidDataException("Metadados do arquivo inválidos.");
        entry.Checksums?.Validate(entry.SizeBytes, entry.LogicalChunkCount);
        if (entry.ChunkReferences != null) ChunkReference.Validate(entry.ChunkReferences, entry.ChunkMessageIds);
        if (entry.Encryption != null && entry.LogicalChunkCount == 0)
            throw new InvalidDataException("O arquivo criptografado não contém referências aos chunks.");

        await using var lease = _storageReads == null ? null : await _storageReads.Manager.BeginReadAsync(
            "integrity:" + Guid.NewGuid().ToString("N"),
            SharedStorageManager.Payloads(MetadataService.CreateFileMetadata(entry)).Take(1).ToList(), token);
        await using var discovery = entry.LogicalChunkCount == 0 ? null : new PartDiscovery(this, entry.ThreadId,
            entry.ChunkMessageIds, entry.BatchId, entry.ChunkReferences, token, verification: true);
        var parts = discovery == null
            ? await CollectPartsAsync(entry.ThreadId, token, entry.BatchId)
            : (await discovery.NextAsync(token))?.ToList() ?? [];
        if (parts.Count == 0) throw new InvalidDataException("O arquivo não contém chunks para verificar.");
        var totalChunks = discovery?.References.Count ?? parts.Count;
        var encryption = EncryptionContext(entry, EncryptedPayloadRoles.Original)?.WithChunkCount(totalChunks);
        var checksums = entry.Checksums;
        var layout = new DownloadFileLayout([], encryption != null, null, allowEmpty: true);
        using var integrity = new DownloadIntegrity();
        int verified = 0;
        var started = Stopwatch.GetTimestamp();
        var lastReport = 0L;
        long downloaded = 0, received = 0;
        Report(false, force: true);
        await DownloadPartsAsync(DiscoverAsync(token), totalChunks, null, integrity,
            status => { if (status == "Aguardando rede...") Report(true, force: true); }, token,
            p =>
            {
                Interlocked.Exchange(ref downloaded, p.DownloadedBytes);
                if (p.RateBytes.HasValue) Interlocked.Exchange(ref received, p.RateBytes.Value);
                Report(false);
            },
            (_, _) => { Interlocked.Increment(ref verified); Report(false); return Task.CompletedTask; },
            encryption, checksums, entry.SizeBytes, verificationLayout: layout, verificationThreadId: entry.ThreadId);
        token.ThrowIfCancellationRequested();
        layout.Validate(checksums);
        if (layout.Regions.Count != totalChunks || layout.Length != entry.SizeBytes)
            throw new InvalidDataException("O tamanho ou a quantidade de chunks diverge dos metadados do arquivo.");
        var sha256 = integrity.Complete(totalChunks);
        if (checksums != null && sha256 != checksums.Sha256)
            throw new PayloadChecksumException("O SHA-256 integral do arquivo não corresponde ao valor registrado.");
        return new(checksums != null ? "checksums" : encryption != null ? "authenticated" : "readable",
            sha256, layout.Length, totalChunks);

        async IAsyncEnumerable<Part> DiscoverAsync([EnumeratorCancellation] CancellationToken cancellation)
        {
            IReadOnlyList<Part> batch = parts;
            while (true)
            {
                // Report the exact part when its length is invalid; never admit unbounded buffers.
                foreach (var part in batch)
                {
                    try
                    {
                        layout.Append([(part.Index, part.Size)], encryption != null, checksums, entry.SizeBytes);
                        if (layout.Length > entry.SizeBytes) throw new InvalidDataException("Tamanho excede o registrado.");
                    }
                    catch (Exception error) when (error is InvalidDataException or OverflowException)
                    { throw new FileIntegrityChunkException(part.Index, error); }
                    yield return part;
                }
                var next = discovery == null ? null : await discovery.NextAsync(cancellation);
                if (next == null) yield break;
                batch = next;
            }
        }

        void Report(bool waiting, bool force = false)
        {
            if (progress == null) return;
            var now = Stopwatch.GetTimestamp();
            var previous = Interlocked.Read(ref lastReport);
            if (!force && Stopwatch.GetElapsedTime(previous, now) < TimeSpan.FromMilliseconds(250)) return;
            if (Interlocked.CompareExchange(ref lastReport, now, previous) != previous) return;
            var bytes = Math.Clamp(Interlocked.Read(ref downloaded), 0L, entry.SizeBytes);
            var rate = (long)(Interlocked.Read(ref received) / Math.Max(0.001, Stopwatch.GetElapsedTime(started, now).TotalSeconds));
            var count = Volatile.Read(ref verified);
            var percent = entry.SizeBytes == 0 ? 0 : Math.Clamp((int)(bytes * 99.0 / entry.SizeBytes), 0, 99);
            progress(new(percent, bytes, entry.SizeBytes, count, totalChunks, waiting ? 0 : rate, waiting));
        }
    }
}
