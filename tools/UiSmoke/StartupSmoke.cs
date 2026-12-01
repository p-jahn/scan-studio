using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScanStudio;

internal static class StartupSmoke
{
    public static void RunApplication(string output, string scenario)
    {
        if (scenario is not ("--enabled" or "--disabled" or "--invalid" or "--background"))
            throw new ArgumentException("Unknown startup scenario.");
        var timings = new Dictionary<string, double>();
        var started = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        void Mark(string name)
        {
            timings.TryAdd(name, (DateTime.UtcNow - started).TotalMilliseconds);
            File.WriteAllText(Path.Combine(output, "startup.json"), JsonSerializer.Serialize(timings));
        }
        Mark("hostEntered");
        var profile = Path.Combine(output, "profile");
        // Read only the configured device; never use the running app's profile, port or token.
        var device = PrinterDevice.Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanStudio"));
        (device ?? new PrinterDevice("Offline startup control", new Uri("http://127.0.0.1:1/"))).Save(profile);
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        if (scenario == "--invalid") File.WriteAllText(Path.Combine(profile, LocalMcpServer.SettingsFileName), "invalid json");
        else LocalMcpServer.SaveSettingsAsync(profile, new() { Enabled = scenario != "--disabled", Port = port }).GetAwaiter().GetResult();
        Mark("profilePrepared");
        var app = new App(profile);
        Mark("appConstructed");
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Activated += (_, _) =>
        {
            if (app.MainWindow is not MainWindow window || timings.ContainsKey("activated")) return;
            Mark("activated");
            window.ContentRendered += (_, _) => { Mark("contentRendered"); rendered.TrySetResult(); };
        };
        app.McpChanged += (_, _) => { if (app.McpRunning) Mark("mcpReady"); };
        app.Startup += (_, _) => Mark("startupEntered");
        app.InitializeComponent();
        Mark("resourcesInitialized");
        app.Startup += async (_, _) =>
        {
            Mark("startupYielded");
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(45);
                while (app.MainWindow is null || (scenario != "--invalid" && scenario != "--disabled" && !app.McpRunning))
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("Startup did not finish.");
                    await Task.Delay(20);
                }
                if (scenario == "--background")
                {
                    await Task.Delay(200);
                    if (app.MainWindow.IsVisible) throw new Exception("Background startup opened a window.");
                    Mark("backgroundStayedHidden");
                    app.OpenWindow();
                }
                await rendered.Task.WaitAsync(TimeSpan.FromSeconds(45));
                if (scenario == "--enabled" && timings["contentRendered"] >= timings["mcpReady"])
                    throw new Exception("The first UI frame waited for MCP startup.");
                while (!((CheckBox)app.MainWindow.FindName("McpEnabledCheck")).IsEnabled)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("MCP settings remained disabled.");
                    await Task.Delay(20);
                }
                await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var window = (MainWindow)app.MainWindow;
                if (!window.IsVisible || !((Button)window.FindName("ChooseDeviceButton")).IsEnabled)
                    throw new Exception("Rendered UI is not usable.");
                if (scenario is "--enabled" or "--background")
                {
                    using var http = new HttpClient();
                    using var response = await http.GetAsync($"http://127.0.0.1:{port}/mcp");
                    if (response.StatusCode != HttpStatusCode.Unauthorized) throw new Exception("MCP listener is not protecting access.");
                }
                else if (app.McpRunning) throw new Exception("Disabled/invalid MCP settings started a server.");
                window.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(output, "startup.png"))) png.Save(stream);
                Mark("checksPassed");
                await app.QuitAsync();
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(output, "error.log"), error.ToString());
                Environment.Exit(1);
            }
        };
        app.Run();
    }
}
