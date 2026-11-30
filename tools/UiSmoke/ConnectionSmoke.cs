using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanStudio;

// Test-only use of WPF's experimental theme API; never changes the Windows theme setting.
#pragma warning disable WPF0001

internal static class ConnectionSmoke
{
    public static void Initialize(App app)
    {
        app.ThemeMode = ThemeMode.System;
        app.Resources = (ResourceDictionary)Application.LoadComponent(new Uri("/ScanStudio;component/ApplicationStyles.xaml", UriKind.Relative));
    }

    private static string output = "";
    private static T Control<T>(Window window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Log(string message) => File.AppendAllText(Path.Combine(output, "connection-smoke.log"), $"{DateTime.Now:O} {message}\n");
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Log("PASS: " + message); }
    private static void Click(Window window, string name) => Control<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Until(Func<bool> condition, int seconds = 8)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Expected UI state did not appear");
            await Task.Delay(50);
        }
    }

    public static async Task Run(App app, string directory)
    {
        output = directory;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        var found = await PrinterDiscovery.FindAsync(http, CancellationToken.None);
        Check(found.Count > 0, "Real mDNS discovery finds a compatible device");
        foreach (var device in found) Log($"DISCOVERED: {device.Name}, {device.Address}, {device.Uuid}");

        var firstProfile = Path.Combine(output, "first-start");
        var first = new MainWindow(firstProfile);
        first.Show();
        var deadline = DateTime.UtcNow.AddSeconds(16);
        while (!Control<Button>(first, "ScanButton").IsEnabled)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("First-start discovery did not connect");
            var picker = app.Windows.OfType<DevicePickerWindow>().FirstOrDefault();
            if (picker is not null && Control<ListBox>(picker, "DeviceList").Items.Count > 1)
            {
                Control<ListBox>(picker, "DeviceList").SelectedIndex = 0;
                Click(picker, "UseButton");
            }
            await Task.Delay(50);
        }
        Check(PrinterDevice.Load(firstProfile)?.Uuid is not null, "First start remembers the discovered device identity");
        Capture(first, "device-connected-dark.png");
        app.ThemeMode = ThemeMode.Light;
        await Task.Delay(150);
        Capture(first, "device-connected-light.png");
        app.ThemeMode = ThemeMode.System;

        async Task InspectPicker()
        {
            await Until(() => app.Windows.OfType<DevicePickerWindow>().Any());
            var picker = app.Windows.OfType<DevicePickerWindow>().Single();
            await Until(() => Control<Button>(picker, "SearchButton").IsEnabled, 14);
            Check(Control<ListBox>(picker, "DeviceList").Items.Count > 0, "Explicit device search displays actual network results");
            Capture(picker, "device-picker-dark.png");
            Control<Expander>(picker, "ManualExpander").IsExpanded = true;
            app.ThemeMode = ThemeMode.Light;
            await Task.Delay(800);
            picker.UpdateLayout();
            var hint = Control<TextBlock>(picker, "ManualHintText");
            Log($"Manual hint: visible={hint.IsVisible}, size={hint.RenderSize}, position={hint.TranslatePoint(new Point(), picker)}");
            Check(hint.IsVisible && hint.ActualHeight > 12, "Advanced address explanation is laid out");
            Capture(picker, "device-picker-manual-light.png");
            picker.Close();
            app.ThemeMode = ThemeMode.System;
        }
        var inspect = InspectPicker();
        Click(first, "ChooseDeviceButton");
        await inspect;
        first.Close();

        using var server = new DeviceServer();
        var profile = Path.Combine(output, "offline-profile");
        var selected = new PrinterDevice("Simuliertes Gerät · Büro", server.Address, "device-a");
        selected.Save(profile);
        var window = new MainWindow(profile);
        window.Show();
        bool Offline() => Control<TextBlock>(window, "ConnectionStatusText").Text == ScanStudio.Text.Get("Offline");
        bool Online() => Control<Button>(window, "ScanButton").IsEnabled;
        await Until(Offline);
        Check(Control<TextBlock>(window, "DeviceText").Text == selected.Name, "Offline start preserves selected device name");
        Capture(window, "device-offline-dark.png");
        await Task.Delay(6500);
        var requests = server.CapabilityRequests.ToArray();
        Check(requests.Length >= 3, "Offline device is retried without user interaction");
        foreach (var pair in requests.Zip(requests.Skip(1)))
        {
            var gap = (pair.Second - pair.First).TotalSeconds;
            Log($"Offline probe interval: {gap:F3} s");
            Check(gap > 2.5 && gap < 4.5, "Offline probe interval is approximately three seconds");
        }
        Check(app.Windows.Count == 1 && PrinterDevice.Load(profile) == selected, "Offline retries open no picker and do not replace saved selection");
        var switchedOn = DateTime.UtcNow;
        server.Online = true;
        await Until(Online);
        Log($"Automatic recovery after {(DateTime.UtcNow - switchedOn).TotalSeconds:F3} s");
        Check(PrinterDevice.Load(profile)!.Uuid == "device-a", "Automatic recovery retains selected physical device");
        Control<ComboBox>(window, "DpiBox").SelectedItem = 200;
        Control<ComboBox>(window, "ColorBox").SelectedValue = "Grayscale8";
        await Task.Delay(3300);
        Check((int)Control<ComboBox>(window, "DpiBox").SelectedItem == 200, "Online probes preserve chosen DPI");

        Click(window, "ScanButton");
        var probesBeforeScan = server.CapabilityRequests.Count;
        await Task.Delay(3400);
        Check(server.CapabilityRequests.Count == probesBeforeScan, "Connection probes pause during scan transfer");
        await Until(() => Control<Button>(window, "ChooseDeviceButton").IsEnabled);
        Check(Control<ListBox>(window, "PageList").Items.Count == 1, "Simulated eSCL scan adds one page");
        server.Online = false;
        await Until(Offline);
        Check(Control<Button>(window, "SaveButton").IsEnabled, "Offline transition keeps existing pages exportable");
        server.Uuid = "device-b";
        server.Online = true;
        await Task.Delay(3500);
        Check(Offline() && PrinterDevice.Load(profile)!.Uuid == "device-a", "Different device at same address is rejected without changing selection");
        server.Uuid = "device-a";
        await Until(Online);
        Check((int)Control<ComboBox>(window, "DpiBox").SelectedItem == 200 &&
            (string)Control<ComboBox>(window, "ColorBox").SelectedValue == "Grayscale8", "Reconnect preserves resolution and color mode");
        Click(window, "DeleteButton");
        window.Session.NewDocument(true);
        window.Close();
        var afterClose = server.CapabilityRequests.Count;
        await Task.Delay(3500);
        Check(server.CapabilityRequests.Count == afterClose, "Closing the app stops all periodic connection probes");
        Check(server.MaxConcurrentCapabilities == 1, "At most one capability probe runs at a time");
        Log("PASS: all connection scenarios; network discovery real, power changes and scan transfer simulated over loopback HTTP");
    }

    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name));
        encoder.Save(file);
    }

    internal sealed class DeviceServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private int activeCapabilities;
        public int MaxConcurrentCapabilities;
        public volatile bool Online;
        public volatile string Uuid = "device-a";
        public string Model = "Simuliertes Gerät · Büro";
        public readonly ConcurrentQueue<DateTime> CapabilityRequests = new();
        public Uri Address { get; }
        private readonly byte[] jpeg;

        public DeviceServer()
        {
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(32, 48, 200, 200, PixelFormats.Gray8, null, Enumerable.Repeat((byte)220, 32 * 48).ToArray(), 32)));
            using var image = new MemoryStream();
            encoder.Save(image);
            jpeg = image.ToArray();
            listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
            _ = Accept();
        }

        private async Task Accept()
        {
            try
            {
                while (!stop.IsCancellationRequested) _ = Respond(await listener.AcceptTcpClientAsync(stop.Token));
            }
            catch (OperationCanceledException) { }
        }

        private async Task Respond(TcpClient client)
        {
            using (client)
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(stop.Token) ?? "";
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                var path = line.Split(' ')[1];
                var status = 200;
                var body = Encoding.UTF8.GetBytes("<Status><State>Idle</State></Status>");
                var headers = "Content-Type: text/xml\r\n";
                if (path == "/eSCL/ScannerCapabilities")
                {
                    CapabilityRequests.Enqueue(DateTime.UtcNow);
                    var active = Interlocked.Increment(ref activeCapabilities);
                    MaxConcurrentCapabilities = Math.Max(MaxConcurrentCapabilities, active);
                    try
                    {
                        if (!Online) { status = 503; body = []; }
                        else
                        {
                            await Task.Delay(300, stop.Token);
                            body = Encoding.UTF8.GetBytes($"""
                                <s:ScannerCapabilities xmlns:s="http://schemas.hp.com/imaging/escl/2011/05/03" xmlns:p="http://www.pwg.org/schemas/2010/12/sm">
                                <p:MakeAndModel>{Model}</p:MakeAndModel><s:UUID>{Uuid}</s:UUID><p:Version>2.0</p:Version>
                                <s:PlatenInputCaps><s:MaxWidth>2550</s:MaxWidth><s:MaxHeight>3508</s:MaxHeight>
                                <s:ColorMode>RGB24</s:ColorMode><s:ColorMode>Grayscale8</s:ColorMode><p:DocumentFormat>image/jpeg</p:DocumentFormat>
                                <s:DiscreteResolution><s:XResolution>75</s:XResolution><s:YResolution>75</s:YResolution></s:DiscreteResolution>
                                <s:DiscreteResolution><s:XResolution>200</s:XResolution><s:YResolution>200</s:YResolution></s:DiscreteResolution>
                                <s:DiscreteResolution><s:XResolution>300</s:XResolution><s:YResolution>300</s:YResolution></s:DiscreteResolution>
                                </s:PlatenInputCaps></s:ScannerCapabilities>
                                """);
                        }
                    }
                    finally { Interlocked.Decrement(ref activeCapabilities); }
                }
                else if (line.StartsWith("POST ")) { status = 201; headers += "Location: /eSCL/ScanJobs/test\r\n"; body = []; }
                else if (path.EndsWith("NextDocument")) { await Task.Delay(4500, stop.Token); body = jpeg; headers = "Content-Type: image/jpeg\r\n"; }
                else if (line.StartsWith("DELETE ")) { status = 204; body = []; }
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\n{headers}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, stop.Token);
                await stream.WriteAsync(body, stop.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException) { }
        }

        public void Dispose() { stop.Cancel(); listener.Stop(); stop.Dispose(); }
    }
}
