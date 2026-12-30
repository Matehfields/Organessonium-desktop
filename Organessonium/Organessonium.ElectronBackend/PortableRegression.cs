using System.Net;
using System.Net.Http.Headers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.Sync;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.ElectronBackend;

internal static class PortableRegression
{
    internal static async Task<int> RunAsync(bool skipMedia)
    {
        if (!OperatingSystem.IsWindows()) LocalDataProtection.InitializePortableKey(RandomNumberGenerator.GetBytes(32));
        var root = Directory.CreateTempSubdirectory("organessonium-portable-");
        try
        {
            var store = new SettingsStore(root.CreateSubdirectory("OrganessoniumData"));
            var settings = store.Load();
            settings.CloseToTray = true;
            store.Save(settings);
            Require(new SettingsStore(store.DataDirectory).Load().CloseToTray, "Persistência do SQLite");

            var folder = root.CreateSubdirectory("sincronização");
            var child = folder.CreateSubdirectory("Projetos");
            var path = Path.Combine(child.FullName, "ação.txt");
            await File.WriteAllTextAsync(path, "teste");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
            var scanner = new SyncScanner();
            var scan = await scanner.ScanAsync(folder.FullName, new Dictionary<string, SyncFileState>());
            Require(scan.Complete && scan.Entries.ContainsKey("Projetos/ação.txt"), "Arquivo sincronizado com caminho relativo");
            Require(SyncPaths.Resolve(folder.FullName, "Projetos/ação.txt") == path, "Reconstrução do caminho local");
            if (!OperatingSystem.IsWindows())
            {
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, "incompatível?"), "teste");
                scan = await scanner.ScanAsync(folder.FullName, new Dictionary<string, SyncFileState>());
                Require(!scan.Complete, "Nome incompatível impede propagação de exclusões");
            }

            var secret = "local-regression"u8.ToArray();
            var purpose = "context"u8.ToArray();
            var wrapped = LocalDataProtection.Protect(secret, purpose);
            Require(secret.SequenceEqual(LocalDataProtection.Unprotect(wrapped, purpose)), "Proteção de dados locais");
            wrapped[^1] ^= 1;
            try
            {
                _ = LocalDataProtection.Unprotect(wrapped, purpose);
                throw new InvalidOperationException("Alteração indevida na proteção local aceita.");
            }
            catch (CryptographicException) { }

            var crypto = new EncryptionService(new DefaultEncryptionKeyProvider(), new CustomEncryptionKeyProvider(store));
            var context = new EncryptedPayloadContext("portable-test", crypto.CreateFileEncryption(EncryptionModes.Standard),
                EncryptedPayloadRoles.Original, 0, 1);
            var sha256 = SHA256.HashData(secret);
            var encrypted = crypto.EncryptBytes(secret, context);
            Require(CryptographicOperations.FixedTimeEquals(SHA256.HashData(crypto.DecryptBytes(encrypted, context)), sha256),
                "Criptografia de payload e SHA-256");

            Console.WriteLine("PASS: SQLite, caminhos sync, proteção local e criptografia de payload.");
            await VerifyTransferAndMetadataAsync(root, store, crypto);
            Console.WriteLine("PASS: OSER v3, metadados V1, checksums de upload e retomada por offset.");

            await VerifyRemoteIntegrityAsync(root, crypto);
            Console.WriteLine("PASS: verificação remota em RAM, hashes, arquivos legados, falhas e cancelamento.");

            if (!skipMedia)
            {
                Require(FfmpegMediaService.Available, "FFmpeg indisponível (use --skip-media apenas para a suíte sem mídia)");
                var image = "P3\n2 3\n255\n255 0 0 0 255 0\n0 0 255 255 255 255\n255 0 255 0 255 255\n"u8.ToArray();
                using var thumbnail = await FfmpegMediaService.ThumbnailAsync(new FileInfo("imagem.png"), CancellationToken.None, input: image);
                Require(ThumbnailCache.DetectImageMime(thumbnail.Bytes) == "image/png" &&
                    BinaryPrimitives.ReadUInt32BigEndian(thumbnail.Bytes.AsSpan(16)) == 2 &&
                    BinaryPrimitives.ReadUInt32BigEndian(thumbnail.Bytes.AsSpan(20)) == 3, "Miniatura preserva o enquadramento");
                Console.WriteLine("PASS: miniatura FFmpeg.");
            }

            using var resources = new PreviewResourceRegistry();
            var resource = new Uri(resources.RegisterBytes("0123456789"u8.ToArray(), "video/mp4"));
            var auth = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await using var media = await MediaServer.StartAsync(resources, auth, CancellationToken.None);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var url = new Uri(new Uri(media.Urls.Single()), resource.PathAndQuery);
            using (var blocked = await client.GetAsync(url)) Require(blocked.StatusCode == HttpStatusCode.NotFound, "Acesso ao loopback protegido");
            client.DefaultRequestHeaders.Add("X-Organessonium-Host", auth);
            client.DefaultRequestHeaders.Range = new RangeHeaderValue(3, 5);
            using var response = await client.GetAsync(url);
            Require(response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.Length == 10 &&
                await response.Content.ReadAsStringAsync() == "345", "Streaming com Range e corpo correto");
            await media.StopAsync();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
        Console.WriteLine("OK: SQLite, sincronização, proteção local, seriais, checkpoints, integridade de transferências e streaming autenticado.");
        if (skipMedia) Console.WriteLine("SKIP: miniatura FFmpeg (solicitado).");
        return 0;
    }

    private static async Task VerifyTransferAndMetadataAsync(DirectoryInfo root, SettingsStore store, EncryptionService crypto)
    {
        var codec = MetadataCodec.ForEncryption(crypto);
        const string json = """{"schemaVersion":2,"entryType":"folder","folderId":"portable-folder"}""";
        var encoded = codec.Encode(json);
        Require(codec.IsEncrypted(encoded) && codec.Decode(encoded) == json && codec.Decode(json) == json,
            "Metadados cifrados V1 e leitura legada");

        var serialCodec = new FolderSerialCodec();
        var serial = new FolderSerial { FolderId = "portable-folder", FolderName = "Ação", GeneratedAt = DateTimeOffset.UtcNow,
            Aggregate = new FolderSerialAggregate { TotalItems = 1, FileCount = 1, TotalBytes = 7 },
            Children = [new FolderSerialEntry { Id = "file", ParentFolderId = "portable-folder", Name = "ação.bin", SizeBytes = 7 }] };
        var serialBytes = serialCodec.EncodeFolder(serial, FolderSerialCodec.PublishedVersion);
        var decoded = serialCodec.DecodeFolder(serialBytes);
        Require(BinaryPrimitives.ReadUInt16LittleEndian(serialBytes.AsSpan(4)) == 3 &&
            decoded.FolderId == serial.FolderId && decoded.Children.Single().Name == "ação.bin" && decoded.Aggregate.TotalBytes == 7,
            "Serial OSER v3 preserva identidade e agregado");

        var directory = root.CreateSubdirectory("transferências");
        var source = new FileInfo(Path.Combine(directory.FullName, "origem.bin"));
        var original = "abcdefg"u8.ToArray();
        await File.WriteAllBytesAsync(source.FullName, original);
        var transfers = new TransferManager(new TransferStateRepository(store.TransfersDirectory));
        var state = await transfers.CreateUploadAsync(source, "/", "root", "application/octet-stream", 4, 2);
        await using (var upload = (await StreamingUploadChecksums.StartAsync(state, transfers, source.OpenRead,
            original.Length, 4, CancellationToken.None))!)
        {
            var first = new byte[4];
            var second = new byte[3];
            await upload.ReadAsync(0, first, CancellationToken.None);
            await upload.ReadAsync(1, second, CancellationToken.None);
            await upload.CompleteAsync(CancellationToken.None);
            Require(first.Concat(second).SequenceEqual(original), "Leitura sequencial do upload");
        }
        var digest = Convert.ToHexStringLower(SHA256.HashData(original));
        var reloaded = await transfers.Repository.LoadActiveByIdAsync(state.TransferId);
        Require(reloaded?.Checksums?.Sha256 == digest && !reloaded.UploadChecksumPending,
            "Manifesto completo de upload persistido no checkpoint");

        var destination = Path.Combine(directory.FullName, "destino.bin");
        var partial = PartialDownloadFile.PartialPath(destination, state.TransferId);
        var layout = new DownloadFileLayout([(0, 4L), (1, 3L)], false, reloaded!.Checksums);
        using (var file = new PartialDownloadFile(partial, destination, layout, false))
        {
            using var tail = file.OpenRegion(1);
            await tail.WriteAsync(original.AsMemory(4));
            file.Flush();
        }
        using (var file = new PartialDownloadFile(partial, destination, layout, true))
        {
            Require(await file.MatchesAsync(layout.Regions[1], reloaded.Checksums!.Chunks[1], CancellationToken.None),
                "Retomada verifica o hash da parte gravada fora de ordem");
            using var head = file.OpenRegion(0);
            await head.WriteAsync(original.AsMemory(0, 4));
            file.Flush();
        }
        Require(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(partial))) == digest,
            "Reconstrução por offset sem dados extras");
    }

    private static async Task VerifyRemoteIntegrityAsync(DirectoryInfo root, EncryptionService crypto)
    {
        var chunks = new[] { "abcd"u8.ToArray(), "efg"u8.ToArray() };
        static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        var manifest = new PayloadChecksums { Sha256 = Digest(chunks.SelectMany(part => part).ToArray()),
            ChunkSizeBytes = 4, Chunks = chunks.Select(Digest).ToList() };
        var encryption = crypto.CreateFileEncryption(EncryptionModes.Standard);
        var entry = new AppEntry
        {
            Type = "file", FileId = "integrity-fixture", ThreadId = "100", Name = "test.bin", SizeBytes = 7,
            Checksums = manifest, Encryption = encryption,
            ChunkReferences = [new() { Index = 0, MessageId = "200", AttachmentId = "300" },
                new() { Index = 1, MessageId = "200", AttachmentId = "301" }]
        };
        var wire = chunks.Select((bytes, index) => crypto.EncryptBytes(bytes,
            new EncryptedPayloadContext(entry.FileId, encryption, EncryptedPayloadRoles.Original, index, 2))).ToArray();
        var requested = new System.Collections.Concurrent.ConcurrentBag<int>();
        var unavailable = false;
        var waitForCancel = false;
        var bodyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = new DiscordMessageDto { Id = "200", Content = "", Attachments =
        [
            new() { Id = "unrelated", FileName = "other.bin", Url = "https://cdn.discordapp.com/other", Size = 3 },
            new() { Id = "301", FileName = "second.bin", Url = "https://cdn.discordapp.com/1", Size = wire[1].Length },
            new() { Id = "300", FileName = "first.bin", Url = "https://cdn.discordapp.com/0", Size = wire[0].Length }
        ] };
        using var fixture = new IntegrityHttpHandler(async (request, token) =>
        {
            Require(request.Method == HttpMethod.Get, "Verificação remota deve usar apenas leitura.");
            if (request.RequestUri!.Host == "discord.com")
                return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(message), System.Text.Encoding.UTF8, "application/json") };
            var index = int.Parse(request.RequestUri.AbsolutePath.Trim('/'));
            requested.Add(index);
            if (waitForCancel)
            {
                bodyEntered.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            if (unavailable && index == 1) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (index == 0) await Task.Delay(30, token); // exercise out-of-order digest admission
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(wire[index]) };
        });
        using var api = new DiscordApiClient("integrity-fixture-" + Guid.NewGuid().ToString("N"),
            new HttpClient(fixture, false));
        var downloader = new ForumDownloader(api, new AppSettings { DownloadThreads = 2 }, crypto,
            () => new HttpClient(fixture, false));
        var result = await downloader.VerifyIntegrityAsync(entry);
        Require(result.Coverage == "checksums" && result.Sha256 == manifest.Sha256 && result.Chunks == 2 &&
            result.Bytes == 7 && requested.Order().SequenceEqual(new[] { 0, 1 }), "Verifica somente attachments exatos e SHA-256 integral.");
        var destination = root.CreateSubdirectory("integrity-download-regression");
        var normalDownload = await downloader.DownloadAndAssembleAsync(entry, destination, _ => { });
        Require((await File.ReadAllBytesAsync(normalDownload.FullName)).SequenceEqual(chunks.SelectMany(part => part)),
            "O download em disco continua reconstruindo os mesmos bytes.");
        entry.Checksums = null;
        Require((await downloader.VerifyIntegrityAsync(entry)).Coverage == "authenticated", "Legado cifrado sem checksums.");
        entry.Checksums = manifest;
        manifest.Sha256 = new string('a', 64);
        try { await downloader.VerifyIntegrityAsync(entry); throw new InvalidOperationException("SHA-256 integral incorreto aceito."); }
        catch (PayloadChecksumException) { }
        manifest.Sha256 = Digest(chunks.SelectMany(part => part).ToArray());
        manifest.Chunks[1] = new string('b', 64);
        try { await downloader.VerifyIntegrityAsync(entry); throw new InvalidOperationException("Hash de chunk incorreto aceito."); }
        catch (FileIntegrityChunkException error) { Require(error.Index == 1, "Identifica chunk divergente."); }
        manifest.Chunks[1] = Digest(chunks[1]);
        wire[1][^1] ^= 1;
        try { await downloader.VerifyIntegrityAsync(entry); throw new InvalidOperationException("Chunk adulterado aceito."); }
        catch (FileIntegrityChunkException error) { Require(error.Index == 1, "Identifica falha de autenticação."); }
        wire[1][^1] ^= 1;
        unavailable = true;
        try { await downloader.VerifyIntegrityAsync(entry); throw new InvalidOperationException("Chunk ausente aceito."); }
        catch (FileIntegrityChunkException error) { Require(error.Index == 1, "Identifica chunk CDN indisponível."); }
        unavailable = false;
        entry.Checksums = null; entry.Encryption = null;
        wire = chunks;
        message.Attachments[1].Size = chunks[1].Length; message.Attachments[2].Size = chunks[0].Length;
        api.InvalidatePayloadMessage(entry.ThreadId, "200");
        Require((await downloader.VerifyIntegrityAsync(entry)).Coverage == "readable", "Legado sem hashes e sem autenticação não é declarado íntegro.");
        // A new verification after cancelling must be possible without leaked worker or RAM reservations.
        waitForCancel = true;
        using var cancel = new CancellationTokenSource();
        var pending = downloader.VerifyIntegrityAsync(entry, token: cancel.Token);
        await bodyEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); throw new InvalidOperationException("Cancelamento ignorado."); }
        catch (OperationCanceledException) { }
        waitForCancel = false;
        Require((await downloader.VerifyIntegrityAsync(entry)).Sha256 == manifest.Sha256, "Reinício após cancelamento.");
    }

    private sealed class IntegrityHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException(scenario);
    }
}
