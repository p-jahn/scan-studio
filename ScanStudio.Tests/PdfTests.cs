using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf.IO;
using Xunit;

namespace ScanStudio.Tests;

public class PdfTests
{
    [Theory]
    [InlineData(0, 144, 216)]
    [InlineData(90, 216, 144)]
    [InlineData(180, 144, 216)]
    [InlineData(270, 216, 144)]
    public void ExportRetainsPageOrderPhysicalSizeAndRotation(int rotation, double width, double height)
    {
        var page = CreatePage(400, 600, 200);
        page.Rotation = rotation;
        var second = CreatePage(300, 100, 100);
        var directory = Path.Combine(Path.GetTempPath(), "ScanStudioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "scans.pdf");
        try
        {
            PdfExporter.Save([page, second], path);
            using var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            Assert.Equal(2, pdf.PageCount);
            Assert.Equal(width, pdf.Pages[0].Width.Point, 2);
            Assert.Equal(height, pdf.Pages[0].Height.Point, 2);
            Assert.Equal(216, pdf.Pages[1].Width.Point, 2);
            Assert.Equal(72, pdf.Pages[1].Height.Point, 2);
            Assert.NotEmpty(pdf.Pages[0].Contents.Elements);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(0, 18, 205.2)]
    [InlineData(90, 205.2, 126)]
    [InlineData(180, 126, 10.8)]
    [InlineData(270, 10.8, 18)]
    public void SearchableExportPreservesUnicodeAndRotatesTextWithImage(int rotation, double x, double y)
    {
        var page = CreatePage(400, 600, 200);
        page.Rotation = rotation;
        Assert.True(page.SetOcr(new(page.OcrBackend, page.OcrLanguage, page.Adjustments,
            [new("Grüße", new System.Windows.Rect(50, 30, 120, 40)), new("123", new System.Windows.Rect(210, 30, 60, 40))])));
        var path = Path.Combine(Path.GetTempPath(), $"scan-studio-{Guid.NewGuid():N}.pdf");
        try
        {
            PdfExporter.Save([page], path, includeOcr: true);
            using (var pdf = UglyToad.PdfPig.PdfDocument.Open(path))
            {
                var exported = pdf.GetPage(1);
                Assert.Equal("Grüße123", exported.Text);
                Assert.Equal(new[] { "Grüße", "123" }, exported.GetWords(
                    UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor.NearestNeighbourWordExtractor.Instance).Select(word => word.Text));
                var first = exported.Letters[0];
                // PdfPig uses bottom-left coordinates. The top-left text baseline sits a few points inside the box.
                Assert.InRange(first.StartBaseLine.X, x - 15, x + 15);
                Assert.InRange(first.StartBaseLine.Y, y - 15, y + 15);
                Assert.All(exported.Letters, letter => Assert.InRange(letter.BoundingBox.Width, 0.01, 44));
            }
            PdfExporter.Save([page], path);
            using var imageOnly = UglyToad.PdfPig.PdfDocument.Open(path);
            Assert.Empty(imageOnly.GetPage(1).Text);
            page.Adjustments = new(5, 0, 0);
            var original = File.ReadAllBytes(path);
            Assert.Throws<InvalidOperationException>(() => PdfExporter.Save([page], path, includeOcr: true));
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CorrectedColorPdfIsCompactWithoutReducingResolutionOrDroppingOcr()
    {
        const int width = 1024, height = 1536;
        var pixels = new byte[width * height * 3];
        var random = new Random(17);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)random.Next(185, 241);
        var bitmap = BitmapSource.Create(width, height, 300, 300, PixelFormats.Rgb24, null, pixels, width * 3);
        bitmap.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var source = new MemoryStream(); encoder.Save(source);
        var original = source.ToArray();
        var page = ScanPage.FromJpeg(original, 300, "RGB24");
        page.Adjustments = new(-5, 15, 10);
        page.SetOcr(new(page.OcrBackend, page.OcrLanguage, page.Adjustments,
            [new("Searchable", new System.Windows.Rect(40, 60, 180, 35))]));
        var losslessBytes = page.GetExportImage().Length;
        var path = Path.Combine(Path.GetTempPath(), $"scan-studio-{Guid.NewGuid():N}.pdf");
        try
        {
            Assert.Equal(1, PdfExporter.Save([page], path, includeOcr: true));
            Assert.True(new FileInfo(path).Length < losslessBytes / 2, "Corrected scan should be substantially smaller than its lossless image.");
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(path);
            var exported = pdf.GetPage(1);
            var image = Assert.Single(exported.GetImages());
            Assert.Equal(width, image.WidthInSamples);
            Assert.Equal(height, image.HeightInSamples);
            Assert.Equal(width * 72.0 / 300, exported.Width, 2);
            Assert.Equal(height * 72.0 / 300, exported.Height, 2);
            Assert.Equal("Searchable", exported.Text);
            Assert.Equal(original, page.Jpeg);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RecognitionIsInvalidatedByCorrectionsEngineAndLanguageButNotRotation()
    {
        var page = CreatePage(400, 600, 200);
        Assert.Equal(OcrBackend.Windows, page.OcrBackend);
        var result = new PageOcr(page.OcrBackend, page.OcrLanguage, page.Adjustments, []);
        Assert.True(page.SetOcr(result));
        page.Rotation = 90;
        Assert.Same(result, page.Ocr);
        page.Adjustments = new(12, -8, 4);
        Assert.Null(page.Ocr);
        Assert.False(page.SetOcr(result));
        result = result with { Adjustments = page.Adjustments };
        Assert.True(page.SetOcr(result));
        page.OcrBackend = OcrBackend.Paddle;
        Assert.Null(page.Ocr);
        Assert.False(page.SetOcr(result));
        result = result with { Backend = page.OcrBackend };
        Assert.True(page.SetOcr(result));
        page.OcrLanguage = page.OcrLanguage == "de-DE" ? "en-US" : "de-DE";
        Assert.Null(page.Ocr);
        Assert.False(page.SetOcr(result));
    }

    private static ScanPage CreatePage(int width, int height, int dpi)
    {
        var pixels = new byte[width * height * 3];
        Array.Fill(pixels, (byte)220);
        var bitmap = BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Rgb24, null, pixels, width * 3);
        bitmap.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return ScanPage.FromJpeg(stream.ToArray(), dpi, "Farbe");
    }
}
