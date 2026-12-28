using System.Net;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Wpf;
using Organessonium.Bridge;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static Task<TestOutcome> UploadSerialTotalsFromLocalBaseAsync()
    {
        var uploadedAt = "2026-01-01T12:00:00Z";
        var old = AppEntry.File("original.bin", "220", uploadedAt, 300, "/");
        old.FileId = Guid.NewGuid().ToString("N");
        old.VersionId = Guid.NewGuid().ToString("N");
        old.MetadataMessageId = "200";
        old.ChunkMessageIds = ["220"];
        old.Encryption = new EncryptionMetadata { Salt = "AAECAwQFBgcICQoLDA0ODw" };
        var codec = new FolderSerialCodec();
        var published = codec.DecodeFolder(codec.EncodeFolder(new FolderSerial
        {
            FolderId = "root",
            FolderName = "root",
            Aggregate = new FolderSerialAggregate { TotalItems = 1, FileCount = 1, TotalBytes = old.SizeBytes },
            Children = [new FolderSerialEntry
            {
                Id = old.FileId, ThreadId = old.ThreadId, Name = old.Name, NamesMessageId = old.MetadataMessageId,
                Encryption = old.Encryption, SizeBytes = old.SizeBytes, UploadedAt = DateTimeOffset.Parse(uploadedAt)
            }]
        }, FolderSerialCodec.PublishedVersion));
        RequireSync(published.Children.Single().SizeBytes == 0, "o teste não exercitou o serial sem tamanhos individuais");
        var extra = AppEntry.File("extra.bin", "222", uploadedAt, 40, "/");
        extra.FileId = Guid.NewGuid().ToString("N");
        extra.ChunkMessageIds = ["222"];
        var replacement = AppEntry.File(old.Name, "221", uploadedAt, 50, "/");
        replacement.FileId = old.FileId;
        replacement.ChunkMessageIds = ["221"];
        FileVersioning.PreservePrevious(old, replacement, uploadedAt);
        RequireSync(AppRegistry.TotalAfterUploads(published, [replacement, extra]) == 390,
            "o serial deve acrescentar os bytes novos e conservar o total da versão arquivada");
        RequireSync(AppRegistry.TotalAfterUploads(published, [extra]) == null,
            "uma lista local incompleta não deve substituir o serial existente");
        return Task.FromResult(TestOutcome.Pass());
    }

    private static async Task<TestOutcome> UploadChecksumOverlapsNetworkAndResumesAsync()
    {
        using var h = new SharedHarness();
        const int chunkBytes = 64 * 1024;
        const int count = 24;
        var bytes = RandomNumberGenerator.GetBytes(chunkBytes * (count - 1) + 137);
        var state = await h.PrepareAsync("streaming-checksum.bin", bytes);
        state.ChunkSizeBytes = chunkBytes; state.TotalChunks = count; state.PayloadLayoutVersion = TransferPayloadLayouts.MultiAttachment;
        var source = new FileInfo(state.SourcePath);
        var firstRead = new UploadReadCounter(source);
        using var cancel = new CancellationTokenSource();
        using var memory = new UploadMemoryCoordinator(2);
        var uploader = new ForumUploader(h.Api, "files", MetadataCodec.ForStore(h.Store));
        await using (var checksums = await StreamingUploadChecksums.StartAsync(state, h.Transfers,
            firstRead.Open, bytes.Length, chunkBytes, cancel.Token))
        {
            var encryption = new EncryptedPayloadContext(state.FileId, state.Encryption!, EncryptedPayloadRoles.Original, 0, count)
                { ReadUploadPlaintext = checksums!.ReadAsync };
            try
            {
                await uploader.UploadResumableGeneratedAsync(state.FileName, count,
                    index => memory.PreparePartAsync(h.Encryption, source, bytes.Length, chunkBytes, encryption.WithChunkIndex(index), cancel.Token, deferBuffers: true),
                    "", "", new Dictionary<int, string>(), encryptedPayload: encryption, useAttachmentReferences: true,
                    streamPreparedParts: true, maxPreparedPartBytes: chunkBytes + EncryptionService.EnvelopeOverheadBytes,
                    cancellationToken: cancel.Token, onBatchUploaded: async batch =>
                    {
                        RequireSync(firstRead.Bytes == chunkBytes && firstRead.Opens == 1 && h.Server.PayloadPosts > 0,
                            "o primeiro corpo de upload leu mais do que a parte transmitida");
                        await h.Transfers.MarkUploadChunksAsync(state, batch);
                        cancel.Cancel();
                    });
                return TestOutcome.Fail("o cancelamento após a primeira parte não foi aplicado");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        var saved = (await h.Transfers.Repository.LoadActiveByIdAsync(state.TransferId))!;
        RequireSync(saved.UploadChecksumPending && saved.UploadedChunks.Count == 1 &&
            saved.Checksums!.Chunks[0] == Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, chunkBytes))),
            "a retomada perdeu a prova durável do plaintext já transmitido");
        var prefixJson = System.Text.Json.JsonSerializer.Serialize(saved, JsonOptions.Web);
        var firstMessage = saved.UploadedChunks[0].MessageId;
        var resumedRead = new UploadReadCounter(source);
        await using (var checksums = await StreamingUploadChecksums.StartAsync(saved, h.Transfers,
            resumedRead.Open, bytes.Length, chunkBytes, default))
        {
            var encryption = new EncryptedPayloadContext(saved.FileId, saved.Encryption!, EncryptedPayloadRoles.Original, 0, count)
                { ReadUploadPlaintext = checksums!.ReadAsync };
            var result = await uploader.UploadResumableGeneratedAsync(saved.FileName, count,
                index => memory.PreparePartAsync(h.Encryption, source, bytes.Length, chunkBytes, encryption.WithChunkIndex(index), default, deferBuffers: true),
                saved.ThreadId, saved.BatchId, saved.UploadedChunks.ToDictionary(chunk => chunk.Index, chunk => chunk.MessageId),
                encryptedPayload: encryption, useAttachmentReferences: true, streamPreparedParts: true, maxParallelParts: 4,
                uploadedChunkReferences: saved.UploadedChunks.Select(chunk => new ChunkReference
                    { Index = chunk.Index, MessageId = chunk.MessageId, AttachmentId = chunk.AttachmentId! }).ToArray(),
                onBatchUploaded: batch => h.Transfers.MarkUploadChunksAsync(saved, batch));
            await checksums.CompleteAsync(default);
            var entry = AppEntry.File(saved.FileName, result.ThreadId, TransferState.Now(), bytes.Length, "/");
            entry.FileId = saved.FileId; entry.ParentFolderId = "root"; entry.Encryption = saved.Encryption;
            entry.ChunkReferences = result.ChunkReferences!.ToList(); entry.ChunkCount = count; entry.Checksums = saved.Checksums;
            await h.Registry.AddEntryAsync(entry);
            var downloaded = await h.Downloader.DownloadAndAssembleAsync(entry, h.Directory.CreateSubdirectory("verified"), _ => { });
            RequireSync(resumedRead.Bytes == bytes.Length && resumedRead.Opens == 1 && resumedRead.Seeks == 0,
                $"a retomada releu a origem: {resumedRead.Bytes}/{bytes.Length} bytes, {resumedRead.Opens} aberturas, {resumedRead.Seeks} reposicionamentos");
            RequireSync(!saved.UploadChecksumPending && entry.Checksums!.Sha256 == Convert.ToHexStringLower(SHA256.HashData(bytes)) &&
                result.ChunkReferences![0].MessageId == firstMessage && (await File.ReadAllBytesAsync(downloaded.FullName)).SequenceEqual(bytes),
                "o arquivo retomado não preservou as referências, os bytes ou os hashes completos");
        }
        // Changing a confirmed prefix is detected even when only the tail would be transmitted on resume.
        bytes[0] ^= 1; await File.WriteAllBytesAsync(source.FullName, bytes);
        var changed = System.Text.Json.JsonSerializer.Deserialize<TransferState>(prefixJson, JsonOptions.Web)!;
        await using (var checksums = await StreamingUploadChecksums.StartAsync(changed, h.Transfers,
            source.OpenRead, bytes.Length, chunkBytes, default))
        {
            try
            {
                await checksums!.ReadAsync(1, new byte[chunkBytes], default);
                return TestOutcome.Fail("um prefixo confirmado alterado foi aceito");
            }
            catch (PayloadChecksumException) { }
        }
        return TestOutcome.Pass();
    }

    private static async Task<TestOutcome> UploadSourceReadOnceAsync()
    {
        var root = Directory.CreateTempSubdirectory("organessonium-upload-read-test-");
        try
        {
            const int chunkBytes = 1024 * 1024;
            var bytes = RandomNumberGenerator.GetBytes(chunkBytes * 12 + 137);
            var source = new FileInfo(Path.Combine(root.FullName, "archive.bin"));
            await File.WriteAllBytesAsync(source.FullName, bytes);
            source.Refresh();
            var store = new SettingsStore(root.CreateSubdirectory("data"));
            var transfers = new TransferManager(new TransferStateRepository(store.TransfersDirectory));
            var count = ArchiveSplitter.GetPartCount(bytes.Length, chunkBytes);
            var state = await transfers.CreateUploadAsync(source, "/", "root", "application/octet-stream", chunkBytes, count);
            var crypto = new EncryptionService(new DefaultEncryptionKeyProvider(), new CustomEncryptionKeyProvider(store));
            state.FileId = Guid.NewGuid().ToString("N");
            state.Encryption = crypto.CreateFileEncryption(EncryptionModes.Standard);
            var reads = new UploadReadCounter(source);
            using var memory = new UploadMemoryCoordinator(4);
            await using var checksums = await StreamingUploadChecksums.StartAsync(state, transfers, reads.Open, bytes.Length, chunkBytes, default);
            var context = new EncryptedPayloadContext(state.FileId, state.Encryption, EncryptedPayloadRoles.Original, 0, count)
                { ReadUploadPlaintext = checksums!.ReadAsync };
            long replayedBytes = 0;
            foreach (var indices in Enumerable.Range(0, count).Chunk(DiscordLimits.AttachmentsPerMessage))
            {
                var parts = new List<PreparedUploadPart>();
                try
                {
                    foreach (var index in indices)
                        parts.Add(await memory.PreparePartAsync(crypto, source, bytes.Length, chunkBytes,
                            context.WithChunkIndex(index), default, deferBuffers: true));
                    await PreparedUploadPart.PrefetchAsync(parts, default);
                    // Requests may transmit out of order. They must use the buffers already read and hashed in order.
                    var beforeSend = reads.Bytes;
                    byte[]? lastCiphertext = null;
                    foreach (var position in Enumerable.Range(0, parts.Count).Reverse())
                    {
                        using var output = new MemoryStream();
                        await parts[position].CopyToAsync(output, default);
                        var index = indices[position];
                        var ciphertext = output.ToArray();
                        var plaintext = crypto.DecryptBytes(ciphertext, context.WithChunkIndex(index));
                        RequireSync(plaintext.AsSpan().SequenceEqual(bytes.AsSpan(index * chunkBytes, plaintext.Length)),
                            "os bytes do corpo não correspondem à faixa original");
                        if (index == count - 1) lastCiphertext = ciphertext;
                    }
                    RequireSync(reads.Bytes == beforeSend && reads.Seeks == 0,
                        "o corpo HTTP releu partes que já estavam preparadas");
                    if (lastCiphertext != null)
                    {
                        RequireSync(reads.Bytes == bytes.Length && reads.Opens == 1,
                            "a transmissão inicial não usou uma única leitura da origem");
                        using var retry = new MemoryStream();
                        await parts[^1].CopyToAsync(retry, default);
                        replayedBytes = parts[^1].LogicalSizeBytes;
                        RequireSync(retry.ToArray().SequenceEqual(lastCiphertext) && reads.Bytes == bytes.Length + replayedBytes,
                            "o retry releu outras faixas ou alterou os bytes cifrados");
                    }
                }
                finally { foreach (var part in parts) part.Dispose(); }
            }
            await checksums.CompleteAsync(default);
            var saved = await transfers.Repository.LoadActiveByIdAsync(state.TransferId);
            RequireSync(reads.Bytes == bytes.Length + replayedBytes && reads.Opens == 1 && reads.Seeks == 1 &&
                saved is { UploadChecksumPending: false, Checksums: { } manifest } &&
                manifest.Sha256 == Convert.ToHexStringLower(SHA256.HashData(bytes)),
                $"a origem foi lida {reads.Bytes}/{bytes.Length} bytes em {reads.Opens} streams");
            Console.WriteLine($"UPLOAD_SOURCE_READ bytes={bytes.Length} firstRead={reads.Bytes - replayedBytes} retry={replayedBytes} opens={reads.Opens}");

            // A resumed archive may have only a tiny final part missing. The prefix must still be verified in large reads.
            var resumedState = await transfers.CreateUploadAsync(source, "/", "root", "application/octet-stream", chunkBytes, count);
            resumedState.Checksums = new PayloadChecksums { ChunkSizeBytes = chunkBytes, Chunks = saved!.Checksums!.Chunks.ToList() };
            resumedState.UploadChecksumPending = true;
            resumedState.UploadedChunks = Enumerable.Range(0, count - 1).Select(index => new TransferChunkState
                { Index = index, MessageId = (index + 1).ToString(), SizeBytes = chunkBytes + EncryptionService.EnvelopeOverheadBytes }).ToList();
            resumedState.PendingChunks = [count - 1];
            var interrupted = System.Text.Json.JsonSerializer.Serialize(resumedState, JsonOptions.Web);
            var resumedReads = new UploadReadCounter(source);
            await using (var resumed = await StreamingUploadChecksums.StartAsync(resumedState, transfers, resumedReads.Open,
                bytes.Length, chunkBytes, default))
            {
                var tail = new byte[137];
                await resumed!.ReadAsync(count - 1, tail, default);
                await resumed.CompleteAsync(default);
                RequireSync(tail.AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - tail.Length)) && resumedReads.Bytes == bytes.Length &&
                    resumedReads.Opens == 1 && resumedReads.Seeks == 0 && resumedReads.Reads < 100 &&
                    resumedState.Checksums!.Sha256 == saved.Checksums.Sha256,
                    "a retomada com parte final curta releu faixas, fragmentou a leitura ou alterou o digest");
            }
            bytes[0] ^= 1;
            await File.WriteAllBytesAsync(source.FullName, bytes);
            var changed = System.Text.Json.JsonSerializer.Deserialize<TransferState>(interrupted, JsonOptions.Web)!;
            await using (var resumed = await StreamingUploadChecksums.StartAsync(changed, transfers, source.OpenRead,
                bytes.Length, chunkBytes, default))
            {
                try
                {
                    await resumed!.ReadAsync(count - 1, new byte[137], default);
                    return TestOutcome.Fail("uma parte confirmada adulterada foi aceita na retomada");
                }
                catch (PayloadChecksumException) { }
            }
            return TestOutcome.Pass();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    private static async Task<TestOutcome> UploadPreemptsBackgroundCleanupAsync()
    {
        using var h = new SharedHarness();
        var old = (await h.UploadAsync([await h.PrepareAsync("cleanup.bin", "old"u8.ToArray())])).Single();
        var intent = await h.Storage.BeginCleanupAsync(old, default);
        await h.Registry.DeleteEntryAsync(old, synchronizeSerials: false);
        using var gate = new CleanupIndexGate(h.Server);
        using var api = new DiscordApiClient(h.Settings.BotToken, new HttpClient(gate, false));
        var registry = new AppRegistry(api, h.Store, h.Settings);
        await registry.RefreshMappingsAsync();
        var maintenance = registry.SharedStorage.ReconcileAsync();
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        RequireSync((await registry.SharedStorage.ReserveManyAsync([], default).WaitAsync(TimeSpan.FromSeconds(2))).Count == 0,
            "um lote sem arquivos compartilhados aguardou o gate e consultou o histórico");
        AppEntry uploaded;
        await using (registry.SharedStorage.PrioritizeUploads())
        {
            await maintenance.WaitAsync(TimeSpan.FromSeconds(5));
            uploaded = (await h.UploadAsync([await h.PrepareAsync("priority.bin", "new-content"u8.ToArray())])).Single();
            RequireSync(!gate.Release.Task.IsCompleted && h.Server.Messages(uploaded.ThreadId).Any(message =>
                message.Attachments.Any(attachment => attachment.Id == uploaded.ChunkReferences!.Single().AttachmentId)),
                "a transmissão aguardou a varredura de manutenção");
        }
        await gate.Restarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        gate.Release.TrySetResult();
        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (h.Server.Messages(old.ThreadId).Any(message => message.Attachments.Any(attachment => attachment.Id == old.ChunkReferences!.Single().AttachmentId)))
        {
            if (DateTime.UtcNow >= timeout) return TestOutcome.Fail("a manutenção interrompida não retomou a limpeza");
            await Task.Delay(50);
        }
        var output = await h.Downloader.DownloadAndAssembleAsync(uploaded, h.Directory.CreateSubdirectory("priority-download"), _ => { });
        RequireSync(await File.ReadAllTextAsync(output.FullName) == "new-content", "a manutenção retomada atingiu o upload novo");
        await h.Storage.WriteRecordAsync(new
        {
            schemaVersion = 1, entryType = "storageMutation", operationId = Guid.NewGuid().ToString("N"),
            fileId = uploaded.FileId, ownerId = h.Storage.OwnerId, state = "pending"
        }, null, default);
        uploaded.Name = "priority-recovered.bin";
        await h.Registry.UpdateEntryAsync(uploaded);
        RequireSync((await h.Registry.RefreshFolderAsync("root", "/")).Single(file => file.Type == "file").Name == uploaded.Name,
            "um claim inativo desta instalação bloqueou a publicação após interromper a manutenção");
        return TestOutcome.Pass();
    }

    private static Task<TestOutcome> ResumeUploadsWithoutJournalScanAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        await h.Registry.RefreshMappingsAsync();
        var interrupted = await Task.WhenAll(Enumerable.Range(0, 3).Select(index => h.PrepareAsync($"restart-{index}.bin", [1, 2, 3])));
        var sent = await h.UploadAsync(interrupted, publish: false);
        foreach (var state in interrupted.Skip(1))
        {
            state.UploadedChunks = [];
            state.PendingChunks = [0];
            await h.Transfers.SaveAsync(state);
        }
        var queued = await h.PrepareAsync("never-sent.bin", [4, 5, 6]);
        queued.SharedAllocationPending = true;
        await h.Transfers.SaveAsync(queued);
        var journal = await h.Registry.GetStorageJournalIndexAsync(default);
        using var gate = new UploadRecoveryBarrier(h.Server, journal.ThreadId, sent[0].ThreadId);
        using var api = new DiscordApiClient(h.Settings.BotToken, new HttpClient(gate, false));
        var registry = new AppRegistry(api, h.Store, h.Settings);
        using var web = new WebView2();
        var firstDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allDone = 0;
        var bridge = new WebMessageBridge(web, script =>
        {
            if (script.Contains("_opsUploadFileProgress", StringComparison.Ordinal) &&
                script.Contains("\"done\"", StringComparison.Ordinal))
            {
                allDone++;
                firstDone.TrySetResult();
            }
            return Task.CompletedTask;
        });
        await using var controller = new AppController(new System.Windows.Window(), h.Store, bridge, _ => Task.CompletedTask);
        var session = new DiscordSession();
        typeof(DiscordSession).GetProperty("Api")!.SetValue(session, api);
        typeof(DiscordSession).GetProperty("Settings")!.SetValue(session, h.Settings);
        controller.SetSession(session);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(AppController).GetField("_registry", flags)!.SetValue(controller, registry);
        var stopwatch = Stopwatch.StartNew();
        var run = (Task)typeof(AppController).GetMethod("ResumeInterruptedTransfersCoreAsync", flags)!
            .Invoke(controller, [interrupted.Append(queued).ToArray(), true])!;
        try
        {
            await firstDone.Task.WaitAsync(TimeSpan.FromSeconds(8));
            RequireSync(allDone == 1 && !run.IsCompleted && !gate.AllowPool.Task.IsCompleted && gate.JournalReads == 0,
                "o primeiro arquivo confirmado ficou preso atrás de outras verificações");
            Console.WriteLine($"UPLOAD_RESUME firstDoneMs={stopwatch.ElapsedMilliseconds}");
        }
        finally { gate.AllowPool.TrySetResult(); }
        await run.WaitAsync(TimeSpan.FromSeconds(15));
        var projected = h.Store.LoadCachedEntriesForFolder("root").Where(entry => entry.Type == "file").ToArray();
        RequireSync(allDone == 4 && projected.Length == 4 && gate.JournalReads == 0 && gate.JournalPosts == 0 &&
            gate.PoolReads == 1, "a retomada releu o histórico, repetiu a leitura do pool ou perdeu arquivos");
        RequireSync(projected.Where(entry => entry.FileId != queued.FileId).All(entry =>
            entry.ChunkReferences!.Single() == sent.Single(before => before.FileId == entry.FileId).ChunkReferences!.Single()) &&
            h.Server.Messages(sent[0].ThreadId).Sum(message => message.Attachments.Count) == 4,
            "partes confirmadas foram reenviadas");
        RequireSync((await h.CatalogAsync()).All(row => row.Members.All(member => member.PendingVersions.Count == 0)),
            "as reservas confirmadas continuaram pendentes no catálogo");
        return TestOutcome.Pass();
    });

    private sealed class UploadRecoveryBarrier(HttpMessageHandler inner, string journal, string pool) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _forward = new(inner, false);
        internal TaskCompletionSource AllowPool { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int PoolReads, JournalReads, JournalPosts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith($"/channels/{journal}/messages", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Get) Interlocked.Increment(ref JournalReads);
                if (request.Method == HttpMethod.Post) Interlocked.Increment(ref JournalPosts);
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (request.Method == HttpMethod.Get && path.EndsWith($"/channels/{pool}/messages", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref PoolReads);
                await AllowPool.Task.WaitAsync(token);
            }
            return await _forward.SendAsync(request, token);
        }
        protected override void Dispose(bool disposing) { if (disposing) _forward.Dispose(); base.Dispose(disposing); }
    }

    private sealed class UploadReadCounter(FileInfo source)
    {
        internal long Bytes;
        internal int Opens;
        internal int Seeks;
        internal int Reads;
        internal Stream Open()
        {
            Interlocked.Increment(ref Opens);
            return new CountedUploadStream(PreparedVideoUpload.OpenSequentialFile(source), this);
        }
    }

    private sealed class CountedUploadStream(Stream input, UploadReadCounter counter) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => input.Length;
        public override long Position
        {
            get => input.Position;
            set { if (value != input.Position) Interlocked.Increment(ref counter.Seeks); input.Position = value; }
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var read = await input.ReadAsync(buffer, token);
            Interlocked.Add(ref counter.Bytes, read);
            Interlocked.Increment(ref counter.Reads);
            return read;
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = input.Read(buffer, offset, count);
            Interlocked.Add(ref counter.Bytes, read);
            Interlocked.Increment(ref counter.Reads);
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            var previous = input.Position;
            var position = input.Seek(offset, origin);
            if (position != previous) Interlocked.Increment(ref counter.Seeks);
            return position;
        }
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) input.Dispose(); base.Dispose(disposing); }
    }

    private sealed class CleanupIndexGate(HttpMessageHandler inner) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _forward = new(inner, false);
        private int _scans;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Restarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/channels/root-thread/messages", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _scans) == 1) Started.TrySetResult();
                else Restarted.TrySetResult();
                await Release.Task.WaitAsync(token);
            }
            return await _forward.SendAsync(request, token);
        }
        protected override void Dispose(bool disposing) { if (disposing) _forward.Dispose(); base.Dispose(disposing); }
    }
}
