using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Wpf;
using Organessonium.Bridge;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static AppController PipelineController(SharedHarness h, DiscordApiClient api, AppRegistry registry, Action<string>? script = null)
    {
        var web = new WebView2();
        var controller = new AppController(new System.Windows.Window(), h.Store,
            new WebMessageBridge(web, value => { script?.Invoke(value); return Task.CompletedTask; }), _ => Task.CompletedTask);
        var session = new DiscordSession();
        typeof(DiscordSession).GetProperty("Api")!.SetValue(session, api);
        typeof(DiscordSession).GetProperty("Settings")!.SetValue(session, h.Settings);
        controller.SetSession(session);
        typeof(AppController).GetField("_registry", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, registry);
        return controller;
    }

    private static Task PipelineInvoke(AppController controller, string method, params object[] arguments) =>
        (Task)typeof(AppController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(controller, arguments)!;

    private static Task<TestOutcome> UploadConflictsUseLocalIndexAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        var source = h.Directory.CreateSubdirectory("Imagens");
        var nested = source.CreateSubdirectory("Agosto");
        var parent = AppEntry.Folder(source.Name, "/");
        await h.Registry.AddEntryAsync(parent);
        var destination = AppEntry.Folder(nested.Name, "/Imagens");
        destination.ParentFolderId = parent.FolderId;
        await h.Registry.AddEntryAsync(destination);
        var sourceState = await h.PrepareAsync("already.bin", [1, 2, 3]);
        var existing = (await h.UploadAsync([sourceState], publish: false)).Single();
        existing.ParentFolderId = destination.FolderId;
        existing.Path = "/Imagens/Agosto";
        await h.Registry.AddEntryAsync(existing);
        await h.Transfers.CompleteAsync(sourceState, keepHistory: false);
        await File.WriteAllBytesAsync(Path.Combine(nested.FullName, existing.Name), [4, 5, 6]);
        var queuedFile = new FileInfo(Path.Combine(nested.FullName, "queued.bin"));
        await File.WriteAllBytesAsync(queuedFile.FullName, [7, 8, 9]);
        var transfers = new TransferManager(new TransferStateRepository(h.Store.TransfersDirectory));
        await transfers.CreateUploadAsync(queuedFile, existing.Path, destination.FolderId, "application/octet-stream", 16, 1);

        var dialog = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var folders = new ConcurrentQueue<string>();
        var posts = h.Server.PayloadPosts;
        await using var controller = PipelineController(h, h.Api, h.Registry, script =>
        {
            if (script.Contains("\"_onUploadConflict\"")) dialog.TrySetResult(script);
            if (script.Contains("\"_opsFolderProgress\"")) folders.Enqueue(script);
        });
        var upload = PipelineInvoke(controller, "UploadPathsAsync", (object)new[] { source.FullName });
        var script = await dialog.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var argsStart = script.IndexOf("f(...", StringComparison.Ordinal) + "f(...".Length;
        using var args = JsonDocument.Parse(script[argsStart..^2]);
        var conflict = args.RootElement[1];
        RequireSync(conflict.GetProperty("fileName").GetString() == existing.Name &&
            conflict.GetProperty("path").GetString() == existing.Path && conflict.GetProperty("existingCount").GetInt32() == 1,
            "o diálogo não encontrou o arquivo na subpasta ainda fechada");
        await controller.HandleJsonMessageAsync(JsonSerializer.Serialize(new
        {
            method = "resolveUploadConflict",
            args = new object?[] { args.RootElement[0].GetString(), "skip", false }
        }));
        await upload.WaitAsync(TimeSpan.FromSeconds(10));
        RequireSync(h.Server.PayloadPosts == posts && (await transfers.RecoverableAsync()).Count == 1,
            "a seleção repetiu um arquivo existente ou um checkpoint ativo");
        RequireSync(folders.Any(script => script.Contains(",0,2]")) && folders.Any(script => script.Contains(",1,2]")) &&
            folders.Any(script => script.Contains(",2,2]")), "a preparação das pastas não apareceu antes da fila de arquivos");
        return TestOutcome.Pass();
    });

    private static Task<TestOutcome> FailedDownloadsCanBeDiscardedAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        const string missingReferences = "O metadata criptografado não contém referências aos chunks.";
        var legacyFailure = new TransferState { TransferType = TransferTypes.Download, FileName = "legado.zip",
            Status = TransferStatuses.Paused, LastError = missingReferences };
        var failed = new TransferState { TransferType = TransferTypes.Download, FileName = "falha.zip",
            Status = TransferStatuses.Downloading };
        var paused = new TransferState { TransferType = TransferTypes.Download, FileName = "pausado.zip",
            Status = TransferStatuses.Paused };
        foreach (var state in new[] { legacyFailure, failed, paused }) await h.Transfers.SaveAsync(state);
        await h.Transfers.RecordDownloadFailureAsync(failed, new InvalidDataException("Parte inválida."));

        var events = new ConcurrentQueue<string>();
        await using var controller = PipelineController(h, h.Api, h.Registry, events.Enqueue);
        await PipelineInvoke(controller, "NotifyInterruptedTransfersAsync");
        var recoverable = await h.Transfers.RecoverableAsync();
        var failures = await h.Transfers.Repository.LoadFailedAsync();
        RequireSync(recoverable.Single().TransferId == paused.TransferId &&
            failures.Select(entry => entry.TransferId).ToHashSet().SetEquals([legacyFailure.TransferId, failed.TransferId]) &&
            events.Any(script => script.Contains("_onInterruptedTransfers") && script.Contains("[1]")) &&
            events.Count(script => script.Contains("_opsTransferFailure")) == 2,
            "falhas reapareceram como downloads interrompidos ou ficaram inacessíveis no painel");
        await controller.HandleJsonMessageAsync(JsonSerializer.Serialize(new
        {
            method = "discardFailedTransfer", args = new[] { failed.TransferId, failed.TransferId }
        }));
        await WaitForVideoConditionAsync(() => events.Any(script => script.Contains("_opsRemove") && script.Contains(failed.TransferId)));
        RequireSync((await h.Transfers.Repository.LoadFailedAsync()).Single().TransferId == legacyFailure.TransferId &&
            (await h.Transfers.RecoverableAsync()).Single().TransferId == paused.TransferId,
            "remover a falha também removeu outra transferência ou deixou o registro persistido");
        return TestOutcome.Pass();
    });

    private static Task<TestOutcome> ResumeAlreadyIndexedUploadsAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        var inputs = await Task.WhenAll(new[] { h.PrepareAsync("index-a.bin", [1, 2, 3]),
            h.PrepareAsync("index-b.bin", [4, 5, 6]) });
        var published = await h.UploadAsync(inputs);
        var metadataIds = h.Server.Messages("root-thread").Select(message => message.Id).ToHashSet();
        var payloadPosts = h.Server.PayloadPosts;
        var replies = new ConcurrentQueue<string>();
        await using var controller = PipelineController(h, h.Api, h.Registry, replies.Enqueue);
        await PipelineInvoke(controller, "ResumeInterruptedTransfersCoreAsync", inputs, true).WaitAsync(TimeSpan.FromSeconds(15));
        var cached = h.Store.LoadCachedEntriesForFolder("root").Where(entry => entry.Type == "file").ToArray();
        RequireSync(cached.Length == 2 && published.All(entry => cached.Single(row => row.FileId == entry.FileId).MetadataMessageId == entry.MetadataMessageId) &&
            h.Server.PayloadPosts == payloadPosts && h.Server.Messages("root-thread").Select(message => message.Id).ToHashSet().SetEquals(metadataIds) &&
            (await h.Transfers.RecoverableAsync()).Count == 0 &&
            replies.Count(reply => reply.Contains("_opsUploadFileProgress") && reply.Contains("\"done\"")) == 2,
            "a retomada de um arquivo já indexado repetiu envios ou ficou com erro no painel");
        var conflicting = cached[0];
        var originalFileId = conflicting.FileId;
        conflicting.FileId = "different-file";
        try { h.Store.CacheUploadedEntry(conflicting); return TestOutcome.Fail("o cache aceitou outra identidade para a mesma mensagem"); }
        catch (InvalidDataException) { }
        RequireSync(h.Store.LoadCachedFileEntry("root", conflicting.MetadataMessageId)?.FileId == originalFileId,
            "um conflito sobrescreveu a entrada já confirmada");
        return TestOutcome.Pass();
    });

    private static Task<TestOutcome> UploadRecoversStalledMetadataReplyAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        using var transport = new StalledUploadReply(h.Server);
        using var client = new HttpClient(transport, false);
        using var api = new DiscordApiClient(h.Settings.BotToken, client, client, responseTimeout: TimeSpan.FromMilliseconds(250));
        var registry = new AppRegistry(api, h.Store, h.Settings);
        await registry.RefreshMappingsAsync();
        var scripts = new ConcurrentQueue<string>();
        await using var controller = PipelineController(h, api, registry, scripts.Enqueue);
        var inputs = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => h.PrepareAsync($"ack-{i}.bin", [(byte)i])));
        foreach (var input in inputs)
        {
            input.SharedAllocationPending = true;
            await h.Transfers.SaveAsync(input);
        }
        await PipelineInvoke(controller, "ResumeInterruptedTransfersCoreAsync", inputs, true).WaitAsync(TimeSpan.FromSeconds(12));
        var cached = h.Store.LoadCachedEntriesForFolder("root").Where(entry => entry.Type == "file").ToArray();
        RequireSync(transport.ReplyRead && transport.NonceReplays == 1 && transport.MetadataWrites == inputs.Length &&
            cached.Length == inputs.Length && cached.Select(entry => entry.FileId).ToHashSet().SetEquals(inputs.Select(state => state.FileId)),
            "a resposta HTTP incompleta travou a fila ou gerou metadados duplicados");
        RequireSync(scripts.Count(script => script.Contains("_opsUploadFileProgress") && script.Contains("\"done\"")) == inputs.Length &&
            scripts.Any(script => script.Contains(NetworkRetryPolicy.WaitingMessage, StringComparison.Ordinal)) &&
            (await h.Transfers.RecoverableAsync()).Count == 0,
            "o painel ou os checkpoints não acompanharam a retomada da confirmação");
        return TestOutcome.Pass();
    });

    private sealed class StalledUploadReply(HttpMessageHandler server) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _forward = new(server, false);
        private string? _firstNonce;
        private string? _firstReply;
        internal bool ReplyRead;
        internal int MetadataWrites;
        internal int NonceReplays;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Post || !request.RequestUri!.AbsolutePath.EndsWith("/channels/root-thread/messages"))
                return await _forward.SendAsync(request, token);

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            RequireSync(body.RootElement.GetProperty("enforce_nonce").GetBoolean(), "o upload não protegeu a repetição.");
            var nonce = body.RootElement.GetProperty("nonce").GetString();
            if (nonce == _firstNonce)
            {
                NonceReplays++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_firstReply!) };
            }
            MetadataWrites++;
            var response = await _forward.SendAsync(request, token);
            if (_firstNonce != null) return response;
            _firstNonce = nonce;
            _firstReply = await response.Content.ReadAsStringAsync(token);
            response.Content.Dispose();
            response.Content = new StalledReplyContent(() => ReplyRead = true);
            return response;
        }

        protected override void Dispose(bool disposing) { if (disposing) _forward.Dispose(); base.Dispose(disposing); }
    }

    private sealed class StalledReplyContent(Action reading) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            reading();
            await stream.WriteAsync("{"u8.ToArray(), cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    private static Task<TestOutcome> ClosingKeepsUploadCheckpointsAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        using var blocked = new BlockFirstPayload(h.Server);
        using var api = new DiscordApiClient(h.Settings.BotToken, new HttpClient(blocked, false));
        var registry = new AppRegistry(api, h.Store, h.Settings);
        await registry.RefreshMappingsAsync();
        var inputs = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => h.PrepareAsync($"close-{i}.bin", [(byte)i])));
        foreach (var input in inputs)
        {
            input.SharedAllocationPending = true;
            await h.Transfers.SaveAsync(input);
        }
        var controller = PipelineController(h, api, registry);
        var upload = PipelineInvoke(controller, "ResumeInterruptedTransfersCoreAsync", inputs, true);
        try { await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { await controller.DisposeAsync(); }
        await upload.WaitAsync(TimeSpan.FromSeconds(10));
        var pending = await h.Transfers.RecoverableAsync();
        RequireSync(pending.Select(state => state.TransferId).ToHashSet().SetEquals(inputs.Select(state => state.TransferId)) &&
            !Directory.Exists(Path.Combine(h.Store.DataDirectory.FullName, "StorageCleanupOutbox")),
            "encerrar o app descartou arquivos da fila ou agendou limpeza remota");
        return TestOutcome.Pass();
    });

    private static Task<TestOutcome> ResumedUploadDestinationsAndCancellationAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        await h.Registry.RefreshMappingsAsync();
        var state = await h.PrepareAsync("resumed.bin", "resume-original"u8.ToArray());
        var reservation = await h.Storage.ReserveAsync(state.FileId, state.TransferId, default);
        state.Storage = reservation.Layout; state.ThreadId = reservation.ThreadId;
        state.PayloadLayoutVersion = TransferPayloadLayouts.SharedStorage;
        await h.Transfers.SaveAsync(state);
        var fileId = state.FileId; var version = state.TransferId; var salt = state.Encryption!.Salt;
        await h.Registry.RunJanitorAsync(default);
        RequireSync(h.Server.DeletedChannels.Contains(reservation.ThreadId) &&
            (await h.Transfers.RecoverableAsync()).Single().SharedAllocationPending, "o janitor não retirou o pool vazio preservando a retomada");
        using var missing = new PipelineHandler(h.Server);
        using var api = new DiscordApiClient(h.Settings.BotToken, new HttpClient(missing, false));
        var registry = new AppRegistry(api, h.Store, h.Settings); await registry.RefreshMappingsAsync();
        var scripts = new ConcurrentQueue<string>();
        await using (var controller = PipelineController(h, api, registry, scripts.Enqueue))
        {
            // Deliberately use the stale in-memory checkpoint, as in an already open resume dialog.
            await PipelineInvoke(controller, "ResumeInterruptedTransfersCoreAsync", new[] { state }, true).WaitAsync(TimeSpan.FromSeconds(25));
            var uploaded = (await registry.LoadCachedFolderAsync("root", "/")).Single();
            RequireSync(uploaded.FileId == fileId && uploaded.VersionId == version && uploaded.Encryption!.Salt == salt &&
                uploaded.ThreadId != reservation.ThreadId && uploaded.ChunkReferences?.Count == 1 &&
                scripts.Any(script => script.Contains("_onAppsBatch")), "a retomada perdeu a identidade, o conteúdo ou o card");
            var downloaded = await h.Downloader.DownloadAndAssembleAsync(uploaded, h.Directory.CreateSubdirectory("verify-resume"), _ => { });
            RequireSync(await File.ReadAllTextAsync(downloaded.FullName) == "resume-original", "o destino novo perdeu os bytes originais");
        }
        var cancelled = await Task.WhenAll(Enumerable.Range(0, 3).Select(index => h.PrepareAsync($"cancel-resume-{index}.bin", new byte[4096])));
        foreach (var transfer in cancelled) { transfer.SharedAllocationPending = true; await h.Transfers.SaveAsync(transfer); }
        using var blocked = new BlockFirstPayload(h.Server);
        using var cancelApi = new DiscordApiClient(h.Settings.BotToken, new HttpClient(blocked, false));
        var cancelRegistry = new AppRegistry(cancelApi, h.Store, h.Settings); await cancelRegistry.RefreshMappingsAsync();
        scripts.Clear();
        await using (var priority = cancelRegistry.SharedStorage.PrioritizeUploads()) // Physical cleanup must not gate cancellation.
        await using (var controller = PipelineController(h, cancelApi, cancelRegistry, scripts.Enqueue))
        {
            var resumed = PipelineInvoke(controller, "ResumeInterruptedTransfersCoreAsync", cancelled, true);
            await blocked.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var operations = (IDictionary)typeof(AppController).GetField("_uploadFileOperations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!;
            var key = operations.Keys.Cast<string>().First(); var op = key[..key.LastIndexOf(':')];
            await controller.HandleJsonMessageAsync(JsonSerializer.Serialize(new { method = "cancelTransfers", args = new[] { op } }));
            await resumed.WaitAsync(TimeSpan.FromSeconds(8));
            RequireSync(cancelled.All(transfer => transfer.Status == TransferStatuses.Cancelled) &&
                !(await h.Transfers.RecoverableAsync()).Any(transfer => cancelled.Any(item => item.TransferId == transfer.TransferId)) &&
                scripts.Any(script => script.Contains("_opsUpdate") && script.Contains("cancelled")),
                "o lote retomado ficou cancelando ou continuou recuperável");
        }
        cancelApi.Dispose();
        return TestOutcome.Pass();
    });

    private static Task<TestOutcome> ImageUploadCompanionsAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        await h.Registry.RefreshMappingsAsync();
        var paths = Enumerable.Range(0, 10).Select(index => Path.Combine(h.Directory.FullName, $"image-{index}." + (index == 0 ? "jpg" : "png"))).ToArray();
        foreach (var path in paths)
        {
            var pixels = Enumerable.Repeat((byte)110, 320 * 240 * 3).ToArray();
            if (path.EndsWith(".jpg"))
                for (var y = 0; y < 240; y++) for (var x = 0; x < 320; x++)
                { var at = (y * 320 + x) * 3; pixels[at] = x < 160 ? (byte)255 : (byte)0; pixels[at + 1] = 0; pixels[at + 2] = x < 160 ? (byte)0 : (byte)255; }
            var bitmap = BitmapSource.Create(320, 240, 96, 96, PixelFormats.Rgb24, null, pixels, 320 * 3);
            BitmapEncoder encoder = path.EndsWith(".jpg") ? new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
            var metadata = path.EndsWith(".jpg") ? new BitmapMetadata("jpg") : null;
            metadata?.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
            encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
            using var file = File.Create(path); encoder.Save(file);
        }
        var stages = new ConcurrentQueue<string>();
        await using var controller = PipelineController(h, h.Api, h.Registry, stages.Enqueue);
        await PipelineInvoke(controller, "UploadPathsAsync", (object)paths).WaitAsync(TimeSpan.FromSeconds(60));
        var entries = await h.Registry.LoadCachedFolderAsync("root", "/");
        RequireSync(entries.Count == paths.Length && entries.All(entry => entry.ChunkReferences is { Count: 1 } &&
            entry.ThumbnailRef != null && entry.ThumbnailRef.MessageId == entry.ChunkReferences[0].MessageId &&
            entry.ThumbnailRef.AttachmentId != entry.ChunkReferences[0].AttachmentId), "a miniatura não acompanhou a imagem no mesmo multipart");
        RequireSync(!stages.Any(script => script.Contains("Gerando miniatura") || script.Contains("Enviando miniatura")), "a imagem manteve um estágio separado de miniatura");
        var first = entries.Single(entry => entry.Name.EndsWith(".jpg"));
        var thumbnail = await h.Downloader.DownloadMessageAttachmentBytesAsync(first.ThreadId, first.ThumbnailRef!.MessageId,
            encryption: new(first.FileId, first.Encryption!, EncryptedPayloadRoles.Preview, 0, 1), attachmentId: first.ThumbnailRef.AttachmentId);
        using var image = new MemoryStream(thumbnail!);
        var decoded = BitmapDecoder.Create(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        RequireSync(decoded.PixelWidth == 200 && Math.Abs(decoded.PixelHeight * 3 - decoded.PixelWidth * 4) <= 2,
            $"a miniatura perdeu a proporção da foto orientada: {decoded.PixelWidth}×{decoded.PixelHeight}");
        var rgb = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
        var top = new byte[4]; var bottom = new byte[4];
        rgb.CopyPixels(new System.Windows.Int32Rect(decoded.PixelWidth / 2, 3, 1, 1), top, 4, 0);
        rgb.CopyPixels(new System.Windows.Int32Rect(decoded.PixelWidth / 2, decoded.PixelHeight - 4, 1, 1), bottom, 4, 0);
        RequireSync(top[2] > 180 && top[0] < 70 && bottom[0] > 180 && bottom[2] < 70, "a miniatura perdeu a orientação EXIF da foto");
        var output = await h.Downloader.DownloadAndAssembleAsync(first, h.Directory.CreateSubdirectory("image-download"), _ => { });
        var original = await File.ReadAllBytesAsync(paths.Single(path => Path.GetFileName(path) == first.Name));
        RequireSync((await File.ReadAllBytesAsync(output.FullName)).SequenceEqual(original),
            "o envio conjunto alterou os bytes do original");
        Console.WriteLine("IMAGE_COMPANIONS 10 originals + 10 thumbnails; paired multipart; authenticated roundtrip");
        return TestOutcome.Pass();
    });

    private static async Task<TestOutcome> CancelledUploadOutboxRecoveryAsync()
    {
        using var h = new SharedHarness();
        var fileId = Guid.NewGuid().ToString("N");
        var cancelled = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => h.PrepareAsync($"cancelled-version-{index}.bin", [1, 2, 3], fileId)));
        await h.UploadAsync(cancelled, publish: false);
        var kept = (await h.UploadAsync([await h.PrepareAsync("keep.bin", "keep"u8.ToArray())])).Single();
        var completed = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();
        using var done = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var subscription = h.Storage.ObserveCleanup(update =>
        {
            if (update.Completed != null && cancelled.Any(state => state.TransferId == update.Completed)) completed[update.Completed] = 0;
            return false;
        }, done.Token);
        await using (h.Storage.PrioritizeUploads())
        {
            foreach (var state in cancelled)
            {
                await h.Storage.CancelReservationAsync(state, default, deferCleanup: true);
                await h.Transfers.CancelAsync(state, false, true);
            }
        }
        // A new manager must recover the durable local intents, independently of the
        // foreground transfer objects that have already been removed.
        var recovered = new SharedStorageManager(h.Api, h.Store, h.Settings, journalIndex: h.Registry.GetStorageJournalIndexAsync);
        while (completed.Count < 2)
        {
            recovered.RequestCleanup();
            await Task.Delay(50, done.Token);
        }
        RequireSync(h.Server.Messages(kept.ThreadId).Sum(message => message.Attachments.Count) == 1 &&
            h.Server.Messages(kept.ThreadId).Any(message => message.Id == kept.ChunkReferences!.Single().MessageId),
            "a limpeza cancelada reteve versões ou removeu os anexos de outro arquivo");
        var output = await h.Downloader.DownloadAndAssembleAsync(kept, h.Directory.CreateSubdirectory("kept-download"), _ => { });
        RequireSync(await File.ReadAllTextAsync(output.FullName) == "keep", "a recuperação da limpeza alterou o arquivo mantido");
        var dedicated = await h.PrepareAsync("dedicated-cancel.bin", [7, 8, 9]);
        var post = await h.Api.CreateForumPostAsync("files", "dedicated-cancel", "test");
        dedicated.ThreadId = post.ThreadId; dedicated.Storage = new StorageLayout { Mode = "dedicated" };
        using (var part = new PreparedUploadPart(new FileInfo(dedicated.SourcePath), 3))
            await h.Api.SendFilesMessageAsync(post.ThreadId, "payload", [part]);
        await h.Storage.CancelReservationAsync(dedicated, default, deferCleanup: true);
        await h.Transfers.CancelAsync(dedicated, false, true);
        while (!h.Server.DeletedChannels.Contains(post.ThreadId)) await Task.Delay(50, done.Token);
        RequireSync(!h.Server.DeletedChannels.Contains(kept.ThreadId), "o cancelamento dedicado removeu o pool de outro arquivo");
        using var empty = new SharedHarness();
        var single = await empty.PrepareAsync("cancel-empty-pool.bin", [1, 2, 3]);
        var only = (await empty.UploadAsync([single], publish: false)).Single();
        await using (empty.Storage.PrioritizeUploads())
        {
            await empty.Storage.CancelReservationAsync(single, default, deferCleanup: true);
            await empty.Transfers.CancelAsync(single, false, true);
        }
        while (!empty.Server.DeletedChannels.Contains(only.ThreadId)) await Task.Delay(50, done.Token);
        RequireSync(empty.Server.Messages(only.ThreadId).Count == 0, "o cancelamento deixou a thread vazia no servidor");
        Console.WriteLine("CANCEL_CLEANUP sharedAttachmentsRemoved=True unrelatedFileKept=True dedicatedThreadDeleted=True emptyPoolDeleted=True");
        return TestOutcome.Pass();
    }

    private static async Task<TestOutcome> MediaReadsWithoutJournalAsync()
    {
        using var h = new SharedHarness();
        var journal = await h.Registry.GetStorageJournalIndexAsync(default);
        await Task.WhenAll(Enumerable.Range(0, 220).Select(_ => h.Api.CreateMessageAsync(journal.ThreadId,
            "{\"schemaVersion\":1,\"entryType\":\"storageBatchReceipt\"}", serializeRoute: false)));
        var entry = (await h.UploadAsync([await h.PrepareAsync("preview.bin", "preview-data"u8.ToArray())])).Single();
        using var transport = new PipelineHandler(h.Server) { Journal = journal.ThreadId };
        using var api = new DiscordApiClient(h.Settings.BotToken, new HttpClient(transport, false));
        var registry = new AppRegistry(api, h.Store, h.Settings);
        var reader = new ForumDownloader(api, h.Settings, h.Encryption, () => new HttpClient(transport, false),
            new StorageReadContext(registry.SharedStorage));
        using (var provider = await reader.OpenVideoChunksAsync(entry, false))
        {
            RequireSync((await provider.DownloadAsync(0, default)).SequenceEqual("preview-data"u8.ToArray()),
                "a reprodução perdeu os bytes do vídeo");
        }
        var file = await reader.DownloadAndAssembleAsync(entry, h.Directory.CreateSubdirectory("read-only"), _ => { });
        RequireSync(await File.ReadAllTextAsync(file.FullName) == "preview-data", "o download perdeu os bytes originais");
        RequireSync(transport.JournalPages == 0 && transport.NamesPages == 0 && transport.Writes == 0,
            "o download ou a reprodução consultou ou escreveu registros técnicos");
        Console.WriteLine($"MEDIA_READ_REQUESTS journalPages={transport.JournalPages} mappingPages={transport.NamesPages} writes={transport.Writes}");
        return TestOutcome.Pass();
    }

    private sealed class PipelineHandler(SyncDiscordFixture server) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _forward = new(server, false);
        internal string? Journal;
        internal int JournalPages;
        internal int NamesPages;
        internal int Writes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head) Interlocked.Increment(ref Writes);
            if (request.Method == HttpMethod.Get && path.EndsWith("/channels/names/messages")) Interlocked.Increment(ref NamesPages);
            if ((request.Method == HttpMethod.Get || request.Method == HttpMethod.Patch) &&
                server.DeletedChannels.Any(thread => path.EndsWith("/channels/" + thread, StringComparison.Ordinal)))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
            if (request.Method == HttpMethod.Get && Journal != null && path.EndsWith("/channels/" + Journal + "/messages"))
                Interlocked.Increment(ref JournalPages);
            return _forward.SendAsync(request, token);
        }
        protected override void Dispose(bool disposing) { if (disposing) _forward.Dispose(); base.Dispose(disposing); }
    }
}
