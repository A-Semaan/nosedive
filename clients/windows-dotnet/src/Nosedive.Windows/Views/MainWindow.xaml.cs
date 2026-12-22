using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Graphics.Dwm;
using Microsoft.Web.WebView2.Core;
using Nosedive.Windows.Settings;
using Nosedive.Windows.Ui;

namespace Nosedive.Windows.Views;

/// <summary>
/// The main window: a frameless WPF window hosting the React interface in WebView2. The page is
/// served from this exe's embedded resources (UiDist, built from ui/) on a private https origin,
/// so it never loads anything from the network. It keeps the last 300 feed lines so the page can
/// be rebuilt at any time.
/// </summary>
public partial class MainWindow : Window
{
    public const string Origin = "https://app.nosedive.invalid";
    private readonly AppController _app;
    private readonly List<FeedItem> _feed = [];
    private readonly Dictionary<string, string> _assets = new(StringComparer.OrdinalIgnoreCase);
    private UiStatus _status = new();
    private int _nextId = 1;

    internal MainWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
        Bridge = new WebBridge(Dispatcher, Origin);
        RegisterWindowMethods();
        Closing += (_, e) =>
        {
            // Closing the window hides it; quitting is in the tray menu.
            e.Cancel = !_app.Quitting;
            Hide();
        };
        SourceInitialized += (_, _) => StyleFrame();
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        Loaded += async (_, _) => await StartWebAsync();
    }

    internal WebBridge Bridge { get; }

    internal UiStatus Status => _status;

    internal IReadOnlyList<FeedItem> Feed => _feed;

    internal void Add(FeedKind kind, string text, bool? dryRun = null)
    {
        var item = new FeedItem(_nextId++, kind.ToString().ToLowerInvariant(), text, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), dryRun);
        _feed.Add(item);
        if (_feed.Count > 300)
        {
            _feed.RemoveAt(0);
        }

        Bridge.Emit("feed", item);
    }

    internal void SetStatus(UiStatus status)
    {
        _status = status;
        Bridge.Emit("status", status);
    }

    internal void PushSettings(AppSettings settings) => Bridge.Emit("settings", UiApi.ToUi(settings));

    /// <summary>Show a page: home, activity, voice, models, vision, safety or about.</summary>
    internal void Navigate(string page)
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Bridge.Emit("navigate", page);
    }

    private async Task StartWebAsync()
    {
        LoadAssets();
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nosedive", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, folder);
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Web.Visibility = Visibility.Collapsed;
            Fallback.Visibility = Visibility.Visible;
            if (e is not WebView2RuntimeNotFoundException)
            {
                FallbackText.Text = "WebView2 couldn't start: " + e.Message;
            }

            return;
        }

        var core = Web.CoreWebView2;
        var s = core.Settings;
#if DEBUG
        s.AreDevToolsEnabled = true;
#else
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false; // no reload, find or print
#endif
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResource;
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true; // the window only ever shows the app's own page
            }
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        Bridge.Attach(core);
        core.Navigate(Origin + "/index.html");
    }

    private void LoadAssets()
    {
        if (_assets.Count > 0)
        {
            return;
        }

        foreach (var name in Assembly.GetExecutingAssembly().GetManifestResourceNames())
        {
            if (name.StartsWith("ui/", StringComparison.Ordinal) || name.StartsWith("ui\\", StringComparison.Ordinal))
            {
                _assets["/" + name[3..].Replace('\\', '/')] = name;
            }
        }
    }

    private void OnWebResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var path = new Uri(e.Request.Uri).AbsolutePath;
        if (path == "/")
        {
            path = "/index.html";
        }

        var env = Web.CoreWebView2.Environment;
        if (!_assets.TryGetValue(path, out var resource) || Assembly.GetExecutingAssembly().GetManifestResourceStream(resource) is not { } stream)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }

        var type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".woff2" => "font/woff2",
            ".json" => "application/json",
            _ => "application/octet-stream",
        };
        e.Response = env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
    }

    // ---------------------------------------------------------------- frameless window

    private HWND Handle => new(new WindowInteropHelper(this).Handle);

    private void RegisterWindowMethods()
    {
        Bridge.Register("window.minimize", _ => WindowState = WindowState.Minimized);
        Bridge.Register("window.maximize", _ => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        Bridge.Register("window.close", _ => Close());
        Bridge.Register("window.drag", _ => NonClientDrag(2 /* HTCAPTION */));
        Bridge.Register("window.resize", a =>
        {
            if (WindowState != WindowState.Maximized)
            {
                NonClientDrag(a.Str("edge") switch
                {
                    "w" => 10u, // HTLEFT
                    "e" => 11u, // HTRIGHT
                    "n" => 12u, // HTTOP
                    "nw" => 13u, // HTTOPLEFT
                    "ne" => 14u, // HTTOPRIGHT
                    "s" => 15u, // HTBOTTOM
                    "sw" => 16u, // HTBOTTOMLEFT
                    "se" => 17u, // HTBOTTOMRIGHT
                    _ => 0u,
                });
            }
        });
    }

    /// <summary>Hands the mouse to Windows' own move or resize loop, as if the frame was pressed.</summary>
    private void NonClientDrag(uint hit)
    {
        if (hit == 0 || (PInvoke.GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) == 0)
        {
            return; // the button is already up: a click, not a drag
        }

        PInvoke.ReleaseCapture();
        PInvoke.SendMessage(Handle, 0x00A1 /* WM_NCLBUTTONDOWN */, hit, 0);
    }

    /// <summary>Dark frame, rounded corners and a subtle teal-grey border on Windows 11.</summary>
    private unsafe void StyleFrame()
    {
        var hwnd = Handle;
        int dark = 1;
        _ = PInvoke.DwmSetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(int));
        int round = 2; // DWMWCP_ROUND
        _ = PInvoke.DwmSetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &round, sizeof(int));
        uint border = 0x00302E1F; // COLORREF (0x00BBGGRR) of #1F2E30
        _ = PInvoke.DwmSetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &border, sizeof(uint));
    }
}
