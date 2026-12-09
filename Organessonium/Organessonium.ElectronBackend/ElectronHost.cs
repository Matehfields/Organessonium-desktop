using System.Collections.Concurrent;
using System.Text.Json;
using Organessonium.Bridge;
using Organessonium.Services;
using Organessonium.Services.Sync;

namespace Organessonium.ElectronBackend;

internal sealed class ElectronHost(HostContext context, Action<object> send, CancellationToken lifetime, string? executable) : IDesktopHost
{
    private int _next;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<NativeReply>> _requests = new();

    internal void Reply(JsonElement message)
    {
        if (_requests.TryGetValue(message.GetProperty("id").GetInt32(), out var completion))
            completion.TrySetResult(message.Deserialize<NativeReply>(Program.PipeJson)!);
    }

    private async Task<JsonElement> RequestAsync(string action, object? args = null)
    {
        var id = Interlocked.Increment(ref _next);
        var completion = new TaskCompletionSource<NativeReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests[id] = completion;
        try
        {
            send(new { kind = "native", id, action, args });
            var result = await completion.Task.WaitAsync(lifetime);
            if (!result.Ok) throw new IOException(result.Error ?? "Falha na operação do sistema.");
            return result.Value;
        }
        finally { _requests.TryRemove(id, out _); }
    }

    public Task DispatchAsync(Func<Task> work, bool background = false) => context.InvokeAsync(work);

    public async Task<string[]> PickAsync(DesktopPicker kind, string title, string? filter = null, string? fileName = null) =>
        (await RequestAsync("pick", new { mode = kind.ToString(), title, filter, fileName })).Deserialize<string[]>() ?? [];

    public async Task<bool> ConfirmAsync(string message, string detail, string action) =>
        (await RequestAsync("confirm", new { message, detail, action })).GetBoolean();

    public Task OpenAsync(string target, bool external = false) => RequestAsync("open", new { target, external });
    public Task ClearBrowserDataAsync() => RequestAsync("clearBrowserData");
    public Task SetStartupAsync(bool enabled) => OperatingSystem.IsWindows() ? StartupManager.SetEnabledAsync(enabled, executable) :
        RequestAsync("startup", new { enabled });
    public Task SetFullscreenAsync(bool enabled) => RequestAsync("fullscreen", new { enabled });
    public async Task<bool> AuthorizeFrameDownloadAsync(string url) =>
        (await RequestAsync("authorizeFrame", new { url })).GetBoolean();

    private sealed record NativeReply(bool Ok, JsonElement Value, string? Error);
}
