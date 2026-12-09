using System.IO;
using Organessonium.Models;

namespace Organessonium.Services;

public sealed partial class ForumDownloader
{
    private async Task<FileInfo> DownloadWithReadLeaseAsync(AppEntry entry, TransferState? checkpoint,
        Func<Task<FileInfo>> download, CancellationToken token)
    {
        if (_storageReads == null) return await download().ConfigureAwait(false);
        var scope = "download:" + (checkpoint?.TransferId ?? Guid.NewGuid().ToString("N"));
        await using var lease = await _storageReads.Manager.BeginReadAsync(scope,
            SharedStorageManager.Payloads(MetadataService.CreateFileMetadata(entry)).Take(1).ToList(), token);
        return await download().ConfigureAwait(false);
    }
}
