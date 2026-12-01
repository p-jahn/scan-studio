using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScanStudio;

internal static class WindowSizeSmoke
{
    public static void RunApplication(string output, string stage)
    {
        if (stage is not ("initial" or "restored" or "minimized" or "--background" or "maximized" or "invalid" or "oversized"))
            throw new ArgumentException("Unknown window-size stage.");
        var profile = Path.Combine(Path.GetDirectoryName(output)!, "profile");
        new PrinterDevice("Offline window-size test", new Uri("http://127.0.0.1:1/")).Save(profile);
        LocalMcpServer.SaveSettingsAsync(profile, new()).GetAwaiter().GetResult();
        var path = Path.Combine(profile, "window.json");
        if (stage == "invalid") File.WriteAllText(path, "invalid json");
        if (stage == "oversized") File.WriteAllText(path, "{\"Width\":100000,\"Height\":100000,\"Maximized\":false}");
        var before = File.Exists(path) ? File.ReadAllText(path) : null;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            File.AppendAllText(Path.Combine(output, "window-size.log"), "PASS: " + message + "\n");
        }
        var app = new App(profile);
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Activated += (_, _) => app.MainWindow.ContentRendered += (_, _) => rendered.TrySetResult();
        app.InitializeComponent();
        app.Startup += async (_, _) =>
        {
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (app.McpInitializing)
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("Background startup did not finish.");
                    await Task.Delay(20);
                }
                var window = (MainWindow)app.MainWindow;
                if (stage == "--background")
                {
                    Check(!window.IsVisible && !window.IsLoaded, "Background startup does not show or load the window");
                    await app.QuitAsync();
                    Check(File.ReadAllText(path) == before, "Quitting an unshown background window preserves saved size and maximized state");
                    return;
                }
                await rendered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (stage is "initial" or "invalid")
                    Check(window.Width == 1160 && window.Height == 800, "Missing or invalid settings preserve the 1160 x 800 default");
                else if (stage == "oversized")
                {
                    var area = SystemParameters.WorkArea;
                    Check(window.Width == Math.Max(window.MinWidth, area.Width) && window.Height == Math.Max(window.MinHeight, area.Height),
                        "Saved size is limited to the current work area");
                }
                else if (stage == "maximized")
                    Check(window.WindowState == WindowState.Maximized, "Maximized state survives process restart and background-only startup");
                else
                    Check(window.WindowState == WindowState.Normal && window.Width == 1340 && window.Height == 910,
                        "User size 1340 x 910 survives process restart without reopening minimized");

                if (stage is "initial" or "restored" or "maximized")
                {
                    var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(window);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(output, "window.png"));
                    png.Save(stream);
                }
                if (stage == "initial")
                {
                    window.Width = 1340; window.Height = 910;
                    await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    window.Close();
                    Check(!window.IsVisible, "Closing the resized window still hides it in the tray");
                    using var saved = JsonDocument.Parse(File.ReadAllText(path));
                    Check(saved.RootElement.GetProperty("Width").GetDouble() == 1340 && saved.RootElement.GetProperty("Height").GetDouble() == 910,
                        "Closing to the tray saves the resized window");
                    app.OpenWindow();
                    Check(window.Width == 1340 && window.Height == 910, "Reopening from the tray preserves the current size");
                }
                if (stage == "restored" || stage == "minimized")
                {
                    if (stage == "minimized") window.WindowState = WindowState.Maximized;
                    window.WindowState = WindowState.Minimized;
                }
                if (stage == "maximized")
                {
                    window.WindowState = WindowState.Normal;
                    await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    Check(window.Width == 1340 && window.Height == 910, "Unmaximizing restores the user's normal size, not full-screen dimensions");
                }
                await app.QuitAsync();
                Check(!File.Exists(path + ".tmp"), "No temporary settings file remains after saving");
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
