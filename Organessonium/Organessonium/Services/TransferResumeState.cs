using System.IO;
using System.Security.Cryptography;
using Organessonium.Models;

namespace Organessonium.Services;

// This state belongs to a live transfer, including pauses and suspension of the OS.
// The on-disk checkpoints remain the recovery contract after the process exits.
internal sealed class TransferResumeState : IDisposable
{
    internal UploadResumeDigest Upload { get; } = new();
    internal DownloadResumeDigest Download { get; } = new();
    internal UploadByteProgress? UploadProgress { get; set; }

    public void Dispose()
    {
        Upload.Dispose();
        Download.Dispose();
        UploadProgress = null;
    }
}

internal readonly record struct TransferFileStamp(long Length, DateTime Modified, DateTime Created)
{
    internal static TransferFileStamp? Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var file = new FileInfo(path);
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0
                ? new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

internal sealed class UploadResumeDigest : IDisposable
{
    private IncrementalHash? _hash;
    private FileStream? _guard;
    private string? _identity;
    private string? _path;
    private TransferFileStamp? _stamp;
    private int _prefix;

    internal IncrementalHash? Take(string identity, string path, TransferFileStamp? stamp, out int prefix)
    {
        prefix = 0;
        IncrementalHash? result = null;
        if (_hash != null && _identity == identity && DesktopPaths.Comparer.Equals(_path, path) && stamp != null && stamp == _stamp)
        {
            prefix = _prefix;
            result = _hash;
            _hash = null;
        }
        Dispose();
        return result;
    }

    internal void Remember(string identity, string path, TransferFileStamp? sourceStamp, int prefix, IncrementalHash hash)
    {
        Dispose();
        if (prefix == 0 || sourceStamp == null) return;
        try
        {
            // Keep a read handle across the pause. Windows denies concurrent writes/deletion;
            // the file stamp also detects normal external changes on other platforms.
            _guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            if (TransferFileStamp.Read(path) != sourceStamp) { Dispose(); return; }
            _hash = hash.Clone();
            _identity = identity;
            _path = path;
            _stamp = sourceStamp;
            _prefix = prefix;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Dispose(); }
    }

    public void Dispose()
    {
        _hash?.Dispose(); _hash = null;
        _guard?.Dispose(); _guard = null;
        _prefix = 0;
    }
}

// The exclusive writer is retained across a live pause. The digest contains only
// a contiguous durable prefix; out-of-order buffers are released to the global budget.
internal sealed class DownloadResumeDigest : IDisposable
{
    private PartialDownloadFile? _file;
    private DownloadIntegrity? _integrity;
    private string? _identity;
    private TransferFileStamp? _stamp;

    internal int Available(TransferState state, string? identity, string path)
    {
        if (_file == null) return 0;
        var count = _integrity!.PrefixCount;
        try
        {
            if (_identity == identity && state.DownloadIdentity == identity && DesktopPaths.Comparer.Equals(_file.Path, path) &&
                _stamp != null && TransferFileStamp.Read(path) == _stamp && HasDurablePrefix(state, count, _file.Length))
                return count;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Dispose();
        return 0;
    }

    internal (PartialDownloadFile File, DownloadIntegrity Integrity) Take(DownloadFileLayout layout)
    {
        var file = _file ?? throw new InvalidOperationException("Retomada local indisponível.");
        var integrity = _integrity!;
        _file = null; _integrity = null;
        file.ReplaceLayout(layout);
        return (file, integrity);
    }

    internal bool Remember(TransferState state, string? identity, PartialDownloadFile file, DownloadIntegrity integrity)
    {
        Dispose();
        var stamp = TransferFileStamp.Read(file.Path);
        try { if (stamp == null || !HasDurablePrefix(state, integrity.PrefixCount, file.Length)) return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        integrity.ReleasePending();
        _file = file;
        _integrity = integrity;
        _identity = identity;
        _stamp = stamp;
        return true;
    }

    private static bool HasDurablePrefix(TransferState state, int count, long length)
    {
        if (count <= 0 || count > state.Chunks.Count || (state.Checksums != null && count > state.Checksums.Chunks.Count)) return false;
        long offset = 0;
        for (var index = 0; index < count; index++)
        {
            var chunk = state.Chunks[index];
            if (chunk.Index != index || !chunk.Downloaded || chunk.Offset != offset || chunk.LogicalSizeBytes < 0 ||
                !PartialDownloadFile.IsDigest(chunk.Sha256) || chunk.LogicalSizeBytes > length - offset ||
                (state.Checksums != null && chunk.Sha256 != state.Checksums.Chunks[index])) return false;
            offset += chunk.LogicalSizeBytes;
        }
        return true;
    }

    public void Dispose()
    {
        _integrity?.Dispose(); _integrity = null;
        _file?.Dispose(); _file = null;
    }
}
