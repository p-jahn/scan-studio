using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace ScanStudio;

public static class PdfExporter
{
    static PdfExporter() => PdfSharp.Fonts.GlobalFontSettings.UseWindowsFontsUnderWindows = true;

    public static int Save(IReadOnlyList<ScanPage> pages, string path, bool includeOcr = false, bool overwrite = true)
    {
        if (pages.Count == 0) throw new ArgumentException(Text.Get("EmptyPdf"));
        if (includeOcr && pages.Any(page => page.Ocr is null)) throw new InvalidOperationException(Text.Get("OcrNotReady"));
        var embeddedWordCount = 0;
        var temporaryPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".scan-studio-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var document = new PdfDocument())
            {
                document.Info.Creator = "Scan Studio";
                document.Info.Title = Path.GetFileNameWithoutExtension(path);
                foreach (var scan in pages)
                {
                    var width = scan.PixelWidth * 72.0 / scan.Dpi;
                    var height = scan.PixelHeight * 72.0 / scan.Dpi;
                    var sideways = scan.Rotation is 90 or 270;
                    var page = document.AddPage();
                    page.Width = XUnit.FromPoint(sideways ? height : width);
                    page.Height = XUnit.FromPoint(sideways ? width : height);
                    using var stream = new MemoryStream(scan.GetExportImage(jpegQuality: 92), writable: false);
                    using var image = XImage.FromStream(stream);
                    using var graphics = XGraphics.FromPdfPage(page);
                    switch (scan.Rotation)
                    {
                        case 90: graphics.TranslateTransform(height, 0); break;
                        case 180: graphics.TranslateTransform(width, height); break;
                        case 270: graphics.TranslateTransform(0, width); break;
                    }
                    graphics.RotateTransform(scan.Rotation);
                    graphics.DrawImage(image, 0, 0, width, height);
                    if (includeOcr)
                    {
                        var font = new XFont("Arial", 10, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
                        var invisible = new XSolidBrush(XColor.FromArgb(0, 0, 0, 0));
                        var scale = 72.0 / scan.Dpi;
                        foreach (var word in scan.Ocr!.Words)
                        {
                            if (string.IsNullOrWhiteSpace(word.Text) || word.Bounds.Width <= 0 || word.Bounds.Height <= 0) continue;
                            var size = graphics.MeasureString(word.Text, font);
                            var state = graphics.Save();
                            graphics.TranslateTransform(word.Bounds.X * scale, word.Bounds.Y * scale);
                            graphics.ScaleTransform(word.Bounds.Width * scale / size.Width, word.Bounds.Height * scale / size.Height);
                            graphics.DrawString(word.Text, font, invisible, new XRect(0, 0, size.Width, size.Height), XStringFormats.TopLeft);
                            graphics.Restore(state);
                            embeddedWordCount++;
                        }
                    }
                }
                document.Save(temporaryPath);
            }
            File.Move(temporaryPath, path, overwrite);
            return embeddedWordCount;
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
