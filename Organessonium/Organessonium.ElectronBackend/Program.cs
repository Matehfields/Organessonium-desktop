using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Organessonium.Bridge;
using Organessonium.Services;
using Organessonium.Services.Diagnostics;
using Organessonium.Services.Sync;

namespace Organessonium.ElectronBackend;

internal sealed class Program(HostContext context)
{
    internal static readonly JsonSerializerOptions PipeJson = new(JsonSerializerDefaults.Web);
    private const int MaximumLineChars = WebMessagePolicy.MaximumMessageBytes + 65536;
    private readonly object _output = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SettingsStore _store = null!;
    private SyncBackgroundHost _sync = null!;
    private AppController _controller = null!;
    private WebMessageBridge _bridge = null!;
    private ElectronHost _host = null!;
    private bool _connecting;
    private bool _initialConnectionAttempted;
    private bool _ready;
    private bool _closing;
    private bool _preview;
    private string? _setupError;
    private bool _offerProxy;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        var context = new HostContext();
        try
        {
            if (args is ["--verify-media-runtime"]) return EmbeddedMediaRuntime.VerifyAsync().GetAwaiter().GetResult();
            if (args is ["--self-test"] or ["--self-test", "--skip-media"])
                return PortableRegression.RunAsync(args.Length == 2).GetAwaiter().GetResult();
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            if (OperatingSystem.IsWindows()) _ = SetCurrentProcessExplicitAppUserModelID("com.matehfields.organessonium.electron");
            return context.Run(new Program(context).RunAsync);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Falha no backend Organessônium ({error.GetType().Name}).");
            return 1;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string applicationId);

    private async Task<int> RunAsync()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), bufferSize: 4096);
        if (await input.ReadLineAsync() is not { Length: > 0 and < 65536 } line) return 2;
        var init = JsonSerializer.Deserialize<Initialization>(line, PipeJson);
        if (init?.Kind != "init" || !Path.IsPathFullyQualified(init.Downloads)) return 2;
        WindowsDownloadsFolder.HostDefaultPath = init.Downloads;
        if (!OperatingSystem.IsWindows()) LocalDataProtection.InitializePortableKey(Convert.FromBase64String(init.Key ?? ""));
        if (!OperatingSystem.IsWindows()) return await StartAsync(input, init);

        await using var instance = new SingleInstanceHost(init.IsolatedData);
        if (!instance.IsPrimary)
        {
            await instance.NotifyPrimaryAsync(!init.Background);
            Send(new { kind = "secondary" });
            return 0;
        }
        instance.OpenRequested += () => Send(new { kind = "show" });
        instance.Listen();
        return await StartAsync(input, init);
    }

    private async Task<int> StartAsync(StreamReader input, Initialization init)
    {
        AppMemoryBudget.Initialize();
        _store = init.IsolatedData == null ? new SettingsStore() : new SettingsStore(new DirectoryInfo(init.IsolatedData));
        AppLogger.Configure(_store.DataDirectory);
        using var diagnostics = DevelopmentDiagnostics.Start([], new(Path.Combine(_store.DataDirectory.FullName, "Logs", "Diagnostics")));
        _host = new ElectronHost(context, Send, _lifetime.Token, init.Executable);
        _bridge = new WebMessageBridge(value => { Send(value); return Task.CompletedTask; });
        _sync = new SyncBackgroundHost(_store, init.IsolatedData == null ? null : Path.Combine(init.IsolatedData, "installation-id.txt"));
        _controller = new AppController(_host, _store, _bridge, _ => { Navigate("index.html"); return Task.CompletedTask; },
            theme => Send(new { kind = "theme", theme }), visible => Send(new { kind = "splash", visible }));
        _controller.AttachSyncHost(_sync);
        _sync.Changed += PublishTray;
        _sync.Notification += message => Send(new { kind = "notification", message });
        try
        {
            await _sync.StartAsync();
            var settings = _store.Load();
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await using var media = await MediaServer.StartAsync(_controller.PreviewResources, key, _lifetime.Token);
            var port = new Uri(media.Urls.Single()).Port;
            Send(new { kind = "boot", port, key, settings = Models.WebAppSettings.FromSettings(settings), configured = settings.IsConfigured });
            _ = Task.Run(() => ReadMessagesAsync(input));
            _ = _store.RemovePlaintextPreviewCacheAsync();
            await _stopped.Task;
            _lifetime.Cancel();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await media.StopAsync(deadline.Token); }
            catch (OperationCanceledException) { }
        }
        finally
        {
            _lifetime.Cancel();
            await _controller.DisposeAsync();
            await _sync.DisposeAsync();
        }
        return 0;
    }

    private void Send(object value)
    {
        if (_stopped.Task.IsCompleted) return;
        // Renderer payload DTOs already carry their shared JSON property names.
        var json = JsonSerializer.Serialize(value, JsonOptions.Web);
        lock (_output)
        {
            try { Console.Out.WriteLine(json); }
            catch (IOException) { _stopped.TrySetResult(); }
        }
    }

    private async Task ReadMessagesAsync(StreamReader input)
    {
        try
        {
            while (await input.ReadLineAsync(_lifetime.Token) is { } line)
            {
                if (line.Length > MaximumLineChars) continue;
                var message = JsonSerializer.Deserialize<JsonElement>(line, JsonOptions.Web);
                if (message.GetProperty("kind").GetString() == "reply") _host.Reply(message);
                else context.Post(async _ => await HandleAsync(message), null);
            }
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException or InvalidOperationException) { }
        finally { _stopped.TrySetResult(); }
    }

    private async Task HandleAsync(JsonElement message)
    {
        if (_stopped.Task.IsCompleted) return;
        try
        {
            switch (message.GetProperty("kind").GetString())
            {
                case "page":
                    _ready = true;
                    SetPreviewVisible(false);
                    await _bridge.SetSettingsAsync(_store.Load());
                    await UpdatePreferencesAsync(message);
                    await _bridge.NotifyReadyAsync();
                    if (_setupError != null)
                    {
                        await _bridge.CallAsync("_onSetupError", _setupError, _offerProxy);
                        _setupError = null;
                    }
                    break;
                case "preferences": await UpdatePreferencesAsync(message); break;
                case "activate":
                    if (!_initialConnectionAttempted)
                    {
                        _initialConnectionAttempted = true;
                        await ConnectStoredAsync();
                    }
                    break;
                case "message":
                    if (_ready && WebMessagePolicy.IsLocalDocument(message.GetProperty("source").GetString()))
                        await HandleRendererAsync(message.GetProperty("payload"));
                    break;
                case "drop":
                    if (_ready && _controller.HasSession && !_preview)
                        await _controller.UploadDroppedPathsAsync(message.GetProperty("paths").Deserialize<string[]>() ?? []);
                    break;
                case "clipboardPaths":
                    if (_ready && _controller.HasSession && !_preview)
                        await _controller.PasteClipboardPathsAsync(message.GetProperty("requestId").GetString() ?? "",
                            message.GetProperty("destination").GetString() ?? "",
                            message.GetProperty("paths").Deserialize<string[]>() ?? []);
                    break;
                case "close": await CloseAsync(message.GetProperty("exit").GetBoolean()); break;
                case "sync": _sync.RequestAll(true); break;
                case "pauseSync": _sync.Pause(message.GetProperty("paused").GetBoolean()); break;
            }
        }
        catch (Exception error)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                AppLogger.Error("Electron.Host", error);
                await _bridge.CallAsync("_onSetupError", "Falha na comunicação com o aplicativo.");
            }
        }
    }

    private async Task HandleRendererAsync(JsonElement payload)
    {
        var json = payload.GetRawText();
        if (!WebMessagePolicy.TryValidate(json, out var method, out var error))
        {
            AppLogger.Info("WebMessage.Rejected", error);
            return;
        }
        switch (method)
        {
            case "setTitleBarDragRegion": return;
            case "setPreviewVisible": SetPreviewVisible(payload.GetProperty("args")[0].GetBoolean()); return;
            case "openExternalLink":
                if (Uri.TryCreate(payload.GetProperty("args")[0].GetString(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    await _host.OpenAsync(uri.AbsoluteUri, external: true);
                return;
            case "openSetup": Navigate("setup.html"); return;
            case "retryStartupConnect": await ConnectStoredAsync(); return;
            case "developmentDiagnostic": return;
            default: await _controller.HandleJsonMessageAsync(json); return;
        }
    }

    private Task UpdatePreferencesAsync(JsonElement message) => _bridge.SetSystemPreferencesAsync(
        message.GetProperty("theme").GetString() == "light" ? "light" : "dark", message.GetProperty("accent").GetString());

    private void Navigate(string page)
    {
        _controller.DisableWorkspaceFileInput();
        SetPreviewVisible(false);
        _ready = false;
        Send(new { kind = "navigate", page });
    }

    private void SetPreviewVisible(bool visible)
    {
        if (_preview == visible) return;
        _preview = visible;
        Send(new { kind = "previewVisibility", visible });
    }

    private async Task ConnectStoredAsync()
    {
        if (_connecting || _controller.HasSession) return;
        var settings = _store.Load();
        if (!settings.IsConfigured) return;
        _connecting = true;
        NetworkConfig.Current.Apply(settings.Proxy);
        var session = new DiscordSession();
        try
        {
            await _bridge.CallAsync("_onSetupConnecting", "Conectando ao Discord...");
            await session.ConnectAsync(settings, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            _controller.SetSession(session);
            Navigate("index.html");
        }
        catch (Exception error)
        {
            await session.DisposeAsync();
            if (_lifetime.IsCancellationRequested) return;
            AppLogger.Error("ConnectConfigured", error);
            var failure = ConnectionErrorClassifier.Classify(error);
            _setupError = failure.Message;
            _offerProxy = failure.Kind is not (ConnectionErrorKind.InvalidToken or ConnectionErrorKind.InvalidChannelConfiguration);
            if (failure.Kind == ConnectionErrorKind.InvalidToken) { settings.BotToken = ""; _store.Save(settings); }
            Navigate("setup.html");
        }
        finally { _connecting = false; }
    }

    private async Task CloseAsync(bool exit)
    {
        if (_closing) return;
        if (!exit && _preview)
        {
            SetPreviewVisible(false);
            await _host.SetFullscreenAsync(false);
            await _bridge.CallAsync("_closePreviewFromHost");
            return;
        }
        _closing = true;
        try
        {
            var background = !exit && _store.Load().CloseToTray;
            if (!background && _controller.HasTransfersInProgress) Send(new { kind = "show" });
            if (!await _controller.ConfirmCloseAsync(background)) return;
            if (background) Send(new { kind = "hide" });
            else _stopped.TrySetResult();
        }
        finally { _closing = false; }
    }

    private void PublishTray()
    {
        var statuses = _sync.Engine?.Statuses ?? [];
        var status = statuses.Any(s => s.State == "attention") ? "Decisões pendentes" :
            statuses.Any(s => s.State is "scanning" or "syncing") ? "Sincronizando..." :
            statuses.Any(s => s.State == "offline") ? "Aguardando conexão" : "Tudo sincronizado";
        Send(new { kind = "tray", status, paused = _sync.Engine?.Paused ?? false });
    }

    private sealed record Initialization(string Kind, string Downloads, string? Key, bool Background, string? IsolatedData, string? Executable);
}
