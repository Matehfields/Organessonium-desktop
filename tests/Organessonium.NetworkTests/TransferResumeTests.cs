using System.Security.Cryptography;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static async Task<TestOutcome> LiveTransferResumeWithoutRereadAsync()
    {
        var root = Directory.CreateTempSubdirectory("organessonium-live-resume-");
        try
        {
            const int partBytes = 1024 * 1024;
            var original = RandomNumberGenerator.GetBytes(3 * partBytes + 137);
            var source = new FileInfo(Path.Combine(root.FullName, "arquivo.zip"));
            await File.WriteAllBytesAsync(source.FullName, original);
            var store = new SettingsStore(root.CreateSubdirectory("data"));
            var transfers = new TransferManager(new TransferStateRepository(store.TransfersDirectory));
            var parts = original.Chunk(partBytes).ToArray();
            var state = await transfers.CreateUploadAsync(source, "/", "root", "application/zip", partBytes, parts.Length);
            using var uploadPause = new TransferPauseState(CancellationToken.None);
            state.LiveResume = uploadPause.ResumeState;
            var reads = new UploadReadCounter(source);
            await using (var upload = await StreamingUploadChecksums.StartAsync(state, transfers, reads.Open, original.Length, partBytes, uploadPause.Token))
            {
                for (var index = 0; index < 2; index++)
                {
                    var bytes = new byte[parts[index].Length];
                    await upload!.ReadAsync(index, bytes, uploadPause.Token);
                    RequireSync(bytes.AsSpan().SequenceEqual(parts[index]), "a origem divergiu durante o primeiro envio");
                    await transfers.MarkUploadChunkAsync(state, index, "local-confirmed-" + index, bytes.Length);
                }
                uploadPause.Toggle();
            }
            RequireSync(reads.Bytes == 2L * partBytes, "o prefixo já foi lido mais de uma vez antes da pausa");
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var unexpected = new FileStream(source.FullName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    return TestOutcome.Fail("a origem pausada permitiu escrita sobre os bytes já conferidos");
                }
                catch (IOException) { }
            }
            uploadPause.Toggle();
            await uploadPause.ResumeAsync();
            await using (var upload = await StreamingUploadChecksums.StartAsync(state, transfers, reads.Open, original.Length, partBytes, uploadPause.Token))
            {
                RequireSync(!upload!.HasUnhashedConfirmedParts, "a retomada perdeu o SHA-256 acumulado");
                for (var index = 2; index < parts.Length; index++)
                {
                    var bytes = new byte[parts[index].Length];
                    await upload.ReadAsync(index, bytes, uploadPause.Token);
                    RequireSync(bytes.AsSpan().SequenceEqual(parts[index]), "a retomada leu uma faixa diferente da origem");
                    await transfers.MarkUploadChunkAsync(state, index, "local-confirmed-" + index, bytes.Length);
                }
                await upload.CompleteAsync(uploadPause.Token);
            }
            var hash = Convert.ToHexStringLower(SHA256.HashData(original));
            RequireSync(reads.Bytes == original.Length && state.Checksums?.Sha256 == hash,
                $"a retomada do upload leu {reads.Bytes} bytes para uma origem de {original.Length}");

            // Use an actual partial file and hash with the network explicitly blocked. All its
            // confirmed regions must finalize through the normal downloader without any requests.
            var entry = AppEntry.File(source.Name, "local-only", TransferState.Now(), original.Length, "/");
            entry.ParentFolderId = "root";
            entry.ChunkMessageIds = parts.Select((_, index) => "local-confirmed-" + index).ToList();
            entry.ChunkCount = parts.Length;
            entry.Checksums = state.Checksums;
            var destination = root.CreateSubdirectory("destino");
            var download = await transfers.CreateDownloadAsync(entry, destination);
            download.DownloadCheckpointVersion = TransferState.DirectDownloadVersion;
            download.DownloadIdentity = TransferManager.DownloadIdentity(entry);
            download.FinalFilePath = PartialDownloadFile.Destination(destination, entry.Name);
            download.PartialFilePath = PartialDownloadFile.PartialPath(download.FinalFilePath, download.TransferId);
            using var downloadPause = new TransferPauseState(CancellationToken.None);
            download.LiveResume = downloadPause.ResumeState;
            var layout = new DownloadFileLayout(parts.Select((bytes, index) => (index, bytes.LongLength)), false, entry.Checksums);
            var partial = new PartialDownloadFile(download.PartialFilePath, download.FinalFilePath, layout, false);
            var integrity = new DownloadIntegrity();
            var released = 0;
            var retained = false;
            var gapReads = 0;
            async Task CompleteRegionAsync(int index, bool saved = false)
            {
                var region = layout.Regions[index];
                var lease = RamUploadBudget.Pool.Rent(parts[index].Length, 0, () => released++, exactSize: true);
                if (saved)
                {
                    RequireSync(await partial.ReadRegionAsync(region, lease.Plaintext, default, count => gapReads += count) &&
                        Convert.ToHexStringLower(SHA256.HashData(lease.Plaintext.Span)) == entry.Checksums!.Chunks[index],
                        "a parte concluída fora de ordem não conservou sua integridade");
                }
                else
                {
                    parts[index].AsMemory().CopyTo(lease.Plaintext);
                    await using var output = partial.OpenRegion(index);
                    await output.WriteAsync(lease.Plaintext);
                }
                integrity.Add(index, lease.Plaintext, lease);
                var chunk = download.Chunks[index];
                chunk.Offset = region.Offset;
                chunk.LogicalSizeBytes = region.Length;
                chunk.SizeBytes = region.Length;
                chunk.Sha256 = entry.Checksums!.Chunks[index];
                chunk.Downloaded = true;
            }
            try
            {
                await CompleteRegionAsync(0);
                await CompleteRegionAsync(2);
                partial.Flush();
                download.DownloadedChunks = [0, 2];
                download.PendingChunks = [1, 3];
                await transfers.SaveAsync(download);
                downloadPause.Toggle();
                retained = downloadPause.ResumeState.Download.Remember(download, download.DownloadIdentity, partial, integrity);
                RequireSync(retained && released == 2 && downloadPause.ResumeState.Download.Available(download, download.DownloadIdentity, partial.Path) == 1,
                    "a pausa reteve buffers fora de ordem ou perdeu o prefixo durável");
                downloadPause.Toggle();
                await downloadPause.ResumeAsync();
                (partial, integrity) = downloadPause.ResumeState.Download.Take(layout);
                retained = false;
                await CompleteRegionAsync(1);
                await CompleteRegionAsync(2, saved: true);
                await CompleteRegionAsync(3);
                partial.Flush();
                download.DownloadedChunks = Enumerable.Range(0, parts.Length).ToList();
                download.PendingChunks.Clear();
                await transfers.SaveAsync(download);
                downloadPause.Toggle();
                retained = downloadPause.ResumeState.Download.Remember(download, download.DownloadIdentity, partial, integrity);
                RequireSync(retained && released == parts.Length + 1 && gapReads == parts[2].Length && PartialDownloadFile.IsActive(download.FinalFilePath),
                    "a pausa perdeu o arquivo parcial ou reteve os buffers já conferidos");
            }
            finally { if (!retained) { integrity.Dispose(); partial.Dispose(); } }
            downloadPause.Toggle();
            await downloadPause.ResumeAsync();
            using var api = new DiscordApiClient("offline-test", new HttpClient(new RejectStartupNetwork()));
            var crypto = new EncryptionService(new DefaultEncryptionKeyProvider(), new CustomEncryptionKeyProvider(store));
            var downloader = new ForumDownloader(api, store.Load(), crypto, () => new HttpClient(new RejectStartupNetwork()));
            var reread = false;
            var file = await downloader.DownloadAndAssembleAsync(entry, destination, download, transfers, _ => { }, downloadPause.Token,
                progress => reread |= progress.Verification != DownloadVerificationStage.None);
            RequireSync(!reread && !PartialDownloadFile.IsActive(download.FinalFilePath) &&
                (await File.ReadAllBytesAsync(file.FullName)).AsSpan().SequenceEqual(original),
                "a retomada releu regiões já conferidas, reteve o destino ou reconstruiu bytes incorretos");

            // Network-wait notifications describe state changes, including recovery and cancellation.
            using var lifetime = new CancellationTokenSource();
            var changes = new List<bool>();
            using (NetworkRetryPolicy.TransferScope(lifetime.Token, () => changes.Add(true), () => changes.Add(false)))
            {
                NetworkRetryPolicy.ReportNetworkWait();
                NetworkRetryPolicy.ReportNetworkWait();
                RequireSync(NetworkRetryPolicy.IsWaitingForNetwork, "o estado de espera não foi publicado");
                NetworkRetryPolicy.ReportNetworkRestored();
                NetworkRetryPolicy.ReportNetworkWait();
                lifetime.Cancel();
                NetworkRetryPolicy.ReportNetworkRestored();
            }
            RequireSync(changes.SequenceEqual(new[] { true, false, true }), "os avisos de rede não respeitaram as transições e o cancelamento");
            Console.WriteLine($"LIVE_RESUME uploadRead={reads.Bytes} original={original.Length} downloadRecheck={reread} outOfOrderRead={gapReads}");
            return TestOutcome.Pass();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }
}
