using System.Text.Json;
using System.Text.Json.Serialization;
#if !ELECTRON
using Microsoft.Web.WebView2.Wpf;
#endif
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed class WebMessageBridge
{
    private readonly Func<object, Task>? _emit = null;

#if ELECTRON
    internal WebMessageBridge(Func<object, Task> emit) => _emit = emit;
#else
    private readonly WebView2 _webView;
    private readonly Func<string, Task>? _scriptExecutor;

    internal WebMessageBridge(WebView2 webView, Func<string, Task> scriptExecutor) : this(webView) => _scriptExecutor = scriptExecutor;

    public WebMessageBridge(WebView2 webView)
    {
        _webView = webView;
    }
#endif

    public Task SetSettingsAsync(AppSettings settings)
    {
        var payload = WebAppSettings.FromSettings(settings);
        if (_emit != null) return _emit(new { kind = "settings", settings = payload });
        var json = JsonSerializer.Serialize(payload, JsonOptions.Web);
        return ExecuteAsync($"window.__organessoniumSettings={json};");
    }

    public Task SetSystemPreferencesAsync(string theme, string? accentColor = null)
    {
        accentColor ??= WindowsAccentService.Read();
        if (_emit != null) return _emit(new { kind = "preferences", theme, accentColor });
        var value = JsonSerializer.Serialize(theme, JsonOptions.Web);
        var accent = JsonSerializer.Serialize(accentColor, JsonOptions.Web);
        return ExecuteAsync($"window.__organessoniumSystemPreferences={{...(window.__organessoniumSystemPreferences||{{}}),theme:{value},accentColor:{accent}}};");
    }

    public Task NotifyReadyAsync()
    {
        var diagnostics = Services.Diagnostics.DevelopmentDiagnostics.Status();
        if (_emit != null) return _emit(new { kind = "ready", diagnostics });
        var status = JsonSerializer.Serialize(diagnostics, JsonOptions.Web);
        return ExecuteAsync("if(typeof window.onBridgeReady==='function')window.onBridgeReady();" +
            $"if(typeof window._onDiagnosticStatus==='function')window._onDiagnosticStatus({status});");
    }

    public async Task CallAsync(string functionName, params object?[] args)
    {
        Services.Diagnostics.DevelopmentDiagnostics.Signal("ui.callback", functionName);
        if (_emit != null)
        {
            await _emit(new { kind = "callback", functionName, args });
            return;
        }
#if !ELECTRON
        if (_scriptExecutor == null && functionName is "_opsAdd" or "_opsUploadBatch" or "_opsUploadFileProgress"
            or "_opsUpdate" or "_opsProgress" or "_opsTransferMetrics" or "_opsTransferResumed"
            or "_opsDownloadCheck" or "_opsFolderProgress" or "_opsTransferFailure" or "_opsClearTransferFailure" or "_opsRemove" or "_opsLibraryProgress")
        {
            var message = JsonSerializer.Serialize(new { kind = "transferProgress", functionName, args }, JsonOptions.Web);
            if (_webView.Dispatcher.CheckAccess()) PostTransferMessage(message);
            else await _webView.Dispatcher.InvokeAsync(() => PostTransferMessage(message));
            return;
        }
        var name = JsonSerializer.Serialize(functionName, JsonOptions.Web);
        var jsonArgs = JsonSerializer.Serialize(args, JsonOptions.Web);
        await ExecuteAsync($"var f=window[{name}];if(typeof f==='function')f(...{jsonArgs});");
#endif
    }

#if !ELECTRON
    private void PostTransferMessage(string message)
    {
        try
        {
            if (_webView.CoreWebView2 is { } view && WebMessagePolicy.IsLocalDocument(view.Source))
                view.PostWebMessageAsJson(message);
        }
        catch (Exception error) { AppLogger.Error("WebView.TransferProgress", error); }
    }
#endif

    public Task SetThumbAsync(string threadId, string dataUrl)
    {
        if (_emit != null) return _emit(new { kind = "thumbnail", threadId, dataUrl });
        var tid = JsonSerializer.Serialize(threadId, JsonOptions.Web);
        var data = JsonSerializer.Serialize(dataUrl, JsonOptions.Web);
        return ExecuteAsync($"window._thumbs=window._thumbs||{{}};window._thumbs[{tid}]={data};if(window._onThumb)window._onThumb({tid});");
    }

    private async Task ExecuteAsync(string script)
    {
#if !ELECTRON
        if (!_webView.Dispatcher.CheckAccess())
        {
            await await _webView.Dispatcher.InvokeAsync(() => ExecuteAsync(script));
            return;
        }

        try
        {
            if (_scriptExecutor != null) { await _scriptExecutor(script); return; }
            if (_webView.CoreWebView2 == null)
            {
                return;
            }

            await _webView.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            AppLogger.Error("WebView.ExecuteScript", ex);
        }
#else
        await Task.FromException(new InvalidOperationException("Electron usa mensagens estruturadas."));
#endif
    }
}
