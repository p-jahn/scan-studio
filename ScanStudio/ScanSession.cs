using System.IO;
using System.Net.Http;
using System.Text.Json.Serialization;

namespace ScanStudio;

public sealed class ScanJob
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string Kind { get; init; }
    public string State { get; internal set; } = "working";
    public string Message { get; internal set; } = "";
    public object? Result { get; internal set; }
    public string? Error { get; internal set; }
    public int? ProgressPercent { get; private set; }
    public double? ExpectedSeconds { get; internal set; }
    public bool ProgressIsEstimated => Kind == "scan" && State == "working" && ExpectedSeconds is not null;
    public event EventHandler? ProgressChanged;
    internal void ReportProgress(int percent)
    {
        if (ProgressPercent == percent) return;
        ProgressPercent = percent;
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    [JsonIgnore] public Task Completion { get; internal set; } = Task.CompletedTask;
    [JsonIgnore] internal CancellationTokenSource Cancellation { get; } = new();
}

// Mutations run on the application's dispatcher. CPU work uses frozen images off-thread.
// This state belongs to the application, not to a window or an MCP connection.
public sealed class ScanSession : IAsyncDisposable
{
    private readonly HttpClient http;
    private readonly string profile;
    private readonly TimeProvider timeProvider;
    private readonly OcrService ocr = new();
    private readonly Dictionary<string, (string Signature, ScanJob Job)> requests = [];
    private readonly Dictionary<string, ScanJob> jobs = [];
    private CancellationTokenSource? probeCancellation;
    private Task? probe;
    private bool disposed;
    private ScanJob? currentJob;
    public ScanDocument Document { get; } = new();
    public PrinterDevice? Device { get; private set; }
    public ScannerCapabilities? Capabilities { get; private set; }
    public DeviceStatus? Status { get; private set; }
    public DateTimeOffset? StatusAt { get; private set; }
    public string ConnectionError { get; private set; } = "";
    public string Message { get; private set; } = Text.Get("StartHint");
    public bool Busy => currentJob is not null;
    public ScanJob? LatestJob { get; private set; }
    public ScanPage? QuickPreview { get; private set; }
    public string ExportDirectory { get; }
    public event EventHandler? Changed;

    public ScanSession(string profileDirectory, HttpClient? client = null, string? exportDirectory = null, TimeProvider? timeProvider = null)
    {
        profile = profileDirectory;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        http = client ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        Device = PrinterDevice.Load(profile);
        ExportDirectory = exportDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scans");
        Document.Changed += (_, _) => Notify();
    }

    public void EnsureIdle()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Busy) throw new InvalidOperationException("busy: Finish or cancel the current operation first.");
    }

    public async Task SelectDeviceAsync(PrinterDevice selected)
    {
        var job = StartJob("connect", null, "", TimeSpan.FromSeconds(20), _ =>
        {
            selected.Save(profile);
            Device = selected; Capabilities = null; Status = null; StatusAt = null;
            return Task.FromResult<object?>(null);
        });
        await job.Completion;
        if (job.State != "completed") throw new InvalidOperationException(job.Error ?? "Device selection cancelled.");
        await CheckConnectionAsync();
    }

    public Task CheckConnectionAsync()
    {
        if (disposed || Busy || Device is null || probe is { IsCompleted: false }) return probe ?? Task.CompletedTask;
        return probe = ProbeAsync();
    }

    private async Task ProbeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        probeCancellation = timeout;
        var selected = Device!;
        try
        {
            var client = new ScannerClient(http, selected.Address);
            var caps = await client.GetCapabilitiesAsync(timeout.Token);
            if (selected.Uuid is not null && !string.Equals(selected.Uuid, caps.Uuid, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Text.Get("WrongDevice"));
            var reconnecting = Capabilities is null;
            Capabilities = caps;
            Device = new(caps.Model, selected.Address, caps.Uuid);
            ConnectionError = "";
            if (Device != selected) Device.Save(profile);
            if (reconnecting)
            {
                try { await ReadStatusAsync(timeout.Token); }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Xml.XmlException) { }
            }
        }
        catch (Exception e)
        {
            if (!disposed && !Busy)
            {
                Capabilities = null; Status = null; StatusAt = null;
                ConnectionError = e is OperationCanceledException ? Text.Get("DeviceNotResponding") : e.Message;
            }
        }
        finally { probeCancellation = null; Notify(); }
    }

    public async Task<DeviceStatus> RefreshStatusAsync()
    {
        var job = StartJob("status", null, "", TimeSpan.FromSeconds(20), async token =>
        {
            if (Device is null || Capabilities is null) throw new InvalidOperationException("device_offline: No configured device is online.");
            await ReadStatusAsync(token);
            return Status;
        });
        await job.Completion;
        if (job.State != "completed") throw new InvalidOperationException(job.Error ?? "Status refresh cancelled.");
        return Status!;
    }

    private async Task ReadStatusAsync(CancellationToken token)
    {
        Status = await new ScannerClient(http, Device!.Address).GetStatusAsync(token);
        StatusAt = DateTimeOffset.Now;
    }

    public ScanJob Scan(ScanSettings settings, string? requestId = null)
    {
        var documentId = Document.Id;
        return StartJob("scan", requestId, $"{documentId}:{settings}", TimeSpan.FromMinutes(5), async token =>
        {
            if (Device is null || Capabilities is null) throw new InvalidOperationException("device_offline: No configured device is online.");
            var job = currentJob!;
            job.ExpectedSeconds = ScanTiming.ExpectedSeconds(Capabilities, settings);
            if (job.ExpectedSeconds is not null) job.ReportProgress(0);
            SetMessage(settings.Preview ? Text.Get("ScanningPreview") : Text.Get("ScanningPage", settings.Dpi));
            using var progressStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var progress = ReportScanProgressAsync(job, progressStop.Token);
            try
            {
                var bytes = await new ScannerClient(http, Device.Address).ScanAsync(Capabilities, settings, token);
                var page = await Task.Run(() => ScanPage.FromJpeg(bytes, settings.Dpi, settings.ColorMode), token);
                token.ThrowIfCancellationRequested();
                if (settings.Preview) QuickPreview = page;
                else Document.Add(page);
                SetMessage(settings.Preview ? Text.Get("PreviewFinished") : Text.Get("PageAdded", page.Number));
                return new { documentId, pageId = page.Id, preview = settings.Preview };
            }
            finally { progressStop.Cancel(); await progress; }
        });
    }

    private async Task ReportScanProgressAsync(ScanJob job, CancellationToken token)
    {
        if (job.ExpectedSeconds is not { } expected) return;
        var started = timeProvider.GetTimestamp();
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), timeProvider, token);
                var elapsed = timeProvider.GetElapsedTime(started).TotalSeconds;
                // Omit a final intermediate step less than one second before expected completion.
                if (expected - elapsed < 1) return;
                var percent = Math.Min(95, (int)(elapsed / expected * 100));
                if (percent != job.ProgressPercent) { job.ReportProgress(percent); Notify(); }
                if (percent == 95) return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public ScanJob Recognize(IReadOnlyList<string> pageIds, string? requestId = null)
    {
        return StartJob("ocr", requestId, $"{Document.Id}:{string.Join(',', pageIds)}", TimeSpan.FromMinutes(10), async token =>
        {
            var selected = pageIds.Select(id => Document.GetPage(id)).ToArray();
            if (selected.Length == 0) throw new ArgumentException("invalid_pages: Select at least one page.");
            foreach (var page in selected)
            {
                token.ThrowIfCancellationRequested();
                SetMessage(Text.Get("OcrSavingPage", page.Number, selected.Length));
                if (page.Ocr is null && !page.SetOcr(await ocr.RecognizeAsync(page, token)))
                    throw new InvalidOperationException("revision_conflict: Page changed during recognition.");
            }
            return new { documentId = Document.Id, pageIds, wordCount = selected.Sum(p => p.Ocr!.Words.Count) };
        });
    }

    public Task<PageOcr> RecognizePreviewAsync(ScanPage page, CancellationToken token) => ocr.RecognizeAsync(page, token);

    public ScanJob Export(string? targetPath, bool includeOcr, bool overwrite = false, string? requestId = null, string[]? pageIds = null, long? expectedRevision = null)
    {
        var path = targetPath ?? Path.Combine(ExportDirectory, $"Scan-{DateTime.Now:yyyy-MM-dd-HHmmss-fff}.pdf");
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("invalid_path: Supply an absolute Windows path ending in .pdf.");
        // An omitted filename must remain stable when an acknowledged request is retried.
        var signature = $"{Document.Id}:{expectedRevision}:{targetPath}:{includeOcr}:{overwrite}:{string.Join(',', pageIds ?? [])}";
        return StartJob("export", requestId, signature, TimeSpan.FromMinutes(10), async token =>
        {
            if (expectedRevision is { } expected && Document.Revision != expected) throw new InvalidOperationException("revision_conflict: Read document_get before exporting.");
            var snapshot = pageIds is null ? Document.Pages.ToArray() : pageIds.Select(id => Document.GetPage(id)).ToArray();
            if (snapshot.Length == 0 || snapshot.Distinct().Count() != snapshot.Length) throw new ArgumentException("invalid_pages: Select at least one page, without duplicates.");
            var revision = Document.Revision;
            var fullDocument = snapshot.SequenceEqual(Document.Pages);
            if (File.Exists(path) && !overwrite) throw new IOException("file_exists: The target already exists. Choose another name or explicitly allow overwrite.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (includeOcr)
                foreach (var page in snapshot)
                {
                    SetMessage(Text.Get("OcrSavingPage", page.Number, snapshot.Length));
                    token.ThrowIfCancellationRequested();
                    if (page.Ocr is null && !page.SetOcr(await ocr.RecognizeAsync(page, token)))
                        throw new InvalidOperationException("revision_conflict: Page changed during recognition.");
                }
            token.ThrowIfCancellationRequested();
            SetMessage(Text.Get("SavingPdf"));
            var embeddedWordCount = await Task.Run(() => PdfExporter.Save(snapshot, path, includeOcr, overwrite));
            if (fullDocument) Document.Saved();
            SetMessage(Text.Get("PdfSaved", snapshot.Length, path));
            return new { path, documentId = Document.Id, revision, pages = snapshot.Length, ocrEnabled = includeOcr, embeddedWordCount };
        });
    }

    public void NewDocument(bool discard)
    {
        EnsureIdle();
        if ((Document.Dirty || Document.RemovedPages.Count > 0) && !discard)
            throw new InvalidOperationException("confirmation_required: Starting a new document discards the current pages and recycle bin. Set discard=true to confirm.");
        Document.New(); QuickPreview = null;
        LatestJob = null;
        SetMessage(Text.Get("NewDocumentHint"));
    }

    public ScanJob GetJob(string id) => jobs.GetValueOrDefault(id) ?? throw new InvalidOperationException("job_not_found: Unknown job ID.");
    public void CancelJob(string id) { var job = GetJob(id); if (job.State == "working") job.Cancellation.Cancel(); }
    public void CancelCurrent() => currentJob?.Cancellation.Cancel();

    private ScanJob StartJob(string kind, string? requestId, string signature, TimeSpan timeout, Func<CancellationToken, Task<object?>> action)
    {
        if (requestId is not null && requests.TryGetValue(requestId, out var previous))
        {
            if (previous.Signature != $"{kind}:{signature}") throw new InvalidOperationException("request_conflict: This request ID already has different arguments.");
            return previous.Job;
        }
        EnsureIdle();
        var job = new ScanJob { Kind = kind };
        job.Cancellation.CancelAfter(timeout);
        currentJob = job;
        LatestJob = job;
        jobs.Add(job.Id, job);
        if (requestId is not null) requests.Add(requestId, ($"{kind}:{signature}", job));
        job.Completion = ExecuteAsync();
        return job;

        async Task ExecuteAsync()
        {
            Notify();
            try
            {
                probeCancellation?.Cancel();
                if (probe is not null) await probe;
                job.Cancellation.Token.ThrowIfCancellationRequested();
                job.Result = await action(job.Cancellation.Token);
                job.State = "completed";
                if (job.Kind == "scan") job.ReportProgress(100);
            }
            catch (OperationCanceledException) { job.State = "cancelled"; SetMessage(Text.Get("Canceled")); }
            catch (Exception error) { job.State = "failed"; job.Error = error.Message; SetMessage(Text.Get("OperationFailed", error.Message)); }
            finally
            {
                currentJob = null;
                job.Cancellation.Dispose();
                Notify();
            }
        }
    }

    private void SetMessage(string message) { Message = message; if (currentJob is not null) currentJob.Message = message; Notify(); }
    private void Notify() => Changed?.Invoke(this, EventArgs.Empty);

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        probeCancellation?.Cancel();
        if (probe is not null) await probe;
        if (currentJob is { } job) { job.Cancellation.Cancel(); await job.Completion; }
        await ocr.DisposeAsync();
        http.Dispose();
    }
}
