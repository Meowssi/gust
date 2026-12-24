using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace Gust.Tray.Ui;

/// <summary>
/// The 3D picture: Gust's own page (three.js, inside this exe) in Microsoft Edge WebView2. The engine exists only while this is on
/// screen. The page can load nothing but the files inside this exe: every other request is refused here, the page's own rules forbid
/// it, and the engine is started with no proxy and no name lookups. Only compiled into the AI build.
/// </summary>
internal sealed class CaseStage : Border, IDisposable
{
    /// <summary>What a fan dragged from the list carries.</summary>
    public const string DragPrefix = "gust-fan:";

    private const string Origin = "https://gust.invalid/"; // a name that can never exist on a network
    private const string DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private const string BrowserArguments = "--disable-background-networking --disable-component-update --disable-domain-reliability " +
        "--disable-sync --no-pings --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\" " +
        "--disable-features=msSmartScreenProtection,CalculateNativeWinOcclusion";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Assembly Own = typeof(CaseStage).Assembly;
    private static readonly Dictionary<string, string> Files = Own.GetManifestResourceNames()
        .Where(n => n.StartsWith("web/", StringComparison.Ordinal))
        .ToDictionary(n => n["web/".Length..].Replace('\\', '/'), n => n, StringComparer.Ordinal);
    private static readonly Lazy<string> Policy = new(BuildPolicy);
    private static bool _loaderSet;

    private WebView2? _web;
    private bool _ready, _disposed;
    private string? _scene, _fans;
    private bool _running = true;
    private int _generation;

    /// <summary>A fan position or the graphics card was clicked (null: somewhere else), with or without Ctrl.</summary>
    public event Action<string?, bool>? Clicked;
    public event Action<string?>? Hovered;
    /// <summary>A fan from the list was dropped on a position: (position, fan key).</summary>
    public event Action<string, string>? Dropped;
    /// <summary>The picture now shows the last scene sent (snapshot).</summary>
    public event Action? Drawn;

    public CaseStage()
    {
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
    }

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gust", "webview2");

    /// <summary>True once something is shown in place of the picture, saying why there is none.</summary>
    public bool Failed { get; private set; }

    public void Show(object scene)
    {
        _scene = JsonSerializer.Serialize(scene, scene.GetType(), Json);
        Post(_scene);
    }

    public void Colour(object fans)
    {
        var json = JsonSerializer.Serialize(fans, fans.GetType(), Json);
        if (json == _fans) return;
        _fans = json;
        Post(json);
    }

    public void SetRunning(bool running)
    {
        if (_running == running) return;
        _running = running;
        Post(RunningJson());
    }

    public void Look(double yaw, double pitch) => Post(JsonSerializer.Serialize(new { type = "look", yaw, pitch }, Json));

    /// <summary>The picture as it is now, as a PNG file (snapshot).</summary>
    public async Task SaveAsync(string path)
    {
        if (_web?.CoreWebView2 is not { } core) return;
        await using var file = File.Create(path);
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }

    private string RunningJson() => JsonSerializer.Serialize(new { type = "running", value = _running }, Json);

    private void Post(string json)
    {
        if (!_ready || _web?.CoreWebView2 is not { } core) return; // sent again when the page says it is ready
        try { core.PostWebMessageAsJson(json); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { Fail("The 3D view stopped."); }
    }

    /// <summary>The colour shown until the picture's first frame: the look's own, so a light look does not flash dark.</summary>
    public System.Drawing.Color Backdrop { get; set; } = System.Drawing.Color.FromArgb(43, 43, 46);

    private async void Start()
    {
        if (_disposed || _web is not null) return;
        var generation = ++_generation;
        Failed = false;
        try
        {
            SetLoader();
            if (!RuntimeInstalled()) { Missing(); return; }
            var web = new WebView2 { DefaultBackgroundColor = Backdrop };
            _web = web;
            Child = web;
            var options = new CoreWebView2EnvironmentOptions(BrowserArguments + NetworkLog())
            {
                IsCustomCrashReportingEnabled = true, // crash reports stay on this PC
            };
            var environment = await CoreWebView2Environment.CreateAsync(null, DataFolder, options);
            if (generation != _generation) return;
            await web.EnsureCoreWebView2Async(environment);
            if (generation != _generation) return;
            Configure(web.CoreWebView2);
            web.CoreWebView2.Navigate(Origin + "index.html");
        }
        catch (Exception ex)
        {
            // Whatever the engine throws, the rest of Gust carries on.
            if (generation == _generation) Fail($"The 3D view could not start ({ex.Message}).");
        }
    }

    private void Stop()
    {
        _generation++;
        _ready = false;
        var web = _web;
        _web = null;
        Child = null;
        web?.Dispose(); // ends the engine's processes, giving its memory back
    }

    private static void SetLoader()
    {
        if (_loaderSet) return;
        // The small native file WebView2 needs is carried inside this exe and written for this user only, not by the service.
        var folder = Path.Combine(DataFolder, "loader-" + typeof(CoreWebView2Environment).Assembly.GetName().Version);
        var path = Path.Combine(folder, "WebView2Loader.dll");
        using var source = Own.GetManifestResourceStream("WebView2Loader.dll") ?? throw new InvalidOperationException("loader missing");
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes.ToArray()))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, bytes.ToArray());
        }
        CoreWebView2Environment.SetLoaderDllFolderPath(folder);
        _loaderSet = true;
    }

    private static bool RuntimeInstalled()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (WebView2RuntimeNotFoundException) { return false; }
    }

    /// <summary>Debug builds only: writes what the engine did on the network to the named file, to check that it did nothing.</summary>
    private static string NetworkLog()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("GUST_NETLOG") is { Length: > 0 } path) return $" --log-net-log=\"{path}\"";
#endif
        return "";
    }

    private void Configure(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsReputationCheckingRequired = false; // SmartScreen would ask Microsoft about our own page

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => Serve(core, e);
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.ProcessFailed += (_, e) =>
        {
            // The engine restarts its graphics and helper processes by itself; only these two leave nothing to draw with.
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.BeginInvoke(() => Fail("The 3D view stopped."));
        };
        core.WebMessageReceived += OnMessage;
    }

    private static void Serve(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = e.Request.Uri;
        if (uri.StartsWith("blob:", StringComparison.Ordinal) || uri.StartsWith("data:", StringComparison.Ordinal)) return;
        if (!uri.StartsWith(Origin, StringComparison.Ordinal))
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }
        var path = new Uri(uri).AbsolutePath.TrimStart('/');
        if (OpenFile(path) is not { } content)
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        var type = Path.GetExtension(path) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".wasm" => "application/wasm",
            ".glb" => "model/gltf-binary",
            _ => "application/octet-stream",
        };
        e.Response = core.Environment.CreateWebResourceResponse(content, 200, "OK",
            $"Content-Type: {type}\r\nContent-Security-Policy: {Policy.Value}\r\nX-Content-Type-Options: nosniff");
    }

    /// <summary>A file of the page: Gust's own are plain resources, three.js is in the packed zip.</summary>
    private static Stream? OpenFile(string path) =>
        Files.TryGetValue(path, out var name) ? Own.GetManifestResourceStream(name)
        : path.StartsWith("vendor/", StringComparison.Ordinal) ? Gust.Ai.PackedFiles.Open("web/" + path)
        : null;

    /// <summary>Only this exe's files may run or be read. The one inline block, the list of module names, is allowed by its hash.</summary>
    private static string BuildPolicy()
    {
        using var reader = new StreamReader(Own.GetManifestResourceStream(Files["index.html"])!, Encoding.UTF8);
        var html = reader.ReadToEnd();
        const string open = "<script type=\"importmap\">";
        var start = html.IndexOf(open, StringComparison.Ordinal) + open.Length;
        var map = html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)];
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(map)));
        return $"default-src 'none'; script-src 'self' 'wasm-unsafe-eval' 'sha256-{hash}'; style-src 'self'; img-src 'self' data: blob:; " +
            "connect-src 'self' blob:; worker-src blob:; base-uri 'none'; form-action 'none'";
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        string? type, slot, fan, message;
        bool ctrl;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            string? Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            (type, slot, fan, message) = (Text("type"), Text("slot"), Text("fan"), Text("message"));
            ctrl = doc.RootElement.TryGetProperty("ctrl", out var c) && c.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return; }
        // Handled after this callback returns: a click can rebuild the view, which must not happen inside the engine's own call.
        Dispatcher.BeginInvoke(() =>
        {
            switch (type)
            {
                case "ready":
                    _ready = true;
                    Post(RunningJson());
                    if (_fans is not null) Post(_fans);
                    if (_scene is not null) Post(_scene);
                    break;
                case "click": Clicked?.Invoke(slot, ctrl); break;
                case "hover": Hovered?.Invoke(slot); break;
                case "drop" when slot is not null && fan is not null: Dropped?.Invoke(slot, fan); break;
                case "drawn": Drawn?.Invoke(); break;
                case "failed": Fail($"The 3D view could not draw ({message})."); break;
            }
        });
    }

    private void Missing()
    {
        var panel = Say("3D view needs Microsoft Edge WebView2");
        var get = new Button { Content = "Get it from Microsoft", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        get.SetResourceReference(StyleProperty, "Primary");
        get.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(DownloadUrl) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { get.Content = DownloadUrl; }
        };
        panel.Children.Add(get);
    }

    private void Fail(string why)
    {
        Stop();
        Say(why);
    }

    private StackPanel Say(string text)
    {
        Failed = true;
        var line = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 420 };
        line.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(line);
        Child = panel;
        return panel;
    }
}
