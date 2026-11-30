using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ModelContextProtocol.Client;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ScanStudio;

#pragma warning disable WPF0001

internal static class McpSmoke
{
    private static string output = "";
    private static MainWindow window = null!;
    private static T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        File.AppendAllText(Path.Combine(output, "mcp.log"), "PASS: " + message + "\n");
    }
    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (!condition()) { if (DateTime.UtcNow > deadline) throw new TimeoutException("MCP UI did not settle."); await Task.Delay(30); }
    }

    public static void RunApplication(string directory, bool real)
    {
        output = directory;
        using var fake = real ? null : new ConnectionSmoke.DeviceServer { Online = true, Model = "DeskJet 2700 All-in-One Printer series" };
        var profile = Path.Combine(output, "profile");
        var device = real ? PrinterDevice.Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanStudio"))
            ?? throw new InvalidOperationException("No previously configured real device.") : new PrinterDevice("Synthetic test scanner", fake!.Address, "device-a");
        device.Save(profile);
        using var free = new TcpListener(IPAddress.Loopback, 0); free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
        LocalMcpServer.SaveSettingsAsync(profile, new() { Port = port }).GetAwaiter().GetResult();
        var app = new App(profile); app.InitializeComponent();
        app.Startup += async (_, _) =>
        {
            try { await Run(app, real); }
            catch (Exception error) { File.AppendAllText(Path.Combine(output, "mcp.log"), error + "\n"); Environment.Exit(1); }
        };
        app.Run();
    }

    private static async Task Run(App app, bool real)
    {
        await Until(() => app.Session?.Capabilities is not null);
        window = (MainWindow)app.MainWindow;
        var session = app.Session!;
        Check(!window.IsVisible && !app.McpRunning, "Background startup creates no visible window; MCP defaults to off");
        app.OpenWindow();
        Check(window.IsVisible && window.HideOnClose, "Opening the background app reuses its shared window");
        Control<TabItem>("AutomationTab").IsSelected = true;
        Control<CheckBox>("McpEnabledCheck").IsChecked = true;
        await Until(() => Control<CheckBox>("McpEnabledCheck").IsEnabled);
        Check(app.McpRunning, "MCP starts successfully: " + app.McpStatus);
        Check((await LocalMcpServer.LoadSettingsAsync(app.ProfileDirectory)).Enabled, "Explicit UI consent persists MCP access");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var endpoint = new Uri($"http://127.0.0.1:{app.McpSettings.Port}/mcp");
        using (var unauthorized = await http.GetAsync(endpoint)) Check(unauthorized.StatusCode == HttpStatusCode.Unauthorized, "Loopback requests still require authentication");
        using (var badOrigin = new HttpRequestMessage(HttpMethod.Get, endpoint))
        {
            badOrigin.Headers.Add("Origin", "https://untrusted.invalid");
            badOrigin.Headers.Add("Authorization", "Bearer " + app.McpSettings.BearerToken);
            using var response = await http.SendAsync(badOrigin);
            Check(response.StatusCode == HttpStatusCode.Forbidden, "Browser requests from another origin are rejected");
        }
        using (var badHost = new HttpRequestMessage(HttpMethod.Get, endpoint))
        {
            badHost.Headers.Host = $"localhost:{app.McpSettings.Port}";
            using var response = await http.SendAsync(badHost);
            Check(response.StatusCode == HttpStatusCode.BadRequest, "Alternate Host values are rejected before tools execute");
        }
        await using var transport = new HttpClientTransport(new() { Endpoint = endpoint, TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + app.McpSettings.BearerToken } }, http);
        await using var client = await McpClient.CreateAsync(transport);
        var tools = await client.ListToolsAsync();
        Check(tools.Any(t => t.Name == "page_get_preview") && tools.Any(t => t.Name == "job_cancel"), "SDK client initializes and discovers application tools");
        var status = await Call(client, "device_get_status", new() { ["refresh"] = true });
        Check(status.GetProperty("online").GetBoolean() && status.GetProperty("capturedAt").ValueKind == JsonValueKind.String, "Device diagnostics include a capture timestamp");

        var id = session.Document.Id;
        var updates = new List<(double Seconds, double Percent)>();
        var clock = Stopwatch.StartNew();
        var firstUpdate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<ProgressNotificationValue>(p =>
        {
            updates.Add((clock.Elapsed.TotalSeconds, p.Progress));
            if (p.Progress > 0 && p.Progress < 100) firstUpdate.TrySetResult();
        });
        Control<TabItem>("ScanTab").IsSelected = true;
        var waitingPreview = client.CallToolAsync("scan_start", new Dictionary<string, object?> { ["documentId"] = id, ["requestId"] = "quick-preview", ["preview"] = true, ["colorMode"] = "Grayscale8" }, progress);
        await firstUpdate.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Check(!waitingPreview.IsCompleted && !Control<ProgressBar>("BusyProgress").IsIndeterminate && Control<ProgressBar>("BusyProgress").Value > 0, "HTTP streams estimated progress while the scan is running and the UI shows the same determinate progress");
        app.ThemeMode = ThemeMode.Light; await Task.Delay(100); Capture("scan-progress-light.png");
        app.ThemeMode = ThemeMode.Dark; await Task.Delay(100); Capture("scan-progress-dark.png");
        var quickResult = await waitingPreview;
        Check(quickResult.IsError != true && quickResult.StructuredContent!.Value.GetProperty("state").GetString() == "completed", "Default MCP scan waits and returns the completed job without polling");
        await Until(() => updates.Count > 0 && updates[^1].Percent == 100);
        Check(updates.Select(p => p.Percent).SequenceEqual(new double[] { 0, 30, 60, 100 }), "Short scan omits the subsecond final intermediate step and jumps directly to 100 on completion");
        Check(updates.Take(updates.Count - 1).Zip(updates.Skip(1).Take(updates.Count - 2)).All(p => p.Second.Seconds - p.First.Seconds >= 0.95), "Intermediate MCP notifications are throttled to at most 1 Hz");
        Check(Control<ProgressBar>("BusyProgress").Value == 100 && !session.Busy, "UI reaches 100 only after the scan successfully completes");
        Capture("scan-completed-dark.png");
        app.ThemeMode = ThemeMode.Light; await Task.Delay(100); Capture("scan-completed-light.png");
        Check(session.QuickPreview?.Dpi == 75 && session.Document.Pages.Count == 0, "MCP preview without DPI uses 75 DPI and adds no PDF page");
        Check(Control<Button>("PreviewButton").IsEnabled, "UI preview is available on a scanner supporting 75 DPI");
        var invalidPreview = await Call(client, "scan_start", new() { ["documentId"] = id, ["requestId"] = "invalid-preview", ["preview"] = true, ["dpi"] = 300 }, error: true);
        var invalidJob = session.GetJob(invalidPreview.GetProperty("id").GetString()!);
        await invalidJob.Completion;
        Check(invalidJob.State == "failed" && session.Document.Pages.Count == 0, "MCP preview rejects explicitly requested 300 DPI");
        var previousPreview = session.QuickPreview;
        Control<ComboBox>("DpiBox").SelectedItem = 300;
        Control<Button>("PreviewButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !session.Busy && !ReferenceEquals(previousPreview, session.QuickPreview));
        Check(session.QuickPreview?.Dpi == 75 && session.Document.Pages.Count == 0, "UI preview uses 75 DPI even with 300 DPI selected for document scans");
        var scan = await Call(client, "scan_start", new() { ["documentId"] = id, ["requestId"] = "physical-scan", ["wait"] = false });
        var jobId = scan.GetProperty("id").GetString()!;
        var duplicate = await Call(client, "scan_start", new() { ["documentId"] = id, ["requestId"] = "physical-scan", ["wait"] = false });
        Check(duplicate.GetProperty("id").GetString() == jobId, "Retrying a scan request returns the same job, not another physical scan");
        await Finish(client, jobId);
        Check(session.Document.Pages[0].Dpi == 300, "MCP document scan without DPI still defaults to 300 DPI");
        Check(session.Document.Pages.Count == 1 && Control<ListBox>("PageList").Items.Count == 1, "MCP scan appears immediately in the desktop page list");
        window.Close();
        Check(!window.IsVisible && session.Document.Pages.Count == 1, "Closing the window preserves the running session and pages");
        var active = await Call(client, "document_get", new() { ["documentId"] = id });
        Check(active.GetProperty("pages").GetArrayLength() == 1, "MCP remains usable with the window hidden");
        if (real)
        {
            var ocr = await Call(client, "ocr_run", new() { ["documentId"] = id, ["requestId"] = "real-ocr" });
            await Finish(client, ocr.GetProperty("id").GetString()!);
            Check(session.Document.Pages[0].Ocr!.Words.Count > 0, "Windows OCR recognizes the actual physical test page");
        }
        var realSave = await Call(client, "pdf_export", new() { ["documentId"] = id, ["requestId"] = "scan-save", ["expectedRevision"] = session.Document.Revision,
            ["includeOcr"] = real, ["path"] = Path.Combine(output, "physical-scan.pdf") });
        await Finish(client, realSave.GetProperty("id").GetString()!);
        Check(File.Exists(Path.Combine(output, "physical-scan.pdf")), "Scanned page exports through MCP while the window is hidden");
        session.NewDocument(true); id = session.Document.Id;
        var first = OcrSmoke.CreatePage(); var second = OcrSmoke.CreatePage();
        session.Document.Add(first); session.Document.Add(second);
        app.OpenWindow(); Control<TabItem>("ScanTab").IsSelected = true;
        var adjust = new Dictionary<string, object?> { ["documentId"] = id, ["pageId"] = first.Id, ["expectedRevision"] = session.Document.Revision, ["contrast"] = 24, ["saturation"] = 18, ["rotation"] = 90 };
        await Call(client, "page_adjust", adjust);
        Check(first.Adjustments == new ImageAdjustments(0, 24, 18) && first.Rotation == 90, "MCP absolute corrections preserve omitted settings and rotate the selected page");
        await Until(() => !first.NeedsPreviewRefresh);
        Check(!ReferenceEquals(first.DisplayPreview, first.Preview), "MCP corrections refresh the thumbnail of a page not selected in the UI");
        await Call(client, "page_adjust", adjust, error: true);
        var stdio = new StdioClientTransport(new() { Command = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe"), Arguments = ["--app-stdio", app.ProfileDirectory, "--mcp-stdio"],
            StandardErrorLines = line => File.AppendAllText(Path.Combine(output, "stdio.log"), line + "\n") });
        await using (var bridge = await McpClient.CreateAsync(stdio, new() { InitializationTimeout = TimeSpan.FromSeconds(20) }))
        {
            var shared = await Call(bridge, "document_get", new() { ["documentId"] = id });
            Check(shared.GetProperty("pages").GetArrayLength() == 2, "Stdio application entry forwards into the same document as HTTP and UI");
            var preview = await bridge.CallToolAsync("page_get_preview", new Dictionary<string, object?> { ["documentId"] = id, ["pageId"] = first.Id });
            Check(preview.IsError != true, "Stdio preview returns successfully");
            var image = preview.Content.OfType<ImageContentBlock>().Single();
            using var bytes = new MemoryStream(image.DecodedData.ToArray());
            var bitmap = BitmapDecoder.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(image.MimeType == "image/jpeg" && bitmap.PixelWidth == 1400 && bitmap.PixelHeight == 1050, "Stdio preserves actual bounded/rotated MCP image bytes");
            var original = await bridge.CallToolAsync("page_get_preview", new Dictionary<string, object?> { ["documentId"] = id, ["pageId"] = first.Id, ["original"] = true });
            Check(!original.Content.OfType<ImageContentBlock>().Single().Data.Span.SequenceEqual(image.Data.Span), "Preview applies actual color corrections rather than returning the original pixels");
            var stdioUpdates = new List<double>();
            var stdioProgress = new Progress<ProgressNotificationValue>(p => stdioUpdates.Add(p.Progress));
            var stdioScan = await bridge.CallToolAsync("scan_start", new Dictionary<string, object?> { ["documentId"] = id, ["requestId"] = "stdio-progress", ["preview"] = true, ["colorMode"] = "Grayscale8" }, stdioProgress);
            await Until(() => stdioUpdates.Count > 0 && stdioUpdates[^1] == 100);
            Check(stdioScan.IsError != true && stdioUpdates.SequenceEqual(new double[] { 0, 30, 60, 100 }), "Stdio bridge forwards token-matched progress through to completion without polling");
        }
        if (!real)
        {
            using var cancelWait = new CancellationTokenSource();
            var retryArgs = new Dictionary<string, object?> { ["documentId"] = id, ["requestId"] = "rejoin-progress", ["preview"] = true, ["colorMode"] = "Grayscale8" };
            var detached = client.CallToolAsync("scan_start", retryArgs, cancellationToken: cancelWait.Token);
            await Until(() => session.LatestJob is { State: "working", ProgressPercent: > 0 });
            var originalJob = session.LatestJob!;
            cancelWait.Cancel();
            try { await detached; throw new Exception("Expected cancelled tool wait."); } catch (OperationCanceledException) { }
            Check(originalJob.State == "working", "Cancelling the MCP wait does not cancel the physical scan");
            var rejoined = await Call(client, "scan_start", retryArgs);
            Check(rejoined.GetProperty("id").GetString() == originalJob.Id && originalJob.State == "completed", "Retrying the same request rejoins the original scan instead of starting another one");
        }
        var recognize = await Call(client, "ocr_run", new() { ["documentId"] = id, ["requestId"] = "synthetic-ocr" });
        await Finish(client, recognize.GetProperty("id").GetString()!);
        var search = await Call(client, "ocr_search", new() { ["documentId"] = id, ["query"] = "invoice 12345", ["limit"] = 1 });
        Check(search.GetProperty("hits").GetArrayLength() == 1 && search.GetProperty("truncated").GetBoolean() && search.GetProperty("complete").GetBoolean(), "Phrase search spans recognized words, applies its limit and reports complete coverage");
        await Call(client, "pages_delete", new() { ["documentId"] = id, ["pageIds"] = new[] { first.Id }, ["expectedRevision"] = session.Document.Revision });
        Control<Expander>("RemovedPagesExpander").IsExpanded = true;
        Control<ListBox>("RemovedPageList").SelectedIndex = 0;
        window.UpdateLayout();
        Control<Button>("RestoreButton").BringIntoView();
        Check(Control<ListBox>("PageList").ActualHeight > 40, "Expanded recycle bin does not collapse the active page list");
        var normalHeight = window.Height;
        window.Height = 900;
        app.ThemeMode = ThemeMode.Dark; await Task.Delay(200); Capture("removed-pages-dark.png");
        app.ThemeMode = ThemeMode.Light; await Task.Delay(200); Capture("removed-pages-light.png");
        Control<Button>("RestoreButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReferenceEquals(first, session.Document.Pages[0]) && first.Ocr is not null && first.Adjustments.Contrast == 24, "UI restores an MCP-deleted page with OCR, corrections and original order");
        window.Height = normalHeight;
        Control<TabItem>("AutomationTab").IsSelected = true;
        Capture("mcp-enabled-light.png");
        app.ThemeMode = ThemeMode.Dark; await Task.Delay(200); Capture("mcp-enabled-dark.png");
        var save = await Call(client, "pdf_export", new() { ["documentId"] = id, ["requestId"] = "synthetic-save", ["expectedRevision"] = session.Document.Revision,
            ["path"] = Path.Combine(output, "searchable.pdf") });
        await Finish(client, save.GetProperty("id").GetString()!);
        var saved = (await Call(client, "job_get", new() { ["jobId"] = save.GetProperty("id").GetString() })).GetProperty("result");
        Check(saved.GetProperty("ocrEnabled").GetBoolean() && saved.GetProperty("embeddedWordCount").GetInt32() > 0,
            "Completed PDF export confirms default document OCR mode and embedded words over MCP");
        var imageOnly = await Call(client, "pdf_export", new() { ["documentId"] = id, ["requestId"] = "image-only-save", ["expectedRevision"] = session.Document.Revision,
            ["includeOcr"] = false, ["path"] = Path.Combine(output, "image-only.pdf") });
        await Finish(client, imageOnly.GetProperty("id").GetString()!);
        var imageOnlySaved = (await Call(client, "job_get", new() { ["jobId"] = imageOnly.GetProperty("id").GetString() })).GetProperty("result");
        Check(!imageOnlySaved.GetProperty("ocrEnabled").GetBoolean() && imageOnlySaved.GetProperty("embeddedWordCount").GetInt32() == 0,
            "Explicit image-only export overrides enabled document OCR and reports zero embedded words");
        Control<CheckBox>("McpEnabledCheck").IsChecked = false;
        await Until(() => !app.McpRunning && Control<CheckBox>("McpEnabledCheck").IsEnabled);
        Check(!(await LocalMcpServer.LoadSettingsAsync(app.ProfileDirectory)).Enabled, "Disabling MCP persists and stops the listener");
        Capture("mcp-disabled-dark.png");
        app.ThemeMode = ThemeMode.Light; await Task.Delay(200); Capture("mcp-disabled-light.png");
        await app.QuitAsync();
        Check(app.Windows.Count == 0, "Explicit Quit closes the main window and shared background session");
    }

    private static async Task<JsonElement> Call(McpClient client, string tool, Dictionary<string, object?> args, bool error = false)
    {
        var result = await client.CallToolAsync(tool, args);
        if ((result.IsError == true) != error) throw new Exception($"Unexpected tool result for {tool}: {string.Join(' ', result.Content.OfType<TextContentBlock>().Select(t => t.Text))}");
        return result.StructuredContent!.Value;
    }
    private static async Task Finish(McpClient client, string id)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (true)
        {
            var job = await Call(client, "job_get", new() { ["jobId"] = id });
            var state = job.GetProperty("state").GetString();
            if (state == "completed") return;
            if (state != "working") throw new Exception($"MCP job {id} ended as {state}: {job}");
            if (DateTime.UtcNow > deadline) throw new TimeoutException("MCP job exceeded deadline.");
            await Task.Delay(100);
        }
    }
    private static void Capture(string name)
    {
        window.UpdateLayout();
        if (Control<TabItem>("ScanTab").IsSelected && Control<Expander>("RemovedPagesExpander").IsExpanded)
        {
            Control<Button>("RestoreButton").BringIntoView();
            window.UpdateLayout();
        }
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32); image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(output, name)); encoder.Save(stream);
    }
}
