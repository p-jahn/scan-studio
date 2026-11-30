using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;

namespace ScanStudio;

public sealed record ScannerCapabilities(string Model, int[] Resolutions, string[] ColorModes,
    int MaxWidth, int MaxHeight, string Version, string? Uuid = null);
public sealed record ScanSettings(int Dpi, string ColorMode, bool A4, bool Preview = false);
public sealed record DeviceStatus(string Printer, string Scanner, string Ink, string Calibration);

public sealed class ScannerClient(HttpClient http, Uri address)
{
    private static readonly XNamespace Scan = "http://schemas.hp.com/imaging/escl/2011/05/03";
    private static readonly XNamespace Pwg = "http://www.pwg.org/schemas/2010/12/sm";
    public Uri Address { get; } = NormalizeAddress(address);

    public static Uri NormalizeAddress(Uri uri)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != "http" && uri.Scheme != "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException(Text.Get("AddressOnly"));
        return uri;
    }

    public async Task<ScannerCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var xml = await GetXmlAsync("eSCL/ScannerCapabilities", cancellationToken);
        var platen = xml.Descendants(Scan + "PlatenInputCaps").FirstOrDefault()
            ?? throw new InvalidOperationException(Text.Get("UnsupportedPlaten"));
        var resolutions = platen.Descendants(Scan + "DiscreteResolution")
            .Where(x => (string?)x.Element(Scan + "XResolution") == (string?)x.Element(Scan + "YResolution"))
            .Select(x => (int)x.Element(Scan + "XResolution")!).Distinct().Order().ToArray();
        var modes = platen.Descendants(Scan + "ColorMode").Select(x => x.Value)
            .Where(x => x is "RGB24" or "Grayscale8").Distinct().ToArray();
        if (resolutions.Length == 0 || modes.Length == 0 ||
            !platen.Descendants().Any(x => x.Value == "image/jpeg" && !x.HasElements))
            throw new InvalidOperationException(Text.Get("UnsupportedJpeg"));
        return new ScannerCapabilities(xml.Descendants(Pwg + "MakeAndModel").FirstOrDefault()?.Value ?? Text.Get("NetworkScanner"),
            resolutions, modes, (int)platen.Element(Scan + "MaxWidth")!, (int)platen.Element(Scan + "MaxHeight")!,
            xml.Descendants(Pwg + "Version").FirstOrDefault()?.Value ?? "2.0", Value(xml.Root!, "UUID"));
    }

    public async Task<DeviceStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var scanner = await GetXmlAsync("eSCL/ScannerStatus", cancellationToken);
        var printer = await TryGetXmlAsync("DevMgmt/ProductStatusDyn.xml", cancellationToken);
        var ink = await TryGetXmlAsync("DevMgmt/ConsumableConfigDyn.xml", cancellationToken);
        var calibration = await TryGetXmlAsync("Calibration/State", cancellationToken);
        var cartridges = ink?.Descendants().Where(x => x.Name.LocalName == "ConsumableInfo")
            .Select(x => $"{Text.Get(Value(x, "ConsumableLabelCode") == "K" ? "Black" : "Color")}: {Value(x, "ConsumablePercentageLevelRemaining") ?? "?"} %");
        var printerState = printer is null ? Text.Get("Unavailable") :
            string.Join(", ", printer.Descendants().Where(x => x.Name.LocalName == "StatusCategory").Select(x => x.Value).Distinct());
        return new DeviceStatus(printerState, Value(scanner.Root!, "State") ?? Text.Get("Unknown"),
            cartridges is null ? Text.Get("Unavailable") : string.Join(" · ", cartridges),
            calibration?.Root?.Value.Trim() ?? Text.Get("Unavailable"));
    }

    public async Task<byte[]> ScanAsync(ScannerCapabilities caps, ScanSettings settings, CancellationToken cancellationToken)
    {
        if (settings.Preview && settings.Dpi != 75)
            throw new ArgumentException(Text.Get("PreviewDpiOnly"));
        if (!caps.Resolutions.Contains(settings.Dpi) || !caps.ColorModes.Contains(settings.ColorMode))
            throw new ArgumentException(Text.Get("UnsupportedSettings"));
        var width = settings.A4 ? Math.Min(2480, caps.MaxWidth) : caps.MaxWidth;
        var height = settings.A4 ? Math.Min(3508, caps.MaxHeight) : caps.MaxHeight;
        var body = new XElement(Scan + "ScanSettings",
            new XAttribute(XNamespace.Xmlns + "scan", Scan), new XAttribute(XNamespace.Xmlns + "pwg", Pwg),
            new XElement(Pwg + "Version", caps.Version),
            new XElement(Scan + "Intent", settings.Preview ? "Preview" : "Document"),
            new XElement(Pwg + "ScanRegions", new XElement(Pwg + "ScanRegion",
                new XElement(Pwg + "Height", height), new XElement(Pwg + "Width", width),
                new XElement(Pwg + "XOffset", 0), new XElement(Pwg + "YOffset", 0))),
            new XElement(Pwg + "InputSource", "Platen"), new XElement(Scan + "ColorMode", settings.ColorMode),
            new XElement(Scan + "XResolution", settings.Dpi), new XElement(Scan + "YResolution", settings.Dpi),
            new XElement(Scan + "DocumentFormatExt", "image/jpeg"));
        Uri? job = null;
        try
        {
            while (job is null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Address, "eSCL/ScanJobs"))
                {
                    Content = new StringContent(body.ToString(), Encoding.UTF8, "text/xml")
                };
                using var response = await http.SendAsync(request, cancellationToken);
                // The carriage may still be returning after the preceding image was transferred.
                // Retry only explicit busy rejections, never an ambiguous transport failure.
                if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.Conflict)
                {
                    await Task.Delay(300, cancellationToken);
                    continue;
                }
                EnsureSuccess(response);
                var location = response.Headers.Location ?? throw new InvalidOperationException(Text.Get("MissingJobAddress"));
                job = new Uri(Address, location);
                if (job.Scheme != Address.Scheme || job.Host != Address.Host || job.Port != Address.Port ||
                    !job.AbsolutePath.StartsWith("/eSCL/ScanJobs/", StringComparison.Ordinal))
                {
                    job = null;
                    throw new InvalidOperationException(Text.Get("UnexpectedJobAddress"));
                }
            }
            var imageUrl = new Uri(job.AbsoluteUri.TrimEnd('/') + "/NextDocument");
            while (true)
            {
                using var image = await http.GetAsync(imageUrl, cancellationToken);
                if (image.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    await Task.Delay(300, cancellationToken);
                    continue;
                }
                EnsureSuccess(image);
                var bytes = await image.Content.ReadAsByteArrayAsync(cancellationToken);
                if (bytes.Length < 3 || bytes[0] != 0xff || bytes[1] != 0xd8 || bytes[2] != 0xff)
                    throw new InvalidOperationException(Text.Get("InvalidJpeg"));
                return bytes;
            }
        }
        finally
        {
            if (job is not null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try { using var response = await http.DeleteAsync(job, cleanup.Token); }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
            }
        }
    }

    private async Task<XDocument> GetXmlAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(new Uri(Address, path), cancellationToken);
        EnsureSuccess(response);
        return XDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private async Task<XDocument?> TryGetXmlAsync(string path, CancellationToken cancellationToken)
    {
        try { return await GetXmlAsync(path, cancellationToken); }
        catch (HttpRequestException) { return null; }
    }

    private static string? Value(XElement parent, string name) =>
        parent.Descendants().FirstOrDefault(x => x.Name.LocalName == name)?.Value;

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var message = response.StatusCode switch
        {
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.Conflict => Text.Get("ScannerBusy"),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Text.Get("AccessDenied"),
            _ => Text.Get("HttpResponse", ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture), response.ReasonPhrase ?? "")
        };
        throw new HttpRequestException(message, null, response.StatusCode);
    }
}
