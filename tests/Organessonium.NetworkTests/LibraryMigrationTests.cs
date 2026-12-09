using Organessonium.LibraryMigrator;
using System.Text.Json;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static async Task<TestOutcome> LibraryMigrationVerificationAndRecoveryAsync()
    {
        using var h = new SharedHarness();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        var source = await h.UploadAsync([
            await h.PrepareAsync("first.bin", "original-1"u8.ToArray()),
            await h.PrepareAsync("second.bin", "original-02"u8.ToArray())
        ]);
        var first = source[0];
        var firstPayload = MetadataService.CreateFileMetadata(first);
        var legacy = (await h.UploadAsync([await h.PrepareAsync("device.bin", "desde o dispositivo"u8.ToArray())],
            publish: false)).Single();
        legacy.ParentFolderId = "phone-id";
        var metadata = new MetadataService(MetadataCodec.ForStore(h.Store), h.Api.DownloadAttachmentBytesAsync);
        await metadata.SendEntryAsync(h.Api, "names", legacy, token);
        await h.Storage.PublishFileReferenceAsync(legacy, "names", token);
        source.Add(legacy);

        var thumbnail = new FileInfo(Path.Combine(h.Directory.FullName, "thumbnail.bin"));
        await File.WriteAllTextAsync(thumbnail.FullName, "miniatura-testada", token);
        using (var memory = new UploadMemoryCoordinator(1))
        {
            var context = new EncryptedPayloadContext(first.FileId, first.Encryption!, EncryptedPayloadRoles.Preview, 0, 1);
            using var part = await memory.PreparePartAsync(h.Encryption, thumbnail, thumbnail.Length,
                EncryptionService.MaximumPlaintextPayloadBytes, context, token);
            var reference = await h.Storage.Batcher.SendAsync(new(first.FileId, first.VersionId, first.ThreadId, first.Storage!),
                context, part, null, token);
            first.ThumbnailRef = new AttachmentReference { MessageId = reference.MessageId, AttachmentId = reference.AttachmentId };
            first.PreviewMessageId = reference.MessageId;
        }
        var bytes = "original-1"u8.ToArray();
        first.Checksums = await FileChecksums.CalculateAsync(() => new MemoryStream(bytes), bytes.Length,
            EncryptionService.MaximumPlaintextPayloadBytes, token);
        first.UploadedAt = "2024-08-12T10:45:12.000-03:00";
        first.ModifiedAt = "2022-03-10T08:51:01.400-03:00";
        first.VersionUploadedAt = "2025-10-03T16:00:09.500-03:00";
        await h.Registry.UpdateEntryAsync(first, token, expectedPayload: firstPayload);
        var seeded = MetadataService.CreateFileMetadata(first);
        seeded.UploadedAt = first.UploadedAt;
        seeded.ModifiedAt = first.ModifiedAt;
        seeded.VersionUploadedAt = first.VersionUploadedAt;
        var rootThread = h.Store.LoadFolderIndexMappings()["root"].ThreadId;
        await h.Api.WriteEncodedDocumentAsync(rootThread, metadata.EncodeJson(JsonSerializer.Serialize(seeded, JsonOptions.Web)),
            first.MetadataMessageId, token);
        bool HasOriginalDates(AppEntry entry) => entry.UploadedAt == first.UploadedAt &&
            entry.ModifiedAt == first.ModifiedAt && entry.VersionUploadedAt == first.VersionUploadedAt;
        var previousSerial = h.Store.LoadFolderIndexMappings()["root"].SerialMessageId;
        var work = h.Directory.CreateSubdirectory("migration");
        var backupPath = h.Directory.CreateSubdirectory("migration-backup").FullName;
        MigrationCheckpoint Open() => new(work.FullName, backupPath, "fixture-account");
        MigrationRun Run(MigrationCheckpoint checkpoint, int workers = 2) =>
            new(checkpoint, new AppRegistry(h.Api, h.Store, h.Settings), h.Api, h.Settings, h.Encryption,
                MetadataCodec.ForStore(h.Store), workers, () => new HttpClient(h.Server, false));

        using (var run = Run(Open()))
        {
            try
            {
                await run.RunAsync(cleanup: true, token);
                return TestOutcome.Fail("a limpeza passou sem migração verificada");
            }
            catch (MigrationException) { }
        }
        var checkpoint = Open();
        var inventory = await h.Registry.ReadMigrationInventoryAsync((_, _) => { }, token);
        checkpoint.Initialize(inventory);
        var block = checkpoint.Get(inventory.Files.Single(file => file.Entry.FileId == source[1].FileId));
        var unknown = Path.Combine(checkpoint.BackupFor(block).FullName, "original.bin");
        await File.WriteAllTextAsync(unknown, "unproven!!!", token);
        var corrupted = new FileInfo(Path.Combine(work.FullName, "corrupt.bin"));
        await File.WriteAllTextAsync(corrupted.FullName, "original-X", token);
        try
        {
            await MigrationPayloads.VerifyFileAsync(corrupted, bytes.Length, first.Sha256, token);
            return TestOutcome.Fail("um arquivo de mesmo tamanho passou com checksum divergente");
        }
        catch (PayloadChecksumException) { }
        try
        {
            await MigrationPayloads.VerifyFileAsync(corrupted, bytes.Length + 1, null, token);
            return TestOutcome.Fail("um arquivo de tamanho divergente passou sem checksum");
        }
        catch (InvalidDataException) { }

        using (var run = Run(checkpoint, workers: 1))
        {
            try
            {
                await run.RunAsync(cleanup: false, token);
                return TestOutcome.Fail("um backup sem prova de origem foi aceito");
            }
            catch (MigrationException) { }
        }
        RequireSync(h.Store.LoadFolderIndexMappings()["root"].SerialMessageId == previousSerial &&
            inventory.Files.All(file => h.Server.Messages(file.Entry.ThreadId)
                .Any(message => message.Attachments.Any(attachment => attachment.Id == file.Entry.ChunkReferences!.Single().AttachmentId))),
            "uma falha antes de publicar alterou o serial ou o conteúdo antigo");
        var stagedBeforeRestart = Open().Get(inventory.Files.Single(file => file.Entry.FileId == first.FileId)).StagedMetadata;
        RequireSync(stagedBeforeRestart != null, "a interrupção não exercitou a retomada de um reenvio já confirmado");
        File.Delete(unknown);

        var resumed = Open();
        using (var run = Run(resumed))
            RequireSync(await run.RunAsync(cleanup: false, token), "a retomada da migração falhou");
        var latest = await h.Registry.ReadMigrationInventoryAsync((_, _) => { }, token);
        var serial = latest.Mappings["root"].SerialMessageId;
        RequireSync(resumed.Manifest is { Verified: 3, Staged: 3, Published: 3, IndexesVerified: true } &&
            serial != previousSerial && h.Server.Messages("serial").Any(message => message.Id == previousSerial) &&
            latest.Files.All(file => file.Entry.Sha256 != null && file.Entry.Versions.Count == 1) &&
            resumed.Get(latest.Files.Single(file => file.Entry.FileId == first.FileId)).StagedMetadata == stagedBeforeRestart &&
            HasOriginalDates(latest.Files.Single(file => file.Entry.FileId == first.FileId).Entry),
            "a retomada não confirmou o serial novo preservando o antigo e os originais");

        var corruptBackup = Path.Combine(resumed.BackupFor(resumed.Get(latest.Files[0])).FullName, "original.bin");
        var original = await File.ReadAllBytesAsync(corruptBackup, token);
        await File.WriteAllBytesAsync(corruptBackup, new byte[original.Length], token);
        using (var run = Run(Open()))
        {
            try
            {
                await run.RunAsync(cleanup: true, token);
                return TestOutcome.Fail("a limpeza passou com backup adulterado");
            }
            catch (PayloadChecksumException) { }
        }
        RequireSync(h.Server.Messages("serial").Any(message => message.Id == previousSerial) &&
            (await h.Registry.ReadMigrationInventoryAsync((_, _) => { }, token)).Files.All(file => file.Entry.Versions.Count == 1),
            "a limpeza fez remoções antes de validar todos os backups");
        await File.WriteAllBytesAsync(corruptBackup, original, token);

        using (var run = Run(Open()))
            RequireSync(await run.RunAsync(cleanup: true, token), "a limpeza comprovada falhou");
        var after = await h.Registry.ReadMigrationInventoryAsync((_, _) => { }, token);
        RequireSync(after.Files.All(file => file.Entry.Versions.Count == 0) &&
            h.Server.Messages("serial").All(message => message.Id != previousSerial) &&
            source.All(file => h.Server.Messages(file.ThreadId).All(message =>
                message.Attachments.All(attachment => attachment.Id != file.ChunkReferences!.Single().AttachmentId))),
            "a limpeza não removeu os anexos substituídos e o serial antigo");
        foreach (var file in after.Files)
        {
            var result = await h.Downloader.DownloadAndAssembleAsync(file.Entry, h.Directory.CreateSubdirectory(file.Entry.FileId),
                _ => { }, token);
            var expected = file.Entry.FileId == first.FileId ? "original-1" :
                file.Entry.FileId == legacy.FileId ? "desde o dispositivo" : "original-02";
            RequireSync(await File.ReadAllTextAsync(result.FullName, token) == expected, "conteúdo final divergente");
        }
        var migratedThumbnail = after.Files.Single(file => file.Entry.FileId == first.FileId).Entry;
        RequireSync(HasOriginalDates(migratedThumbnail), "a limpeza mudou as datas originais do arquivo");
        var thumb = await h.Downloader.DownloadMessageAttachmentBytesAsync(migratedThumbnail.ThreadId,
            migratedThumbnail.PreviewMessageId, cancellationToken: token,
            encryption: new(first.FileId, migratedThumbnail.Encryption!, EncryptedPayloadRoles.Preview, 0, 1),
            attachmentId: migratedThumbnail.ThumbnailRef!.AttachmentId);
        RequireSync(thumb!.SequenceEqual("miniatura-testada"u8.ToArray()), "a miniatura deixou de abrir depois da limpeza");
        return TestOutcome.Pass();
    }
}
