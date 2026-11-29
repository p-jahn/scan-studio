using System.Net;
using System.Net.Http;
using System.Xml.Linq;
using Xunit;

namespace ScanStudio.Tests;

public class ScannerTests
{
    private const string CapabilitiesXml = """
        <scan:ScannerCapabilities xmlns:scan="http://schemas.hp.com/imaging/escl/2011/05/03" xmlns:pwg="http://www.pwg.org/schemas/2010/12/sm">
          <pwg:Version>2.63</pwg:Version><pwg:MakeAndModel>DeskJet 2700</pwg:MakeAndModel><scan:UUID>printer-17</scan:UUID>
          <scan:Platen><scan:PlatenInputCaps><scan:MaxWidth>2550</scan:MaxWidth><scan:MaxHeight>3508</scan:MaxHeight>
            <scan:SettingProfile><scan:ColorMode>RGB24</scan:ColorMode><scan:ColorMode>Grayscale8</scan:ColorMode><pwg:DocumentFormat>image/jpeg</pwg:DocumentFormat>
              <scan:DiscreteResolution><scan:XResolution>100</scan:XResolution><scan:YResolution>100</scan:YResolution></scan:DiscreteResolution>
              <scan:DiscreteResolution><scan:XResolution>300</scan:XResolution><scan:YResolution>300</scan:YResolution></scan:DiscreteResolution>
            </scan:SettingProfile>
          </scan:PlatenInputCaps></scan:Platen>
        </scan:ScannerCapabilities>
        """;

    [Fact]
    public async Task ScanUsesRequestedResolutionAndAreaAndReleasesJob()
    {
        XDocument? requestXml = null;
        var deleted = false;
        var busyResponses = new Queue<HttpStatusCode>([HttpStatusCode.ServiceUnavailable, HttpStatusCode.Conflict]);
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Delete) { deleted = true; return new(HttpStatusCode.NoContent); }
            if (request.RequestUri!.AbsolutePath.EndsWith("ScannerCapabilities"))
                return new(HttpStatusCode.OK) { Content = new StringContent(CapabilitiesXml) };
            if (request.Method == HttpMethod.Post)
            {
                if (busyResponses.TryDequeue(out var busy)) return new(busy);
                requestXml = XDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.Location = new Uri("/eSCL/ScanJobs/17", UriKind.Relative);
                return response;
            }
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([0xff, 0xd8, 0xff, 0x12]) };
        }));
        var client = new ScannerClient(http, new Uri("http://printer.local"));
        var caps = await client.GetCapabilitiesAsync(CancellationToken.None);
        Assert.Equal("printer-17", caps.Uuid);
        var result = await client.ScanAsync(caps, new ScanSettings(300, "Grayscale8", true), CancellationToken.None);
        Assert.Equal(new byte[] { 0xff, 0xd8, 0xff, 0x12 }, result);
        Assert.True(deleted);
        string? Value(string name) => requestXml!.Descendants().First(x => x.Name.LocalName == name).Value;
        Assert.Equal("300", Value("XResolution"));
        Assert.Equal("300", Value("YResolution"));
        Assert.Equal("Grayscale8", Value("ColorMode"));
        Assert.Equal("2480", Value("Width"));
        Assert.Equal("3508", Value("Height"));
        Assert.Equal("image/jpeg", Value("DocumentFormatExt"));
        Assert.Equal("Platen", Value("InputSource"));
        Assert.Equal("Document", Value("Intent"));
    }

    [Fact]
    public async Task CancelingImageTransferStillReleasesTheScanJob()
    {
        using var cancellation = new CancellationTokenSource();
        var deleted = false;
        using var http = new HttpClient(new Handler((request, token) =>
        {
            if (request.Method == HttpMethod.Delete) { deleted = true; Assert.False(token.IsCancellationRequested); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
            if (request.Method == HttpMethod.Post)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.Location = new Uri("/eSCL/ScanJobs/18", UriKind.Relative);
                return Task.FromResult(response);
            }
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        }));
        var client = new ScannerClient(http, new Uri("http://printer.local"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ScanAsync(
            new("Test", [100], ["RGB24"], 2550, 3508, "2.63"), new(100, "RGB24", false, true), cancellation.Token));
        Assert.True(deleted);
    }

    [Fact]
    public async Task InvalidScannerResponseDoesNotBecomeAnImage()
    {
        using var http = new HttpClient(new Handler((request, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Error</html>") };
            if (request.Method == HttpMethod.Post) response.Headers.Location = new Uri("/eSCL/ScanJobs/19", UriKind.Relative);
            return Task.FromResult(response);
        }));
        var client = new ScannerClient(http, new Uri("http://printer.local"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ScanAsync(
            new("Test", [100], ["RGB24"], 2550, 3508, "2.63"), new(100, "RGB24", false), CancellationToken.None));
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
