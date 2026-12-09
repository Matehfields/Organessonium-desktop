using System.IO;
#if !ELECTRON
using System.Windows.Media.Imaging;
#endif

namespace Organessonium.Services;

public static class ThumbnailCache
{
    internal const int ImageShortEdge = 200;
    internal const int ImageMaxEdge = 2048;
    private const int MemoryEntryLimit = 128;
    private static readonly object MemorySync = new();
    private static readonly Dictionary<string, (string Value, LinkedListNode<string> Node)> Memory = new();
    private static readonly LinkedList<string> MemoryOrder = new();
    private static DirectoryInfo? CacheDirectory;

    public static void Configure(DirectoryInfo previewDirectory)
    {
        Clear();
        CacheDirectory = Directory.CreateDirectory(previewDirectory.FullName);
    }

    public static bool IsImage(string fileName)
    {
        return MediaFileTypes.IsImage(fileName);
    }

    public static bool IsVideo(string fileName)
    {
        return MediaFileTypes.IsVideo(fileName);
    }

    public static bool Has(string threadId)
    {
        return Get(threadId) != null;
    }

    public static string? Get(string threadId)
    {
        lock (MemorySync)
        {
            if (Memory.TryGetValue(threadId, out var value))
            {
                MemoryOrder.Remove(value.Node);
                MemoryOrder.AddLast(value.Node);
                return value.Value;
            }
        }

        var file = ThumbnailFile(threadId) ?? LegacyThumbnailFile(threadId);
        if (file?.Exists != true || file.Length == 0)
        {
            return null;
        }

        try
        {
            if (!EncryptedPreviewCache.IsEncrypted(file))
            {
                TryDelete(file);
                return null;
            }

            var url = ResourceUrl(threadId, file);
            Remember(threadId, url);
            return url;
        }
        catch
        {
            return null;
        }
    }

    public static void Remove(string threadId)
    {
        lock (MemorySync) RemoveFromMemory(threadId);
        var file = ThumbnailFile(threadId);
        if (file?.Exists == true)
        {
            TryDelete(file);
        }

        var legacy = LegacyThumbnailFile(threadId);
        if (legacy?.Exists == true)
        {
            TryDelete(legacy);
        }
    }

    public static void Clear()
    {
        lock (MemorySync)
        {
            Memory.Clear();
            MemoryOrder.Clear();
        }
    }

    private static void Remember(string key, string value)
    {
        lock (MemorySync)
        {
            RemoveFromMemory(key);
            Memory[key] = (value, MemoryOrder.AddLast(key));
            while (Memory.Count > MemoryEntryLimit)
                RemoveFromMemory(MemoryOrder.First!.Value);
        }
    }

    private static void RemoveFromMemory(string key)
    {
        if (!Memory.Remove(key, out var value)) return;
        MemoryOrder.Remove(value.Node);
    }

#if !ELECTRON
    public static string? GenerateAndStore(string threadId, byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return Store(threadId, CreateImagePng(decoder.Frames[0]));
        }
        catch
        {
            return null;
        }
    }

    public static byte[] CreateSquareJpeg(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var side = Math.Max(1, Math.Min(frame.PixelWidth, frame.PixelHeight));
        var crop = new CroppedBitmap(
            frame,
            new System.Windows.Int32Rect(
                Math.Max(0, (frame.PixelWidth - side) / 2),
                Math.Max(0, (frame.PixelHeight - side) / 2),
                side,
                side));
        crop.Freeze();

        return Encode(crop, 200.0 / side, new JpegBitmapEncoder { QualityLevel = 88 });
    }

    internal static byte[] CreateImagePng(BitmapSource frame) =>
        Encode(frame, ImageScale(frame.PixelWidth, frame.PixelHeight), new PngBitmapEncoder());

    private static byte[] Encode(BitmapSource source, double scale, BitmapEncoder encoder)
    {
        if (scale != 1d)
        {
            var resized = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale));
            resized.Freeze();
            source = resized;
        }
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
#endif

    internal static double ImageScale(int width, int height) =>
        Math.Min(1d, Math.Min((double)ImageShortEdge / Math.Min(width, height),
            (double)ImageMaxEdge / Math.Max(width, height)));

    public static string? Store(string threadId, byte[] imageBytes)
    {
        try
        {
            var file = ThumbnailFile(threadId, createDirectory: true);
            if (file == null) return null;
            EncryptedPreviewCache.Store(file, imageBytes);
            var url = ResourceUrl(threadId, file);
            Remember(threadId, url);
            return url;
        }
        catch
        {
            return null;
        }
    }

    private static FileInfo? ThumbnailFile(string threadId, bool createDirectory = false)
    {
        var dir = CacheDirectory;
        if (dir == null)
        {
            return null;
        }

        if (createDirectory)
        {
            dir.Create();
        }

        var safe = string.IsNullOrWhiteSpace(threadId) ? "item" : threadId;
        safe = string.Concat(safe.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));
        if (string.IsNullOrWhiteSpace(safe))
        {
            safe = "item";
        }

        return new FileInfo(Path.Combine(dir.FullName, "thumb_" + safe + ".preview"));
    }

    private static FileInfo? LegacyThumbnailFile(string threadId)
    {
        var dir = CacheDirectory;
        if (dir == null)
        {
            return null;
        }

        var safe = string.IsNullOrWhiteSpace(threadId) ? "item" : threadId;
        safe = string.Concat(safe.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));
        if (string.IsNullOrWhiteSpace(safe))
        {
            safe = "item";
        }

        return new FileInfo(Path.Combine(dir.FullName, "thumb_" + safe + ".jpg"));
    }

    private static string ResourceUrl(string key, FileInfo file) =>
        $"https://{PreviewResourceRegistry.Host}/thumbnail/{SafeName(key)}?v={file.LastWriteTimeUtc.Ticks:x}";

    internal static FileInfo? ResolveResource(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.Host != PreviewResourceRegistry.Host || !uri.IsDefaultPort) return null;
        var parts = uri.AbsolutePath.Split('/');
        if (parts.Length != 3 || parts[1] != "thumbnail" || parts[2].Length == 0 ||
            parts[2] != SafeName(parts[2])) return null;
        var file = ThumbnailFile(parts[2]) ?? LegacyThumbnailFile(parts[2]);
        return file?.Exists == true && EncryptedPreviewCache.IsEncrypted(file) ? file : null;
    }

    private static string SafeName(string key) => string.IsNullOrWhiteSpace(key) ? "item" :
        string.Concat(key.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));

    internal static string DetectImageMime(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 &&
            bytes[1] == 0x50 &&
            bytes[2] == 0x4E &&
            bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 6 &&
            bytes[0] == 0x47 &&
            bytes[1] == 0x49 &&
            bytes[2] == 0x46)
        {
            return "image/gif";
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 &&
            bytes[1] == 0x49 &&
            bytes[2] == 0x46 &&
            bytes[3] == 0x46 &&
            bytes[8] == 0x57 &&
            bytes[9] == 0x45 &&
            bytes[10] == 0x42 &&
            bytes[11] == 0x50)
        {
            return "image/webp";
        }

        return "image/png";
    }

    private static void TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch
        {
            // Cache cleanup should not block file operations.
        }
    }
}
