using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;

namespace Organessonium.Services;

public sealed record PreviewResourceResponse(int Status, string Reason, string Headers, Stream? Content);

/// <summary>Opaque virtual HTTPS resources. No listener, port, socket or arbitrary path resolution.</summary>
public sealed class PreviewResourceRegistry : IDisposable
{
    // WebView2 requires available response content at deferral completion. Keep each media response small.
    public const int VideoResponseBytes = 512 * 1024;
    public const string Host = "media.organessonium.local";
    public const string UrlFilter = "https://" + Host + "/*";
    private static readonly ArrayPool<byte> VideoResponseBuffers = ArrayPool<byte>.Create(VideoResponseBytes, 4);
    private readonly ConcurrentDictionary<string, Resource> _resources = new();
    private bool _disposed;
    internal long BufferedResponseBytes => _resources.Values.Sum(resource => resource.Streams.Keys.OfType<AvailableMemoryStream>().Sum(stream => stream.BufferedBytes));

    public string Register(FileInfo file, string mime) => Register(new Resource(file, null, null, mime));
    public string RegisterBytes(byte[] bytes, string mime) => Register(new Resource(null, bytes, null, mime));
    public string RegisterVideo(VideoStreamSession session, string mime) => Register(new Resource(null, null, session, mime));
    internal static string CachedVideoUrl(string url) => url.Replace("/preview/", "/video-cache/", StringComparison.Ordinal);
    private string Register(Resource resource)
    {
        var id = Guid.NewGuid().ToString("N");
        _resources[id] = resource;
        var path = resource.Mime == "application/pdf" ? "pdf" : "preview";
        return $"https://{Host}/{path}/{id}";
    }
    public FileInfo? GetFileFromUrl(string? url) => Find(url)?.File;
    public VideoStreamSession? GetVideo(string? url) => Find(url)?.Video;
    public bool IsPdfResource(string? url) => IsPdfUrl(url) && Find(url)?.Mime == "application/pdf";

    public async Task<PreviewResourceResponse> OpenAsync(string url, string method, string? range)
    {
        if (_disposed) return Empty(410, "Gone");
        var resource = Find(url);
        var cacheOnly = Uri.TryCreate(url, UriKind.Absolute, out var requested) &&
            requested.AbsolutePath.StartsWith("/video-cache/", StringComparison.Ordinal);
        if (resource == null && ThumbnailCache.ResolveResource(url) is { } thumbnail)
        {
            using var input = EncryptedPreviewCache.OpenRead(thumbnail);
            var header = new byte[12];
            var headerBytes = input.Read(header);
            resource = new Resource(thumbnail, null, null, ThumbnailCache.DetectImageMime(header.AsSpan(0, headerBytes)));
        }
        if (resource == null) return Empty(404, "Not Found");
        if (cacheOnly && resource.Video == null) return Empty(404, "Not Found");
        if (method is not ("GET" or "HEAD")) return Empty(405, "Method Not Allowed");
        var length = resource.Video?.Length ?? resource.FileLength ?? resource.Bytes?.LongLength ?? 0;
        var parsed = ParseRange(range, length);
        if (parsed == null) return Empty(416, "Range Not Satisfiable", "Content-Range: bytes */" + length + "\r\n");
        var (start, end) = parsed.Value;
        var boundedVideo = resource.Video != null && method == "GET";
        if (boundedVideo) end = Math.Min(end, start + VideoResponseBytes - 1);
        var count = length == 0 ? 0 : end - start + 1;
        var partial = !string.IsNullOrEmpty(range) || boundedVideo;
        var mime = string.IsNullOrWhiteSpace(resource.Mime) || resource.Mime.Contains('\r') || resource.Mime.Contains('\n')
            ? "application/octet-stream" : resource.Mime;
        var headers = $"Content-Type: {mime}\r\nContent-Length: {count}\r\nAccept-Ranges: bytes\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: https://organessonium.local\r\n";
        if (mime == "application/pdf") headers += "Content-Disposition: inline\r\nX-Content-Type-Options: nosniff\r\n";
        if (partial) headers += $"Content-Range: bytes {start}-{end}/{length}\r\n";
        Stream? content = null;
        if (method == "GET" && count > 0)
        {
            if (resource.Video != null)
            {
                if (cacheOnly)
                {
                    if (resource.Responses.CurrentCount <= 1 || !resource.Responses.Wait(0))
                        return Empty(503, "Playback Busy", "Access-Control-Allow-Origin: https://organessonium.local\r\n");
                }
                else await resource.Responses.WaitAsync(resource.Video.Cancellation).ConfigureAwait(false);
                var transferred = false;
                byte[]? bytes = null;
                try
                {
                    bytes = VideoResponseBuffers.Rent(checked((int)count));
                    if (cacheOnly)
                    {
                        if (!resource.Video.TryReadCached(start, bytes.AsSpan(0, checked((int)count))))
                            return Empty(503, "Range Not Cached", "Access-Control-Allow-Origin: https://organessonium.local\r\n");
                    }
                    else await resource.Video.ReadAsync(start, bytes.AsMemory(0, checked((int)count)), resource.Video.Cancellation).ConfigureAwait(false);
                    content = new AvailableMemoryStream(bytes, checked((int)count), (stream, buffer) =>
                    {
                        VideoResponseBuffers.Return(buffer, clearArray: true);
                        resource.Streams.TryRemove(stream, out _);
                        resource.Responses.Release();
                    });
                    transferred = true;
                }
                finally
                {
                    if (!transferred)
                    {
                        if (bytes != null) VideoResponseBuffers.Return(bytes, clearArray: true);
                        resource.Responses.Release();
                    }
                }
            }
            else if (resource.File != null)
                content = resource.Encrypted
                    ? EncryptedPreviewCache.OpenRead(resource.File, start, count, stream => { resource.Streams.TryRemove(stream, out _); })
                    : new VirtualFileStream(new DiskFile(resource.File), start, count);
            else if (resource.Bytes != null)
                content = new MemoryStream(resource.Bytes, checked((int)start), checked((int)count), false);
            if (content != null && !resource.Track(content))
            {
                content.Dispose();
                return Empty(410, "Gone");
            }
        }
        return new PreviewResourceResponse(partial ? 206 : 200, partial ? "Partial Content" : "OK", headers, content);
    }

    internal static (long Start, long End)? ParseRange(string? range, long length)
    {
        if (string.IsNullOrEmpty(range)) return (0, Math.Max(0, length - 1));
        if (length <= 0 || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = range[6..].Split('-');
        if (parts.Length != 2) return null;
        if (parts[0].Length == 0)
        {
            if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0) return null;
            return (Math.Max(0, length - suffix), length - 1);
        }
        if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start) || start >= length) return null;
        var end = length - 1;
        if (parts[1].Length > 0 && !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out end)) return null;
        if (end < start) return null;
        return (start, Math.Min(end, length - 1));
    }

    private Resource? Find(string? url) => Token(url) is string id && _resources.TryGetValue(id, out var resource) &&
        (IsPdfUrl(url) == (resource.Mime == "application/pdf")) ? resource : null;

    private static bool IsPdfUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.AbsolutePath.StartsWith("/pdf/", StringComparison.Ordinal);

    private static string? Token(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != Host || !uri.IsDefaultPort || uri.Query.Length > 0 || uri.UserInfo.Length > 0) return null;
        var parts = uri.AbsolutePath.Split('/');
        return parts.Length == 3 && parts[1] is "preview" or "video-cache" or "pdf" && Guid.TryParseExact(parts[2], "N", out _) ? parts[2] : null;
    }
    private static PreviewResourceResponse Empty(int status, string reason, string extra = "") =>
        new(status, reason, extra + "Content-Length: 0\r\nCache-Control: no-store\r\n", null);

    public void RemoveUrl(string? url)
    {
        if (Token(url) is string id && _resources.TryRemove(id, out var resource)) resource.Dispose();
    }
    public void Dispose()
    {
        _disposed = true;
        foreach (var pair in _resources.ToArray()) RemoveUrl($"https://{Host}/preview/{pair.Key}");
    }
    private sealed class Resource(FileInfo? file, byte[]? bytes, VideoStreamSession? video, string mime) : IDisposable
    {
        public FileInfo? File { get; } = file;
        public bool Encrypted { get; } = file != null && EncryptedPreviewCache.IsEncrypted(file);
        public long? FileLength { get; } = file == null ? null : EncryptedPreviewCache.IsEncrypted(file) ? EncryptedPreviewCache.PlaintextLength(file) : file.Length;
        public byte[]? Bytes { get; } = bytes;
        public VideoStreamSession? Video { get; } = video;
        public string Mime { get; } = mime;
        public ConcurrentDictionary<Stream, byte> Streams { get; } = new();
        public SemaphoreSlim Responses { get; } = new(4, 4);
        private readonly object _sync = new();
        private bool _closed;
        public bool Track(Stream stream)
        {
            lock (_sync)
            {
                if (_closed) return false;
                Streams[stream] = 0;
                return true;
            }
        }
        public void Dispose()
        {
            lock (_sync)
            {
                _closed = true;
                Video?.Dispose();
                foreach (var stream in Streams.Keys) stream.Dispose();
                Streams.Clear();
            }
        }
    }
    private sealed class DiskFile(FileInfo file) : IVirtualFile
    {
        public long Length => file.Length;
        public async ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            await using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, true);
            input.Position = offset;
            return await input.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
        }
    }
}
