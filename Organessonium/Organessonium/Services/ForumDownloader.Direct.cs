using System.IO;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Organessonium.Models;

namespace Organessonium.Services;

public sealed partial class ForumDownloader
{
    private const int DownloadCheckpointParts = 64;
    private const long DownloadCheckpointBytes = 384L * 1024 * 1024;
    private static readonly TimeSpan DownloadCheckpointInterval = TimeSpan.FromSeconds(8);

    private static Task<IDisposable> ReserveDownloadMemoryAsync(long bytes, bool preview, CancellationToken token) =>
        preview ? RamUploadBudget.ReserveExternalBytesAsync(bytes, bytes, token) : RamUploadBudget.ReserveBytesAsync(bytes, token);

    private static async Task<FileInfo?> RecoverFinalizedDownloadAsync(TransferState state, AppEntry entry,
        Action<string> status, Action<DownloadProgress>? progress, CancellationToken token)
    {
        if (state.DownloadCheckpointVersion != TransferState.DirectDownloadVersion || !state.DownloadReadyToFinalize ||
            state.DownloadIdentity != TransferManager.DownloadIdentity(entry) || !PartialDownloadFile.OwnsPartial(state) ||
            File.Exists(state.PartialFilePath) || !File.Exists(state.FinalFilePath) || !PartialDownloadFile.IsDigest(state.DownloadSha256) ||
            state.Chunks.Count == 0 || state.Chunks.Any(chunk => !chunk.Downloaded || chunk.LogicalSizeBytes < 0)) return null;
        long length = 0;
        foreach (var chunk in state.Chunks.OrderBy(chunk => chunk.Index))
        {
            if (chunk.Offset != length) return null;
            length = checked(length + chunk.LogicalSizeBytes);
        }
        var file = new FileInfo(state.FinalFilePath!);
        if (file.Length != length || (entry.Checksums != null && state.DownloadSha256 != entry.Checksums.Sha256)) return null;
        var report = BeginDownloadVerification(length, status, progress);
        if (!await FileChecksums.MatchesAsync(file, state.DownloadSha256!, token, report)) return null;
        if (entry.Encryption != null) EnsureExpectedPlaintextLength(file, entry.SizeBytes);
        status("Download concluído.");
        progress?.Invoke(new DownloadProgress(100, "Download concluído.", length, length, Assembling: true));
        return file;
    }

    private async Task<FileInfo> DownloadDirectAsync(IReadOnlyList<Part> parts, DirectoryInfo destination, string name,
        Action<string> status, CancellationToken token, Action<DownloadProgress>? progress,
        EncryptedPayloadContext? encryption = null, long expectedLength = -1, PayloadChecksums? checksums = null,
        TransferState? checkpoint = null, TransferManager? manager = null, string? identity = null,
        PartDiscovery? discovery = null, bool preview = false, int discoveredVerifiedPrefix = 0)
    {
        preview |= _previewDownload;
        var knownParts = new ConcurrentDictionary<int, Part>(parts.ToDictionary(part => part.Index));
        var references = discovery?.References ?? parts;
        var layout = new DownloadFileLayout(parts.Select(part => (part.Index, part.Size)), encryption != null,
            discovery == null ? checksums : null);
        if (discovery != null && checksums != null && layout.Regions.Any(region => region.Length !=
                Math.Min(checksums.ChunkSizeBytes, checked(expectedLength - (long)region.Index * checksums.ChunkSizeBytes))))
            throw new InvalidDataException("Os tamanhos dos chunks divergem do manifesto de checksums.");
        var totalLength = discovery != null && expectedLength >= 0 ? expectedLength : layout.Length;
        var state = checkpoint ?? new TransferState { TransferType = TransferTypes.Download, FileName = name, DestinationPath = destination.FullName };
        var finalPath = PartialDownloadFile.Destination(destination, name);
        var partialPath = PartialDownloadFile.PartialPath(finalPath, state.TransferId);
        var modern = state.DownloadCheckpointVersion == TransferState.DirectDownloadVersion;
        if (modern && (state.DownloadIdentity != identity || !PartialDownloadFile.OwnsPartial(state) ||
            !SameFilePath(state.FinalFilePath!, finalPath)))
            throw new InvalidDataException("O checkpoint não corresponde ao arquivo, versão ou destino solicitado.");
        var continuation = checkpoint?.LiveResume?.Download;
        var verifiedPrefix = modern ? continuation?.Available(state, identity, partialPath) ?? 0 : 0;
        if (verifiedPrefix < discoveredVerifiedPrefix) throw new LiveDownloadChangedException();
        if (verifiedPrefix == 0 && PartialDownloadFile.IsActive(finalPath)) throw new DownloadAlreadyActiveException();
        destination.Create();
        if (!modern && string.IsNullOrWhiteSpace(state.TempPath)) ValidateDestination(destination, totalLength);

        if (discovery == null && modern && state.DownloadReadyToFinalize && !File.Exists(partialPath) && File.Exists(finalPath) &&
            new FileInfo(finalPath).Length == layout.Length && PartialDownloadFile.IsDigest(state.DownloadSha256) &&
            (checksums == null || state.DownloadSha256 == checksums.Sha256) &&
            state.Chunks.Count == parts.Count && state.Chunks.All(chunk => chunk.Downloaded))
        {
            var recovered = new FileInfo(finalPath);
            var report = BeginDownloadVerification(layout.Length, status, progress);
            if (await FileChecksums.MatchesAsync(recovered, state.DownloadSha256!, token, report))
            {
                if (encryption != null) EnsureExpectedPlaintextLength(recovered, expectedLength);
                return recovered;
            }
        }

        var previous = state.Chunks.ToDictionary(chunk => chunk.Index);
        var initialParts = parts.ToDictionary(part => part.Index);
        state.Chunks = references.OrderBy(part => part.Index).Select(reference =>
        {
            var part = initialParts.GetValueOrDefault(reference.Index) ?? reference;
            var region = part.Index < layout.Regions.Count ? layout.Regions[part.Index] : null;
            previous.TryGetValue(part.Index, out var old);
            if (modern && (old == null || (region != null && old.Offset.HasValue &&
                    (old.Offset != region.Offset || old.LogicalSizeBytes != region.Length)) ||
                old.MessageId != part.MessageId || (old.AttachmentId ?? "") != part.AttachmentId))
                throw new InvalidDataException("Os intervalos ou referências do checkpoint foram alterados.");
            var chunk = new TransferChunkState
            {
                Index = part.Index, MessageId = part.MessageId, AttachmentId = part.AttachmentId,
                Offset = old?.Offset, LogicalSizeBytes = old?.LogicalSizeBytes ?? -1, SizeBytes = old?.SizeBytes ?? 0,
                Downloaded = old?.Downloaded ?? false, Sha256 = old?.Sha256, TempChunkPath = old?.TempChunkPath
            };
            if (region != null) { chunk.Offset = region.Offset; chunk.LogicalSizeBytes = region.Length; chunk.SizeBytes = part.Size; }
            return chunk;
        }).ToList();
        state.FileName = name; state.DestinationPath = destination.FullName;
        state.PartialFilePath = partialPath; state.FinalFilePath = finalPath;
        state.DownloadIdentity = identity; state.DownloadCheckpointVersion = TransferState.DirectDownloadVersion;
        state.TotalChunks = references.Count; state.Status = TransferStatuses.Downloading;
        state.DownloadReadyToFinalize = false;
        var existed = modern && File.Exists(partialPath);
        var (file, integrity) = verifiedPrefix > 0 ? continuation!.Take(layout) :
            (new PartialDownloadFile(partialPath, finalPath, layout, modern || (checkpoint != null && File.Exists(partialPath))), new DownloadIntegrity());
        var resumeLength = existed ? file.Length : 0;
        using var checkpointGate = new SemaphoreSlim(1, 1);
        var lastCheckpoint = Stopwatch.GetTimestamp();
        long bytesSinceCheckpoint = 0;
        var dirty = false;
        var awaitingFlush = new HashSet<int>();
        var confirmedThisRun = new HashSet<int>();
        var verifiedBytes = previous.Values.Where(chunk => chunk.Index < verifiedPrefix).Sum(chunk => chunk.LogicalSizeBytes);
        var savedRegions = existed ? previous.Values.Where(chunk => chunk.Downloaded && chunk.Index >= verifiedPrefix).ToArray() : [];
        var remainingToCheck = savedRegions.Length;
        var resumeBytes = savedRegions.Sum(chunk => Math.Max(0, chunk.LogicalSizeBytes));
        long resumeBytesRead = 0;
        var lastResumeProgress = Stopwatch.GetTimestamp();
        var resumeProgressSync = new object();
        var durable = verifiedPrefix > 0;
        var retain = false;
        var writerOpen = true;
        try
        {
            if (remainingToCheck > 0)
            {
                status("Verificando partes já gravadas...");
                ReportResumeProgress(complete: false);
            }
            var initial = PrepareParts(parts);
            dirty = true;
            await SaveCheckpointAsync(token);
            ValidateDestination(destination, totalLength, Math.Min(totalLength, PartialDownloadFile.AllocatedBytes(partialPath)));
            var initialPercent = totalLength > 0 ? (int)Math.Min(99, verifiedBytes * 100d / totalLength) : 0;
            progress?.Invoke(new DownloadProgress(initialPercent, $"{FormatBytes(verifiedBytes)} / {FormatBytes(totalLength)} baixados", verifiedBytes, totalLength, RateBytes: 0));
            try
            {
                await DownloadPartsAsync(PendingPartsAsync(initial, token), references.Count, file, integrity, status, token, progress,
                    async (part, digest) =>
                {
                    // Once a verified write has finished, persist it even if pause cancelled the attempt.
                    await checkpointGate.WaitAsync(CancellationToken.None);
                    try
                    {
                        var chunk = state.Chunks[part.Index];
                        var region = layout.Regions[part.Index];
                        dirty |= !part.ReusedPartial || chunk.Offset != region.Offset ||
                            chunk.LogicalSizeBytes != region.Length || chunk.Sha256 != digest ||
                            chunk.SizeBytes != part.Size || !string.IsNullOrWhiteSpace(chunk.TempChunkPath);
                        chunk.Offset = region.Offset; chunk.LogicalSizeBytes = region.Length;
                        chunk.Sha256 = digest; chunk.Downloaded = true; chunk.SizeBytes = part.Size;
                        confirmedThisRun.Add(chunk.Index);
                        if (manager == null || part.ReusedPartial) return;
                        durable = false;
                        awaitingFlush.Add(chunk.Index);
                        bytesSinceCheckpoint += region.Length;
                        if (awaitingFlush.Count >= DownloadCheckpointParts ||
                            bytesSinceCheckpoint >= DownloadCheckpointBytes ||
                            Stopwatch.GetElapsedTime(lastCheckpoint) >= DownloadCheckpointInterval)
                            await SaveCheckpointAsync(CancellationToken.None);
                    }
                    finally { checkpointGate.Release(); }
                }, encryption, checksums, totalLength, preview, OnResumeBytesRead, OnResumeRegionChecked,
                    verificationThreadId: state.ThreadId, alreadyVerifiedBytes: verifiedBytes);
            }
            finally
            {
                await checkpointGate.WaitAsync(CancellationToken.None);
                try { if (dirty) await SaveCheckpointAsync(CancellationToken.None); }
                finally { checkpointGate.Release(); }
            }
            if (layout.Regions.Count != references.Count) throw new InvalidDataException("A descoberta de partes ficou incompleta.");
            layout.Validate(checksums);
            var digest = integrity.Complete(references.Count);
            if (checksums != null && digest != checksums.Sha256)
                throw new PayloadChecksumException("O checksum do arquivo completo não confere. O destino anterior foi preservado.");
            if (file.Length != layout.Length)
                throw new InvalidDataException("O tamanho do arquivo parcial diverge das regiões verificadas.");
            file.Flush();
            state.DownloadReadyToFinalize = true; state.DownloadSha256 = digest;
            if (manager != null) await manager.SaveAsync(state, token);
            token.ThrowIfCancellationRequested();
            file.CloseWriter();
            writerOpen = false;
            File.Move(partialPath, finalPath, overwrite: true);
            var output = new FileInfo(finalPath);
            if (encryption != null) EnsureExpectedPlaintextLength(output, expectedLength);
            status("Download concluído.");
            progress?.Invoke(new DownloadProgress(100, "Download concluído.", layout.Length, layout.Length, Assembling: true));
            return output;
        }
        catch (Exception error) when (error is OperationCanceledException || NetworkRetryPolicy.IsTransient(error) ||
            TransferMemoryPressureException.Find(error) != null)
        {
            retain = true;
            throw;
        }
        finally
        {
            if (!(retain && durable && writerOpen && continuation?.Remember(state, identity, file, integrity) == true))
            {
                integrity.Dispose();
                file.Dispose();
            }
            if (checkpoint == null && !state.DownloadReadyToFinalize && File.Exists(partialPath)) File.Delete(partialPath);
        }

        async IAsyncEnumerable<Part> PendingPartsAsync(IReadOnlyList<Part> initial,
            [EnumeratorCancellation] CancellationToken cancellation)
        {
            var batch = initial;
            while (true)
            {
                foreach (var part in batch) yield return part;
                var next = discovery == null ? null : await discovery.NextAsync(cancellation);
                if (next == null) yield break;
                layout.Append(next.Select(part => (part.Index, part.Size)), encryption != null, checksums, expectedLength);
                foreach (var part in next) knownParts[part.Index] = part;
                batch = PrepareParts(next);
            }
        }

        IReadOnlyList<Part> PrepareParts(IReadOnlyList<Part> batch)
        {
            var prepared = new List<Part>(batch.Count);
            foreach (var part in batch)
            {
                var region = layout.Regions[part.Index];
                previous.TryGetValue(part.Index, out var old);
                if (modern && old?.Offset is not null &&
                    (old.Offset != region.Offset || old.LogicalSizeBytes != region.Length))
                    throw new InvalidDataException("Os intervalos do checkpoint foram alterados.");
                if (part.Index < verifiedPrefix) continue;
                var digest = checksums?.Chunks[part.Index] ?? old?.Sha256;
                var checkExisting = existed && old?.Downloaded == true;
                var verifyPartial = checkExisting && resumeLength >= checked(region.Offset + region.Length) && PartialDownloadFile.IsDigest(digest);
                if (checkExisting && !verifyPartial) OnResumeRegionChecked();
                prepared.Add(part with { SavedDigest = digest, ReusePartialCandidate = verifyPartial, TempPartPath = old?.TempChunkPath });
            }
            return prepared;
        }

        async Task SaveCheckpointAsync(CancellationToken cancellation)
        {
            try
            {
                if (manager != null && awaitingFlush.Count != 0)
                    file.Flush();
            }
            catch
            {
                foreach (var index in awaitingFlush) { state.Chunks[index].Downloaded = false; state.Chunks[index].Sha256 = null; }
                throw;
            }
            finally
            {
                awaitingFlush.Clear();
                state.DownloadedChunks = state.Chunks.Where(chunk => chunk.Downloaded).Select(chunk => chunk.Index).ToList();
                state.PendingChunks = state.Chunks.Where(chunk => !chunk.Downloaded).Select(chunk => chunk.Index).ToList();
            }
            if (manager != null) await manager.SaveAsync(state, cancellation);
            durable = true;
            dirty = false;
            bytesSinceCheckpoint = 0;
            lastCheckpoint = Stopwatch.GetTimestamp();
            CleanupLegacyParts(state, knownParts, confirmedThisRun);
        }

        void OnResumeBytesRead(int count)
        {
            lock (resumeProgressSync)
            {
                resumeBytesRead += count;
                var now = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(lastResumeProgress, now) < TimeSpan.FromMilliseconds(250)) return;
                lastResumeProgress = now;
                ReportResumeProgress(complete: false);
            }
        }

        void OnResumeRegionChecked()
        {
            lock (resumeProgressSync)
                if (--remainingToCheck == 0) ReportResumeProgress(complete: true);
        }

        void ReportResumeProgress(bool complete) => progress?.Invoke(new DownloadProgress(0,
            "Conferindo partes salvas...", resumeBytesRead, resumeBytes, Assembling: true,
            Verification: DownloadVerificationStage.Resume, VerificationComplete: complete));
    }

    private static Action<long>? BeginDownloadVerification(long totalBytes, Action<string> status, Action<DownloadProgress>? progress)
    {
        const string message = "Verificando integridade do arquivo...";
        status(message);
        if (progress == null) return null;
        progress(new DownloadProgress(99, message, 0, totalBytes, Assembling: true, Verification: DownloadVerificationStage.Final));
        var previous = Stopwatch.GetTimestamp();
        return bytes =>
        {
            var now = Stopwatch.GetTimestamp();
            if (bytes < totalBytes && Stopwatch.GetElapsedTime(previous, now) < TimeSpan.FromMilliseconds(250)) return;
            previous = now;
            progress(new DownloadProgress(99, message, bytes, totalBytes, Assembling: true, Verification: DownloadVerificationStage.Final));
        };
    }

    private static void CleanupLegacyParts(TransferState state, IReadOnlyDictionary<int, Part> parts, IReadOnlySet<int> confirmed)
    {
        if (string.IsNullOrWhiteSpace(state.TempPath)) return;
        var directory = new DirectoryInfo(state.TempPath);
        if (!directory.Name.Equals(".organessonium_parts_" + state.TransferId[..Math.Min(12, state.TransferId.Length)], StringComparison.Ordinal) ||
            !directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0) return;
        foreach (var chunk in state.Chunks.Where(chunk => chunk.Downloaded && confirmed.Contains(chunk.Index) && !string.IsNullOrWhiteSpace(chunk.TempChunkPath)))
        {
            if (!parts.TryGetValue(chunk.Index, out var part)) continue;
            var expected = Path.Combine(directory.FullName, TempPartFileName(part));
            if (!SameFilePath(expected, chunk.TempChunkPath!) || !File.Exists(expected) ||
                (File.GetAttributes(expected) & FileAttributes.ReparsePoint) != 0) continue;
            TryDelete(new FileInfo(expected));
            if (!File.Exists(expected)) chunk.TempChunkPath = null;
        }
        if (!directory.EnumerateFileSystemInfos().Any()) { directory.Delete(); state.TempPath = ""; }
    }
}
