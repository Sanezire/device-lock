using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RemoteLock.Core;

namespace RemoteLock.Server;

public sealed record ServerOptions
{
    public required IStore Store { get; init; }
    public required ILockController Locks { get; init; }
    public ISecretProtector Protector { get; init; } = new PlainProtector();
    public PairingService Pairing { get; init; } = new();
    /// <summary>Settings the phone can change; defaults to the store without startup control.</summary>
    public ISettingsService? Settings { get; init; }
    /// <summary>Live view and talk; null when this host can't do calls.</summary>
    public ICallService? Calls { get; init; }
    /// <summary>Sleep, restart and shut down; null when this host can't.</summary>
    public IPowerControl? Power { get; init; }
    /// <summary>Photos taken on wrong passwords; null when this host has none.</summary>
    public IPhotoStore? Photos { get; init; }
    /// <summary>Messages at the top of the laptop's screen; null when this host has no screen.</summary>
    public IScreenMessages? ScreenMessages { get; init; }
    public IFileInbox? Files { get; init; }
    public IAlarm? Alarm { get; init; }
    public IMedia? Media { get; init; }
    public ILaptopInfo? LaptopInfo { get; init; }
    public IScreenshots? Screenshots { get; init; }
    public LaptopFolders? Folders { get; init; }
    /// <summary>0 picks a free port.</summary>
    public int Port { get; init; } = Protocol.DefaultPort;
    public string LaptopName { get; init; } = Environment.MachineName;
    public bool Advertise { get; init; } = true;
}

public sealed class ServerInfo
{
    public required string LaptopName { get; init; }
    public required string Fingerprint { get; init; }
    public int Port { get; set; }
}

public sealed class RemoteLockServer : IAsyncDisposable
{
    private const int MaxConnections = 16;
    private readonly WebApplication _app;
    private readonly IStore _store;

    private RemoteLockServer(WebApplication app, IStore store, PairingService pairing, ServerInfo info)
    {
        _app = app;
        _store = store;
        Pairing = pairing;
        Info = info;
        Sessions = app.Services.GetRequiredService<SessionRegistry>();
    }

    public PairingService Pairing { get; }
    public ServerInfo Info { get; }
    public SessionRegistry Sessions { get; }

    /// <summary>Starts a new pairing window and returns the text to show as a QR code.</summary>
    public string BeginPairing(IEnumerable<string>? hosts = null) => Protocol.PairingUri(
        _store.LaptopId(), Info.LaptopName,
        hosts ?? LocalNetwork.Addresses().Select(a => a.Address.ToString()).Take(4),
        Info.Port, Info.Fingerprint, Pairing.Begin());

    public void RemoveDevice(string id)
    {
        _store.RemoveDevice(id);
        Sessions.Disconnect(id);
    }

    public static async Task<RemoteLockServer> StartAsync(ServerOptions options, CancellationToken cancel = default)
    {
        var certificate = ServerCertificate.LoadOrCreate(options.Store, options.Protector);
        var info = new ServerInfo
        {
            LaptopName = options.LaptopName,
            Fingerprint = ServerCertificate.Fingerprint(certificate),
            Port = options.Port,
        };

        // Not the current directory: at sign-in that is System32, and stray config files there must not apply.
        var builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxConcurrentConnections = MaxConnections * 2;
            kestrel.Limits.MaxConcurrentUpgradedConnections = MaxConnections;
            kestrel.Limits.MaxRequestBodySize = Protocol.MaxMessageBytes;
            if (options.Port == 0) kestrel.Listen(IPAddress.Loopback, 0, o => o.UseHttps(certificate));
            else kestrel.ListenAnyIP(options.Port, o => o.UseHttps(certificate));
        });
        builder.Services.Configure<HostOptions>(h => h.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.Services.AddSingleton(options.Store);
        builder.Services.AddSingleton(options.Locks);
        builder.Services.AddSingleton(options.Pairing);
        builder.Services.AddSingleton(info);
        builder.Services.AddSingleton(options.Settings ?? new StoreSettingsService(options.Store));
        builder.Services.AddSingleton<SessionRegistry>();
        if (options.Advertise) builder.Services.AddHostedService<MdnsWorker>();

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Use(async (context, next) =>
        {
            var remote = context.Connection.RemoteIpAddress;
            // Browsers always send Origin; the phone app never does.
            if (remote is null || !LocalNetwork.IsAllowed(remote, context.Connection.LocalIpAddress) || context.Request.Headers.ContainsKey("Origin"))
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
            else await next(context);
        });
        app.Map(Protocol.Path, async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var services = context.RequestServices;
            var session = new ClientSession(socket, options.Store, options.Pairing, options.Locks,
                services.GetRequiredService<SessionRegistry>(), info, services.GetRequiredService<ISettingsService>(), options.Calls,
                options.Power, options.Photos, options.ScreenMessages, options.Files, options.Alarm, options.Media, options.LaptopInfo, options.Screenshots, options.Folders, services.GetRequiredService<ILogger<ClientSession>>());
            var lifetime = services.GetRequiredService<IHostApplicationLifetime>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted, lifetime.ApplicationStopping);
            await session.RunAsync(stop.Token);
        });

        await app.StartAsync(cancel);
        if (options.Port == 0) info.Port = new Uri(app.Urls.First()).Port;
        var server = new RemoteLockServer(app, options.Store, options.Pairing, info);
        // Entries are written by the lock screen process too, so watch the store rather than hooking writes.
        _ = server.WatchActivityAsync(app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        return server;
    }

    /// <summary>How often new activity is checked for and pushed to phones.</summary>
    public static TimeSpan ActivityPollInterval { get; set; } = TimeSpan.FromSeconds(1.5);

    private async Task WatchActivityAsync(CancellationToken stopping)
    {
        ActivityEntry? last = null;
        try { last = _store.ListActivity(1).FirstOrDefault(); } catch (Exception) { }
        while (!stopping.IsCancellationRequested)
        {
            try { await Task.Delay(ActivityPollInterval, stopping); }
            catch (OperationCanceledException) { return; }
            try
            {
                var latest = _store.ListActivity(1).FirstOrDefault();
                // A new entry, or the latest one grew (another wrong password) or got its photo.
                if (latest is null || latest == last) continue;
                if (last is null || latest.Id != last.Id || latest.Count != last.Count || latest.Photo != last.Photo)
                    Sessions.BroadcastActivity(latest);
                last = latest;
            }
            catch (Exception) { /* store busy; next time */ }
        }
    }

    /// <summary>Completes when the host is asked to stop (Ctrl+C or SIGTERM).</summary>
    public Task WaitForShutdownAsync() => _app.WaitForShutdownAsync();

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
