using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Organessonium.Services;

namespace Organessonium;

public partial class MainWindow
{
    private const string EvergreenBootstrapper = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    private readonly CancellationTokenSource _webViewRuntimeLifetime = new();
    private Task? _webViewInstallation;

    private async Task<CoreWebView2Environment> CreateWebViewEnvironmentAsync(CoreWebView2EnvironmentOptions options)
    {
        Task<CoreWebView2Environment> CreateAsync() =>
            CoreWebView2Environment.CreateAsync(null, _store.WebViewDataDirectory.FullName, options)
                .WaitAsync(WebViewStartupTimeout, _webViewRuntimeLifetime.Token);

        try { return await CreateAsync(); }
        catch (WebView2RuntimeNotFoundException) when (!_shutdownInProgress)
        {
            if (_webViewInstallation is { IsCompleted: false })
                ShowRuntimeProgress("Aguardando o instalador da Microsoft…");
            else
                _webViewInstallation = InstallWebViewRuntimeAsync(_webViewRuntimeLifetime.Token);

            try { await _webViewInstallation.WaitAsync(TimeSpan.FromMinutes(10), _webViewRuntimeLifetime.Token); }
            catch (TimeoutException error)
            {
                throw new WebViewRuntimeInstallException("A instalação está demorando. Clique em Tentar novamente para continuar aguardando.", error);
            }
            catch (Exception error) when (error is not (WebViewRuntimeInstallException or OperationCanceledException))
            {
                throw new WebViewRuntimeInstallException("Verifique a conexão com a internet e clique em Tentar novamente.", error);
            }
            ShowStartupSplash();
            return await CreateAsync();
        }
    }

    private void ShowRuntimeProgress(string stage, int? percent = null)
    {
        if (_shutdownInProgress ||
            StartupStatusPanel.Visibility == Visibility.Visible && RetryWebViewButton.Visibility == Visibility.Visible) return;
        StartupStatusTitle.Text = "Preparando o WebView2";
        StartupStatusMessage.Text = percent.HasValue ? $"{stage} {percent}%" : stage;
        StartupStatusProgress.IsIndeterminate = !percent.HasValue;
        StartupStatusProgress.Value = percent ?? 0;
        StartupStatusProgress.Visibility = Visibility.Visible;
        RetryWebViewButton.Visibility = Visibility.Collapsed;
        SplashOmega.Visibility = Visibility.Collapsed;
        StartupStatusPanel.Visibility = Visibility.Visible;
    }

    private async Task InstallWebViewRuntimeAsync(CancellationToken token)
    {
        var staging = Directory.CreateTempSubdirectory("Organessonium-WebView2-");
        var installer = Path.Combine(staging.FullName, "MicrosoftEdgeWebView2Setup.exe");
        Process? process = null;
        try
        {
            await DownloadWebViewBootstrapperAsync(installer, token);
            ShowRuntimeProgress("Verificando a assinatura do instalador…");
            // Keep the same file locked against writes and replacement from validation through launch.
            using (var executable = new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Task.Run(() => VerifyMicrosoftInstaller(executable), token);
                token.ThrowIfCancellationRequested();

                ShowRuntimeProgress("Instalando o WebView2. Acompanhe o progresso na janela da Microsoft…");
                process = Process.Start(new ProcessStartInfo(installer)
                {
                    UseShellExecute = false,
                    ArgumentList = { "/install" }
                }) ?? throw new WebViewRuntimeInstallException("O instalador da Microsoft não abriu. Clique em Tentar novamente.");
            }

            // Setup can display a completion dialog after the runtime is registered.
            while (!process.HasExited)
            {
                token.ThrowIfCancellationRequested();
                if (IsWebViewRuntimeAvailable()) return;
                await Task.Delay(1000, token);
            }
            ShowRuntimeProgress("Confirmando a instalação do runtime…");
            for (var attempt = 0; attempt < 10; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (IsWebViewRuntimeAvailable()) return;
                if (process.ExitCode != 0) break;
                await Task.Delay(1000, token);
            }
            throw new WebViewRuntimeInstallException(
                $"O runtime ainda está indisponível após o instalador da Microsoft (código 0x{process.ExitCode:X8}). Clique em Tentar novamente.");
        }
        finally
        {
            if (process == null) CleanWebViewInstaller(staging, installer);
            else _ = CleanWebViewInstallerAfterExitAsync(process, staging, installer);
        }
    }

    private static bool IsWebViewRuntimeAvailable()
    {
        try { return !string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (WebView2RuntimeNotFoundException) { return false; }
    }

    private static async Task CleanWebViewInstallerAfterExitAsync(Process process, DirectoryInfo staging, string installer)
    {
        using (process)
        {
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            catch (InvalidOperationException error) { AppLogger.Error("WebView.InstallerCleanup", error); }
        }
        CleanWebViewInstaller(staging, installer);
    }

    private static void CleanWebViewInstaller(DirectoryInfo staging, string installer)
    {
        try
        {
            File.Delete(installer);
            staging.Delete();
        }
        catch (IOException error) { AppLogger.Error("WebView.InstallerCleanup", error); }
        catch (UnauthorizedAccessException error) { AppLogger.Error("WebView.InstallerCleanup", error); }
    }

    private async Task DownloadWebViewBootstrapperAsync(string installer, CancellationToken token)
    {
        const int maximumBootstrapperBytes = 16 * 1024 * 1024;
        const string downloadStage = "Baixando o instalador da Microsoft…";
        ShowRuntimeProgress(downloadStage);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var client = new HttpClient();
        try
        {
            using var response = await client.GetAsync(EvergreenBootstrapper, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength;
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps || length is <= 0 or > maximumBootstrapperBytes)
                throw new InvalidDataException("Resposta inválida ao baixar o instalador do WebView2.");

            await using var upstream = await response.Content.ReadAsStreamAsync(deadline.Token);
            await using var output = new FileStream(installer, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true);
            var buffer = new byte[64 * 1024];
            long received = 0;
            var lastPercent = -1;
            int count;
            while ((count = await upstream.ReadAsync(buffer, deadline.Token)) > 0)
            {
                received += count;
                if (received > maximumBootstrapperBytes || received > length)
                    throw new InvalidDataException("Tamanho inválido do instalador do WebView2.");
                await output.WriteAsync(buffer.AsMemory(0, count), deadline.Token);
                var percent = length.HasValue ? (int)(received * 100 / length.Value) : -1;
                if (percent == lastPercent) continue;
                ShowRuntimeProgress(downloadStage, percent);
                lastPercent = percent;
            }
            if (received == 0 || length.HasValue && received != length.Value)
                throw new InvalidDataException("O download do instalador do WebView2 ficou incompleto.");
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new WebViewRuntimeInstallException("O download do instalador demorou demais. Verifique a conexão e tente novamente.", error);
        }
    }

    private static void VerifyMicrosoftInstaller(FileStream executable)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var path = Marshal.StringToHGlobalUni(executable.Name);
        var fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var trust = new WinTrustData
        {
            Size = (uint)Marshal.SizeOf<WinTrustData>(),
            UiChoice = 2, // WTD_UI_NONE
            RevocationChecks = 1, // WTD_REVOKE_WHOLECHAIN
            UnionChoice = 1, // WTD_CHOICE_FILE
            FileInfo = fileInfo,
            StateAction = 1 // WTD_STATEACTION_VERIFY
        };
        try
        {
            Marshal.StructureToPtr(new WinTrustFileInfo
            {
                Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                Path = path,
                FileHandle = executable.SafeFileHandle.DangerousGetHandle()
            }, fileInfo, false);
            var status = WinVerifyTrust(new IntPtr(-1), ref action, ref trust);
            if (status != 0)
                throw new WebViewRuntimeInstallException($"A assinatura do instalador do WebView2 não pôde ser confirmada (0x{status:X8}). Tente novamente.");

            var provider = WTHelperProvDataFromStateData(trust.StateData);
            var signerInfo = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
            var certInfo = signerInfo == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signerInfo, 0);
            var certificate = certInfo == IntPtr.Zero ? IntPtr.Zero : Marshal.PtrToStructure<WinTrustProviderCertificate>(certInfo).Certificate;
            if (certificate == IntPtr.Zero)
                throw new WebViewRuntimeInstallException("Não foi possível identificar o assinante do instalador do WebView2. Tente novamente.");
            using var signer = new X509Certificate2(certificate);
            if (!signer.GetNameInfo(X509NameType.SimpleName, false).Equals("Microsoft Corporation", StringComparison.Ordinal))
                throw new WebViewRuntimeInstallException("O instalador recebido não está assinado pela Microsoft. Tente novamente.");
        }
        finally
        {
            trust.StateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(new IntPtr(-1), ref action, ref trust);
            Marshal.FreeHGlobal(fileInfo);
            Marshal.FreeHGlobal(path);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        internal uint Size;
        internal IntPtr Path, FileHandle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        internal uint Size;
        internal IntPtr PolicyCallbackData, ClientData;
        internal uint UiChoice, RevocationChecks, UnionChoice;
        internal IntPtr FileInfo;
        internal uint StateAction;
        internal IntPtr StateData, UrlReference;
        internal uint ProviderFlags, UiContext;
        internal IntPtr SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustProviderCertificate
    {
        internal uint Size;
        internal IntPtr Certificate;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref WinTrustData data);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider, uint signer, int counterSigner, uint counterSignerIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);

    private sealed class WebViewRuntimeInstallException(string message, Exception? inner = null) : IOException(message, inner);
}
