using System.ComponentModel;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Owlwatch.Desktop.Bridge;
using Owlwatch.Desktop.Models;
using Owlwatch.Desktop.Security;
using Owlwatch.Desktop.Services;

namespace Owlwatch.Desktop;

public partial class MainWindow : System.Windows.Window, IWindowBridgeHost
{
    private const string VirtualHostName = "appassets.owlwatch.local";
    private const string AppOriginPrefix = "https://appassets.owlwatch.local/";
    private const long MaxBackgroundFileBytes = 8L * 1024L * 1024L;

    private readonly SettingsService _settingsService;
    private readonly TrayService _trayService;
    private readonly WebBridgeRouter _bridgeRouter;
    private bool _forceExit;
    private bool _webViewReady;

    public MainWindow()
    {
        InitializeComponent();

        _settingsService = new SettingsService();
        var tokenStore = new DpapiTokenStore();
        _bridgeRouter = new WebBridgeRouter(
            host: this,
            settingsService: _settingsService,
            bluetoothService: new BluetoothInteropService(),
            lanDiscoveryService: new LanDiscoveryService(),
            lanStreamServer: new LanStreamServer(),
            lanStreamClient: new LanStreamClient(),
            relayService: new TieneDiagaRelayService(tokenStore),
            otaService: new GitHubOtaService());

        _trayService = new TrayService();
        _trayService.ShowRequested += () => Dispatcher.Invoke(ToggleWindowVisibility);
        _trayService.StopBroadcastRequested += () => _bridgeRouter.StopActiveBroadcastFromTray();
        _trayService.ExitRequested += () => Dispatcher.Invoke(ForceShutdown);

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
        StateChanged += OnWindowStateChanged;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            AppSettings settings = _settingsService.Get();
            string userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Owlwatch",
                "WebView2");
            Directory.CreateDirectory(userDataDir);

            string browserArgs = settings.HardwareAcceleration ? "" : "--disable-gpu";
            var envOptions = new CoreWebView2EnvironmentOptions(browserArgs);
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataDir,
                options: envOptions);

            await WebView.EnsureCoreWebView2Async(env);
            CoreWebView2 core = WebView.CoreWebView2;

            string uiRoot = UiAssetExtractor.EnsureUiRootPath();
            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                uiRoot,
                CoreWebView2HostResourceAccessKind.Deny);

            ConfigureWebViewSecurity(core);
            core.WebMessageReceived += OnWebMessageReceived;
            _webViewReady = true;

            core.Navigate($"{AppOriginPrefix}index.html");
        }
        catch (Exception ex)
        {
            App.LogCrash("MainWindow.OnWindowLoaded", ex);
            System.Windows.MessageBox.Show(
                $"WebView2 başlatılamadı. Microsoft Edge WebView2 Runtime kurulu olduğundan emin olun.\n\nDetay: {ex.Message}",
                "Owlwatch Desktop",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ForceShutdown();
        }
    }

    private static void ConfigureWebViewSecurity(CoreWebView2 core)
    {
        CoreWebView2Settings s = core.Settings;
        s.IsWebMessageEnabled = true;
        s.IsScriptEnabled = true;
        s.AreDefaultScriptDialogsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
#if DEBUG
        s.AreDevToolsEnabled = true;
        s.AreDefaultContextMenusEnabled = true;
#else
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
#endif

        core.PermissionRequested += (_, args) =>
        {
            bool isAppOrigin = args.Uri.StartsWith(AppOriginPrefix, StringComparison.OrdinalIgnoreCase);
            bool isMediaPermission = args.PermissionKind is CoreWebView2PermissionKind.Camera
                or CoreWebView2PermissionKind.Microphone;

            args.State = isAppOrigin && isMediaPermission
                ? CoreWebView2PermissionState.Allow
                : CoreWebView2PermissionState.Deny;
        };

        core.NavigationStarting += (_, args) =>
        {
            if (!args.Uri.StartsWith(AppOriginPrefix, StringComparison.OrdinalIgnoreCase))
            {
                args.Cancel = true;
            }
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
        };
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string raw = e.WebMessageAsJson;
        _ = Task.Run(() => _bridgeRouter.HandleWebMessageAsync(raw));
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_forceExit && _settingsService.Get().MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            _trayService.ShowBalloon("Owlwatch Desktop", "Uygulama sistem tepsisinde çalışmaya devam ediyor.");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _webViewReady = false;
        try { _bridgeRouter.Dispose(); } catch (Exception ex) { App.LogCrash(nameof(OnClosed), ex); }
        try { _trayService.Dispose(); } catch (Exception ex) { App.LogCrash(nameof(OnClosed), ex); }
        try { WebView.Dispose(); } catch (Exception ex) { App.LogCrash(nameof(OnClosed), ex); }
        base.OnClosed(e);
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        string state = WindowState == System.Windows.WindowState.Maximized ? "maximized" : "normal";
        _bridgeRouter.NotifyWindowStateChanged(state);
    }

    private void ToggleWindowVisibility()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            Show();
            if (WindowState == System.Windows.WindowState.Minimized)
            {
                WindowState = System.Windows.WindowState.Normal;
            }
            Activate();
        }
    }

    private void ForceShutdown()
    {
        _forceExit = true;
        Close();
    }

    public void ShutdownForUpdate()
    {
        Dispatcher.BeginInvoke(ForceShutdown);
    }

    public void SetBroadcastWakeRequired(bool required)
    {
        const uint Continuous = 0x80000000;
        const uint SystemRequired = 0x00000001;
        void Apply() => SetThreadExecutionState(required ? Continuous | SystemRequired : Continuous);

        if (Dispatcher.CheckAccess()) Apply();
        else Dispatcher.BeginInvoke(Apply);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public void DragMoveWindow()
    {
        Dispatcher.Invoke(() =>
        {
            try
            {
                DragMove();
            }
            catch
            {
                // Ignore if mouse button was released before DragMove ran.
            }
        });
    }

    public void MinimizeWindow()
    {
        Dispatcher.Invoke(() => WindowState = System.Windows.WindowState.Minimized);
    }

    public void ToggleMaximizeWindow()
    {
        Dispatcher.Invoke(() =>
        {
            WindowState = WindowState == System.Windows.WindowState.Maximized
                ? System.Windows.WindowState.Normal
                : System.Windows.WindowState.Maximized;
        });
    }

    public void CloseOrHideWindow()
    {
        Dispatcher.Invoke(Close);
    }

    public string? PickBackgroundImageFile()
    {
        return Dispatcher.Invoke(() =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Arka Plan Resmi Seç",
                Filter = "Resim Dosyaları|*.png;*.jpg;*.jpeg;*.webp",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return null;
            }

            var sourceInfo = new FileInfo(dialog.FileName);
            if (!sourceInfo.Exists || sourceInfo.Length <= 0)
            {
                throw new InvalidOperationException("Seçilen resim dosyası okunamadı.");
            }

            if (sourceInfo.Length > MaxBackgroundFileBytes)
            {
                throw new InvalidOperationException("Arka plan resmi en fazla 8 MB olabilir.");
            }

            string ext = sourceInfo.Extension.ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
            {
                throw new InvalidOperationException("Yalnızca PNG, JPG veya WEBP resimleri desteklenir.");
            }

            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Owlwatch");
            Directory.CreateDirectory(appDir);

            foreach (string oldFile in Directory.GetFiles(appDir, "custom-bg.*"))
            {
                try { File.Delete(oldFile); } catch { }
            }

            string destPath = Path.Combine(appDir, $"custom-bg{ext}");
            File.Copy(sourceInfo.FullName, destPath, overwrite: true);
            return destPath;
        });
    }

    public void PostJsonToWeb(string json)
    {
        if (!_webViewReady) return;
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                WebView.CoreWebView2?.PostWebMessageAsJson(json);
            }
            catch
            {
                // Ignore if WebView is tearing down.
            }
        });
    }
}
