using Organessonium.Models;
using Organessonium.Services;
using System.Text.Json;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static async Task<TestOutcome> OriginalFileMimeTypesAsync()
    {
        var metadata = new MetadataService();
        var cases = new[] { ("game.ZIP", "application/zip"), ("archive.7z", "application/x-7z-compressed"),
            ("game.rar", "application/vnd.rar"), ("archive.tar.gz", "application/gzip"),
            ("document.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
            ("table.csv", "text/csv"), ("settings.json", "application/json"), ("music.m4a", "audio/mp4"),
            ("photo.HEIC", "image/heic"), ("unknown.bin", FileMimeTypes.Unknown) };
        foreach (var (name, expected) in cases)
        {
            var entry = AppEntry.File(name, "payload-thread", TransferState.Now(), 3, "/");
            entry.ParentFolderId = "root";
            entry.ChunkMessageIds.Add("chunk-message");
            var encoded = await metadata.CreateWritePayloadAsync(entry);
            RequireSync(encoded.Attachment == null, "o metadata de teste deveria caber no conteúdo cifrado");
            using var document = JsonDocument.Parse(metadata.DecodeJson(encoded.Content));
            RequireSync(entry.MimeType == expected && document.RootElement.GetProperty("mimeType").GetString() == expected,
                "tipo MIME incorreto no arquivo enviado: " + name);
        }

        var old = metadata.ToAppEntry(new MetadataEnvelope("legacy-message", new FileMetadata
        {
            Name = "Borderlands.zip", FileId = "archive-id", ThreadId = "payload-thread", MimeType = FileMimeTypes.Unknown,
            UploadedAt = TransferState.Now(), ParentFolderId = "root", SizeBytes = 3, Chunks = ["chunk-message"]
        }))!;
        RequireSync(FileMimeTypes.Resolve(old.Name, old.MimeType) == "application/zip" && old.MimeType == FileMimeTypes.Unknown &&
            FileMimeTypes.Resolve("document.bin", "application/pdf") == "application/pdf" &&
            FileMimeTypes.Resolve("archive.7z", "") == "application/x-7z-compressed",
            "o fallback local alterou o metadata recebido ou descartou um tipo específico existente");
        return TestOutcome.Pass();
    }

    private static async Task<TestOutcome> MediaUploadTypesAsync()
    {
        using var h = new SharedHarness();
        var cases = new[] { ("HEIC", "image/heic"), ("HEIF", "image/heif"), ("AVIF", "image/avif"), ("JXL", "image/jxl"),
            ("TIFF", "image/tiff"), ("JFIF", "image/jpeg"), ("ICO", "image/vnd.microsoft.icon"), ("MOV", "video/quicktime"),
            ("MTS", "video/mp2t"), ("M2TS", "video/mp2t"), ("WMV", "video/x-ms-wmv"), ("OGV", "video/ogg"), ("3G2", "video/3gpp2") };
        var states = await Task.WhenAll(cases.Select(item => h.PrepareAsync("media." + item.Item1, [1, 2, 3])));
        var uploaded = await h.UploadAsync(states);
        var refreshed = await h.Registry.RefreshFolderAsync("root", "/");
        RequireSync(refreshed.Count == cases.Length && uploaded.SelectMany(entry => entry.ChunkReferences!).Select(reference => reference.AttachmentId).Distinct().Count() == cases.Length,
            "o upload misto perdeu arquivos ou compartilhou identificadores de anexos");
        foreach (var item in cases)
        {
            var entry = refreshed.Single(entry => entry.Name == "media." + item.Item1);
            RequireSync(entry.MimeType == item.Item2 && (item.Item2.StartsWith("image/") ? ThumbnailCache.IsImage(entry.Name) : ThumbnailCache.IsVideo(entry.Name)),
                "o metadata remoto não preservou a classificação de mídia");
        }
        return TestOutcome.Pass();
    }
}
