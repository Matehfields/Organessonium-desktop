using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Organessonium.Services;
using Organessonium.Services.Sync;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    public AppController(Window owner, SettingsStore store, WebMessageBridge bridge, Func<DiscordSession, Task> onConnected,
        Action<string>? onThemeChanged = null, Action<bool>? onSplashChanged = null, Func<HttpClient>? downloadClientFactory = null)
        : this(new WpfDesktopHost(owner), store, bridge, onConnected, onThemeChanged, onSplashChanged, downloadClientFactory)
    {
        if (Application.Current is App { SyncHost: { } syncHost }) AttachSyncHost(syncHost);
    }
}

internal sealed class WpfDesktopHost(Window owner) : IDesktopHost
{
    public Task DispatchAsync(Func<Task> work, bool background = false) =>
        owner.Dispatcher.InvokeAsync(work, background ? DispatcherPriority.Background : DispatcherPriority.Normal).Task.Unwrap();

    public Task<string[]> PickAsync(DesktopPicker kind, string title, string? filter = null, string? fileName = null) =>
        owner.Dispatcher.InvokeAsync<string[]>(() =>
        {
            if (kind == DesktopPicker.Folder)
            {
                var folder = new OpenFolderDialog { Title = title };
                return folder.ShowDialog(owner) == true ? [folder.FolderName] : [];
            }
            if (kind == DesktopPicker.Save)
            {
                var save = new SaveFileDialog { Title = title, Filter = filter ?? "", FileName = fileName ?? "", AddExtension = true };
                return save.ShowDialog(owner) == true ? [save.FileName] : [];
            }
            var open = new OpenFileDialog { Title = title, Filter = filter ?? "", Multiselect = kind == DesktopPicker.Files };
            return open.ShowDialog(owner) == true ? open.FileNames : [];
        }).Task;

    public Task<bool> ConfirmAsync(string message, string detail, string action) => owner.Dispatcher.InvokeAsync(() =>
    {
        var dialog = new Window
        {
            Owner = owner, Title = "Organessônium", Width = 500, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(24), Width = 452 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 });
        panel.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Opacity = .72 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var close = new Button { Content = "Fechar", MinWidth = 88, IsCancel = true };
        var confirm = new Button { Content = action, MinWidth = 136, Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        close.Click += (_, _) => dialog.DialogResult = false;
        confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(close);
        buttons.Children.Add(confirm);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        return dialog.ShowDialog() == true;
    }).Task;

    public Task OpenAsync(string target, bool external = false)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public Task ClearBrowserDataAsync() => owner is MainWindow window ? window.ClearAccountBrowserDataAsync() : Task.CompletedTask;
    public Task SetStartupAsync(bool enabled) => StartupManager.SetEnabledAsync(enabled);
    public Task SetFullscreenAsync(bool enabled)
    {
        if (owner is MainWindow window) window.SetBridgeFullscreen(enabled);
        return Task.CompletedTask;
    }
    public Task<bool> AuthorizeFrameDownloadAsync(string url) => Task.FromResult(owner is MainWindow window && window.AuthorizeVideoFrameDownload(url));
}
