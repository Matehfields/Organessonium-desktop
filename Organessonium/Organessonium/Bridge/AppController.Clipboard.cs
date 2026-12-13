using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Organessonium.Models;
using Organessonium.Services;

namespace Organessonium.Bridge;

public sealed partial class AppController
{
    private const int ClipboardBlockBytes = 1024 * 1024;
    private readonly SemaphoreSlim _clipboardFileGate = new(1);
    private ClipboardFile? _clipboardFile;

    internal async Task PasteClipboardPathsAsync(string requestId, string destination, IReadOnlyList<string> paths)
    {
        var accepted = CanAcceptWorkspaceFiles && _currentPath == destination && paths.Count > 0;
        if (accepted) _ = RunAsync(() => UploadPathsInFolderAsync(paths, destination));
        await _bridge.CallAsync("_onClipboardPathsHandled", requestId, accepted);
    }

    private Task ReadWindowsClipboardPathsAsync(string requestId, string destination) =>
        PasteClipboardPathsAsync(requestId, destination,
            CanAcceptWorkspaceFiles && _currentPath == destination && OperatingSystem.IsWindows()
                ? WindowsClipboardFiles.Read() : []);

    private async Task HandleClipboardFileAsync(string method, JsonElement[] args)
    {
        var requestId = ArgString(args, 0);
        if (!Guid.TryParseExact(requestId, "N", out _)) return;
        var repository = _transferManager.Repository;
        ClipboardFile? upload = null;
        string? error = null;
        await _clipboardFileGate.WaitAsync();
        try
        {
            if (method == "beginClipboardFile")
            {
                var destination = ArgString(args, 1);
                var length = args[3].GetInt64();
                if (!CanAcceptWorkspaceFiles || _currentPath != destination || length < 0)
                    throw new InvalidOperationException("A pasta de destino mudou durante a colagem.");
                if (_clipboardFile != null) repository.DeleteClipboardUploadSource(_clipboardFile.Path);
                var root = repository.ClipboardUploadDirectory;
                root.Create();
                if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("O diretório temporário da área de transferência está indisponível.");
                var stage = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
                var path = Path.Combine(stage.FullName, CleanUploadName(ArgString(args, 2)));
                _clipboardFile = new(requestId, destination, path, length);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            else if (_clipboardFile is { } file && file.Id == requestId)
            {
                if (!CanAcceptWorkspaceFiles || _currentPath != file.Destination)
                    throw new InvalidOperationException("A pasta de destino mudou durante a colagem.");
                if (method == "appendClipboardFile")
                {
                    var data = ArgString(args, 2);
                    if (data.Length > (ClipboardBlockBytes + 2) / 3 * 4) throw new InvalidDataException();
                    var offset = args[1].GetInt64();
                    var bytes = Convert.FromBase64String(data);
                    await using var stream = new FileStream(file.Path, FileMode.Append, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                    if (offset != stream.Length || bytes.Length == 0 || bytes.Length > ClipboardBlockBytes || bytes.Length > file.Length - offset)
                        throw new InvalidDataException();
                    await stream.WriteAsync(bytes);
                }
                else if (method == "finishClipboardFile")
                {
                    if (new FileInfo(file.Path).Length != file.Length) throw new InvalidDataException();
                    upload = file;
                    _clipboardFile = null;
                }
                else
                {
                    repository.DeleteClipboardUploadSource(file.Path);
                    _clipboardFile = null;
                }
            }
            else error = "O arquivo colado deixou de estar disponível.";
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (_clipboardFile?.Id == requestId)
            {
                repository.DeleteClipboardUploadSource(_clipboardFile.Path);
                _clipboardFile = null;
            }
            error = "Não foi possível preparar o arquivo colado para upload.";
        }
        finally { _clipboardFileGate.Release(); }
        if (upload != null) _ = RunAsync(() => UploadStagedClipboardFileAsync(upload));
        await _bridge.CallAsync("_onClipboardFileWritten", requestId, error);
    }

    private async Task UploadStagedClipboardFileAsync(ClipboardFile file)
    {
        try { await UploadPathsInFolderAsync([file.Path], file.Destination); }
        finally
        {
            if (!_closing && File.Exists(file.Path) && !(await _transferManager.RecoverableAsync())
                .Any(transfer => string.Equals(transfer.SourcePath, file.Path, DesktopPaths.Comparison)))
                _transferManager.Repository.DeleteClipboardUploadSource(file.Path);
        }
    }

    private async Task DiscardUnfinishedClipboardFileAsync()
    {
        await _clipboardFileGate.WaitAsync();
        try
        {
            if (_clipboardFile != null) _transferManager.Repository.DeleteClipboardUploadSource(_clipboardFile.Path);
            _clipboardFile = null;
        }
        finally { _clipboardFileGate.Release(); }
    }

    private sealed record ClipboardFile(string Id, string Destination, string Path, long Length);
}

internal static class WindowsClipboardFiles
{
    private const uint FileDropFormat = 15;
    private const uint FileCount = uint.MaxValue;
    private const uint MaxPaths = 10000;

    internal static string[] Read()
    {
        if (!OpenClipboard(IntPtr.Zero)) return [];
        try
        {
            var handle = GetClipboardData(FileDropFormat);
            if (handle == IntPtr.Zero) return [];
            var count = DragQueryFile(handle, FileCount, null, 0);
            if (count == 0 || count > MaxPaths) return [];
            var paths = new List<string>((int)count);
            for (uint index = 0; index < count; index++)
            {
                var length = DragQueryFile(handle, index, null, 0);
                if (length == 0 || length > 32767) continue;
                var path = new StringBuilder((int)length + 1);
                if (DragQueryFile(handle, index, path, length + 1) == length && Path.IsPathFullyQualified(path.ToString()))
                    paths.Add(path.ToString());
            }
            return paths.ToArray();
        }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? path, uint length);
}
