using System.IO;
using System.Security.Cryptography;
using Organessonium.Models;

namespace Organessonium.Services;

// First reads follow the logical chunk order. The exact plaintext handed to encryption
// also feeds the whole-file digest. Only confirmed gaps on resume and actual retries need another range read.
internal sealed class StreamingUploadChecksums : IAsyncDisposable
{
    private readonly TransferState _state;
    private readonly TransferManager _transfers;
    private readonly Func<Stream> _open;
    private readonly Action? _validateSource;
    private readonly long _size;
    private readonly int _chunkBytes;
    private readonly HashSet<int> _confirmed;
    private readonly UploadResumeDigest? _resume;
    private readonly string _identity;
    private readonly string _sourcePath;
    private readonly TransferFileStamp? _sourceStamp;
    private readonly SemaphoreSlim _reader = new(1, 1);
    private IncrementalHash _whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private Stream? _input;
    private int _nextIndex;

    private StreamingUploadChecksums(TransferState state, TransferManager transfers, Func<Stream> open,
        long size, int chunkBytes, Action? validateSource)
    {
        _state = state;
        _transfers = transfers;
        _open = open;
        _validateSource = validateSource;
        _size = size;
        _chunkBytes = chunkBytes;
        _confirmed = state.UploadedChunks.Select(chunk => chunk.Index).ToHashSet();
        _resume = state.LiveResume?.Upload;
        _identity = $"{state.TransferId}:{state.FileId}:{size}:{chunkBytes}:{state.FastStartApplied}";
        _sourcePath = state.SourcePath;
        _sourceStamp = _resume == null ? null : TransferFileStamp.Read(_sourcePath);
        if (_resume?.Take(_identity, _sourcePath, _sourceStamp, out var prefix) is { } saved)
        {
            if (prefix <= state.TotalChunks && state.Checksums!.Chunks.Take(prefix).All(PayloadChecksums.IsHash))
            {
                _whole.Dispose();
                _whole = saved;
                _nextIndex = prefix;
            }
            else saved.Dispose();
        }
    }

    internal bool HasUnhashedConfirmedParts => _confirmed.Any(index => index >= _nextIndex);

    internal static async Task<StreamingUploadChecksums?> StartAsync(TransferState state, TransferManager transfers,
        Func<Stream> open, long size, int chunkBytes, CancellationToken token, Action? validateSource = null)
    {
        if (!state.UploadChecksumPending && state.Checksums != null)
        {
            state.Checksums.Validate(size, state.TotalChunks);
            return null;
        }
        // Old partial uploads without a manifest retain their original compatibility contract.
        if (state.Checksums == null && state.UploadedChunks.Count > 0) return null;
        if (!state.UploadChecksumPending)
        {
            state.Checksums = new PayloadChecksums
            {
                ChunkSizeBytes = Math.Max(1, chunkBytes),
                Chunks = Enumerable.Repeat("", state.TotalChunks).ToList()
            };
            state.UploadChecksumPending = true;
        }
        state.Normalize();
        if (state.Checksums!.ChunkSizeBytes != Math.Max(1, chunkBytes))
            throw new InvalidDataException("O layout dos checksums não corresponde ao upload.");
        await transfers.SaveAsync(state, token);
        return new StreamingUploadChecksums(state, transfers, open, size, Math.Max(1, chunkBytes), validateSource);
    }

    internal async Task ReadAsync(int index, Memory<byte> bytes, CancellationToken token)
    {
        if (index < 0 || index >= _state.TotalChunks || bytes.Length != PartLength(index))
            throw new InvalidDataException("A faixa da origem não corresponde ao checksum do upload.");
        await _reader.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var input = OpenChecked();
            if (index > _nextIndex)
            {
                var scratchLength = Math.Min(_chunkBytes, 1024 * 1024);
                // A tiny final part must not turn verification of the confirmed prefix into tiny HDD reads.
                // This temporary buffer fits the I/O headroom of the two preparation workers.
                var scratch = bytes.Length < scratchLength ? new byte[scratchLength] : null;
                try
                {
                    await ReadConfirmedThroughAsync(index, scratch == null ? bytes[..scratchLength] : scratch.AsMemory(), token).ConfigureAwait(false);
                }
                finally { if (scratch != null) CryptographicOperations.ZeroMemory(scratch); }
            }
            Seek(input, (long)index * _chunkBytes);
            await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes.Span));
            // Persist the proof before allowing the ciphertext to leave the process.
            await _transfers.RecordUploadChecksumAsync(_state, index, hash, token).ConfigureAwait(false);
            if (index == _nextIndex)
            {
                _whole.AppendData(bytes.Span);
                _nextIndex++;
            }
        }
        finally { _reader.Release(); }
    }

    internal async Task CompleteAsync(CancellationToken token)
    {
        await _reader.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_nextIndex < _state.TotalChunks)
            {
                var length = Math.Min(_chunkBytes, 1024 * 1024);
                using var reservation = await RamUploadBudget.ReserveBytesAsync(length, token).ConfigureAwait(false);
                var buffer = new byte[length];
                try { await ReadConfirmedThroughAsync(_state.TotalChunks, buffer, token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(buffer); }
            }
            OpenChecked();
            var previous = _state.Checksums!;
            var result = new PayloadChecksums
            {
                ChunkSizeBytes = _chunkBytes,
                Chunks = previous.Chunks,
                Sha256 = Convert.ToHexStringLower(_whole.GetCurrentHash())
            };
            result.Validate(_size, _state.TotalChunks);
            _state.Checksums = result;
            _state.UploadChecksumPending = false;
            try { await _transfers.SaveAsync(_state, token).ConfigureAwait(false); }
            catch
            {
                _state.Checksums = previous;
                _state.UploadChecksumPending = true;
                throw;
            }
            if (_input != null)
            {
                await _input.DisposeAsync().ConfigureAwait(false);
                _input = null;
            }
        }
        finally { _reader.Release(); }
    }

    private async Task ReadConfirmedThroughAsync(int exclusiveEnd, Memory<byte> buffer, CancellationToken token)
    {
        var input = OpenChecked();
        while (_nextIndex < exclusiveEnd)
        {
            var index = _nextIndex;
            if (!_confirmed.Contains(index))
                throw new InvalidDataException("Uma parte original foi preparada fora da ordem do checksum.");
            Seek(input, (long)index * _chunkBytes);
            var remaining = PartLength(index);
            using var chunk = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // Use a temporary digest state so a cancelled or changed confirmed part cannot corrupt the prefix.
            IncrementalHash? candidate = _whole.Clone();
            try
            {
                while (remaining > 0)
                {
                    var count = Math.Min(buffer.Length, remaining);
                    if (count == 0) throw new InvalidDataException("Buffer de verificação da retomada vazio.");
                    await input.ReadExactlyAsync(buffer[..count], token).ConfigureAwait(false);
                    chunk.AppendData(buffer.Span[..count]);
                    candidate.AppendData(buffer.Span[..count]);
                    remaining -= count;
                }
                if (Convert.ToHexStringLower(chunk.GetHashAndReset()) != _state.Checksums!.Chunks[index])
                    throw new PayloadChecksumException("A origem mudou desde o envio de uma parte confirmada.");
                _whole.Dispose();
                _whole = candidate;
                candidate = null;
                _nextIndex++;
            }
            finally { candidate?.Dispose(); }
        }
    }

    private int PartLength(int index) => checked((int)Math.Min(_chunkBytes, _size - (long)index * _chunkBytes));

    private Stream OpenChecked()
    {
        _validateSource?.Invoke();
        var input = _input;
        if (input == null)
        {
            input = _open();
            if (_sourceStamp != null && TransferFileStamp.Read(_sourcePath) != _sourceStamp)
            {
                input.Dispose();
                throw new IOException("A origem mudou durante a retomada do upload.");
            }
            _input = input;
        }
        if (input.Length != _size) throw new IOException("O tamanho da origem mudou durante o upload.");
        return input;
    }

    private static void Seek(Stream input, long offset)
    {
        if (input.Position != offset) input.Position = offset;
    }

    public async ValueTask DisposeAsync()
    {
        if (_state.UploadChecksumPending) _resume?.Remember(_identity, _sourcePath, _sourceStamp, _nextIndex, _whole);
        else _resume?.Dispose();
        if (_input != null) await _input.DisposeAsync().ConfigureAwait(false);
        _whole.Dispose();
        _reader.Dispose();
    }
}
