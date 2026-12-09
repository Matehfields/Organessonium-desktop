namespace Organessonium.Bridge;

internal enum DesktopPicker { File, Files, Folder, Save }

internal interface IDesktopHost
{
    Task DispatchAsync(Func<Task> work, bool background = false);
    Task<string[]> PickAsync(DesktopPicker kind, string title, string? filter = null, string? fileName = null);
    Task<bool> ConfirmAsync(string message, string detail, string action);
    Task OpenAsync(string target, bool external = false);
    Task ClearBrowserDataAsync();
    Task SetStartupAsync(bool enabled);
    Task SetFullscreenAsync(bool enabled);
    Task<bool> AuthorizeFrameDownloadAsync(string url);
}
