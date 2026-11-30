using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ScanStudio;

/// <summary>Connects stdio to the already-running app. Never creates application/document state or windows.</summary>
public static class McpStdioBridge
{
    /// <summary>
    /// Call before WPF startup for --mcp-stdio and exit with the returned code.
    /// Protocol output exclusively owns stdout. This method neither enables nor starts the HTTP host.
    /// </summary>
    public static async Task<int> RunAsync(string profileDirectory, CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = await LocalMcpServer.LoadSettingsAsync(profileDirectory, cancellationToken).ConfigureAwait(false);
            if (!settings.Enabled)
            {
                await Console.Error.WriteLineAsync("Scan Studio MCP: access is disabled or settings are unavailable. Enable Local MCP in the running application first.").ConfigureAwait(false);
                return 1;
            }

            // Bypass system proxies and prohibit redirects: the credential must never leave this loopback endpoint.
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            await using var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://127.0.0.1:{settings.Port}/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + settings.BearerToken }
            }, http, NullLoggerFactory.Instance);
            await using var client = await McpClient.CreateAsync(transport, new McpClientOptions
            {
                ClientInfo = new() { Name = "ScanStudio.StdioBridge", Version = "0.1.0" },
                InitializationTimeout = TimeSpan.FromSeconds(15)
            }, NullLoggerFactory.Instance, cancellationToken).ConfigureAwait(false);

            // The stdio client's negotiated version must also govern the upstream tool wire shape.
            // In particular, pre-2026 clients require object-root output schemas and wrapped scalar results.
            // Let the SDK do that conversion at the source rather than rewriting JSON here.
            Task<McpClient>? compatibleClient = null;
            var clientLock = new object();
            Task<McpClient> GetClientAsync(McpServer downstream)
            {
                var version = downstream.NegotiatedProtocolVersion;
                if (version is null || version == client.NegotiatedProtocolVersion) return Task.FromResult(client);
                lock (clientLock)
                {
                    return compatibleClient ??= McpClient.CreateAsync(transport, new McpClientOptions
                    {
                        ClientInfo = new() { Name = "ScanStudio.StdioBridge", Version = "0.1.0" },
                        ProtocolVersion = version,
                        InitializationTimeout = TimeSpan.FromSeconds(15)
                    }, NullLoggerFactory.Instance, cancellationToken);
                }
            }

            // Typed SDK handlers return the original protocol results, not AIFunction text conversions.
            // This preserves schemas, pagination, structured content, images and IsError results.
            var options = new McpServerOptions
            {
                ServerInfo = new() { Name = "ScanStudio.StdioBridge", Version = "0.1.0" },
                Capabilities = new() { Tools = new() },
                Handlers = new()
                {
                    ListToolsHandler = async (request, ct) => await (await GetClientAsync(request.Server).ConfigureAwait(false))
                        .ListToolsAsync(request.Params ?? new ListToolsRequestParams(), ct).ConfigureAwait(false),
                    CallToolHandler = async (request, ct) =>
                    {
                        var upstream = await GetClientAsync(request.Server).ConfigureAwait(false);
                        var parameters = request.Params ?? throw new InvalidOperationException("Missing tool call parameters.");
                        // Keep the original token and forward only this request's notifications.
                        await using var registration = upstream.RegisterNotificationHandler(NotificationMethods.ProgressNotification, async (notification, token) =>
                        {
                            var update = JsonSerializer.SerializeToElement(notification.Params).Deserialize<ProgressNotificationParams>();
                            if (parameters.ProgressToken is { } expected && update?.ProgressToken == expected)
                                await request.Server.NotifyProgressAsync(update, token).ConfigureAwait(false);
                        });
                        return await upstream.CallToolAsync(parameters, ct).ConfigureAwait(false);
                    }
                }
            };
            await using var stdio = new StdioServerTransport(options, NullLoggerFactory.Instance);
            await using var server = McpServer.Create(stdio, options, NullLoggerFactory.Instance);
            try { await server.RunAsync(cancellationToken).ConfigureAwait(false); }
            finally
            {
                if (compatibleClient is not null)
                    await (await compatibleClient.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
            }
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return 0; }
        catch (Exception)
        {
            // Exception messages can contain HTTP headers or tool/document content. Never print them.
            await Console.Error.WriteLineAsync("Scan Studio MCP bridge failed. Check profile settings and ensure the application is running with Local MCP enabled on its configured port.").ConfigureAwait(false);
            return 1;
        }
    }
}
