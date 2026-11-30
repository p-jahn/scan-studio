using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

namespace ScanStudio;

/// <summary>A local configuration credential, not an OAuth access token. Keep the profile private.</summary>
public sealed record LocalMcpSettings
{
    [JsonRequired]
    public bool Enabled { get; init; }
    [JsonRequired]
    public int Port { get; init; } = 52743;
    [JsonRequired]
    public string BearerToken { get; init; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public override string ToString() => $"Local MCP: Enabled={Enabled}, Port={Port}, BearerToken=[redacted]";
}

/// <summary>Owns only the transport; supplied tools must operate on the application's existing state.</summary>
public static class LocalMcpServer
{
    public const string SettingsFileName = "local-mcp.json";

    /// <summary>Missing settings return disabled defaults without creating a file. Invalid files fail closed.</summary>
    public static async Task<LocalMcpSettings> LoadSettingsAsync(
        string profileDirectory, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(profileDirectory, SettingsFileName);
        LocalMcpSettings settings;
        try
        {
            await using var stream = File.OpenRead(path);
            settings = await JsonSerializer.DeserializeAsync<LocalMcpSettings>(stream,
                cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("Local MCP settings are empty.");
        }
        catch (FileNotFoundException) { return new LocalMcpSettings(); }
        catch (DirectoryNotFoundException) { return new LocalMcpSettings(); }
        ValidateSettings(settings);
        return settings;
    }

    /// <summary>Atomically saves settings. Restart the host after changing settings, including disabling it.</summary>
    public static async Task SaveSettingsAsync(string profileDirectory, LocalMcpSettings settings,
        CancellationToken cancellationToken = default)
    {
        ValidateSettings(settings);
        Directory.CreateDirectory(profileDirectory);
        var path = Path.Combine(profileDirectory, SettingsFileName);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, settings,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public static async Task<IAsyncDisposable> StartAsync(string profileDirectory,
        IEnumerable<McpServerTool> tools, CancellationToken cancellationToken = default)
    {
        var settings = await LoadSettingsAsync(profileDirectory, cancellationToken).ConfigureAwait(false);
        return await StartAsync(settings, tools, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts explicitly enabled settings, or throws. Cancellation stops the host; still dispose it.</summary>
    public static async Task<IAsyncDisposable> StartAsync(LocalMcpSettings settings,
        IEnumerable<McpServerTool> tools, CancellationToken cancellationToken = default)
    {
        ValidateSettings(settings);
        ArgumentNullException.ThrowIfNull(tools);
        if (!settings.Enabled) throw new InvalidOperationException("Local MCP access is disabled in this profile.");
        cancellationToken.ThrowIfCancellationRequested();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Production
        });
        // No environment/appsettings URL overrides, request logging, or token/content diagnostics.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, settings.Port));
        builder.Services.AddMcpServer(options =>
        {
            options.ServerInfo = new() { Name = "ScanStudio", Version = "0.1.0" };
        }).WithHttpTransport(options =>
        {
            options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients;
#pragma warning disable MCP9004 // Explicitly keep obsolete SSE disabled, even if the process sets the SDK switch.
            options.EnableLegacySse = false;
#pragma warning restore MCP9004
        }).WithTools(tools);

        var app = builder.Build();
        var expectedAuthorizationHash = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + settings.BearerToken));
        app.Use(async (context, next) =>
        {
            // Exact authority, not suffix matching: prevents DNS rebinding and alternate local names.
            if (!string.Equals(context.Request.Host.Value, $"127.0.0.1:{settings.Port}", StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            var origins = context.Request.Headers.Origin;
            if (origins.Count != 0 && (origins.Count != 1 ||
                !string.Equals(origins[0], $"http://127.0.0.1:{settings.Port}", StringComparison.Ordinal)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var authorization = context.Request.Headers.Authorization;
            if (authorization.Count != 1 || !CryptographicOperations.FixedTimeEquals(
                expectedAuthorizationHash, SHA256.HashData(Encoding.UTF8.GetBytes(authorization[0] ?? ""))))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }
            await next(context).ConfigureAwait(false);
        });
        app.MapMcp("/mcp");
        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            return new ServerHost(app, cancellationToken);
        }
        catch (Exception exception)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            if (exception is OperationCanceledException) throw;
            throw new InvalidOperationException(
                $"Could not start Local MCP on 127.0.0.1:{settings.Port}. Check whether the port is already in use.", exception);
        }
    }

    internal static void ValidateSettings(LocalMcpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Port is < 1 or > 65535)
            throw new InvalidDataException("Local MCP port must be between 1 and 65535.");
        if (settings.BearerToken is not { Length: 64 } || !settings.BearerToken.All(Uri.IsHexDigit))
            throw new InvalidDataException("Local MCP bearer token must contain 64 hexadecimal characters.");
    }

    private sealed class ServerHost(WebApplication app, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private readonly Task shutdown = app.WaitForShutdownAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            app.Lifetime.StopApplication();
            try { await shutdown.ConfigureAwait(false); }
            finally { await app.DisposeAsync().ConfigureAwait(false); }
        }
    }
}
