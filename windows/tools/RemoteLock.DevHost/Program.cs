// Headless server with a pretend lock, for testing phone clients. Never ships to users.
using RemoteLock.Core;
using RemoteLock.Server;

string? Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

var locks = new SimulatedLockController(locked: true);
await using var server = await RemoteLockServer.StartAsync(new ServerOptions
{
    Store = new MemoryStore(),
    Locks = locks,
    Port = int.Parse(Arg("--port") ?? "47850"),
    LaptopName = "DevHost",
    Advertise = !args.Contains("--no-mdns"),
    Pairing = new PairingService { Lifetime = TimeSpan.FromMinutes(30) },
});

var uri = server.BeginPairing(Arg("--host") is { } host ? [host] : null);
Console.WriteLine($"PAIR {uri}");
if (Arg("--uri-file") is { } file) File.WriteAllText(file, uri);
Console.Out.Flush();
await server.WaitForShutdownAsync();
