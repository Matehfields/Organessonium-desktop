using System.Net;
using System.Net.Http.Headers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.Sync;

namespace Organessonium.ElectronBackend;

internal static class PortableRegression
{
    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsWindows()) LocalDataProtection.InitializePortableKey(RandomNumberGenerator.GetBytes(32));
        var root = Directory.CreateTempSubdirectory("organessonium-portable-");
        try
        {
            var store = new SettingsStore(root.CreateSubdirectory("OrganessoniumData"));
            var settings = store.Load();
            settings.CloseToTray = true;
            store.Save(settings);
            Require(new SettingsStore(store.DataDirectory).Load().CloseToTray, "Persistência do SQLite");

            var folder = root.CreateSubdirectory("sincronização");
            var child = folder.CreateSubdirectory("Projetos");
            var path = Path.Combine(child.FullName, "ação.txt");
            await File.WriteAllTextAsync(path, "teste");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
            var scanner = new SyncScanner();
            var scan = await scanner.ScanAsync(folder.FullName, new Dictionary<string, SyncFileState>());
            Require(scan.Complete && scan.Entries.ContainsKey("Projetos/ação.txt"), "Arquivo sincronizado com caminho relativo");
            Require(SyncPaths.Resolve(folder.FullName, "Projetos/ação.txt") == path, "Reconstrução do caminho local");
            if (!OperatingSystem.IsWindows())
            {
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, "incompatível?"), "teste");
                scan = await scanner.ScanAsync(folder.FullName, new Dictionary<string, SyncFileState>());
                Require(!scan.Complete, "Nome incompatível impede propagação de exclusões");
            }

            var secret = "local-regression"u8.ToArray();
            var purpose = "context"u8.ToArray();
            var wrapped = LocalDataProtection.Protect(secret, purpose);
            Require(secret.SequenceEqual(LocalDataProtection.Unprotect(wrapped, purpose)), "Proteção de dados locais");
            wrapped[^1] ^= 1;
            try
            {
                _ = LocalDataProtection.Unprotect(wrapped, purpose);
                throw new InvalidOperationException("Alteração indevida na proteção local aceita.");
            }
            catch (CryptographicException) { }

            var crypto = new EncryptionService(new DefaultEncryptionKeyProvider(), new CustomEncryptionKeyProvider(store));
            var context = new EncryptedPayloadContext("portable-test", crypto.CreateFileEncryption(EncryptionModes.Standard),
                EncryptedPayloadRoles.Original, 0, 1);
            var sha256 = SHA256.HashData(secret);
            var encrypted = crypto.EncryptBytes(secret, context);
            Require(CryptographicOperations.FixedTimeEquals(SHA256.HashData(crypto.DecryptBytes(encrypted, context)), sha256),
                "Criptografia de payload e SHA-256");

            if (FfmpegMediaService.Available)
            {
                var image = "P3\n2 3\n255\n255 0 0 0 255 0\n0 0 255 255 255 255\n255 0 255 0 255 255\n"u8.ToArray();
                using var thumbnail = await FfmpegMediaService.ThumbnailAsync(new FileInfo("imagem.png"), CancellationToken.None, input: image);
                Require(ThumbnailCache.DetectImageMime(thumbnail.Bytes) == "image/png" &&
                    BinaryPrimitives.ReadUInt32BigEndian(thumbnail.Bytes.AsSpan(16)) == 2 &&
                    BinaryPrimitives.ReadUInt32BigEndian(thumbnail.Bytes.AsSpan(20)) == 3, "Miniatura preserva o enquadramento");
            }

            using var resources = new PreviewResourceRegistry();
            var resource = new Uri(resources.RegisterBytes("0123456789"u8.ToArray(), "video/mp4"));
            var auth = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await using var media = await MediaServer.StartAsync(resources, auth, CancellationToken.None);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var url = new Uri(new Uri(media.Urls.Single()), resource.PathAndQuery);
            using (var blocked = await client.GetAsync(url)) Require(blocked.StatusCode == HttpStatusCode.NotFound, "Acesso ao loopback protegido");
            client.DefaultRequestHeaders.Add("X-Organessonium-Host", auth);
            client.DefaultRequestHeaders.Range = new RangeHeaderValue(3, 5);
            using var response = await client.GetAsync(url);
            Require(response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.Length == 10 &&
                await response.Content.ReadAsStringAsync() == "345", "Streaming com Range e corpo correto");
            await media.StopAsync();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
        Console.WriteLine("OK: SQLite, caminhos de sincronização, proteção local e streaming autenticado.");
        return 0;
    }

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException(scenario);
    }
}
