using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf.IO;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace ScanStudio.Tests;

public sealed class SessionTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ScanStudioTests", Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }

    [Fact]
    public void RemovedPagesRestoreTheirOriginalAndEditsInTheCurrentPageOrder()
    {
        var d = new ScanDocument();
        var a = Page(); var b = Page(); var c = Page(); var appended = Page();
        d.Add(a); d.Add(b); d.Add(c);
        b.Adjustments = new(-12, 31, 6); b.Rotation = 270;
        var ocr = new PageOcr(b.OcrBackend, b.OcrLanguage, b.Adjustments, [new("Retained", new Rect(5, 9, 30, 12))]);
        b.SetOcr(ocr);
        d.Remove([b.Id]);
        d.Reorder([c.Id, a.Id]);
        d.Add(appended);
        d.Restore([b.Id]);
        Assert.Equal(new[] { c, b, a, appended }, d.Pages);
        Assert.Equal(new[] { 1, 2, 3, 4 }, d.Pages.Select(p => p.Number));
        Assert.Same(b, d.GetPage(b.Id));
        Assert.Same(ocr, b.Ocr);
        Assert.Equal(new ImageAdjustments(-12, 31, 6), b.Adjustments);
        Assert.Equal(270, b.Rotation);
        Assert.Empty(d.RemovedPages);
        var revision = d.Revision;
        Assert.Throws<InvalidOperationException>(() => d.Remove([a.Id, "missing"]));
        Assert.Equal(4, d.Pages.Count);
        Assert.Equal(revision, d.Revision);
    }

    [Fact]
    public async Task OnlySuccessfulFullDocumentExportPurgesTheRecycleBinAndRetriesDoNotWriteAgain()
    {
        await using var session = new ScanSession(directory, exportDirectory: Path.Combine(directory, "scans"));
        var a = Page(); var b = Page(); var removed = Page();
        session.Document.Add(a); session.Document.Add(b); session.Document.Add(removed);
        session.Document.Remove([removed.Id]);
        Directory.CreateDirectory(directory);
        var existing = Path.Combine(directory, "existing.pdf");
        File.WriteAllText(existing, "do not overwrite");
        var failed = session.Export(existing, false);
        await failed.Completion;
        Assert.Equal("failed", failed.State);
        Assert.Equal("do not overwrite", File.ReadAllText(existing));
        Assert.Same(removed, Assert.Single(session.Document.RemovedPages));

        var subset = session.Export(Path.Combine(directory, "subset.pdf"), false, pageIds: [b.Id]);
        await subset.Completion;
        Assert.Equal("completed", subset.State);
        Assert.Single(session.Document.RemovedPages);
        Assert.True(session.Document.Dirty);
        using (var pdf = PdfReader.Open(Path.Combine(directory, "subset.pdf"), PdfDocumentOpenMode.Import)) Assert.Single(pdf.Pages);

        var revision = session.Document.Revision;
        var full = session.Export(null, false, requestId: "save-once", expectedRevision: revision);
        await full.Completion;
        Assert.Equal("completed", full.State);
        Assert.Empty(session.Document.RemovedPages);
        Assert.False(session.Document.Dirty);
        Assert.Throws<InvalidOperationException>(() => session.Document.GetPage(removed.Id, true));
        var output = Assert.Single(Directory.GetFiles(session.ExportDirectory, "*.pdf"));
        using (var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import)) Assert.Equal(2, pdf.PageCount);
        Assert.Same(full, session.Export(null, false, requestId: "save-once", expectedRevision: revision));
        Assert.Single(Directory.GetFiles(session.ExportDirectory));
        Assert.Throws<InvalidOperationException>(() => session.Export(null, true, requestId: "save-once", expectedRevision: revision));
    }

    [Theory]
    [InlineData(true, false, 3)]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    public async Task ExportReportsOcrModeAndOnlyWordsActuallyEmbedded(bool includeOcr, bool emptyRecognition, int expectedWords)
    {
        await using var session = new ScanSession(directory, exportDirectory: Path.Combine(directory, "scans"));
        var first = Page(); var second = Page(); var removed = Page();
        first.SetOcr(new(first.OcrBackend, first.OcrLanguage, first.Adjustments, emptyRecognition ? [] :
            [new("Alpha", new Rect(5, 5, 30, 10)), new("Beta", new Rect(5, 25, 25, 10)),
             new(" ", new Rect(5, 45, 20, 10)), new("Skipped", new Rect(5, 65, 0, 10))]));
        second.SetOcr(new(second.OcrBackend, second.OcrLanguage, second.Adjustments, emptyRecognition ? [] :
            [new("Gamma", new Rect(5, 5, 30, 10))]));
        removed.SetOcr(new(removed.OcrBackend, removed.OcrLanguage, removed.Adjustments,
            [new("Removed", new Rect(5, 5, 30, 10))]));
        session.Document.Add(first); session.Document.Add(second); session.Document.Add(removed);
        session.Document.Remove([removed.Id]);

        var job = session.Export(null, includeOcr);
        await job.Completion;
        Assert.Equal("completed", job.State);
        var result = System.Text.Json.JsonSerializer.SerializeToElement(job.Result);
        Assert.Equal(includeOcr, result.GetProperty("ocrEnabled").GetBoolean());
        Assert.Equal(expectedWords, result.GetProperty("embeddedWordCount").GetInt32());
        Assert.Equal(2, result.GetProperty("pages").GetInt32());
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(result.GetProperty("path").GetString()!);
        Assert.Equal(includeOcr && !emptyRecognition ? "AlphaBeta" : "", pdf.GetPage(1).Text);
        Assert.Equal(includeOcr && !emptyRecognition ? "Gamma" : "", pdf.GetPage(2).Text);
    }

    [Fact]
    public async Task CancelledScanIsExclusiveIdempotentAndPreservesRemovedPages()
    {
        var transfer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = 0; var released = false;
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posted++;
                var response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.Location = new Uri("/eSCL/ScanJobs/test", UriKind.Relative);
                return response;
            }
            if (request.Method == HttpMethod.Delete) { released = true; return new(HttpStatusCode.NoContent); }
            if (request.RequestUri!.AbsolutePath.EndsWith("NextDocument"))
            {
                transfer.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(Capabilities) };
        }));
        new PrinterDevice("Test scanner", new Uri("http://scanner.invalid"), "test").Save(directory);
        await using var session = new ScanSession(directory, client);
        await session.CheckConnectionAsync();
        Assert.NotNull(session.Capabilities);
        var page = Page(); session.Document.Add(page); session.Document.Remove([page.Id]);
        var settings = new ScanSettings(300, "RGB24", true);
        var job = session.Scan(settings, "scan-once");
        await transfer.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(job.ExpectedSeconds);
        Assert.Null(job.ProgressPercent);
        Assert.True(session.Busy);
        Assert.Same(job, session.Scan(settings, "scan-once"));
        Assert.Throws<InvalidOperationException>(() => session.Scan(settings, "other-scan"));
        Assert.Throws<InvalidOperationException>(() => session.NewDocument(true));
        session.CancelJob(job.Id);
        await job.Completion;
        Assert.Equal("cancelled", session.GetJob(job.Id).State);
        Assert.NotEqual(100, job.ProgressPercent);
        Assert.True(released);
        Assert.Equal(1, posted);
        Assert.Empty(session.Document.Pages);
        Assert.Single(session.Document.RemovedPages);
        Assert.False(session.Busy);
        Assert.Same(job, session.Scan(settings, "scan-once"));
        Assert.Throws<InvalidOperationException>(() => session.NewDocument(false));
        var previous = session.Document.Id;
        session.NewDocument(true);
        Assert.NotEqual(previous, session.Document.Id);
        Assert.Empty(session.Document.RemovedPages);
    }

    [Theory]
    [InlineData(75, "Grayscale8", true, true, 3.3184, false)]
    [InlineData(75, "RGB24", true, false, 4.9131, false)]
    [InlineData(75, "RGB24", false, false, 4.9516, false)]
    [InlineData(300, "Grayscale8", true, false, 6.1664, false)]
    [InlineData(600, "RGB24", true, false, 68.6673, false)]
    [InlineData(75, "Grayscale8", true, true, 3.3184, true)]
    public async Task ScanProgressIsThrottledSkipsTheLastSubsecondStepAndCompletesOnlyOnSuccess(
        int dpi, string mode, bool a4, bool preview, double expectedSeconds, bool cancel)
    {
        var clock = new FakeTimeProvider();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jpeg = Page().Jpeg;
        var capabilities = Capabilities.Replace("Test scanner", "DeskJet 2700 All-in-One Printer series")
            .Replace("<scan:SettingProfile>", """
                <scan:SettingProfile><scan:ColorMode>Grayscale8</scan:ColorMode>
                <scan:DiscreteResolution><scan:XResolution>75</scan:XResolution><scan:YResolution>75</scan:YResolution></scan:DiscreteResolution>
                <scan:DiscreteResolution><scan:XResolution>600</scan:XResolution><scan:YResolution>600</scan:YResolution></scan:DiscreteResolution>
                """);
        using var client = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.Location = new Uri("/eSCL/ScanJobs/progress", UriKind.Relative);
                return response;
            }
            if (request.RequestUri!.AbsolutePath.EndsWith("NextDocument"))
            {
                await release.Task.WaitAsync(token);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(jpeg) };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(capabilities) };
        }));
        new PrinterDevice("Test scanner", new Uri("http://scanner.invalid"), "test").Save(directory);
        await using var session = new ScanSession(directory, client, timeProvider: clock);
        await session.CheckConnectionAsync();
        var job = session.Scan(new(dpi, mode, a4, preview));
        Assert.Equal(expectedSeconds, job.ExpectedSeconds!.Value, 4);
        Assert.Equal(0, job.ProgressPercent);
        Assert.True(job.ProgressIsEstimated);
        var updates = new List<(DateTimeOffset At, int Percent)>();
        job.ProgressChanged += (_, _) => updates.Add((clock.GetUtcNow(), job.ProgressPercent!.Value));
        async Task Advance(double seconds, int? expected = null)
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChange(object? sender, EventArgs e) => changed.TrySetResult();
            job.ProgressChanged += OnChange;
            clock.Advance(TimeSpan.FromSeconds(seconds));
            if (expected is not null) await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            else await Task.Delay(30);
            job.ProgressChanged -= OnChange;
            if (expected is not null) Assert.Equal(expected, job.ProgressPercent);
        }
        await Advance(0.999);
        Assert.Empty(updates);
        await Advance(0.001, (int)(100 / expectedSeconds));
        await Advance(expectedSeconds - 2.1, Math.Min(95, (int)((expectedSeconds - 1.1) / expectedSeconds * 100)));
        var beforeLastStep = job.ProgressPercent;
        var count = updates.Count;
        await Advance(1);
        await Advance(10);
        Assert.Equal(beforeLastStep, job.ProgressPercent);
        Assert.Equal(count, updates.Count);
        Assert.Equal("working", job.State);
        Assert.All(updates.Zip(updates.Skip(1)), pair => Assert.True((pair.Second.At - pair.First.At).TotalSeconds >= 1));
        if (cancel) session.CancelJob(job.Id); else release.SetResult();
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(cancel ? "cancelled" : "completed", job.State);
        Assert.False(job.ProgressIsEstimated);
        if (cancel) Assert.DoesNotContain(updates, u => u.Percent == 100);
        else { Assert.Equal(100, job.ProgressPercent); Assert.Equal(100, updates[^1].Percent); }
    }

    private static ScanPage Page()
    {
        var bitmap = BitmapSource.Create(80, 120, 100, 100, PixelFormats.Rgb24, null, Enumerable.Repeat((byte)220, 80 * 120 * 3).ToArray(), 80 * 3);
        bitmap.Freeze();
        var encoder = new JpegBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream);
        return ScanPage.FromJpeg(stream.ToArray(), 100, "RGB24");
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private const string Capabilities = """
        <scan:ScannerCapabilities xmlns:scan="http://schemas.hp.com/imaging/escl/2011/05/03" xmlns:pwg="http://www.pwg.org/schemas/2010/12/sm">
          <pwg:Version>2.63</pwg:Version><pwg:MakeAndModel>Test scanner</pwg:MakeAndModel><scan:UUID>test</scan:UUID>
          <scan:Platen><scan:PlatenInputCaps><scan:MaxWidth>2550</scan:MaxWidth><scan:MaxHeight>3508</scan:MaxHeight>
            <scan:SettingProfile><scan:ColorMode>RGB24</scan:ColorMode><pwg:DocumentFormat>image/jpeg</pwg:DocumentFormat>
              <scan:DiscreteResolution><scan:XResolution>300</scan:XResolution><scan:YResolution>300</scan:YResolution></scan:DiscreteResolution>
            </scan:SettingProfile>
          </scan:PlatenInputCaps></scan:Platen>
        </scan:ScannerCapabilities>
        """;
}
