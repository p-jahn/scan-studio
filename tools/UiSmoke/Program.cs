using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScanStudio;

// Explicit real-device smoke check. Run through Invoke-BackgroundDesktop.ps1, never by default.
internal static class Program
{
    private static string output = "";
    private static readonly object logLock = new();
    private static MainWindow window = null!;
    private static T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Log(string text) { lock (logLock) File.AppendAllText(Path.Combine(output, "ui-smoke.log"), $"{DateTime.Now:O} {text}\n"); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Log("PASS: " + message); }
    private static void Click(string name)
    {
        var button = Control<Button>(name);
        Check(button.IsEnabled, name + " enabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static async Task Idle()
    {
        var deadline = DateTime.UtcNow.AddMinutes(4);
        while (!Control<Button>("ChooseDeviceButton").IsEnabled)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("UI remained busy");
            await Task.Delay(100);
        }
        Log(Control<TextBlock>("StatusText").Text);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--app-stdio" && args[2] == "--mcp-stdio")
        {
            var bridge = new App(args[1]); bridge.InitializeComponent(); bridge.Run(); return;
        }
        if (args.Length is < 2 or > 3 || args[0] is not ("--scan" or "--connection" or "--corrections" or "--localization" or "--ocr" or "--mcp" or "--mcp-real" or "--startup" or "--window-size") ||
            (args[0] is "--localization" or "--mcp" or "--mcp-real" or "--startup" or "--window-size" ? args.Length != 3 : args.Length != 2)) Environment.Exit(2);
        output = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(output);
        var desktop = new StringBuilder(256);
        if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desktop, desktop.Capacity * 2, out _) ||
            !desktop.ToString().StartsWith("ScanStudio-", StringComparison.Ordinal))
        {
            Log("Refusing to open test windows outside the isolated ScanStudio desktop.");
            Environment.Exit(2);
        }
        // Offscreen HWND/popup capture can crash in amdxx64.dll on this runner at process teardown.
        // Keep this test host on software rendering; do not change the real app's graphics settings.
        RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        if (args[0] == "--window-size")
        {
            WindowSizeSmoke.RunApplication(output, args[2]);
            return;
        }
        if (args[0] == "--startup")
        {
            StartupSmoke.RunApplication(output, args[2]);
            return;
        }
        if (args[0] is "--mcp" or "--mcp-real")
        {
            McpSmoke.RunApplication(output, args[0] == "--mcp-real");
            return;
        }
        // Test-only simulation of a Windows display language; never changes Windows settings.
        if (args[0] == "--localization") CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(args[2]);
        var app = new App();
        if (args[0] is "--connection" or "--corrections" or "--localization" or "--ocr")
        {
            // Share production styles without its automatic startup window or real user profile.
            ConnectionSmoke.Initialize(app);
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += async (_, _) =>
            {
                try
                {
                    if (args[0] == "--connection") await ConnectionSmoke.Run(app, output);
                    else if (args[0] == "--localization") await LocalizationSmoke.Run(app, output, args[2]);
                    else if (args[0] == "--ocr") await OcrSmoke.Run(app, output);
                    else await CorrectionSmoke.Run(app, output);
                    app.Shutdown();
                }
                catch (Exception error) { Log(error.ToString()); Environment.Exit(1); }
            };
            app.Run();
            return;
        }
        ConnectionSmoke.Initialize(app);
        app.StartupUri = new Uri("pack://application:,,,/ScanStudio;component/MainWindow.xaml");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) =>
        {
            if (app.MainWindow is not MainWindow main) return;
            timer.Stop();
            window = main;
            try
            {
                await Run();
                Log("PASS: full real-device UI smoke check");
                window.Close();
            }
            catch (Exception error) { Log(error.ToString()); Environment.Exit(1); }
        };
        timer.Start();
        app.Run();
    }

    private static async Task Run()
    {
        await Idle();
        Check(Control<Button>("ScanButton").IsEnabled, "Connected to real scanner");
        Log(Control<TextBlock>("DeviceText").Text);
        Click("ScanButton");
        await Idle();
        var list = Control<ListBox>("PageList");
        Check(list.Items.Count == 1, "300 DPI scan adds exactly one page");
        var first = (ScanPage)list.Items[0];
        Check(first.Dpi == 300 && first.PixelWidth == 2480 && first.PixelHeight == 3508, "300 DPI A4 dimensions");
        Control<ComboBox>("DpiBox").SelectedItem = 200;
        Control<ComboBox>("ColorBox").SelectedValue = "Grayscale8";
        Click("ScanButton");
        await Idle();
        Check(list.Items.Count == 2, "Second scan appends instead of replacing");
        var second = (ScanPage)list.Items[1];
        Check(second.Dpi == 200 && second.PixelWidth == 1653 && second.PixelHeight == 2338, "200 DPI A4 dimensions");
        Check(second.ColorMode == "Grayscale8", "Grayscale selected through UI");
        Click("PreviewButton");
        await Idle();
        Check(list.Items.Count == 2 && list.SelectedIndex == -1, "Quick preview adds no PDF page and clears selection");
        Check(Control<TextBlock>("ImageInfo").Text.StartsWith("75 DPI"), "Quick preview uses minimum supported resolution");
        list.SelectedIndex = 1;
        Click("RotateButton");
        Click("MoveUpButton");
        Check(ReferenceEquals(list.Items[0], second) && second.Rotation == 90, "Rotated second page moves before first page");
        Check(Control<Button>("ScanButton").IsEnabled && list.Items.Count == 2, "Device stays connected after scanning and page edits");
        var pdfPath = Path.Combine(output, "scan-studio-e2e.pdf");
        if (File.Exists(pdfPath)) throw new IOException("Use a fresh output directory; PDF already exists");
        var save = Task.Run(() => RespondToSaveDialog(pdfPath));
        Click("SaveButton");
        await save;
        await Idle();
        Check(File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 10000, "Native save dialog produces nonempty PDF");
        Check(!window.Title.Contains('•'), "Successful export clears unsaved marker");
        Capture("scans-redacted.png", redact: true);
        Control<TabItem>("DiagnosticsTab").IsSelected = true;
        Click("RefreshButton");
        await Idle();
        Log("Ink: " + Control<TextBlock>("InkText").Text);
        Log("Calibration: " + Control<TextBlock>("CalibrationText").Text);
        Capture("diagnostics.png");
    }

    private static void Capture(string name, bool redact = false)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        if (redact)
        {
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawImage(bitmap, new Rect(0, 0, bitmap.Width, bitmap.Height));
                foreach (var element in new FrameworkElement[] { Control<Image>("PreviewImage"), Control<ListBox>("PageList") })
                    drawing.DrawRectangle(Brushes.DimGray, null, element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize)));
            }
            bitmap = new RenderTargetBitmap(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var image = File.Create(Path.Combine(output, name));
        encoder.Save(image);
    }

    internal static void RespondToSaveDialog(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        nint dialog = 0;
        while (DateTime.UtcNow < deadline)
        {
            var candidate = FindWindow("#32770", ScanStudio.Text.Get("SavePdfTitle"));
            GetWindowThreadProcessId(candidate, out var process);
            if (candidate != 0 && process == Environment.ProcessId) { dialog = candidate; break; }
            Thread.Sleep(100);
        }
        if (dialog == 0) throw new TimeoutException("Save dialog did not appear");
        nint edit = 0;
        while (edit == 0 && DateTime.UtcNow < deadline)
        {
            EnumChildWindows(dialog, (child, _) =>
            {
                var name = new StringBuilder(256);
                GetClassName(child, name, name.Capacity);
                if (name.ToString() == "Edit" && GetDlgCtrlID(child) == 1001) edit = child;
                return true;
            }, 0);
            if (edit == 0) Thread.Sleep(100);
        }
        if (edit == 0) { PostMessage(dialog, 0x0010, 0, 0); throw new Exception("Filename edit not found"); }
        SendMessage(edit, 0x000C, 0, path); // WM_SETTEXT, only on this process's own dialog.
        PostMessage(dialog, 0x0111, 1, 0); // WM_COMMAND / IDOK, without keyboard or foreground activation.
        while (DateTime.UtcNow < deadline && IsWindow(dialog)) Thread.Sleep(100);
        if (IsWindow(dialog)) { PostMessage(dialog, 0x0010, 0, 0); throw new TimeoutException("Save dialog did not close"); }
    }

    private delegate bool EnumWindow(nint window, nint parameter);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder value, int length, out int needed);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string className, string title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumWindow callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint window, uint message, nint wparam, string lparam);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wparam, nint lparam);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
}
