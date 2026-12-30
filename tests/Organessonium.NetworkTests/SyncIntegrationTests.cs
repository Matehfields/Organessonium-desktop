using System.IO;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.Sync;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    // Real repositories, encrypted upload/download, serials, SQLite and engine; only HTTP is simulated.
    private static async Task<TestOutcome> SyncDiscordPublicationAndRecoveryAsync()
    {
        var temporary = Directory.CreateTempSubdirectory("organessonium-sync-discord-");
        try
        {
            using var server = new SyncDiscordFixture();
            var settings = new AppSettings { BotToken = "sync-fixture-" + Guid.NewGuid().ToString("N"),
                NamesChannelId = "names", FoldersForumId = "folders", AppsForumId = "files", SerialChannelId = "serial",
                SearchWorkers = 1, UploadThreads = 2, DownloadThreads = 2, PreviewEnabled = false };
            var storeA = new SettingsStore(Directory.CreateDirectory(Path.Combine(temporary.FullName, "A", "Data")));
            var storeB = new SettingsStore(Directory.CreateDirectory(Path.Combine(temporary.FullName, "B", "Data")));
            storeA.Save(settings); storeB.Save(settings);
            var stateA = new SyncStateStore(storeA, Path.Combine(temporary.FullName, "A", "identity.txt"));
            var stateB = new SyncStateStore(storeB, Path.Combine(temporary.FullName, "B", "identity.txt"));
            using var apiA = new DiscordApiClient(settings.BotToken, new HttpClient(server, false));
            using var apiB = new DiscordApiClient(settings.BotToken, new HttpClient(server, false));
            using var cloudA = new CloudSyncRepository(storeA, settings, apiA, () => new HttpClient(server, false));
            using var cloudB = new CloudSyncRepository(storeB, settings, apiB, () => new HttpClient(server, false));
            var a = new SyncFolderBinding { Name = "Projetos", LocalPath = Directory.CreateDirectory(Path.Combine(temporary.FullName, "A", "Local")).FullName };
            await cloudA.CreateOrLinkAsync(a, stateA, false, CancellationToken.None);
            var b = new SyncFolderBinding { Name = "Projetos", SyncFolderId = a.SyncFolderId, CloudFolderId = a.CloudFolderId,
                CloudPath = a.CloudPath, LocalPath = Directory.CreateDirectory(Path.Combine(temporary.FullName, "B", "Local")).FullName };
            await cloudB.CreateOrLinkAsync(b, stateB, true, CancellationToken.None);
            stateA.SaveFolder(a); stateB.SaveFolder(b);
            var deviceRegistry = new AppRegistry(apiB, storeB, settings);
            await deviceRegistry.RefreshMappingsAsync();
            var devices = await deviceRegistry.LoadSynchronizedDevicesAsync(forceRefresh: true);
            RequireSync(devices.Count(d => d.DeviceType == "pc") == 2 && devices.Any(d => d.DeviceType == "phone"),
                "dois PCs com o mesmo nome foram combinados ou a galeria existente foi removida");
            var sources = await cloudB.DiscoverAsync(CancellationToken.None);
            RequireSync(sources.Count == 2 && sources.Single(s => s.FolderId != a.CloudFolderId).Sync?.CanonicalFolderId == a.CloudFolderId,
                "segundo vínculo criou uma cópia independente da pasta lógica");
            var path = SyncPaths.Resolve(a.LocalPath, "src/grande.dat");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = RandomNumberGenerator.GetBytes(64 * 1024);
                var remaining = 2 * EncryptionService.MaximumPlaintextPayloadBytes + 65536;
                while (remaining > 0) { var count = (int)Math.Min(buffer.Length, remaining); await file.WriteAsync(buffer.AsMemory(0, count)); remaining -= count; }
            }
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
            await using var engineA = new SyncEngine(stateA, cloudA);
            await using var engineB = new SyncEngine(stateB, cloudB);
            var progress = new List<SyncTransferProgress>(); engineA.Progress += p => progress.Add(p);
            server.RejectNextFileProjection = true;
            await engineA.SynchronizeAsync(a);
            RequireSync(engineA.Statuses.Single().State == "offline", "falha do índice não foi conservadora");
            var sent = server.PayloadPosts;
            var sentBytes = Interlocked.Read(ref server.PayloadBytesRead);
            var sentParts = server.FileThreads().SelectMany(server.Messages).SelectMany(message => message.Attachments
                .Select(attachment => (message.Id, attachment.Id))).ToArray();
            RequireSync(sentParts.Length == 3 && sentBytes == new FileInfo(path).Length + 3L * EncryptionService.EnvelopeOverheadBytes,
                "o envio inicial não publicou exatamente os três chunks criptografados");
            await engineA.SynchronizeAsync(a);
            var remote = await cloudA.ReadAsync(a, CancellationToken.None);
            var revision = remote.Heads["src/grande.dat"].Single();
            var recoveredParts = server.FileThreads().SelectMany(server.Messages).SelectMany(message => message.Attachments
                .Select(attachment => (message.Id, attachment.Id))).ToArray();
            // A shared thread can flush partial batches while later chunks are being prepared.
            RequireSync(revision.Payload is { Encryption: not null, ChunkRefs.Count: 3 } && revision.Payload.Chunks?.Count is null or 0 &&
                ChunkReference.Validate(revision.Payload.ChunkRefs, totalChunks: 3).Select(part => (part.MessageId, part.AttachmentId))
                    .ToHashSet().SetEquals(sentParts) && recoveredParts.Length == sentParts.Length && recoveredParts.ToHashSet().SetEquals(sentParts) &&
                server.PayloadPosts == sent && Interlocked.Read(ref server.PayloadBytesRead) == sentBytes,
                "recuperação do card reenviou conteúdo ou perdeu chunks criptografados");
            await engineB.SynchronizeAsync(b);
            RequireSync(await CloudSyncRepository.HashAsync(SyncPaths.Resolve(b.LocalPath, "src/grande.dat"), default) == revision.Hash,
                "download real não reconstruiu o conteúdo criptografado");
            var folderId = AppRegistry.SyncDirectoryId(a.SyncFolderId, "src");
            await deviceRegistry.RefreshMappingsAsync();
            var cards = await deviceRegistry.RefreshFolderAsync(folderId, a.CloudPath + "/src");
            RequireSync(cards.Count == 1 && cards[0].Sync?.RevisionId == revision.RevisionId && cards[0].ChunkReferences?.Count == 3,
                "revisão confirmada não apareceu no índice dos cards");
            var serial = await deviceRegistry.LoadCachedFolderAsync(folderId, a.CloudPath + "/src");
            RequireSync(serial.Single().FileId == revision.FileId && serial.Single().Sync?.Hash == revision.Hash,
                "serial/cache perdeu a identidade ou extensão de sincronização");
            cards[0].Favorite = true;
            await deviceRegistry.UpdateEntryAsync(cards[0]);
            await using (var changed = new FileStream(path, FileMode.Open, FileAccess.Write))
                await changed.WriteAsync("local-change"u8.ToArray());
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
            await engineA.SynchronizeAsync(a);
            var updatedCards = await deviceRegistry.RefreshFolderAsync(folderId, a.CloudPath + "/src");
            RequireSync(updatedCards.Single().Favorite && updatedCards.Single().Sync?.RevisionId != revision.RevisionId,
                "a nova revisão apagou o favorito do card existente");
            b.AutomaticRemoteUpdates = true;
            await engineB.SynchronizeAsync(b);
            revision = (await cloudA.ReadAsync(a, CancellationToken.None)).Heads["src/grande.dat"].Single();
            a.DeletionPolicy = "propagate"; b.DeletionPolicy = "propagate";
            File.Delete(path);
            await engineA.SynchronizeAsync(a); await engineB.SynchronizeAsync(b);
            RequireSync(!File.Exists(SyncPaths.Resolve(b.LocalPath, "src/grande.dat")) &&
                (await deviceRegistry.RefreshFolderAsync(folderId, a.CloudPath + "/src")).Count == 0 &&
                !server.DeletedChannels.Contains(revision.Payload!.ThreadId), "tombstone não atualizou cards ou apagou a última cópia de recuperação");
            RequireSync(server.PublishedContents.All(content => content == "" || content == "metadata" ||
                SerialMessageEnvelope.TryParse(content, out _) || MetadataCodec.Standard().IsEncrypted(content)),
                "uma publicação nova deixou campos em plaintext");
            RequireSync(server.PublishedMetadataAttachments.All(content => MetadataCodec.Standard().IsEncrypted(content)),
                "um metadata/serial foi publicado como anexo em plaintext");
            RequireSync(server.PublishedTitles.All(title => !title.Contains("grande.dat")),
                "título do post revelou nome de arquivo");
            return TestOutcome.Pass();
        }
        finally { SqliteConnection.ClearAllPools(); try { temporary.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private sealed class SyncDiscordFixture : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Dictionary<string, DiscordMessageDto>> _channels = new();
        private readonly Dictionary<string, byte[]> _attachments = new();
        private readonly Dictionary<string, string> _parents = new();
        private readonly Dictionary<string, string> _threadNames = new();
        private readonly Dictionary<string, DiscordMessageDto> _messagesByNonce = new();
        private ulong _next = 930000000000000000;
        public int PayloadPosts { get; private set; }
        public bool RejectNextFileProjection;
        public bool RejectNextMetadataUpdate;
        internal bool DiscardBinaryPayloads;
        internal long PayloadBytesRead;
        internal bool RejectNextUnarchive;
        internal bool RejectNextAttachmentEdit;
        internal Dictionary<string, bool> ArchivedThreads { get; } = new();
        internal Dictionary<string, bool> LockedThreads { get; } = new();
        internal ConcurrentDictionary<(string Thread, string Message), int> MessageReads { get; } = new();
        internal ConcurrentDictionary<string, int> MessagePages { get; } = new();
        internal int MissingMessageReads;
        internal List<(string Thread, string Message)> DeletedMessages { get; } = [];
        internal IReadOnlyList<DiscordMessageDto> Messages(string channel) { lock (_gate) return _channels.GetValueOrDefault(channel)?.Values.ToArray() ?? []; }
        internal IReadOnlyList<string> FileThreads() { lock (_gate) return _parents.Where(pair => pair.Value == "files").Select(pair => pair.Key).ToArray(); }
        public List<string> DeletedChannels { get; } = [];
        public List<string> PublishedContents { get; } = [];
        public List<string> PublishedMetadataAttachments { get; } = [];
        public List<string> PublishedTitles { get; } = [];
        public SyncDiscordFixture()
        {
            _channels["names"] = []; _channels["serial"] = []; _channels["root-thread"] = [];
            var metadata = new MetadataService();
            Add("names", metadata.SerializeFolderIndex(new("root", "root-thread", "")));
            Add("root-thread", metadata.SerializeFolderIndexHeader("root", "root", "root"));
            Add("names", JsonSerializer.Serialize(new FolderMetadata { FolderId = "synchronized", Name = "synchronized", ParentFolderId = "root" }, JsonOptions.Web));
            Add("names", JsonSerializer.Serialize(new FolderMetadata { FolderId = "phone-id", Name = "PHONE", ParentFolderId = "synchronized", DeviceType = "phone" }, JsonOptions.Web));
        }
        private DiscordMessageDto Add(string channel, string content, string? id = null)
        {
            var message = new DiscordMessageDto { Id = id ?? (++_next).ToString(), Content = content,
                Author = new DiscordUserDto { Id = "fixture-bot", Bot = true } };
            _channels[channel][message.Id] = message; return message;
        }
        public DiscordMessageDto SeedLegacyMetadata(string json)
        {
            var message = Add("root-thread", "");
            var bytes = Encoding.UTF8.GetBytes(json);
            Attach(message, [("metadata.json", bytes, bytes.Length)]);
            return message;
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value, JsonOptions.Web), Encoding.UTF8, "application/json") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/users/@me", StringComparison.Ordinal)) return Json(new { id = "fixture-bot", bot = true });
            if (path.StartsWith("/attachments/", StringComparison.Ordinal))
            { lock (_gate) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(_attachments[path.Split('/')[^1]]) }; }
            if (path.Contains("/guilds/", StringComparison.Ordinal)) { lock (_gate) return Json(new { threads = Threads().Where(thread => !thread.ThreadMetadata!.Archived).ToArray() }); }
            var offset = path.IndexOf("/channels/", StringComparison.Ordinal);
            if (offset < 0) return new(HttpStatusCode.NotFound);
            var parts = path[(offset + 10)..].Split('/'); var channel = parts[0];
            if (request.Method == HttpMethod.Get)
            {
                lock (_gate)
                {
                    if (parts.Length == 1) return Json(new { id = channel, type = channel is "folders" or "files" ? 15 : 11, guild_id = "fixture",
                        name = _threadNames.GetValueOrDefault(channel, ""),
                        thread_metadata = new { archived = ArchivedThreads.GetValueOrDefault(channel), locked = LockedThreads.GetValueOrDefault(channel) } });
                    if (parts.Length > 2 && parts[1] == "threads") return Json(new { threads = Threads().Where(thread => thread.ParentId == channel).ToArray(), has_more = false });
                    // This legacy fixture uses an alias instead of a snowflake for the root thread.
                    if (parts.Length == 3 && parts[1] == "messages" && channel == "root-thread" && parts[2] == channel)
                        return Json(_channels[channel].Values.First());
                    if (parts.Length == 3 && _channels.GetValueOrDefault(channel)?.TryGetValue(parts[2], out var m) == true)
                    { MessageReads.AddOrUpdate((channel, parts[2]), 1, (_, count) => count + 1); return Json(m); }
                    if (parts.Length == 2 && parts[1] == "messages")
                    {
                        var query = request.RequestUri.Query.TrimStart('?').Split('&').Select(p => p.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
                        MessagePages.AddOrUpdate(channel, 1, (_, count) => count + 1);
                        var messages = _channels.GetValueOrDefault(channel)?.Values.AsEnumerable() ?? [];
                        if (query.TryGetValue("before", out var before)) messages = messages.Where(m => ulong.Parse(m.Id) < ulong.Parse(before));
                        if (query.TryGetValue("around", out var around))
                        {
                            var ordered = messages.OrderBy(m => ulong.Parse(m.Id)).ToArray();
                            var center = Array.FindIndex(ordered, message => message.Id == around);
                            var take = int.Parse(query.GetValueOrDefault("limit", "100"));
                            messages = ordered.Skip(Math.Max(0, center - take / 2)).Take(take);
                        }
                        return Json(messages.OrderByDescending(m => ulong.Parse(m.Id)).Take(int.Parse(query.GetValueOrDefault("limit", "100"))).ToArray());
                    }
                    if (parts.Length == 3 && parts[1] == "messages") MissingMessageReads++;
                    return new(HttpStatusCode.NotFound);
                }
            }
            if (request.Method == HttpMethod.Delete)
            {
                lock (_gate)
                {
                    if (parts.Length == 3) { _channels.GetValueOrDefault(channel)?.Remove(parts[2]); DeletedMessages.Add((channel, parts[2])); }
                    else { DeletedChannels.Add(channel); _channels.Remove(channel); }
                    return new(HttpStatusCode.NoContent);
                }
            }
            if (request.Method == HttpMethod.Patch && parts.Length == 1)
            {
                using var state = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                lock (_gate)
                {
                    if (state.RootElement.TryGetProperty("name", out var name))
                        _threadNames[channel] = name.GetString()!;
                    if (state.RootElement.TryGetProperty("archived", out var archived))
                    {
                        if (!archived.GetBoolean() && RejectNextUnarchive) { RejectNextUnarchive = false; return new(HttpStatusCode.Forbidden); }
                        ArchivedThreads[channel] = archived.GetBoolean();
                    }
                    return Json(new { id = channel });
                }
            }
            JsonDocument document;
            var uploadedFiles = new List<(string Name, byte[] Bytes, long Length)>();
            if (request.Content is MultipartFormDataContent multipart)
            {
                document = JsonDocument.Parse(await multipart.First(p => p.Headers.ContentDisposition?.Name?.Trim('"') == "payload_json").ReadAsStringAsync(token));
                foreach (var file in multipart.Where(p => p.Headers.ContentDisposition?.FileName != null))
                {
                    var name = file.Headers.ContentDisposition?.FileNameStar ?? file.Headers.ContentDisposition!.FileName!.Trim('"');
                    if (DiscardBinaryPayloads && name != "serial.bin" && name.EndsWith(".bin", StringComparison.Ordinal))
                    {
                        var size = file.Headers.ContentLength ?? throw new InvalidDataException("Multipart sem tamanho.");
                        await file.CopyToAsync(Stream.Null, token);
                        Interlocked.Add(ref PayloadBytesRead, size);
                        uploadedFiles.Add((name, [], size));
                    }
                    else
                    {
                        var bytes = await file.ReadAsByteArrayAsync(token);
                        if (name != "serial.bin" && name.EndsWith(".bin", StringComparison.Ordinal))
                            Interlocked.Add(ref PayloadBytesRead, bytes.LongLength);
                        uploadedFiles.Add((name, bytes, bytes.Length));
                    }
                }
            }
            else document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            using (document)
            {
                var forum = parts.Length == 2 && parts[1] == "threads";
                var payload = forum ? document.RootElement.GetProperty("message") : document.RootElement;
                var content = payload.TryGetProperty("content", out var value) ? value.GetString() ?? "" : "";
                lock (_gate)
                {
                    if (RejectNextMetadataUpdate && request.Method == HttpMethod.Patch)
                    { RejectNextMetadataUpdate = false; return new(HttpStatusCode.Forbidden); }
                    var metadataAttachment = uploadedFiles.FirstOrDefault(file => file.Name == "metadata.json");
                    var inspected = metadataAttachment.Bytes is { Length: > 0 }
                        ? Encoding.UTF8.GetString(metadataAttachment.Bytes) : content;
                    inspected = inspected.TrimStart().StartsWith('{') ? MetadataCodec.Standard().Decode(inspected) : inspected;
                    if (RejectNextFileProjection && inspected.Contains("\"entryType\":\"file\"", StringComparison.Ordinal))
                    { RejectNextFileProjection = false; return new(HttpStatusCode.Forbidden); }
                    PublishedContents.Add(content);
                    foreach (var file in uploadedFiles.Where(file => file.Name is "metadata.json" or "sync-revision.json" or "serial.bin"))
                        PublishedMetadataAttachments.Add(Encoding.UTF8.GetString(file.Bytes));
                    if (forum)
                    {
                        PublishedTitles.Add(document.RootElement.GetProperty("name").GetString()!);
                        var thread = (++_next).ToString(); _channels[thread] = []; _parents[thread] = channel;
                        _threadNames[thread] = document.RootElement.GetProperty("name").GetString()!;
                        var message = Add(thread, content, id: thread); Attach(message, uploadedFiles);
                        if (channel == "files") PayloadPosts++;
                        return Json(new { id = thread, message });
                    }
                    var result = request.Method == HttpMethod.Post ? Add(channel, content) : new DiscordMessageDto { Id = parts[2], Content = content };
                    if (request.Method == HttpMethod.Post && payload.TryGetProperty("nonce", out var nonce) &&
                        payload.TryGetProperty("enforce_nonce", out var enforce) && enforce.GetBoolean())
                    {
                        if (_messagesByNonce.TryGetValue(nonce.GetString()!, out var alreadySent) &&
                            _channels[channel].ContainsKey(alreadySent.Id))
                        {
                            _channels[channel].Remove(result.Id);
                            return Json(alreadySent);
                        }
                        _messagesByNonce[nonce.GetString()!] = result;
                    }
                    if (request.Method == HttpMethod.Patch && _channels[channel].TryGetValue(parts[2], out var previous))
                    {
                        result.Author = previous.Author;
                        if (!payload.TryGetProperty("content", out _)) result.Content = previous.Content;
                        if (uploadedFiles.Count == 0 && payload.TryGetProperty("attachments", out var keep))
                        {
                            if (RejectNextAttachmentEdit) { RejectNextAttachmentEdit = false; return new(HttpStatusCode.Forbidden); }
                            var ids = keep.EnumerateArray().Select(attachment => attachment.GetProperty("id").GetString()).ToHashSet();
                            result.Attachments = previous.Attachments.Where(attachment => ids.Contains(attachment.Id)).ToList();
                        }
                        else if (!payload.TryGetProperty("attachments", out _)) result.Attachments = previous.Attachments;
                    }
                    Attach(result, uploadedFiles); _channels[channel][result.Id] = result;
                    return Json(result);
                }
            }
        }
        private void Attach(DiscordMessageDto message, IReadOnlyList<(string Name, byte[] Bytes, long Length)> files)
        {
            if (files.Count == 0) return;
            message.Attachments = [];
            foreach (var file in files)
            {
                var attachmentId = (++_next).ToString();
                _attachments[attachmentId] = file.Bytes;
                message.Attachments.Add(new DiscordAttachmentDto { Id = attachmentId, FileName = file.Name, Size = file.Length,
                    Url = "https://sync.fixture/attachments/" + attachmentId });
            }
        }
        private IEnumerable<DiscordChannelDto> Threads() => _parents.Select(pair => new DiscordChannelDto
            { Id = pair.Key, ParentId = pair.Value, Name = _threadNames.GetValueOrDefault(pair.Key, ""), Type = 11,
                ThreadMetadata = new DiscordThreadMetadataDto { Archived = ArchivedThreads.GetValueOrDefault(pair.Key) } });
    }
}
