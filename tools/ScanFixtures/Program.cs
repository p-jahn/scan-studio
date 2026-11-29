using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using ScanStudio;

// Offline developer tool for raster PDFs exported by Scan Studio. No scanner or UI involved.
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private sealed record Fixture(string File, string Sha256, string SourcePdf, string SourceSha256,
        int SourcePage, int Width, int Height, int Dpi, string ColorMode);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "extract") Extract(args[1], args[2]);
            else if (args.Length == 2 && args[0] == "verify") Verify(args[1]);
            else throw new ArgumentException("Usage: extract <scan-studio.pdf> <new-directory> | verify <fixture-directory>");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Extract(string source, string destination)
    {
        if (Directory.Exists(destination)) throw new IOException("Use a new directory; existing fixtures are never overwritten.");
        using var document = PdfReader.Open(source, PdfDocumentOpenMode.Import);
        var sourceHash = Hash(File.ReadAllBytes(source));
        var fixtures = new List<Fixture>();
        var images = new List<byte[]>();
        for (var index = 0; index < document.PageCount; index++)
        {
            var page = document.Pages[index];
            var objects = page.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject")
                ?? throw new InvalidDataException("Page has no image resources.");
            var candidates = objects.Elements.Values.Select(value => value is PdfReference reference ? reference.Value : value)
                .OfType<PdfDictionary>().Where(value => value.Elements.GetName("/Subtype") == "/Image").ToArray();
            if (candidates.Length != 1 || candidates[0].Elements.GetName("/Filter") != "/DCTDecode")
                throw new InvalidDataException("Expected exactly one original JPEG per page (Scan Studio export).");
            var image = candidates[0];
            var bytes = image.Stream.Value;
            var color = image.Elements.GetName("/ColorSpace") switch
            {
                "/DeviceGray" => "Graustufen",
                "/DeviceRGB" => "Farbe",
                _ => throw new InvalidDataException("Unsupported image color space.")
            };
            // Scan Studio exports uncropped images at their physical size, possibly rotated.
            var width = image.Elements.GetInteger("/Width");
            var height = image.Elements.GetInteger("/Height");
            var dpiLong = Math.Max(width, height) * 72 / Math.Max(page.Width.Point, page.Height.Point);
            var dpiShort = Math.Min(width, height) * 72 / Math.Min(page.Width.Point, page.Height.Point);
            var dpi = (int)Math.Round(dpiLong);
            if (dpi <= 0 || Math.Abs(dpiLong - dpi) > 0.1 || Math.Abs(dpiShort - dpi) > 0.1)
                throw new InvalidDataException("Page size does not establish an unambiguous integer DPI.");
            var scan = ScanPage.FromJpeg(bytes, dpi, color);
            if (scan.PixelWidth != width || scan.PixelHeight != height) throw new InvalidDataException("JPEG dimensions differ from PDF metadata.");
            var name = $"page-{index + 1:00}-{dpi}dpi-{(color == "Farbe" ? "color" : "gray")}.jpg";
            fixtures.Add(new(name, Hash(bytes), Path.GetFileName(source), sourceHash, index + 1, width, height, dpi, color));
            images.Add(bytes);
        }
        Directory.CreateDirectory(destination);
        for (var index = 0; index < fixtures.Count; index++) File.WriteAllBytes(Path.Combine(destination, fixtures[index].File), images[index]);
        File.WriteAllText(Path.Combine(destination, "manifest.json"), JsonSerializer.Serialize(fixtures, Json));
        Verify(destination);
    }

    private static void Verify(string directory)
    {
        var fixtures = JsonSerializer.Deserialize<Fixture[]>(File.ReadAllText(Path.Combine(directory, "manifest.json")), Json)
            ?? throw new InvalidDataException("Missing fixtures.");
        if (fixtures.Length == 0) throw new InvalidDataException("Empty fixture set.");
        foreach (var fixture in fixtures)
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, fixture.File));
            if (Hash(bytes) != fixture.Sha256) throw new InvalidDataException($"Checksum mismatch: {fixture.File}");
            var scan = ScanPage.FromJpeg(bytes, fixture.Dpi, fixture.ColorMode);
            if (scan.PixelWidth != fixture.Width || scan.PixelHeight != fixture.Height)
                throw new InvalidDataException($"Dimension mismatch: {fixture.File}");
            Console.WriteLine($"OK {fixture.File}: {scan.PixelWidth} x {scan.PixelHeight}, {scan.Dpi} DPI, {scan.ColorMode}, SHA-256 verified");
        }
    }
}
