using System.Net.Http;
using System.Xml;
using Zeroconf;

namespace ScanStudio;

public static class PrinterDiscovery
{
    public static async Task<IReadOnlyList<PrinterDevice>> FindAsync(HttpClient http, CancellationToken token)
    {
        var hosts = await ZeroconfResolver.ResolveAsync(new[] { "_uscan._tcp.local.", "_uscans._tcp.local." },
            scanTime: TimeSpan.FromSeconds(3), retries: 1, cancellationToken: token);
        var addresses = hosts.SelectMany(host => host.Services.Values
            .Where(service => service.Name is "_uscan._tcp.local." or "_uscans._tcp.local.")
            .SelectMany(service => host.IPAddresses.Select(ip =>
                new UriBuilder(service.Name == "_uscans._tcp.local." ? "https" : "http", ip, service.Port).Uri)))
            .Distinct().ToArray();
        var devices = await Task.WhenAll(addresses.Select(async address =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var caps = await new ScannerClient(http, address).GetCapabilitiesAsync(timeout.Token);
                return new PrinterDevice(caps.Model, address, caps.Uuid);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or XmlException or InvalidOperationException or FormatException)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
        }));
        // The same physical device may advertise HTTP, HTTPS and multiple network addresses.
        return devices.OfType<PrinterDevice>().GroupBy(device => device.Uuid ?? device.Address.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(device => device.Address.Scheme == "https" ? 0 : 1).First())
            .OrderBy(device => device.Name).ToArray();
    }
}
