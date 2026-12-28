using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Organessonium.Bridge;
using Organessonium.Services;
using ComTypes = System.Runtime.InteropServices.ComTypes;
using Windows.Graphics;

namespace Organessonium;

public partial class MainWindow : Window
{
    private const string LocalWebHost = "organessonium.local";
    private const int CaptionControlsWidth = 144;
    private const int CaptionControlsHeight = 48;
    private static readonly TimeSpan WebViewStartupTimeout = TimeSpan.FromSeconds(30);
    private static readonly Lazy<DirectoryInfo> WebRootDirectory = new(ResolveWebRootDirectoryCore);
    private readonly DispatcherTimer _startupNavigationTimeout = new() { Interval = WebViewStartupTimeout };
    private SettingsStore _store = null!;
    private WebMessageBridge? _bridge;
    private AppController? _controller;
    private WebView2PreviewAdapter? _previewAdapter;
    private Services.Diagnostics.DiagnosticWebView? _diagnosticWebView;
    private string? _pendingSetupError;
    private bool _pendingSetupProxy;
    private bool _draggingFiles;
    private HwndSource? _windowSource;
    private string _lastDropSignature = "";
    private long _lastDropTick;
    private string _lastSystemTheme = WindowThemeService.InitialTheme();
    private readonly Windows.UI.ViewManagement.UISettings? _windowsColors = WindowsAccentService.TryCreate();
    private string _lastSystemAccent = "";
    private bool _recoveringWebView;
    private bool _isWebViewFullscreen;
    private bool _isPreviewVisible;
    private WindowState _savedWindowState;
    private WindowStyle _savedWindowStyle;
    private ResizeMode _savedResizeMode;
    private Rect _savedWindowBounds;
    private bool _maximizeAfterRestore;
    private bool _shutdownInProgress;
    private bool _closeConfirmationPending;
    private bool _transferCloseApproved;
    private AppWindowTitleBar? _nativeTitleBar;
    private WindowChrome? _windows10Chrome;
    private bool _usesIntegratedTitleBar;
    private bool _lastCaptionMaximized;
    private int _lastTitleBarLeftInset = -1;
    private int _lastTitleBarRightInset = -1;
    private int _lastTitleBarHeight = -1;
    private RectInt32[]? _lastNativeDragRectangles;
    private readonly Dictionary<IntPtr, NativeFileDropTarget> _oleDropTargets = new();

    private const int WmDropFiles = 0x0233;
    private const uint DragQueryFileCount = 0xFFFFFFFF;
    private const int SOk = 0;
    private const int DropEffectCopy = 1;
    private const short CfHdrop = 15;

    public MainWindow() : this(null) { }

    internal async Task NotifyUnexpectedErrorAsync(Exception error)
    {
        if (NetworkRetryPolicy.IsTransient(error)) return;
        if (_shutdownInProgress || _bridge == null) return;
        try
        {
            await _bridge.CallAsync("_onNonfatalError", "Ocorreu um erro inesperado. A operação pode ter sido interrompida; tente novamente.");
        }
        catch (Exception ex) { AppLogger.Error("App.ErrorNotification", ex); }
    }

    internal MainWindow(SettingsStore? store)
    {
        _store = store!;
        InitializeComponent();
        _startupNavigationTimeout.Tick += (_, _) =>
            ShowWebViewStartupFailure(new TimeoutException("A interface não concluiu o carregamento."));
        ContentRendered += OnContentRendered;
        Closing += OnClosing;
        Activated += (_, _) => _ = RefreshSystemThemeAsync();
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        if (_windowsColors != null) _windowsColors.ColorValuesChanged += OnSystemAccentChanged;
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) =>
        {
            UpdateWindows10WorkArea();
            _ = PublishNativeTitleBarMetricsAsync();
        };
        RootHost.SizeChanged += (_, _) =>
        {
            if (_windows10Chrome != null &&
                (StartupSplash.Visibility == Visibility.Visible || WebView.Source?.AbsolutePath == "/setup.html"))
                ResetNativeTitleBarDragRegion();
        };
        StateChanged += OnHostWindowStateChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyWindowTheme(_lastSystemTheme);
        ConfigureIntegratedTitleBar(_lastSystemTheme);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateWindows10WorkArea();
            ResetNativeTitleBarDragRegion();
        }));
    }

    private async void OnContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnContentRendered;
        await StartWebViewAsync();
    }

    private async Task StartWebViewAsync()
    {
        ShowStartupSplash();
        try
        {
            _store ??= await (Application.Current is App app
                ? app.GetDesktopStoreAsync() : Task.Run(() => new SettingsStore()));
            var settings = await Task.Run(_store.Load);
            if (_shutdownInProgress) return;

            _bridge = new WebMessageBridge(WebView);
            _controller = new AppController(
                this,
                _store,
                _bridge,
                async _ => await Dispatcher.InvokeAsync(() => LoadLocalPage("index.html")),
                theme => Dispatcher.Invoke(() => ApplyWindowTheme(theme)),
                visible => Dispatcher.Invoke(() => SetStartupSplashVisible(visible)));

            ApplyWindowTheme(settings.Theme);
            await InitializeWebViewCoreAsync(settings);
            if (_shutdownInProgress) return;
            WireDropSupport();
            InstallShellDropSupport();

            ApplyWindowTheme(settings.Theme);
            if (settings.IsConfigured) _ = ConnectConfiguredAsync();
            else LoadLocalPage("setup.html");
        }
        catch (Exception ex)
        {
            ShowWebViewStartupFailure(ex);
        }
    }

    private void ApplyWindowTheme(string? theme)
    {
        WindowThemeService.Apply(this, theme);
        ApplyHostChromeColors(theme);
    }

    private void ApplyHostChromeColors(string? theme)
    {
        var dark = WindowThemeService.IsDarkTheme(theme);
        var background = new SolidColorBrush(dark ? Color.FromRgb(16, 16, 16) : Color.FromRgb(248, 248, 248));
        RootHost.Background = background;
        StartupSplash.Background = background;
        SplashOmega.Foreground = new SolidColorBrush(dark ? Color.FromRgb(166, 166, 166) : Color.FromRgb(87, 96, 106));
        StartupStatusTitle.Foreground = StartupStatusMessage.Foreground =
            new SolidColorBrush(dark ? Color.FromRgb(242, 242, 242) : Color.FromRgb(32, 33, 36));
        WebView.DefaultBackgroundColor = dark
            ? System.Drawing.Color.FromArgb(16, 16, 16)
            : System.Drawing.Color.FromArgb(248, 248, 248);
        if (_nativeTitleBar != null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            ApplyNativeTitleBarColors(_nativeTitleBar, dark);
        }
    }

    private void ConfigureIntegratedTitleBar(string? theme)
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var chrome = new WindowChrome
                {
                    GlassFrameThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(0),
                    CaptionHeight = CaptionControlsHeight,
                    UseAeroCaptionButtons = false
                };
                WindowChrome.SetWindowChrome(this, chrome);
                _windows10Chrome = chrome;
                _usesIntegratedTitleBar = true;
                StartupCaptionButtons.Visibility = Visibility.Visible;
                UpdateStartupMaximizeButton();
                return;
            }

            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || !AppWindowTitleBar.IsCustomizationSupported()) return;
            var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
            var titleBar = appWindow.TitleBar;
            ConfigureNativeTitleBar(titleBar, WindowThemeService.IsDarkTheme(theme));

            _nativeTitleBar = titleBar;
            _usesIntegratedTitleBar = true;
        }
        catch (Exception ex)
        {
            _nativeTitleBar = null;
            _usesIntegratedTitleBar = false;
            AppLogger.Debug("Window.TitleBar", "Native title bar integration unavailable: " + ex.Message);
        }
    }

    private static void ConfigureNativeTitleBar(AppWindowTitleBar titleBar, bool dark)
    {
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            titleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
            ApplyNativeTitleBarColors(titleBar, dark);
        }
    }

    private static void ApplyNativeTitleBarColors(AppWindowTitleBar titleBar, bool dark)
    {
        var transparent = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        titleBar.ButtonBackgroundColor = transparent;
        titleBar.ButtonInactiveBackgroundColor = transparent;
        titleBar.ButtonForegroundColor = dark
            ? Windows.UI.Color.FromArgb(255, 242, 242, 242)
            : Windows.UI.Color.FromArgb(255, 32, 33, 36);
        titleBar.ButtonInactiveForegroundColor = dark
            ? Windows.UI.Color.FromArgb(255, 166, 166, 166)
            : Windows.UI.Color.FromArgb(255, 95, 99, 104);
    }

    private async Task PublishNativeTitleBarMetricsAsync(bool force = false)
    {
        var bridge = _bridge;
        if (!_usesIntegratedTitleBar || bridge == null)
        {
            return;
        }

        var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var custom = _windows10Chrome != null;
        var enabled = !custom || !_isWebViewFullscreen;
        var maximized = WindowState == WindowState.Maximized;
        var leftInset = custom ? 0 : ToTitleBarDip(_nativeTitleBar!.LeftInset, dpiScale);
        var rightInset = custom ? (enabled ? CaptionControlsWidth : 0) : ToTitleBarDip(_nativeTitleBar!.RightInset, dpiScale);
        var height = custom ? CaptionControlsHeight : ToTitleBarDip(_nativeTitleBar!.Height, dpiScale);
        if (!force &&
            leftInset == _lastTitleBarLeftInset &&
            rightInset == _lastTitleBarRightInset &&
            height == _lastTitleBarHeight &&
            (!custom || maximized == _lastCaptionMaximized))
        {
            return;
        }

        _lastTitleBarLeftInset = leftInset;
        _lastTitleBarRightInset = rightInset;
        _lastTitleBarHeight = height;
        _lastCaptionMaximized = maximized;
        await bridge.CallAsync("_onNativeTitleBarMetrics", new
        {
            enabled,
            leftInset,
            rightInset,
            height
        });
        if (custom) await bridge.CallAsync("_onWindowsCaptionButtons", enabled, maximized);
    }

    private void ResetNativeTitleBarDragRegion()
    {
        if (!_usesIntegratedTitleBar || _isWebViewFullscreen)
        {
            return;
        }

        var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = _windows10Chrome != null
            ? ToTitleBarPixels(RootHost.ActualWidth - CaptionControlsWidth, dpiScale)
            : Math.Max(0, ToTitleBarPixels(ActualWidth, dpiScale) - _nativeTitleBar!.RightInset);
        var height = _windows10Chrome != null
            ? ToTitleBarPixels(CaptionControlsHeight, dpiScale) : Math.Max(0, _nativeTitleBar!.Height);
        ApplyNativeTitleBarDragRectangles(width > 0 && height > 0
            ? [new RectInt32(0, 0, width, height)]
            : Array.Empty<RectInt32>());
    }

    private void ApplyNativeTitleBarDragRectangles(RectInt32[] rectangles)
    {
        if (!_usesIntegratedTitleBar)
        {
            return;
        }

        if (_lastNativeDragRectangles != null &&
            _lastNativeDragRectangles.SequenceEqual(rectangles))
        {
            return;
        }

        _nativeTitleBar?.SetDragRectangles(rectangles);
        _lastNativeDragRectangles = rectangles;
    }

    private void SetNativeTitleBarDragRegion(JsonElement message)
    {
        if (!_usesIntegratedTitleBar || _isWebViewFullscreen ||
            !message.TryGetProperty("args", out var args) ||
            args.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var values = args.EnumerateArray().ToArray();
        if (values.Length % 4 != 0 ||
            !values.All(value => value.TryGetDouble(out _)))
        {
            return;
        }

        var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var custom = _windows10Chrome != null;
        var maximumWidth = ToTitleBarPixels(custom ? RootHost.ActualWidth - CaptionControlsWidth : ActualWidth, dpiScale);
        var captionHeight = custom ? ToTitleBarPixels(CaptionControlsHeight, dpiScale) : _nativeTitleBar!.Height;
        var maximumHeight = Math.Min(ToTitleBarPixels(ActualHeight, dpiScale), captionHeight);
        var rectangles = new List<RectInt32>(values.Length / 4);
        for (var index = 0; index < values.Length; index += 4)
        {
            var x = Math.Clamp(ToTitleBarPixels(values[index].GetDouble(), dpiScale), 0, maximumWidth);
            var y = Math.Clamp(ToTitleBarPixels(values[index + 1].GetDouble(), dpiScale), 0, maximumHeight);
            var width = Math.Clamp(ToTitleBarPixels(values[index + 2].GetDouble(), dpiScale), 0, maximumWidth - x);
            var height = Math.Clamp(ToTitleBarPixels(values[index + 3].GetDouble(), dpiScale), 0, maximumHeight - y);
            if (width > 0 && height > 0)
            {
                rectangles.Add(new RectInt32(x, y, width, height));
            }
        }

        ApplyNativeTitleBarDragRectangles(rectangles.ToArray());
    }

    private void OnStartupCaptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string command }) RunCaptionCommand(command);
    }

    private void RunCaptionCommand(string? command)
    {
        if (_windows10Chrome == null || _isWebViewFullscreen || _shutdownInProgress) return;
        switch (command)
        {
            case "minimize":
                SystemCommands.MinimizeWindow(this);
                break;
            case "maximize":
                if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                else SystemCommands.MaximizeWindow(this);
                break;
            case "close":
                SystemCommands.CloseWindow(this);
                break;
        }
    }

    private void UpdateStartupMaximizeButton()
    {
        var maximized = WindowState == WindowState.Maximized;
        var action = maximized ? "Restaurar" : "Maximizar";
        StartupMaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        StartupMaximizeButton.ToolTip = action;
        AutomationProperties.SetName(StartupMaximizeButton, action);
    }

    private void UpdateWindows10WorkArea()
    {
        if (_windows10Chrome == null || _shutdownInProgress) return;
        var margin = new Thickness(0);
        if (!_isWebViewFullscreen && WindowState == WindowState.Maximized && PresentationSource.FromVisual(this) != null)
        {
            // The maximized Win32 frame can extend beyond the monitor's work area.
            var handle = new WindowInteropHelper(this).Handle;
            var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            var start = PointFromScreen(new Point(area.Left, area.Top));
            var end = PointFromScreen(new Point(area.Right, area.Bottom));
            margin = new Thickness(Math.Max(0, start.X), Math.Max(0, start.Y),
                Math.Max(0, ActualWidth - end.X), Math.Max(0, ActualHeight - end.Y));
        }
        if (RootHost.Margin != margin) RootHost.Margin = margin;
    }

    private void HandleWindowsCaptionMessage(JsonElement args)
    {
        var command = args[0].GetString();
        if (args.GetArrayLength() == 1)
        {
            RunCaptionCommand(command);
            return;
        }
        if (_windows10Chrome == null || _isWebViewFullscreen || _shutdownInProgress ||
            args.GetArrayLength() != 3 || !args[1].TryGetDouble(out var x) || !args[2].TryGetDouble(out var y)) return;

        // The WebView only hands window gestures over from the empty caption area.
        var dpi = VisualTreeHelper.GetDpi(RootHost);
        var pixelX = x * dpi.DpiScaleX;
        var pixelY = y * dpi.DpiScaleY;
        if (_lastNativeDragRectangles?.Any(rect => pixelX >= rect.X && pixelY >= rect.Y &&
            pixelX < rect.X + rect.Width && pixelY < rect.Y + rect.Height) != true) return;
        if (command == "maximize")
        {
            RunCaptionCommand(command);
            return;
        }

        const int htCaption = 2;
        const uint wmNcLeftButtonDown = 0x00A1, wmNcRightButtonUp = 0x00A5;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        if (command == "menu")
        {
            var point = RootHost.PointToScreen(new Point(x, y));
            PostCaptionMessage(handle, wmNcRightButtonUp, htCaption, (int)point.X, (int)point.Y);
        }
        else if (command == "drag")
        {
            var primaryMouseButton = System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01;
            if ((GetAsyncKeyState(primaryMouseButton) & 0x8000) == 0) return;
            var point = System.Windows.Forms.Cursor.Position;
            ReleaseCapture();
            PostCaptionMessage(handle, wmNcLeftButtonDown, htCaption, point.X, point.Y);
        }
    }

    private static void PostCaptionMessage(IntPtr handle, uint message, int hitTest, int x, int y)
    {
        // Non-client mouse messages pack both signed screen coordinates in LPARAM.
        var position = new IntPtr((x & 0xffff) | ((y & 0xffff) << 16));
        PostMessage(handle, message, new IntPtr(hitTest), position);
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    private static int ToTitleBarDip(int pixels, double dpiScale)
    {
        return Math.Max(0, (int)Math.Round(pixels / Math.Max(1, dpiScale), MidpointRounding.AwayFromZero));
    }

    private static int ToTitleBarPixels(double dips, double dpiScale)
    {
        return Math.Max(0, (int)Math.Round(dips * Math.Max(1, dpiScale), MidpointRounding.AwayFromZero));
    }

    private void SetStartupSplashVisible(bool visible)
    {
        if (!visible) _startupNavigationTimeout.Stop();
        if (_windows10Chrome != null) _windows10Chrome.CaptionHeight = visible ? CaptionControlsHeight : 0;
        StartupSplash.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        WebView.Visibility = visible ? Visibility.Hidden : Visibility.Visible;
    }

    private void ShowStartupSplash()
    {
        _startupNavigationTimeout.Stop();
        StartupStatusPanel.Visibility = Visibility.Collapsed;
        SplashOmega.Visibility = Visibility.Visible;
        SetStartupSplashVisible(true);
    }

    private void ShowWebViewStartupFailure(Exception error)
    {
        if (_shutdownInProgress) return;
        AppLogger.Error("WebView.Startup", error);
        _startupNavigationTimeout.Stop();
        var runtimeFailed = error is WebView2RuntimeNotFoundException or WebViewRuntimeInstallException;
        StartupStatusTitle.Text = runtimeFailed ? "Não foi possível instalar o WebView2" : "Não foi possível carregar a interface";
        StartupStatusMessage.Text = error is WebViewRuntimeInstallException installation
            ? installation.Message
            : "Clique em Tentar novamente para recarregar a interface.";
        StartupStatusProgress.Visibility = Visibility.Collapsed;
        RetryWebViewButton.Visibility = Visibility.Visible;
        SplashOmega.Visibility = Visibility.Collapsed;
        StartupStatusPanel.Visibility = Visibility.Visible;
        SetStartupSplashVisible(true);
        ResetNativeTitleBarDragRegion();
        RetryWebViewButton.Focus();
    }

    private async void OnRetryWebView(object sender, RoutedEventArgs e)
    {
        if (_controller == null) await StartWebViewAsync();
        else await RecoverWebViewAsync();
    }

    private async Task InitializeWebViewCoreAsync(Models.AppSettings settings)
    {
        using var startup = Services.Diagnostics.DevelopmentDiagnostics.Begin("startup", "startup.webview");
        var options = new CoreWebView2EnvironmentOptions();
        if (settings.HardwareAcceleration == false)
        {
            options.AdditionalBrowserArguments = "--disable-gpu --disable-gpu-compositing";
        }

        var environment = await CreateWebViewEnvironmentAsync(options);
        if (_shutdownInProgress) return;
        await WebView.EnsureCoreWebView2Async(environment).WaitAsync(WebViewStartupTimeout);
        if (_shutdownInProgress) return;
        environment.ProcessInfosChanged += (_, _) => AppMemoryBudget.RegisterWebViewProcesses(
            environment.GetProcessInfos().Select(info => info.ProcessId));
        AppMemoryBudget.RegisterWebViewProcesses(environment.GetProcessInfos().Select(info => info.ProcessId));
        WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            LocalWebHost,
            ResolveWebRootDirectory().FullName,
            CoreWebView2HostResourceAccessKind.Allow);
        WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        WebView.CoreWebView2.Settings.HiddenPdfToolbarItems = CoreWebView2PdfToolbarItems.Save | CoreWebView2PdfToolbarItems.SaveAs;
#if DEBUG
        WebView.CoreWebView2.Settings.AreDevToolsEnabled = true;
#else
        WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif
        WebView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
        WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        WebView.CoreWebView2.NavigationStarting += OnNavigationStarting;
        WebView.CoreWebView2.FrameNavigationStarting += OnFrameNavigationStarting;
        WebView.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
        WebView.CoreWebView2.DownloadStarting += OnDownloadStarting;
        WebView.CoreWebView2.PermissionRequested += OnPermissionRequested;
        WebView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
        WebView.CoreWebView2.ProcessFailed += OnWebViewProcessFailed;
        WebView.CoreWebView2.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
        _diagnosticWebView = await Services.Diagnostics.DiagnosticWebView.AttachAsync(WebView.CoreWebView2);
        _previewAdapter = new WebView2PreviewAdapter(WebView.CoreWebView2, _controller!.PreviewResources);
        _previewAdapter.Attach();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_shutdownInProgress || _closeConfirmationPending)
        {
            e.Cancel = true;
            return;
        }

        if (Application.Current is not App { Exiting: true } && (_isWebViewFullscreen || _isPreviewVisible))
        {
            e.Cancel = true;
            _isPreviewVisible = false;
            SetWebViewFullscreen(false);
            if (_bridge != null) await _bridge.CallAsync("_closePreviewFromHost");
            return;
        }
        if (!_transferCloseApproved && _controller?.HasTransfersInProgress == true)
        {
            e.Cancel = true;
            _closeConfirmationPending = true;
            bool approved;
            try { approved = await _controller.ConfirmCloseAsync(Application.Current is App { KeepBackgroundOnClose: true }); }
            finally { _closeConfirmationPending = false; }
            if (!approved) return;
        }
        _transferCloseApproved = false;
        if (Application.Current is App backgroundApp && backgroundApp.KeepBackgroundOnClose)
        {
            e.Cancel = true;
            Hide();
            backgroundApp.WindowHidden(this);
            return;
        }

        e.Cancel = true;
        _shutdownInProgress = true;
        _webViewRuntimeLifetime.Cancel();
        _startupNavigationTimeout.Stop();
        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        if (_windowsColors != null) _windowsColors.ColorValuesChanged -= OnSystemAccentChanged;
        RemoveShellDropSupport();
        try
        {
            _previewAdapter?.Dispose();
            if (_controller != null)
            {
                await _controller.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("App.Shutdown", ex);
        }
        finally
        {
            _diagnosticWebView?.Dispose();
            _diagnosticWebView = null;
            WebView.Dispose();
            Closing -= OnClosing;
            Close();
            if (Application.Current is App desktopApp) desktopApp.WindowReleased(this);
        }
    }

    internal async Task<bool> ConfirmExitDesktopAsync()
    {
        if (_controller?.HasTransfersInProgress != true) return true;
        if (!IsVisible) { Show(); Activate(); }
        _closeConfirmationPending = true;
        try { return _transferCloseApproved = await _controller.ConfirmCloseAsync(false); }
        finally { _closeConfirmationPending = false; }
    }

    private async void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_shutdownInProgress) return;
        var view = WebView;
        if (_bridge == null)
        {
            SetStartupSplashVisible(false);
            return;
        }

        if (!e.IsSuccess)
        {
            if (StartupSplash.IsVisible && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                ShowWebViewStartupFailure(new InvalidOperationException($"Falha ao abrir a interface ({e.WebErrorStatus})."));
            return;
        }
        if (!WebMessagePolicy.IsLocalDocument(WebView.CoreWebView2?.Source))
        {
            return;
        }

        try
        {
            RefreshShellDropTargets();
            await _bridge.SetSystemPreferencesAsync(WindowThemeService.InitialTheme());
            await _bridge.SetSettingsAsync(_store.Load());
            await PublishNativeTitleBarMetricsAsync(force: true);
            await _bridge.NotifyReadyAsync();
            if (_pendingSetupError != null)
            {
                var error = _pendingSetupError;
                _pendingSetupError = null;
                await _bridge.CallAsync("_onSetupError", error, _pendingSetupProxy);
                _pendingSetupProxy = false;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("WebView.NavigationCompleted", ex);
        }
        finally
        {
            await Task.Delay(50);
            if (!_shutdownInProgress && ReferenceEquals(view, WebView) && StartupStatusPanel.Visibility != Visibility.Visible)
                SetStartupSplashVisible(false);
        }
    }
    private void OnWebViewProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_shutdownInProgress) return;
        AppLogger.Error(
            "WebView.ProcessFailed",
            new InvalidOperationException("WebView2 process failed: " + e.ProcessFailedKind));
        // Chromium restarts these processes itself; recreating the control loses the user's session.
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.GpuProcessExited or CoreWebView2ProcessFailedKind.UtilityProcessExited)
            return;
        Dispatcher.BeginInvoke(new Action(() => _ = RecoverWebViewAsync()));
    }

    private void OnContainsFullScreenElementChanged(object? sender, object e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        SetWebViewFullscreen(WebView.CoreWebView2?.ContainsFullScreenElement == true);
    }

    public void SetBridgeFullscreen(bool enabled)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => SetBridgeFullscreen(enabled));
            return;
        }

        SetWebViewFullscreen(enabled);
    }
    private void SetWebViewFullscreen(bool enabled)
    {
        if (enabled == _isWebViewFullscreen)
        {
            return;
        }

        if (enabled)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var monitor = System.Windows.Forms.Screen.FromHandle(handle).Bounds;
            _savedWindowState = WindowState;
            _savedWindowStyle = WindowStyle;
            _savedResizeMode = ResizeMode;
            _savedWindowBounds = RestoreBounds;

            _isWebViewFullscreen = true;
            UpdateWindows10WorkArea();
            ApplyNativeTitleBarDragRectangles([]);
            if (_nativeTitleBar != null) _nativeTitleBar.ExtendsContentIntoTitleBar = false;
            if (_windows10Chrome != null) WindowChrome.SetWindowChrome(this, null);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanMinimize;
            const uint frameChanged = 0x20, noZOrder = 0x04, noActivate = 0x10;
            if (!SetWindowPos(handle, IntPtr.Zero, monitor.X, monitor.Y, monitor.Width, monitor.Height,
                frameChanged | noZOrder | noActivate))
            {
                SetWebViewFullscreen(false);
                _ = _bridge?.CallAsync("_onHostFullscreenEnded");
            }
            if (_windows10Chrome != null) _ = PublishNativeTitleBarMetricsAsync(force: true);
            return;
        }

        var minimized = WindowState == WindowState.Minimized;
        _isWebViewFullscreen = false;
        WindowStyle = _savedWindowStyle;
        ResizeMode = _savedResizeMode;
        if (_windows10Chrome != null) WindowChrome.SetWindowChrome(this, _windows10Chrome);
        if (_nativeTitleBar != null) _nativeTitleBar.ExtendsContentIntoTitleBar = true;
        if (!_savedWindowBounds.IsEmpty)
        {
            Left = _savedWindowBounds.Left;
            Top = _savedWindowBounds.Top;
            Width = _savedWindowBounds.Width;
            Height = _savedWindowBounds.Height;
        }
        if (minimized) _maximizeAfterRestore = _savedWindowState == WindowState.Maximized;
        else WindowState = _savedWindowState;
        _ = PublishNativeTitleBarMetricsAsync(force: true);
    }

    private void OnHostWindowStateChanged(object? sender, EventArgs e)
    {
        if (_isWebViewFullscreen && WindowState == WindowState.Minimized)
        {
            SetWebViewFullscreen(false);
            _ = _bridge?.CallAsync("_onHostFullscreenEnded");
        }
        else if (_maximizeAfterRestore && WindowState != WindowState.Minimized)
        {
            _maximizeAfterRestore = false;
            WindowState = WindowState.Maximized;
        }
        if (_windows10Chrome != null)
        {
            UpdateWindows10WorkArea();
            UpdateStartupMaximizeButton();
        }
        _ = PublishNativeTitleBarMetricsAsync();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    private async Task RecoverWebViewAsync()
    {
        if (!Dispatcher.CheckAccess())
        {
            await await Dispatcher.InvokeAsync(RecoverWebViewAsync);
            return;
        }

        if (_recoveringWebView || _shutdownInProgress || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        _recoveringWebView = true;
        ShowStartupSplash();
        try
        {
            var oldWebView = WebView;
            _previewAdapter?.Dispose();
            UnwireCoreWebView(oldWebView);
            UnwireWebViewDropSupport(oldWebView);
            UninstallWebViewShellDropSupport(oldWebView);
            RootHost.Children.Remove(oldWebView);
            if (oldWebView is IDisposable disposable)
            {
                disposable.Dispose();
            }

            WebView = new WebView2 { Visibility = Visibility.Hidden };
            RootHost.Children.Add(WebView);
            _bridge = new WebMessageBridge(WebView);
            _controller?.AttachBridge(_bridge);

            var settings = _store.Load();
            ApplyWindowTheme(settings.Theme);
            await InitializeWebViewCoreAsync(settings);
            if (_shutdownInProgress) return;
            if (_windowSource == null)
            {
                WireDropSupport();
                InstallShellDropSupport();
            }
            else
            {
                WireWebViewDropSupport(WebView);
                InstallWebViewShellDropSupport(WebView);
            }
            ApplyWindowTheme(settings.Theme);
            if (settings.IsConfigured)
            {
                if (_controller?.HasSession == true)
                {
                    LoadLocalPage("index.html");
                }
                else
                {
                    _ = ConnectConfiguredAsync();
                }
            }
            else
            {
                LoadLocalPage("setup.html");
            }
        }
        catch (Exception ex)
        {
            ShowWebViewStartupFailure(ex);
        }
        finally
        {
            _recoveringWebView = false;
        }
    }

    private void UnwireCoreWebView(WebView2 webView)
    {
        _diagnosticWebView?.Dispose();
        _diagnosticWebView = null;
        try
        {
            if (webView.CoreWebView2 == null)
            {
                return;
            }

            webView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
            webView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
            webView.CoreWebView2.FrameNavigationStarting -= OnFrameNavigationStarting;
            webView.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
            webView.CoreWebView2.DownloadStarting -= OnDownloadStarting;
            webView.CoreWebView2.PermissionRequested -= OnPermissionRequested;
            webView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            webView.CoreWebView2.ProcessFailed -= OnWebViewProcessFailed;
            webView.CoreWebView2.ContainsFullScreenElementChanged -= OnContainsFullScreenElementChanged;
            SetWebViewFullscreen(false);
        }
        catch
        {
            // A crashed WebView2 can throw while exposing CoreWebView2.
        }
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(() => _ = RefreshSystemThemeAsync()));
    }

    private async Task RefreshSystemThemeAsync(bool force = false)
    {
        var current = WindowThemeService.InitialTheme();
        var accent = WindowsAccentService.Read(_windowsColors);
        if (!force && string.Equals(current, _lastSystemTheme, StringComparison.OrdinalIgnoreCase) &&
            accent == _lastSystemAccent)
        {
            return;
        }

        _lastSystemTheme = current;
        _lastSystemAccent = accent;
        if (_store == null)
        {
            ApplyWindowTheme(current);
            return;
        }

        var settings = _store.Load();
        if (string.Equals(settings.Theme, "system", StringComparison.OrdinalIgnoreCase))
        {
            ApplyWindowTheme("system");
        }

        if (_bridge != null)
        {
            await _bridge.SetSystemPreferencesAsync(current, accent);
            await _bridge.CallAsync("_onSystemThemeChanged", current);
            await _bridge.CallAsync("_onSystemAccentChanged", accent);
        }
    }

    private void OnSystemAccentChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshSystemThemeAsync()));
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_controller == null)
        {
            return;
        }

        var json = e.WebMessageAsJson;
        if (!WebMessagePolicy.TryValidate(json, out var method, out var error))
        {
            AppLogger.Info("WebMessage.Rejected", error);
            return;
        }

        if (!WebMessagePolicy.IsTrustedSource(e.Source, WebView.CoreWebView2?.Source))
        {
            AppLogger.Info("WebMessage.OriginRejected", method);
            return;
        }

        if (TryHandleHostMessage(json, method))
        {
            return;
        }

        await _controller.HandleJsonMessageAsync(json);
    }

    private bool TryHandleHostMessage(string json, string method)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            switch (method)
            {
                case "developmentDiagnostic":
                    return true;
                case "retryStartupConnect":
                    RetryStartupConnect();
                    return true;
                case "openSetup":
                    OpenStartupSetup();
                    return true;
                case "setTitleBarDragRegion":
                    SetNativeTitleBarDragRegion(document.RootElement);
                    return true;
                case "windowsCaptionCommand":
                    HandleWindowsCaptionMessage(document.RootElement.GetProperty("args"));
                    return true;
                case "setPreviewVisible":
                    if (document.RootElement.TryGetProperty("args", out var previewArgs) &&
                        previewArgs.ValueKind == JsonValueKind.Array &&
                        previewArgs.GetArrayLength() > 0)
                    {
                        _isPreviewVisible = previewArgs[0].ValueKind == JsonValueKind.True;
                    }
                    return true;
                case "openExternalLink":
                    if (document.RootElement.TryGetProperty("args", out var linkArgs) &&
                        linkArgs.ValueKind == JsonValueKind.Array &&
                        linkArgs.GetArrayLength() > 0 &&
                        linkArgs[0].ValueKind == JsonValueKind.String)
                    {
                        OpenExternalLink(linkArgs[0].GetString());
                    }
                    return true;
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (WebMessagePolicy.IsLocalDocument(e.Uri))
        {
            _controller?.DisableWorkspaceFileInput();
            return;
        }

        e.Cancel = true;
        if (e.IsUserInitiated)
        {
            OpenExternalLink(e.Uri);
        }
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        e.Cancel = _controller?.PreviewResources.IsPdfResource(e.Uri) != true;
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (e.IsUserInitiated)
        {
            OpenExternalLink(e.Uri);
        }
    }

    private (string Url, DateTimeOffset Expires)? _videoFrameDownload;

    internal bool AuthorizeVideoFrameDownload(string url)
    {
        const string prefix = "blob:https://organessonium.local/";
        if (!WebMessagePolicy.IsLocalDocument(WebView.Source?.AbsoluteUri) || !url.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(url[prefix.Length..], "D", out _)) return false;
        _videoFrameDownload = (url, DateTimeOffset.UtcNow.AddSeconds(10));
        return true;
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_videoFrameDownload is not { } frame || frame.Expires < DateTimeOffset.UtcNow ||
            frame.Url != e.DownloadOperation.Uri || e.DownloadOperation.MimeType != "image/png")
        {
            e.Cancel = true;
            return;
        }
        _videoFrameDownload = null;
        e.Handled = true;
        var deferral = e.GetDeferral();
        _ = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "Quadro.png", DefaultExt = ".png", Filter = "Imagem PNG (*.png)|*.png" };
                if (dialog.ShowDialog(this) == true) e.ResultFilePath = dialog.FileName;
                else e.Cancel = true;
            }
            finally { deferral.Complete(); }
        });
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        var setupClipboard = e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.IsUserInitiated &&
            Uri.TryCreate(e.Uri, UriKind.Absolute, out var origin) && origin.Scheme == Uri.UriSchemeHttps &&
            origin.Host == LocalWebHost && origin.IsDefaultPort && string.IsNullOrEmpty(origin.UserInfo) &&
            Uri.TryCreate(WebView.CoreWebView2?.Source, UriKind.Absolute, out var source) &&
            WebMessagePolicy.IsLocalDocument(source) && source.AbsolutePath == "/setup.html";
        e.State = setupClipboard ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        e.SavesInProfile = false;
        e.Handled = true;
    }

    private void OpenExternalLink(string? url)
    {
        if (!ExternalLinkPolicy.TryNormalize(url, out var normalized))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Error("ExternalLink.Open", ex);
        }
    }

    private void RetryStartupConnect()
    {
        var settings = _store.Load();
        ApplyWindowTheme(settings.Theme);
        if (!settings.IsConfigured)
        {
            OpenStartupSetup();
            return;
        }

        SetStartupSplashVisible(true);
        _ = ConnectConfiguredAsync();
    }

    private void OpenStartupSetup()
    {
        _pendingSetupError = null;
        _pendingSetupProxy = false;
        SetStartupSplashVisible(true);
        LoadLocalPage("setup.html");
    }

    internal Task ClearAccountBrowserDataAsync() => Dispatcher.InvokeAsync(async () =>
    {
        if (WebView.CoreWebView2 != null)
            await WebView.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
    }).Task.Unwrap();
    private async Task ConnectConfiguredAsync()
    {
        if (_controller == null || _bridge == null)
        {
            return;
        }

        var settings = _store.Load();
        NetworkConfig.Current.Apply(settings.Proxy);
        var session = new DiscordSession();
        try
        {
            await _bridge.CallAsync("_onStartupStatus", "Conectando ao bot...");
            await session.ConnectAsync(settings);
            _controller.SetSession(session);
            await _bridge.CallAsync("_onStartupStatus", "Bot conectado. Abrindo Organessônium...");
            await Dispatcher.InvokeAsync(() => LoadLocalPage("index.html"));
        }
        catch (Exception ex)
        {
            AppLogger.Error("ConnectConfigured", ex);
            await session.DisposeAsync();
            var message = ResolveConnectError(ex);
            var kind = ConnectionErrorClassifier.Classify(ex).Kind;
            if (kind is ConnectionErrorKind.InvalidToken or ConnectionErrorKind.InvalidChannelConfiguration)
            {
                _pendingSetupProxy = false;
                if (kind == ConnectionErrorKind.InvalidToken) settings.BotToken = "";
                _store.Save(settings);
                _pendingSetupError = message;
                await Dispatcher.InvokeAsync(() => LoadLocalPage("setup.html"));
            }
            else
            {
                _pendingSetupError = message;
                _pendingSetupProxy = true;
                await Dispatcher.InvokeAsync(() => LoadLocalPage("setup.html"));
            }
        }
    }

    private void LoadLocalPage(string fileName)
    {
        var safeName = fileName.Replace('\\', '/').TrimStart('/');
        var localFile = Path.Combine(ResolveWebRootDirectory().FullName, safeName.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(localFile))
        {
            throw new FileNotFoundException("Arquivo web não encontrado.", localFile);
        }

        if (_windows10Chrome != null && safeName == "setup.html") ResetNativeTitleBarDragRegion();
        WebView.CoreWebView2.Navigate($"https://{LocalWebHost}/{safeName}");
        if (StartupSplash.IsVisible)
        {
            _startupNavigationTimeout.Stop();
            _startupNavigationTimeout.Start();
        }
    }

    private static DirectoryInfo ResolveWebRootDirectory()
    {
        return WebRootDirectory.Value;
    }

    private static DirectoryInfo ResolveWebRootDirectoryCore()
    {
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "web")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "web")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "web")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "web")),
            Path.Combine(AppContext.BaseDirectory, "web")
        };

        foreach (var path in candidates)
        {
            if (File.Exists(Path.Combine(path, "index.html")) && File.Exists(Path.Combine(path, "setup.html")))
            {
                return new DirectoryInfo(path);
            }
        }

        return ExtractEmbeddedWebRoot();
    }

    internal static DirectoryInfo ExtractEmbeddedWebRoot(string? target = null)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resources = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("web/", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (resources.Count == 0)
        {
            throw new DirectoryNotFoundException("Arquivos web embutidos não encontrados.");
        }

        target ??= Path.Combine(
            Path.GetTempPath(),
            "Organessonium",
            "web-" + assembly.ManifestModule.ModuleVersionId.ToString("N"));
        var targetDir = Directory.CreateDirectory(target);
        var marker = Path.Combine(targetDir.FullName, ".extract-complete");
        if (File.Exists(marker))
        {
            return targetDir;
        }

        foreach (var file in targetDir.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            try { file.Delete(); } catch { }
        }

        foreach (var dir in targetDir.EnumerateDirectories("*", SearchOption.AllDirectories).OrderByDescending(dir => dir.FullName.Length))
        {
            try { dir.Delete(true); } catch { }
        }

        foreach (var resource in resources)
        {
            var relative = resource["web/".Length..].Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relative))
            {
                continue;
            }

            var output = Path.Combine(targetDir.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(output) ?? targetDir.FullName);
            using var input = assembly.GetManifestResourceStream(resource);
            if (input == null)
            {
                continue;
            }

            using var outputStream = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.Read);
            input.CopyTo(outputStream);
        }

        File.WriteAllText(marker, DateTimeOffset.UtcNow.ToString("O"));
        return targetDir;
    }

    private void WireDropSupport()
    {
        AllowDrop = true;
        RootHost.AllowDrop = true;

        PreviewDragOver += OnHostPreviewDragOver;
        PreviewDragLeave += OnHostPreviewDragLeave;
        PreviewDrop += OnHostPreviewDrop;
        RootHost.PreviewDragOver += OnHostPreviewDragOver;
        RootHost.PreviewDragLeave += OnHostPreviewDragLeave;
        RootHost.PreviewDrop += OnHostPreviewDrop;

        WireWebViewDropSupport(WebView);
    }

    private void WireWebViewDropSupport(WebView2 webView)
    {
        webView.AllowDrop = true;

        try
        {
            webView.AllowExternalDrop = false;
        }
        catch
        {
            // Older WebView2 runtimes may not expose this path consistently.
        }

        webView.PreviewDragOver += OnHostPreviewDragOver;
        webView.PreviewDragLeave += OnHostPreviewDragLeave;
        webView.PreviewDrop += OnHostPreviewDrop;
    }

    private void UnwireWebViewDropSupport(WebView2 webView)
    {
        webView.PreviewDragOver -= OnHostPreviewDragOver;
        webView.PreviewDragLeave -= OnHostPreviewDragLeave;
        webView.PreviewDrop -= OnHostPreviewDrop;
    }

    private void RefreshShellDropTargets()
    {
        if (_windowSource is { Handle: var windowHandle } && windowHandle != IntPtr.Zero)
        {
            DragAcceptFiles(windowHandle, true);
            RegisterOleDropTarget(windowHandle);
            RegisterChildDropTargets(windowHandle);
        }

        if (WebView.Handle != IntPtr.Zero)
        {
            DragAcceptFiles(WebView.Handle, true);
            RegisterOleDropTarget(WebView.Handle);
            RegisterChildDropTargets(WebView.Handle);
        }
    }

    private void OnHostPreviewDragOver(object sender, DragEventArgs e)
    {
        if (!HasDropPaths(e.Data))
        {
            return;
        }

        e.Handled = true;
        if (_controller?.CanAcceptWorkspaceFiles != true)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Copy;
        if (!_draggingFiles)
        {
            _draggingFiles = true;
            _ = _bridge?.CallAsync("_onDragOver");
        }
    }

    private void OnHostPreviewDragLeave(object sender, DragEventArgs e)
    {
        if (!_draggingFiles)
        {
            return;
        }

        _draggingFiles = false;
        _ = _bridge?.CallAsync("_onDragLeave");
    }

    private void OnHostPreviewDrop(object sender, DragEventArgs e)
    {
        if (!HasDropPaths(e.Data))
        {
            return;
        }

        e.Handled = true;
        _draggingFiles = false;
        _ = _bridge?.CallAsync("_onDragLeave");
        if (_controller?.CanAcceptWorkspaceFiles != true)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Copy;

        var files = ExtractDropPaths(e.Data);
        if (files.Count > 0)
        {
            StartDroppedUpload(files);
        }
    }

    private void InstallShellDropSupport()
    {
        _windowSource = PresentationSource.FromVisual(this) as HwndSource;
        if (_windowSource != null)
        {
            _windowSource.AddHook(OnShellDropMessage);
            DragAcceptFiles(_windowSource.Handle, true);
            RegisterOleDropTarget(_windowSource.Handle);
            RegisterChildDropTargets(_windowSource.Handle);
        }

        InstallWebViewShellDropSupport(WebView);
    }

    private void InstallWebViewShellDropSupport(WebView2 webView)
    {
        webView.MessageHook += OnShellDropMessage;
        if (webView.Handle != IntPtr.Zero)
        {
            DragAcceptFiles(webView.Handle, true);
            RegisterOleDropTarget(webView.Handle);
            RegisterChildDropTargets(webView.Handle);
        }
    }

    private void UninstallWebViewShellDropSupport(WebView2 webView)
    {
        webView.MessageHook -= OnShellDropMessage;
        if (webView.Handle != IntPtr.Zero)
        {
            DragAcceptFiles(webView.Handle, false);
            UnregisterOleDropTarget(webView.Handle);
        }
    }

    private void RemoveShellDropSupport()
    {
        if (_windowSource != null)
        {
            DragAcceptFiles(_windowSource.Handle, false);
            UnregisterOleDropTarget(_windowSource.Handle);
            _windowSource.RemoveHook(OnShellDropMessage);
            _windowSource = null;
        }

        UninstallWebViewShellDropSupport(WebView);
        foreach (var handle in _oleDropTargets.Keys.ToArray())
        {
            UnregisterOleDropTarget(handle);
        }
    }

    private IntPtr OnShellDropMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmDropFiles)
        {
            return IntPtr.Zero;
        }

        var paths = QueryDroppedFiles(wParam);
        DragFinish(wParam);
        handled = true;
        _draggingFiles = false;
        _ = _bridge?.CallAsync("_onDragLeave");
        StartDroppedUpload(paths);
        return IntPtr.Zero;
    }

    private void StartDroppedUpload(IReadOnlyList<string> paths)
    {
        if (_controller?.CanAcceptWorkspaceFiles != true || paths.Count == 0)
        {
            return;
        }

        var signature = string.Join("|", paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        var now = Environment.TickCount64;
        if (signature == _lastDropSignature && now - _lastDropTick < 1200)
        {
            return;
        }

        _lastDropSignature = signature;
        _lastDropTick = now;
        _ = _controller.UploadDroppedPathsAsync(paths);
    }

    private void RegisterOleDropTarget(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _oleDropTargets.ContainsKey(hwnd))
        {
            return;
        }

        try
        {
            var target = new NativeFileDropTarget(
                () => _controller?.CanAcceptWorkspaceFiles == true,
                paths => Dispatcher.BeginInvoke(new Action(() => StartDroppedUpload(paths))),
                active => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _draggingFiles = active;
                    _ = _bridge?.CallAsync(active ? "_onDragOver" : "_onDragLeave");
                })));
            var hr = RegisterDragDrop(hwnd, target);
            if (hr != SOk)
            {
                RevokeDragDrop(hwnd);
                hr = RegisterDragDrop(hwnd, target);
            }

            if (hr == SOk)
            {
                _oleDropTargets[hwnd] = target;
            }
            else
            {
                AppLogger.Info("DragDrop.RegisterOle", "RegisterDragDrop failed 0x" + hr.ToString("X") + " for " + hwnd.ToString("X"));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("DragDrop.RegisterOle", ex, hwnd.ToString("X"));
        }
    }

    private void UnregisterOleDropTarget(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !_oleDropTargets.Remove(hwnd))
        {
            return;
        }

        try
        {
            RevokeDragDrop(hwnd);
        }
        catch
        {
            // Best-effort cleanup for windows that may already be gone.
        }
    }

    private static bool HasDropPaths(IDataObject data)
    {
        return data.GetDataPresent(DataFormats.FileDrop) ||
               data.GetDataPresent("FileNameW") ||
               data.GetDataPresent("FileName");
    }

    private static List<string> ExtractDropPaths(IDataObject data)
    {
        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return files.Where(File.Exists).Concat(files.Where(Directory.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        foreach (var format in new[] { "FileNameW", "FileName" })
        {
            if (data.GetData(format) is string[] names)
            {
                return names.Where(path => File.Exists(path) || Directory.Exists(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }

            if (data.GetData(format) is string name && (File.Exists(name) || Directory.Exists(name)))
            {
                return [name];
            }
        }

        return [];
    }

    private static List<string> QueryDroppedFiles(IntPtr dropHandle)
    {
        var count = DragQueryFile(dropHandle, DragQueryFileCount, null, 0);
        var files = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            var length = DragQueryFile(dropHandle, i, null, 0);
            if (length == 0)
            {
                continue;
            }

            var buffer = new StringBuilder((int)length + 1);
            DragQueryFile(dropHandle, i, buffer, buffer.Capacity);
            var path = buffer.ToString();
            if (File.Exists(path) || Directory.Exists(path))
            {
                files.Add(path);
            }
        }

        return files;
    }

    private static List<string> ExtractOleDropPaths(ComTypes.IDataObject dataObject)
    {
        var format = new ComTypes.FORMATETC
        {
            cfFormat = CfHdrop,
            dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = ComTypes.TYMED.TYMED_HGLOBAL
        };

        try
        {
            dataObject.GetData(ref format, out var medium);
            try
            {
                return medium.unionmember != IntPtr.Zero ? QueryDroppedFiles(medium.unionmember) : [];
            }
            finally
            {
                ReleaseStgMedium(ref medium);
            }
        }
        catch
        {
            return [];
        }
    }

    private void RegisterChildDropTargets(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        EnumChildWindows(hwnd, (child, _) =>
        {
            DragAcceptFiles(child, true);
            RegisterOleDropTarget(child);
            return true;
        }, IntPtr.Zero);
    }

    private static bool IsAuthError(Exception ex)
    {
        return ConnectionErrorClassifier.Classify(ex).Kind == ConnectionErrorKind.InvalidToken;
    }

    private static string ResolveConnectError(Exception ex)
    {
        return ConnectionErrorClassifier.Classify(ex).Message;
    }

    private static string NetworkErrorHtml(string message, string? theme)
    {
        var dark = WindowThemeService.IsDarkTheme(theme);
        var background = dark ? "#101010" : "#F8F8F8";
        var card = dark ? "#171717" : "#FFFFFF";
        var border = dark ? "#2B2B2B" : "#D8DEE4";
        var text = dark ? "#E8EAED" : "#1F2328";
        var muted = dark ? "#B8B8B8" : "#57606A";
        var codeBackground = dark ? "#101010" : "#F6F8FA";
        var button = dark ? "#2F2F2F" : "#F6F8FA";
        var buttonHover = dark ? "#3A3A3A" : "#EAEFF4";
        var safe = message.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        return $$$"""
            <!DOCTYPE html><html><head><meta charset="UTF-8"><style>
            *{margin:0;padding:0;box-sizing:border-box;font-family:'Segoe UI',sans-serif}
            body{background:{{{background}}};color:{{{text}}};min-height:100vh;display:flex;align-items:center;justify-content:center;padding:32px}
            .box{width:min(560px,100%);background:{{{card}}};border:1px solid {{{border}}};border-radius:12px;padding:28px;box-shadow:0 24px 60px rgba(0,0,0,.28)}
            h1{font-size:22px;margin-bottom:10px}p{color:{{{muted}}};line-height:1.55;font-size:14px;margin-bottom:14px}
            code{display:block;background:{{{codeBackground}}};border:1px solid {{{border}}};color:{{{text}}};border-radius:8px;padding:12px;white-space:normal;font-size:12px;line-height:1.45}
            .actions{display:flex;gap:10px;flex-wrap:wrap;margin-top:18px}.actions button{border:1px solid {{{border}}};background:{{{button}}};color:{{{text}}};border-radius:8px;padding:10px 14px;font-size:13px;font-weight:600;cursor:pointer}.actions button:hover{background:{{{buttonHover}}}}.actions .primary{background:#1A73E8;border-color:#1A73E8;color:white}.actions .primary:hover{background:#1765CC}
            </style></head><body><main class="box"><h1>Não foi possível iniciar o bot</h1>
            <p>O app não conseguiu conectar ao Discord. Verifique sua conexão ou ajuste as configurações do bot.</p><code>{{{safe}}}</code>
            <div class="actions"><button class="primary" type="button" onclick="sendHost('retryStartupConnect')">Tentar novamente</button><button type="button" onclick="sendHost('openSetup')">Configurar conexão</button></div></main>
            <script>function sendHost(method){if(window.chrome&&window.chrome.webview)window.chrome.webview.postMessage({method:method,args:[]});}</script></body></html>
            """;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [ComVisible(true)]
    private sealed class NativeFileDropTarget : IDropTarget
    {
        private readonly Func<bool> _canAccept;
        private readonly Action<IReadOnlyList<string>> _onDrop;
        private readonly Action<bool> _onDragState;
        private bool _acceptsFiles;

        public NativeFileDropTarget(Func<bool> canAccept, Action<IReadOnlyList<string>> onDrop, Action<bool> onDragState)
        {
            _canAccept = canAccept;
            _onDrop = onDrop;
            _onDragState = onDragState;
        }

        public int DragEnter(ComTypes.IDataObject dataObject, int keyState, NativePoint point, ref int effect)
        {
            var format = new ComTypes.FORMATETC { cfFormat = CfHdrop, dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT,
                lindex = -1, tymed = ComTypes.TYMED.TYMED_HGLOBAL };
            _acceptsFiles = dataObject.QueryGetData(ref format) == SOk;
            var accepted = _acceptsFiles && _canAccept();
            effect = accepted ? DropEffectCopy : 0;
            _onDragState(accepted);
            return SOk;
        }

        public int DragOver(int keyState, NativePoint point, ref int effect)
        {
            effect = _acceptsFiles && _canAccept() ? DropEffectCopy : 0;
            return SOk;
        }

        public int DragLeave()
        {
            _acceptsFiles = false;
            _onDragState(false);
            return SOk;
        }

        public int Drop(ComTypes.IDataObject dataObject, int keyState, NativePoint point, ref int effect)
        {
            _onDragState(false);
            var paths = _acceptsFiles && _canAccept() ? ExtractOleDropPaths(dataObject) : [];
            _acceptsFiles = false;
            effect = paths.Count > 0 ? DropEffectCopy : 0;
            if (paths.Count > 0)
            {
                _onDrop(paths);
            }

            return SOk;
        }
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("00000122-0000-0000-C000-000000000046")]
    private interface IDropTarget
    {
        [PreserveSig]
        int DragEnter(
            [In] ComTypes.IDataObject dataObject,
            int keyState,
            NativePoint point,
            ref int effect);

        [PreserveSig]
        int DragOver(
            int keyState,
            NativePoint point,
            ref int effect);

        [PreserveSig]
        int DragLeave();

        [PreserveSig]
        int Drop(
            [In] ComTypes.IDataObject dataObject,
            int keyState,
            NativePoint point,
            ref int effect);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, int cch);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(IntPtr hDrop);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("ole32.dll")]
    private static extern int RegisterDragDrop(IntPtr hwnd, IDropTarget dropTarget);

    [DllImport("ole32.dll")]
    private static extern int RevokeDragDrop(IntPtr hwnd);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref ComTypes.STGMEDIUM medium);
}


