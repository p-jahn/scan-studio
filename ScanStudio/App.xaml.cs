using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace ScanStudio;

public partial class App : Application
{
    public string ProfileDirectory { get; }
    public ScanSession? Session { get; private set; }
    public LocalMcpSettings McpSettings { get; private set; } = new();
    public string McpStatus { get; private set; } = Text.Get("McpStopped");
    public bool McpRunning => mcpHost is not null;
    public bool McpInitializing { get; private set; } = true;
    public event EventHandler? McpChanged;
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private IAsyncDisposable? mcpHost;
    private Task backgroundStartup = Task.CompletedTask;
    private TrayIcon? tray;
    private Mutex? instance;
    private EventWaitHandle? openSignal;
    private RegisteredWaitHandle? openWait;
    private bool quitting;

    public App() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanStudio")) { }

    public App(string profileDirectory)
    {
        ProfileDirectory = profileDirectory;
        // CurrentUICulture starts with the user's Windows display language, not regional formats.
        var language = Text.SelectCulture(CultureInfo.CurrentUICulture);
        CultureInfo.CurrentUICulture = language;
        CultureInfo.DefaultThreadCurrentUICulture = language;
    }

    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        if (e.Args.Contains("--mcp-stdio"))
        {
            Shutdown(await Task.Run(() => McpStdioBridge.RunAsync(ProfileDirectory)));
            return;
        }
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProfileDirectory.ToUpperInvariant())))[..16];
        instance = new Mutex(true, @"Local\ScanStudio-" + identity, out var first);
        openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ScanStudio-Open-" + identity);
        if (!first) { openSignal.Set(); Shutdown(); return; }
        Session = new ScanSession(ProfileDirectory);
        var window = new MainWindow(Session, settingsDirectory: ProfileDirectory) { HideOnClose = true };
        MainWindow = window;
        openWait = ThreadPool.RegisterWaitForSingleObject(openSignal, (_, _) => Dispatcher.BeginInvoke(OpenWindow), null, Timeout.Infinite, false);
        backgroundStartup = InitializeBackgroundAsync();
        if (!e.Args.Contains("--background")) OpenWindow();
    }

    private async Task InitializeBackgroundAsync()
    {
        // Paint first; tray setup, the initial device probe and MCP are not needed for the first frame.
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (quitting) return;
        tray = new TrayIcon(OpenWindow, async () => await QuitAsync());
        poll.Tick += async (_, _) => await Session!.CheckConnectionAsync();
        poll.Start();
        _ = Session!.CheckConnectionAsync();
        try
        {
            McpSettings = await LocalMcpServer.LoadSettingsAsync(ProfileDirectory);
            if (McpSettings.Enabled) await SetMcpEnabledAsync(true);
        }
        catch (Exception error) { McpStatus = Text.Get("McpFailed", error.Message); }
        McpInitializing = false;
        McpChanged?.Invoke(this, EventArgs.Empty);
    }

    public void OpenWindow()
    {
        if (quitting || MainWindow is not MainWindow window) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public async Task SetMcpEnabledAsync(bool enabled)
    {
        if (Session is null) throw new InvalidOperationException("Application session has not started.");
        if (mcpHost is not null) { await mcpHost.DisposeAsync(); mcpHost = null; }
        McpSettings = McpSettings with { Enabled = enabled };
        try
        {
            await LocalMcpServer.SaveSettingsAsync(ProfileDirectory, McpSettings);
            if (enabled) mcpHost = await Task.Run(() => LocalMcpServer.StartAsync(McpSettings, new McpTools(Session, Dispatcher).CreateTools()));
            McpStatus = enabled ? Text.Get("McpRunning", $"http://127.0.0.1:{McpSettings.Port}/mcp") : Text.Get("McpStopped");
        }
        catch (Exception error)
        {
            McpStatus = Text.Get("McpFailed", error.Message);
            throw;
        }
        finally { McpChanged?.Invoke(this, EventArgs.Empty); }
    }

    public string ClientConfiguration(bool stdio)
    {
        object server = stdio
            ? new { command = Path.Combine(AppContext.BaseDirectory, "ScanStudio.exe"), args = new[] { "--mcp-stdio" } }
            : (object)new { url = $"http://127.0.0.1:{McpSettings.Port}/mcp", headers = new { Authorization = "Bearer " + McpSettings.BearerToken } };
        return JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["scan-studio"] = server } }, new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task QuitAsync()
    {
        if (quitting || MainWindow is not MainWindow window || Session is null) return;
        if (Session.Busy || Session.Document.Dirty || Session.Document.RemovedPages.Count > 0) OpenWindow();
        if (Session.Busy)
        {
            if (MessageBox.Show(window, Text.Get("QuitBusy"), "Scan Studio", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        else if (!window.ConfirmDiscard()) return;
        quitting = true;
        poll.Stop();
        await backgroundStartup;
        // Stop accepting commands before cancelling work and releasing the shared session.
        if (mcpHost is not null) { await mcpHost.DisposeAsync(); mcpHost = null; }
        await Session.DisposeAsync();
        window.AllowExit = true;
        window.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        openWait?.Unregister(null);
        openSignal?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
