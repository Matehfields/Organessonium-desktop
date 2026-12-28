using System.IO;

namespace Organessonium.Services;

internal static class FileMimeTypes
{
    internal const string Unknown = "application/octet-stream";

    // Resolve the original file by its name. Encrypted attachments still use
    // the binary transport MIME type, independently of this metadata.
    internal static string FromName(string name)
    {
        if (MediaFileTypes.MimeType(name) is { } media) return media;
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".flac" => "audio/flac",
            ".wav" => "audio/wav",
            ".ogg" or ".oga" or ".opus" => "audio/ogg",
            ".aac" => "audio/aac",
            ".m4a" => "audio/mp4",
            ".pdf" => "application/pdf",
            ".txt" or ".log" or ".ini" or ".cfg" => "text/plain",
            ".md" or ".markdown" => "text/markdown",
            ".rtf" => "application/rtf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".docm" => "application/vnd.ms-word.document.macroenabled.12",
            ".xls" => "application/vnd.ms-excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xlsm" => "application/vnd.ms-excel.sheet.macroenabled.12",
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".pptm" => "application/vnd.ms-powerpoint.presentation.macroenabled.12",
            ".odt" => "application/vnd.oasis.opendocument.text",
            ".ods" => "application/vnd.oasis.opendocument.spreadsheet",
            ".odp" => "application/vnd.oasis.opendocument.presentation",
            ".csv" => "text/csv",
            ".tsv" => "text/tab-separated-values",
            ".zip" or ".zipx" => "application/zip",
            ".jar" or ".war" or ".ear" => "application/java-archive",
            ".apk" => "application/vnd.android.package-archive",
            ".cbz" => "application/vnd.comicbook+zip",
            ".epub" => "application/epub+zip",
            ".xpi" => "application/x-xpinstall",
            ".rar" => "application/vnd.rar",
            ".7z" => "application/x-7z-compressed",
            ".tar" => "application/x-tar",
            ".gz" or ".tgz" => "application/gzip",
            ".bz2" or ".bzip2" or ".tbz" or ".tbz2" => "application/x-bzip2",
            ".xz" or ".txz" => "application/x-xz",
            ".zst" => "application/zstd",
            ".lzma" => "application/x-lzma",
            ".cab" => "application/vnd.ms-cab-compressed",
            ".iso" => "application/x-iso9660-image",
            ".arj" => "application/x-arj",
            ".lzh" => "application/x-lzh-compressed",
            ".wim" => "application/x-ms-wim",
            ".dmg" => "application/x-apple-diskimage",
            ".deb" => "application/vnd.debian.binary-package",
            ".rpm" => "application/x-rpm",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".yaml" or ".yml" => "application/yaml",
            ".html" or ".htm" => "text/html",
            ".css" => "text/css",
            ".js" or ".mjs" or ".cjs" or ".jsx" => "text/javascript",
            ".ts" or ".tsx" => "text/typescript",
            ".py" => "text/x-python",
            ".java" => "text/x-java-source",
            ".c" or ".h" => "text/x-c",
            ".cpp" or ".cxx" or ".hpp" => "text/x-c++",
            ".cs" => "text/x-csharp",
            ".go" => "text/x-go",
            ".rs" => "text/x-rust",
            ".php" => "application/x-httpd-php",
            ".rb" => "text/x-ruby",
            ".swift" => "text/x-swift",
            ".kt" or ".kts" => "text/x-kotlin",
            ".sh" => "application/x-sh",
            ".bat" or ".cmd" or ".ps1" => "text/plain",
            ".exe" or ".dll" => "application/vnd.microsoft.portable-executable",
            ".msi" => "application/x-msi",
            ".wasm" => "application/wasm",
            ".sqlite" or ".sqlite3" => "application/vnd.sqlite3",
            ".ttf" => "font/ttf",
            ".otf" => "font/otf",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".ics" => "text/calendar",
            ".vcf" => "text/vcard",
            ".vtt" => "text/vtt",
            ".srt" => "application/x-subrip",
            ".torrent" => "application/x-bittorrent",
            _ => Unknown
        };
    }

    internal static string Resolve(string name, string? stored) =>
        string.IsNullOrWhiteSpace(stored) || string.Equals(stored.Trim(), Unknown, StringComparison.OrdinalIgnoreCase)
            ? FromName(name)
            : stored;
}
