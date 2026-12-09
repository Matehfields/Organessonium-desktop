using System.Security.Cryptography;
using System.Net.Http;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.LibraryMigrator;

internal sealed class MigrationPayloads : IDisposable
{
    private const int ChunkBytes = EncryptionService.MaximumPlaintextPayloadBytes;
    private readonly ForumDownloader _downloader;
    private readonly ForumUploader _uploader;
    private readonly SharedStorageManager _storage;
    private readonly EncryptionService _encryption;
    private readonly TransferManager _transfers;
    private readonly UploadMemoryCoordinator _memory = new(4);
    private readonly AppSettings _settings;

    internal MigrationPayloads(DiscordApiClient discord, AppSettings settings, EncryptionService encryption,
        SharedStorageManager storage, IMetadataCodec codec, string transferPath, Func<HttpClient>? attachmentClient)
    {
        _settings = settings;
        _encryption = encryption;
        _storage = storage;
        _transfers = new TransferManager(new TransferStateRepository(new DirectoryInfo(transferPath)));
        _downloader = new ForumDownloader(discord, settings, encryption, attachmentClient, new StorageReadContext(storage));
        _uploader = new ForumUploader(discord, settings.AppsForumId, codec);
    }

    internal async Task VerifyOriginalAsync(AppEntry source, MigrationItem item, DirectoryInfo backup, CancellationToken token)
    {
        var file = new FileInfo(Path.Combine(backup.FullName, "original.bin"));
        var entry = source.AtLocation(source.ParentFolderId ?? AppRegistry.RootFolderId, source.Path);
        entry.Name = file.Name;
        var expectedSha256 = item.OriginalSha256 ?? source.Sha256;
        if (item.OriginalSha256 == null)
        {
            var state = await _transfers.ResumeMigrationDownloadAsync(entry, backup, DownloadId(item), token);
            if (file.Exists)
            {
                if (!state.DownloadReadyToFinalize || !PayloadChecksums.IsHash(state.DownloadSha256))
                    throw new MigrationException("Há um arquivo de backup sem registro de download concluído.");
            }
            else
            {
                var downloaded = await _downloader.DownloadAndAssembleAsync(entry, backup, state, _transfers, _ => { }, token);
                if (downloaded.FullName != file.FullName)
                    throw new InvalidDataException("O download foi concluído em outro caminho.");
                file.Refresh();
            }
            expectedSha256 ??= state.DownloadSha256;
        }
        item.OriginalSha256 = await VerifyFileAsync(file, source.SizeBytes, expectedSha256, token);

        if (HasThumbnail(source))
        {
            var thumbnail = new FileInfo(Path.Combine(backup.FullName, "miniatura.bin"));
            if (!thumbnail.Exists) await DownloadThumbnailAsync(source, thumbnail.FullName, token);
            item.ThumbnailSha256 = await VerifyFileAsync(thumbnail, null, item.ThumbnailSha256, token);
        }
        if (HasVideo(source))
        {
            var video = new FileInfo(Path.Combine(backup.FullName, "video-480p.bin"));
            if (!video.Exists)
            {
                var working = Directory.CreateDirectory(Path.Combine(backup.FullName, "video-download"));
                var download = await _downloader.DownloadVideoPreview480Async(entry, working, cancellationToken: token)
                    ?? throw new InvalidDataException("O vídeo de 480p referenciado está ausente.");
                await VerifyFileAsync(download, source.VideoPreviewSizeBytes > 0 ? source.VideoPreviewSizeBytes : null,
                    item.VideoSha256, token);
                File.Move(download.FullName, video.FullName);
            }
            item.VideoSha256 = await VerifyFileAsync(video, source.VideoPreviewSizeBytes > 0 ? source.VideoPreviewSizeBytes : null,
                item.VideoSha256, token);
        }
    }

    internal Task CompleteDownloadAsync(MigrationItem item) => _transfers.Repository.DeleteActiveAsync(DownloadId(item));

    internal async Task CompleteUploadAsync(MigrationItem item)
    {
        await _transfers.Repository.DeleteActiveAsync(item.TargetVersion);
        await _transfers.Repository.DeleteActiveAsync(RoleId(item, EncryptedPayloadRoles.Preview));
        await _transfers.Repository.DeleteActiveAsync(RoleId(item, EncryptedPayloadRoles.Video480p));
    }

    private static string DownloadId(MigrationItem item) => RoleId(item, "download");
    private static string RoleId(MigrationItem item, string role) => MigrationCheckpoint.Key(item.TargetVersion + "/" + role)[..32];

    internal async Task<FileMetadata> UploadAsync(AppEntry source, MigrationItem item, DirectoryInfo backup, CancellationToken token)
    {
        var original = new FileInfo(Path.Combine(backup.FullName, "original.bin"));
        var upload = await _transfers.Repository.LoadActiveByIdAsync(item.TargetVersion, token);
        var recover = upload != null;
        if (upload == null)
        {
            upload = await _transfers.CreateUploadAsync(original, source.Path, source.ParentFolderId, source.MimeType,
                ChunkBytes, ArchiveSplitter.GetPartCount(item.Size, ChunkBytes), token, persist: false);
            upload.TransferId = item.TargetVersion;
            upload.BatchId = item.TargetVersion[..10];
            upload.FileId = source.FileId;
            upload.Encryption = _encryption.CreateFileEncryption(source.Encryption?.Mode == EncryptionModes.Custom
                ? EncryptionModes.Custom : _settings.EncryptionMode);
            upload.SharedAllocationPending = item.Size <= DiscordLimits.DedicatedThreadThresholdBytes;
            if (!upload.SharedAllocationPending) upload.Storage = new StorageLayout { Mode = "dedicated" };
            upload.Checksums = await FileChecksums.CalculateAsync(original.OpenRead, item.Size, ChunkBytes, token);
            await _transfers.SaveAsync(upload, token);
        }
        if (upload.Checksums?.Sha256 != item.OriginalSha256)
            throw new PayloadChecksumException("O SHA-256 do backup diverge do estado do reenvio.");
        if (upload.SharedAllocationPending)
        {
            var allocation = await _storage.ReserveAsync(source.FileId, item.TargetVersion, token);
            upload.Storage = allocation.Layout;
            upload.ThreadId = allocation.ThreadId;
            upload.PayloadLayoutVersion = TransferPayloadLayouts.SharedStorage;
            upload.SharedAllocationPending = false;
            await _transfers.SaveAsync(upload, token);
        }
        SharedUploadContext? shared = null;
        if (upload.Storage?.Shared == true)
        {
            var reservation = new SharedStorageReservation(source.FileId, item.TargetVersion, upload.ThreadId, upload.Storage);
            await _storage.VerifyReservationAsync(reservation, token);
            shared = new SharedUploadContext(_storage, reservation);
        }
        var result = await SendAsync(original, upload, EncryptedPayloadRoles.Original, shared, recover, token);
        var payload = new FileMetadata
        {
            FileId = source.FileId,
            ThreadId = result.ThreadId,
            BatchId = result.BatchId,
            Name = source.Name,
            MimeType = source.MimeType,
            UploadedAt = source.UploadedAt,
            ModifiedAt = source.ModifiedAt,
            VersionUploadedAt = source.VersionUploadedAt,
            SizeBytes = item.Size,
            ParentFolderId = source.ParentFolderId,
            Chunks = null,
            ChunkRefs = result.ChunkReferences!.ToList(),
            Checksums = upload.Checksums,
            Encryption = upload.Encryption,
            Storage = upload.Storage,
            VersionId = item.TargetVersion
        };
        if (item.ThumbnailSha256 != null)
        {
            var preview = await SendPreviewAsync("miniatura.bin", EncryptedPayloadRoles.Preview);
            var reference = preview.ChunkReferences!.Single();
            payload.Preview = new PreviewMetadata
            {
                ThumbnailRef = new AttachmentReference { MessageId = reference.MessageId, AttachmentId = reference.AttachmentId }
            };
        }
        if (item.VideoSha256 != null)
        {
            var preview = await SendPreviewAsync("video-480p.bin", EncryptedPayloadRoles.Video480p);
            payload.Preview ??= new PreviewMetadata();
            payload.Preview.Video480p = new VideoPreviewMetadata
            {
                SizeBytes = new FileInfo(Path.Combine(backup.FullName, "video-480p.bin")).Length,
                Chunks = null,
                ChunkRefs = preview.ChunkReferences!.ToList()
            };
        }
        if (shared == null) await _uploader.ArchiveThreadAsync(result.ThreadId, token);
        return payload;

        async Task<ForumUploadResult> SendPreviewAsync(string name, string role)
        {
            var path = new FileInfo(Path.Combine(backup.FullName, name));
            var id = RoleId(item, role);
            var state = await _transfers.Repository.LoadActiveByIdAsync(id, token);
            var resumed = state != null;
            var count = ArchiveSplitter.GetPartCount(path.Length, ChunkBytes);
            if (role == EncryptedPayloadRoles.Preview && count != 1)
                throw new InvalidDataException("A miniatura excede o limite de um anexo.");
            if (state == null)
            {
                state = await _transfers.CreateUploadAsync(path, source.Path, source.ParentFolderId, source.MimeType,
                    ChunkBytes, count, token, persist: false);
                state.TransferId = id;
                state.BatchId = item.TargetVersion[..10];
                state.FileId = source.FileId;
                state.ThreadId = result.ThreadId;
                state.Encryption = upload.Encryption;
                await _transfers.SaveAsync(state, token);
            }
            return await SendAsync(path, state, role, shared, resumed, token);
        }
    }

    private async Task<ForumUploadResult> SendAsync(FileInfo file, TransferState state, string role,
        SharedUploadContext? shared, bool recover, CancellationToken token)
    {
        var references = state.UploadedChunks.Select(chunk => new ChunkReference
        {
            Index = chunk.Index, MessageId = chunk.MessageId, AttachmentId = chunk.AttachmentId ?? ""
        }).ToDictionary(reference => reference.Index);
        if (recover && shared != null && references.Count != state.TotalChunks)
        {
            var recovered = await _storage.RecoverChunksAsync(shared.Reservation, role, state.TotalChunks, token);
            foreach (var reference in recovered) references.TryAdd(reference.Index, reference);
        }
        var context = new EncryptedPayloadContext(state.FileId, state.Encryption!, role, 0, state.TotalChunks)
        { Checksums = state.Checksums };

        var result = await _uploader.UploadResumableGeneratedAsync(state.FileName, state.TotalChunks,
            index => _memory.PreparePartAsync(_encryption, file, state.SizeBytes, ChunkBytes, context.WithChunkIndex(index),
                token, deferBuffers: true, isolateSendCancellation: shared != null),
            state.ThreadId, state.BatchId, new Dictionary<int, string>(),
            cancellationToken: token, maxParallelParts: 2, encryptedPayload: context,
            useAttachmentReferences: true, uploadedChunkReferences: references.Values.ToArray(),
            onBatchUploaded: batch => _transfers.MarkUploadChunksAsync(state, batch, CancellationToken.None),
            batchPreparationGate: _memory.BatchPreparationGate, maxPreparedPartBytes: ChunkBytes + EncryptionService.EnvelopeOverheadBytes,
            streamPreparedParts: true, sharedUpload: shared);
        ChunkReference.Validate(result.ChunkReferences ?? throw new InvalidDataException("Reenvio sem referências de anexos."),
            totalChunks: state.TotalChunks);
        return result;
    }

    internal async Task VerifyRemoteAsync(AppEntry entry, MigrationItem item, DirectoryInfo backup, CancellationToken token)
    {
        var local = Directory.CreateDirectory(Path.Combine(backup.FullName, "confirmacao"));
        var copy = entry.AtLocation(entry.ParentFolderId ?? AppRegistry.RootFolderId, entry.Path);
        copy.Name = "confirmacao.bin";
        var file = await _downloader.DownloadAndAssembleAsync(copy, local, _ => { }, token);
        await VerifyFileAsync(file, item.Size, item.OriginalSha256, token);
        File.Delete(file.FullName);
        if (item.ThumbnailSha256 != null)
        {
            var path = Path.Combine(local.FullName, "miniatura.bin");
            await DownloadThumbnailAsync(copy, path, token);
            await VerifyFileAsync(new FileInfo(path), null, item.ThumbnailSha256, token);
            File.Delete(path);
        }
        if (item.VideoSha256 != null)
        {
            var video = await _downloader.DownloadVideoPreview480Async(copy, local, cancellationToken: token)
                ?? throw new InvalidDataException("O reenvio não contém o vídeo de 480p.");
            await VerifyFileAsync(video, entry.VideoPreviewSizeBytes, item.VideoSha256, token);
            File.Delete(video.FullName);
        }
    }

    private async Task DownloadThumbnailAsync(AppEntry entry, string path, CancellationToken token)
    {
        var encryption = entry.Encryption == null ? null :
            new EncryptedPayloadContext(entry.FileId, entry.Encryption, EncryptedPayloadRoles.Preview, 0, 1);
        var bytes = await _downloader.DownloadMessageAttachmentBytesAsync(entry.ThreadId, entry.PreviewMessageId,
            cancellationToken: token, encryption: encryption, attachmentId: entry.ThumbnailRef?.AttachmentId)
            ?? throw new InvalidDataException("A miniatura referenciada está ausente.");
        try
        {
            var temp = path + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, token);
            File.Move(temp, path, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static async Task VerifyBackupAsync(MigrationItem item, DirectoryInfo backup, CancellationToken token)
    {
        if (item.OriginalSha256 == null) throw new InvalidDataException("O backup ainda não tem SHA-256 confirmado.");
        await VerifyFileAsync(new FileInfo(Path.Combine(backup.FullName, "original.bin")), item.Size, item.OriginalSha256, token);
        if (item.ThumbnailSha256 != null)
            await VerifyFileAsync(new FileInfo(Path.Combine(backup.FullName, "miniatura.bin")), null, item.ThumbnailSha256, token);
        if (item.VideoSha256 != null)
            await VerifyFileAsync(new FileInfo(Path.Combine(backup.FullName, "video-480p.bin")), null, item.VideoSha256, token);
    }

    internal static async Task<string> VerifyFileAsync(FileInfo file, long? expectedSize, string? expectedSha256,
        CancellationToken token)
    {
        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (expectedSize.HasValue && stream.Length != expectedSize.Value)
            throw new InvalidDataException("O tamanho em bytes não corresponde ao original.");
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
        if (expectedSha256 != null && !hash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new PayloadChecksumException("O SHA-256 não corresponde ao original verificado.");
        return hash;
    }

    private static bool HasThumbnail(AppEntry entry) => entry.PreviewMessageId.Length > 0;
    private static bool HasVideo(AppEntry entry) => entry.VideoPreviewMessageId.Length > 0 ||
        entry.VideoPreviewChunkMessageIds.Count > 0 || entry.VideoPreviewChunkReferences is { Count: > 0 };

    public void Dispose() => _memory.Dispose();
}
