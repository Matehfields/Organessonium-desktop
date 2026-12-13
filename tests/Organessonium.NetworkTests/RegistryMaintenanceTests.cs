using System.Reflection;
using Microsoft.Web.WebView2.Wpf;
using Organessonium.Bridge;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.NetworkTests;

internal static partial class Program
{
    private static async Task<TestOutcome> PendingFolderSerialSurvivesRestartAsync()
    {
        using var h = new SharedHarness();
        var parent = AppEntry.Folder("Imagens", "/");
        await h.Registry.AddEntryAsync(parent);
        var existing = AppEntry.Folder("Daora", "/Imagens");
        existing.ParentFolderId = parent.FolderId;
        await h.Registry.AddEntryAsync(existing);
        var previous = h.Store.LoadFolderIndexMappings()[parent.FolderId];

        var uploaded = (await h.UploadAsync([await h.PrepareAsync("photo.bin", [1, 2, 3])], publish: false)).Single();
        var subfolder = AppEntry.Folder("Agosto", "/Imagens");
        subfolder.ParentFolderId = parent.FolderId;
        await using (await h.Registry.BeginUploadIndexBatchAsync())
        {
            await h.Registry.AddEntryAsync(subfolder, synchronizeSerials: false);
            uploaded.ParentFolderId = subfolder.FolderId;
            uploaded.Path = "/Imagens/Agosto";
            await h.Registry.AddEntryAsync(uploaded, synchronizeSerials: false);
        }
        RequireSync(h.Store.LoadFolderIndexMappings()[parent.FolderId].SerialSha256 == previous.SerialSha256,
            "o teste não reproduziu a interrupção antes de salvar o serial");

        var reopened = new SettingsStore(h.Store.DataDirectory);
        var registry = new AppRegistry(h.Api, reopened, h.Settings);
        var visible = await registry.LoadFolderSerialAsync(parent.FolderId, "/Imagens");
        RequireSync(visible.Any(entry => entry.FolderId == subfolder.FolderId) &&
            (await registry.LoadFolderSerialAsync(subfolder.FolderId, "/Imagens/Agosto")).Any(entry => entry.FileId == uploaded.FileId),
            "o serial anterior escondeu filhos confirmados após reabrir");
        RequireSync(reopened.PendingFolderSerialIds().ToHashSet().SetEquals([parent.FolderId, subfolder.FolderId]),
            "a pendência das duas pastas não sobreviveu ao reinício");

        await registry.ResumePendingFolderSerialsAsync();
        var mappings = reopened.LoadFolderIndexMappings();
        var remote = new SerialIndexService(h.Api, h.Settings, h.Directory.CreateSubdirectory("fresh-serials"), MetadataCodec.ForStore(reopened));
        var parentSerial = await remote.LoadFolderAsync(mappings[parent.FolderId]);
        var leafSerial = await remote.LoadFolderAsync(mappings[subfolder.FolderId]);
        RequireSync(parentSerial?.Children.Select(entry => entry.Id).ToHashSet().SetEquals([existing.FolderId, subfolder.FolderId]) == true &&
            leafSerial?.Children.Single().Id == uploaded.FileId && reopened.PendingFolderSerialIds().Length == 0,
            "a retomada não disponibilizou as duas pastas em outro cache ou deixou uma pendência concluída");
        RequireSync(!reopened.CacheFolderEntriesFromIndex(parent.FolderId, [existing], previous) &&
            (await registry.LoadFolderSerialAsync(parent.FolderId, "/Imagens")).Any(entry => entry.FolderId == subfolder.FolderId),
            "uma leitura atrasada substituiu o índice depois de confirmar a nova revisão");
        return TestOutcome.Pass();
    }

    private static Task<TestOutcome> SerialRefreshAndSilentReconciliationAsync() => OnHiddenDispatcherAsync(async () =>
    {
        using var h = new SharedHarness();
        await h.UploadAsync([await h.PrepareAsync("known.bin", [1, 2, 3])]);
        var unindexed = AppEntry.File("unindexed.bin", "external-payload", TransferState.Now(), 4, "/");
        unindexed.ChunkCount = 1; unindexed.ChunkMessageIds = ["external-message"];
        var metadata = new MetadataService(MetadataCodec.ForStore(h.Store), h.Api.DownloadAttachmentBytesAsync);
        await metadata.SendEntryAsync(h.Api, "root-thread", unindexed);
        using var barrier = new MetadataReadBarrier(h.Server);
        using var api = new DiscordApiClient(h.Settings.BotToken, new HttpClient(barrier, false));
        var registry = new AppRegistry(api, h.Store, h.Settings);
        using var web = new WebView2(); var owner = new System.Windows.Window();
        var readStates = new List<bool>();
        var auditDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bridge = new WebMessageBridge(web, script =>
        {
            if (script.Contains("_onServerReadState")) readStates.Add(script.Contains("[true]"));
            if (script.Contains("_onLibraryAuditProgress") && script.Contains("\"phase\":\"done\"")) auditDone.TrySetResult();
            return Task.CompletedTask;
        });
        await using var controller = new AppController(owner, h.Store, bridge, _ => Task.CompletedTask);
        var session = new DiscordSession(); typeof(DiscordSession).GetProperty("Api")!.SetValue(session, api);
        typeof(DiscordSession).GetProperty("Settings")!.SetValue(session, h.Settings); controller.SetSession(session);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(AppController).GetField("_registry", flags)!.SetValue(controller, registry);
        await ((Task)typeof(AppController).GetMethod("RefreshServerIndexAsync", flags)!.Invoke(controller, [false])!).WaitAsync(TimeSpan.FromSeconds(10));
        await barrier.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        RequireSync(readStates.SequenceEqual(new[] { true, false }) &&
            !h.Store.LoadCachedEntriesForFolder("root").Any(entry => entry.Name == unindexed.Name),
            "a leitura rápida esperou pela varredura de metadados");
        readStates.Clear();
        await ((Task)typeof(AppController).GetMethod("LoadFolderAtPathAsync", flags)!.Invoke(controller, ["/", "[\"root\"]", false])!).WaitAsync(TimeSpan.FromSeconds(10));
        RequireSync(readStates.SequenceEqual(new[] { true, false }), "abrir a pasta esperou pela auditoria em andamento");
        barrier.Allow.TrySetResult();
        await auditDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
        RequireSync(h.Store.LoadCachedEntriesForFolder("root").Any(entry => entry.Name == unindexed.Name),
            "a auditoria de F5 não reconciliou o arquivo fora do serial");
        readStates.Clear();
        var rebuilt = AppEntry.File("rebuild-only.bin", "second-payload", TransferState.Now(), 4, "/");
        rebuilt.ChunkCount = 1; rebuilt.ChunkMessageIds = ["second-message"];
        await metadata.SendEntryAsync(h.Api, "root-thread", rebuilt);
        auditDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await ((Task)typeof(AppController).GetMethod("RefreshServerIndexAsync", flags)!.Invoke(controller, [true])!).WaitAsync(TimeSpan.FromSeconds(15));
        await auditDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
        RequireSync(readStates.SequenceEqual(new[] { true, false }) &&
            h.Store.LoadCachedEntriesForFolder("root").Count(entry => entry.Name == rebuilt.Name || entry.Name == unindexed.Name) == 2,
            "Ctrl+F5 não reconciliou o metadata ausente do serial");
        auditDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await ((Task)typeof(AppController).GetMethod("LoadAppsAsync", flags)!.Invoke(controller, null)!).WaitAsync(TimeSpan.FromSeconds(10));
        await auditDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
        return TestOutcome.Pass();
    });

    private static async Task<TestOutcome> JanitorArchivesOnlyIdleAsync()
    {
        using var h = new SharedHarness();
        var entry = (await h.UploadAsync([await h.PrepareAsync("kept.bin", [4, 5, 6])])).Single();
        var otherOwner = Guid.NewGuid().ToString("N");
        var otherStorage = new SharedStorageManager(h.Api, h.Store, h.Settings, ownerId: otherOwner,
            journalIndex: h.Registry.GetStorageJournalIndexAsync);
        var otherPool = await otherStorage.ReserveAsync(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), default);
        await using (await h.Api.AcquireThreadWriteAsync(entry.ThreadId, default))
        await using (await h.Api.AcquireThreadWriteAsync(otherPool.ThreadId, default))
        {
            await h.Registry.RunJanitorAsync(default);
            RequireSync((await h.Api.GetChannelAsync(entry.ThreadId)).ThreadMetadata?.Archived == false &&
                (await h.Api.GetChannelAsync(otherPool.ThreadId)).ThreadMetadata?.Archived == false,
                "o janitor arquivou um pool com escrita ativa");
        }
        await h.Api.UnarchiveThreadAsync(entry.ThreadId);
        await h.Api.UnarchiveThreadAsync(otherPool.ThreadId);
        await h.Registry.RunJanitorAsync(default);
        RequireSync((await h.Api.GetChannelAsync(entry.ThreadId)).ThreadMetadata?.Archived == true &&
            (await h.Api.GetChannelAsync(otherPool.ThreadId)).ThreadMetadata?.Archived == true &&
            (await h.CatalogAsync()).Any(row => row.StorageId == otherPool.Layout.StorageId && row.OwnerId == otherOwner && row.Members.Count == 1) &&
            h.Server.Messages(entry.ThreadId).Sum(message => message.Attachments.Count) == 1 &&
            (await h.Registry.LoadCachedFolderAsync("root", "/")).Any(candidate => candidate.FileId == entry.FileId),
            "o janitor deixou uma thread inativa aberta ou removeu conteúdo válido");
        return TestOutcome.Pass();
    }

    private sealed class MetadataReadBarrier(HttpMessageHandler inner) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _forward = new(inner, false);
        internal TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Allow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/channels/root-thread/messages"))
            {
                Started.TrySetResult(); await Allow.Task.WaitAsync(token);
            }
            return await _forward.SendAsync(request, token);
        }
        protected override void Dispose(bool disposing) { if (disposing) _forward.Dispose(); base.Dispose(disposing); }
    }
}
