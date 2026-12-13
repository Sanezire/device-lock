// Dependency-free test runner: `dotnet run` exits non-zero when anything fails.
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemoteLock.Core;
using RemoteLock.Server;

var failures = 0;
async Task Test(string name, Func<Task> body)
{
    try { await body().WaitAsync(TimeSpan.FromSeconds(30)); Console.WriteLine($"ok    {name}"); }
    catch (Exception e) { failures++; Console.WriteLine($"FAIL  {name}: {e.Message}"); }
}
static void Check(bool condition, string what) { if (!condition) throw new Exception(what); }
static Task Sync(Action a) { a(); return Task.CompletedTask; }

await Test("payloads and pairing URI match the shared vectors", () => Sync(() =>
{
    using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors.json")));
    var v = doc.RootElement;
    string S(string k) => v.GetProperty(k).GetString()!;
    Check(Protocol.AuthPayload(S("nonce"), S("fingerprint"), S("deviceId")) == S("authPayload"), "auth payload");
    Check(Protocol.PairPayload(S("nonce"), S("fingerprint"), S("token"), S("publicKey")) == S("pairPayload"), "pair payload");
    Check(Protocol.CommandPayload(S("nonce"), 7, "unlock") == S("commandPayload"), "command payload");
    Check(Protocol.RequestPayload(S("nonce"), 8, "setSettings", S("requestBody")) == S("requestPayload"), "request payload");
    Check(Protocol.PairingUri(S("laptopId"), S("laptopName"), ["192.168.1.20", "10.0.0.5"], 47850, S("fingerprint"), S("token")) == S("pairingUri"), "uri");
    Check(DeviceSignature.Verify(S("publicKey"), S("authPayload"), S("authSignature")), "signature vector");
}));

await Test("password and recovery code unlock; wrong text does not", () => Sync(() =>
{
    var passwords = new PasswordService(new MemoryStore(), 1000);
    var code = passwords.SetPassword("correct horse");
    Check(passwords.Verify("correct horse"), "password");
    Check(passwords.Verify(code.ToLowerInvariant().Replace("-", "")), "recovery code, any case");
    Check(!passwords.Verify("correct horsf") && !passwords.Verify(""), "wrong accepted");
    try { passwords.SetPassword("abc"); throw new Exception("short password accepted"); }
    catch (ArgumentException) { }
    passwords.Clear();
    Check(!passwords.Verify("correct horse") && !passwords.IsConfigured, "clear");
}));

await Test("guessing is delayed but never permanently blocked", () => Sync(() =>
{
    var clock = new FakeClock();
    var throttle = new AttemptThrottle(clock);
    for (var i = 0; i < 4; i++) throttle.RecordFailure();
    Check(throttle.RemainingDelay == TimeSpan.Zero, "early delay");
    for (var i = 0; i < 15; i++) throttle.RecordFailure();
    Check(throttle.RemainingDelay == TimeSpan.FromSeconds(60), "minute cap");
    for (var i = 0; i < 100; i++) throttle.RecordFailure();
    Check(throttle.RemainingDelay == TimeSpan.FromMinutes(5), "cap");
    clock.Now += TimeSpan.FromSeconds(301);
    Check(throttle.RemainingDelay == TimeSpan.Zero, "expiry");
}));

await Test("pairing token is single use, expires, and dies after bad guesses", () => Sync(() =>
{
    var clock = new FakeClock();
    var pairing = new PairingService(clock);
    var token = pairing.Begin();
    Check(pairing.TryConsume(token) && !pairing.TryConsume(token), "single use");
    token = pairing.Begin();
    clock.Now += TimeSpan.FromMinutes(3);
    Check(!pairing.TryConsume(token), "expiry");
    token = pairing.Begin();
    for (var i = 0; i < 5; i++) pairing.TryConsume("nope");
    Check(!pairing.TryConsume(token), "bad guesses");
}));

await Test("auto-lock: idle threshold and once-a-day time", () => Sync(() =>
{
    var s = new MemoryStore();
    var last = default(DateOnly);
    var day = new DateTime(2026, 12, 12, 22, 29, 0);
    Check(!AutoLock.ShouldLock(s, TimeSpan.FromHours(5), day, ref last), "off by default");
    s.SetSetting(SettingKeys.AutoLockIdle, "10");
    Check(!AutoLock.ShouldLock(s, TimeSpan.FromMinutes(9), day, ref last), "too early");
    Check(AutoLock.ShouldLock(s, TimeSpan.FromMinutes(10), day, ref last), "idle");
    s.SetSetting(SettingKeys.AutoLockIdle, null);
    s.SetSetting(SettingKeys.AutoLockAt, "22:30");
    Check(!AutoLock.ShouldLock(s, TimeSpan.Zero, day, ref last), "before time");
    Check(AutoLock.ShouldLock(s, TimeSpan.Zero, day.AddMinutes(1), ref last), "at time");
    Check(!AutoLock.ShouldLock(s, TimeSpan.Zero, day.AddMinutes(1.5), ref last), "only once");
    Check(!AutoLock.ShouldLock(s, TimeSpan.Zero, day.AddDays(1).AddMinutes(5), ref last), "late wake-up");
    Check(AutoLock.ShouldLock(s, TimeSpan.Zero, day.AddDays(1).AddMinutes(1), ref last), "next day");
    var settings = new StoreSettingsService(s);
    Check(settings.Apply(new SettingsChange { AutoLockMinutes = 7 }) is not null, "bad minutes accepted");
    Check(settings.Apply(new SettingsChange { AutoLockAt = "25:00" }) is not null, "bad time accepted");
    Check(settings.Apply(new SettingsChange { IndicatorCorner = "middle" }) is not null, "bad corner accepted");
    Check(settings.Apply(new SettingsChange { IndicatorCorner = "bottom-left", Control = false }) is null &&
          settings.Read() is { IndicatorCorner: "bottom-left", Control: false }, "corner and control");
    Check(settings.Read().Photo == false && settings.Apply(new SettingsChange { Photo = true }) is null && settings.Read().Photo, "photo setting");
    Check(settings.Apply(new SettingsChange { AutoLockMinutes = 15, AutoLockAt = "" }) is null && settings.Read() is { AutoLockMinutes: 15, AutoLockAt: null }, "apply");
}));

await Test("only local network addresses are accepted", () => Sync(() =>
{
    foreach (var ok in new[] { "127.0.0.1", "192.168.1.9", "10.1.2.3", "172.31.0.1", "::ffff:192.168.0.2", "fe80::1", "100.101.102.103", "fd7a:115c:a1e0::1" })
        Check(LocalNetwork.IsLocal(IPAddress.Parse(ok)), ok);
    foreach (var no in new[] { "8.8.8.8", "172.32.0.1", "::ffff:1.1.1.1", "2001:4860::1", "100.128.0.1", "100.63.255.255" })
        Check(!LocalNetwork.IsLocal(IPAddress.Parse(no)), no);
    var tail = IPAddress.Parse("100.101.102.103");
    Check(LocalNetwork.IsAllowed(tail, IPAddress.Parse("100.64.0.9")), "tailnet to tailnet");
    Check(!LocalNetwork.IsAllowed(tail, IPAddress.Parse("192.168.1.20")), "CGNAT neighbour on the Wi-Fi");
    Check(LocalNetwork.IsAllowed(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("192.168.1.20")), "LAN");
}));

await Test("mDNS recognises our queries and ignores junk", () => Sync(() =>
{
    var service = new Mdns.Service("RemoteLock-abc", Protocol.ServiceType, "remotelock-abc", 47850, ["id=abc"]);
    byte[] Query(string name, byte type)
    {
        var o = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.')) { o.Add((byte)label.Length); o.AddRange(Encoding.ASCII.GetBytes(label)); }
        o.AddRange(new byte[] { 0, 0, type, 0, 1 });
        return o.ToArray();
    }
    Check(Mdns.IsQueryFor(Query("_remotelock._tcp.local", 12), service), "PTR");
    Check(!Mdns.IsQueryFor(Query("_printer._tcp.local", 12), service), "other service");
    Check(!Mdns.IsQueryFor(Mdns.BuildResponse(service, IPAddress.Loopback, 120), service), "responses ignored");
    Check(!Mdns.IsQueryFor(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12 }, service), "pointer loop");
}));

var store = new MemoryStore();
var locks = new SimulatedLockController(locked: true);
var calls = new FakeCalls();
var power = new FakePower();
var photos = new FakePhotos();
var screenMessages = new FakeScreenMessages();
var files = new FakeFiles();
var alarm = new FakeAlarm();
var media = new FakeMedia();
var shots = new FakeShots();
var shared = Path.Combine(Path.GetTempPath(), "iraac-shared-" + Guid.NewGuid().ToString("N"));
var outside = Path.Combine(Path.GetTempPath(), "iraac-outside-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(shared, "School"));
Directory.CreateDirectory(outside);
File.WriteAllText(Path.Combine(outside, "secret.txt"), "not for the phone");
var bigFile = new byte[300_000];
Random.Shared.NextBytes(bigFile);
File.WriteAllBytes(Path.Combine(shared, "School", "notes.bin"), bigFile);
File.WriteAllText(Path.Combine(shared, "a.txt"), "hello");
try { Directory.CreateSymbolicLink(Path.Combine(shared, "escape"), outside); } catch (Exception) { }
var folders = new LaptopFolders(new Dictionary<string, string> { ["downloads"] = shared });
await using var server = await RemoteLockServer.StartAsync(new ServerOptions
{
    Store = store, Locks = locks, Port = 0, Advertise = false, LaptopName = "Test", Calls = calls, Power = power, Photos = photos, ScreenMessages = screenMessages, Files = files, Alarm = alarm, Media = media, LaptopInfo = new FakeInfo(), Screenshots = shots, Folders = folders,
});
var phone = new Phone(server);

await Test("an unknown phone is refused", async () =>
{
    using var c = await phone.ConnectAsync();
    await c.Send(new { type = "auth", deviceId = "nobody", signature = phone.Sign(Protocol.AuthPayload(c.Nonce, server.Info.Fingerprint, "nobody")) });
    Check((await c.Receive()).GetProperty("code").GetString() == "unauthorized", "expected refusal");
});

await Test("a command before authentication does nothing", async () =>
{
    using var c = await phone.ConnectAsync();
    await c.Send(new { type = "command", command = "unlock", seq = 1, signature = phone.Sign(Protocol.CommandPayload(c.Nonce, 1, "unlock")) });
    await c.Receive();
    Check(locks.Status.Locked, "unlocked without authentication");
});

await Test("pairing with a wrong token registers nothing", async () =>
{
    server.BeginPairing(["127.0.0.1"]);
    using var c = await phone.ConnectAsync();
    await phone.SendPair(c, "wrong-token");
    Check((await c.Receive()).GetProperty("code").GetString() == "pairing_failed", "expected failure");
    Check(store.ListDevices().Count == 0, "device stored");
});

await Test("pair, reconnect, unlock, lock, receive pushes", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string deviceId;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        var ready = await c.Receive();
        Check(ready.GetProperty("type").GetString() == "ready" && ready.GetProperty("locked").GetBoolean(), "ready");
        deviceId = ready.GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(deviceId);
    await phone.Command(d, "unlock", 1);
    var seen = new[] { await d.Receive(), await d.Receive() };
    Check(seen.Any(m => m.GetProperty("type").GetString() == "result" && m.GetProperty("ok").GetBoolean()), "result");
    Check(seen.Any(m => m.GetProperty("type").GetString() == "status" && !m.GetProperty("locked").GetBoolean()), "push");
    Check(!locks.Status.Locked, "still locked");

    await locks.LockAsync(); // locked at the laptop
    Check((await d.Receive()).GetProperty("locked").GetBoolean(), "local change pushed");

    await phone.Command(d, "unlock", 1); // replayed sequence number
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && locks.Status.Locked, "replay accepted");

    await d.Send(new { type = "command", command = "unlock", seq = 2, signature = phone.Sign("something else") });
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && locks.Status.Locked, "bad signature accepted");

    locks.SetWindowsLocked(true);
    Check((await d.Receive()).GetProperty("windowsLocked").GetBoolean(), "windows state");
    await phone.Command(d, "unlock", 3);
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && locks.Status.Locked, "unlocked through Windows lock");
    locks.SetWindowsLocked(false);
    await d.Receive();

    server.RemoveDevice(deviceId);
    try
    {
        await phone.Command(d, "unlock", 4);
        await d.Receive();
    }
    catch (Exception e) when (e is WebSocketException or JsonException or IOException or InvalidOperationException) { }
    Check(locks.Status.Locked, "removed phone could still unlock");
});

await Test("a paired phone reads and changes settings, and can remove a phone", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    store.AddDevice(new PairedDevice("other", "Old phone", phone.PublicKey + "x", DateTimeOffset.UtcNow, null));
    using var d = await phone.AuthenticateAsync(id);

    await phone.Request(d, "getSettings", 1, null);
    var s = (await d.Receive()).GetProperty("settings");
    Check(s.GetProperty("ownerName").GetString() == "Iraac" && s.GetProperty("intro").GetBoolean(), "defaults");
    Check(s.GetProperty("phones").EnumerateArray().Any(p => p.GetProperty("you").GetBoolean() && p.GetProperty("online").GetBoolean()), "phone list");

    await phone.Request(d, "setSettings", 2, "{\"ownerName\":\"Ann\",\"intro\":false,\"background\":\"#3b0710\"}");
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "set ok");
    s = (await d.Receive()).GetProperty("settings");
    Check(s.GetProperty("ownerName").GetString() == "Ann" && !s.GetProperty("intro").GetBoolean(), "set applied");
    Check(store.GetSetting(SettingKeys.BackgroundColor) == "#3B0710", "stored");

    await phone.Request(d, "setSettings", 3, "{\"background\":\"red; drop\"}");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "bad colour accepted");
    await d.Receive();

    // A body that differs from what was signed is refused.
    await d.Send(new { type = "command", command = "setSettings", seq = 4, body = "{\"intro\":true}",
        signature = phone.Sign(Protocol.RequestPayload(d.Nonce, 4, "setSettings", "{\"intro\":false}")) });
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && store.GetSetting(SettingKeys.IntroEnabled) == "off", "tampered body");

    await phone.Request(d, "removePhone", 5, "other");
    await d.Receive();
    await d.Receive();
    Check(store.GetDevice("other") is null, "phone not removed");
    server.RemoveDevice(id);
});

await Test("live view signalling: offer, answer, candidates both ways, end", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using (var d = await phone.AuthenticateAsync(id))
    {
        await phone.Request(d, "callStart", 1, "refuse");
        Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "refusal not passed on");

        await phone.Request(d, "callStart", 2, "v=0 offer\r\na=x");
        var answer = await d.Receive();
        Check(answer.GetProperty("type").GetString() == "callAnswer" && answer.GetProperty("sdp").GetString() == "v=0 answer", "answer");
        Check(calls.Offer == "v=0 offer\r\na=x", "offer intact");

        await phone.Request(d, "callIce", 3, "{\"candidate\":\"c1\"}");
        await calls.Peer!.SendIceCandidateAsync("{\"candidate\":\"c2\"}");
        var ice = await d.Receive();
        Check(ice.GetProperty("type").GetString() == "callIce" && ice.GetProperty("candidate").GetString()!.Contains("c2"), "laptop candidate");
        for (var i = 0; i < 50 && calls.Candidates.Count == 0; i++) await Task.Delay(20);
        Check(calls.Candidates.SequenceEqual(["{\"candidate\":\"c1\"}"]), "phone candidate");

        await phone.Request(d, "callView", 4, "screen");
        for (var i = 0; i < 50 && calls.View != "screen"; i++) await Task.Delay(20);
        Check(calls.View == "screen", "switch to screen");

        await locks.UnlockAsync();
        await d.Receive(); // status
        await phone.Request(d, "controlStart", 5, null);
        Check((await d.Receive()).GetProperty("ok").GetBoolean() && calls.Controlling, "control starts in screen view");
        await phone.Request(d, "controlStop", 6, null);
        await d.Receive();
        Check(!calls.Controlling, "control stops");
        await locks.LockAsync();
        await d.Receive(); // status
        await phone.Request(d, "controlStart", 7, null);
        Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && !calls.Controlling, "no control while locked");

        await phone.Request(d, "callEnd", 8, null);
        for (var i = 0; i < 50 && calls.Ended is null; i++) await Task.Delay(20);
        Check(calls.Ended is not null, "end");
        calls.Ended = null;
    }
    // Dropping the connection also ends the call.
    for (var i = 0; i < 100 && calls.Ended is null; i++) await Task.Delay(20);
    Check(calls.Ended is not null, "disconnect ends call");
    server.RemoveDevice(id);
});

await Test("activity history and the lock screen message", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    await locks.UnlockAsync();
    await d.Receive(); // status

    await phone.Request(d, "showMessage", 1, "Call me");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "message accepted while unlocked");
    await d.Receive();

    await phone.Request(d, "lock", 2, null);
    for (var i = 0; i < 2; i++) await d.Receive(); // result and status
    await phone.Request(d, "showMessage", 3, new string('x', PhoneMessage.MaxLength + 1));
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "long message accepted");
    await d.Receive();
    await phone.Request(d, "showMessage", 4, "  This laptop is lost.\nPlease call.  ");
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "message refused");
    Check((await d.Receive()).GetProperty("settings").GetProperty("phoneMessage").GetString() == "This laptop is lost. Please call.", "message in settings");
    Check(PhoneMessage.Read(store) == "This laptop is lost. Please call.", "message stored");

    await phone.Request(d, "clearMessage", 5, null);
    await d.Receive();
    Check(!(await d.Receive()).GetProperty("settings").TryGetProperty("phoneMessage", out _) && PhoneMessage.Read(store) is null, "cleared");

    ActivityLog.Record(store, ActivityKinds.Failed, "Wrong password", "On the lock screen");
    ActivityLog.Record(store, ActivityKinds.Failed, "Wrong password", "On the lock screen");
    await phone.Request(d, "getActivity", 6, null);
    var entries = (await d.Receive()).GetProperty("entries").EnumerateArray().ToList();
    Check(entries[0].GetProperty("count").GetInt32() == 2 && entries[0].GetProperty("kind").GetString() == "failed", "grouped failures");
    Check(entries[1].GetProperty("text").GetString() == "Locked from phone" && entries[1].GetProperty("detail").GetString() == "Test phone", "lock recorded");
    server.RemoveDevice(id);
});

await Test("power commands are signed and checked", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        var ready = await c.Receive();
        id = ready.GetProperty("deviceId").GetString()!;
        Check(ready.TryGetProperty("macs", out _), "wake addresses in ready");
    }
    using var d = await phone.AuthenticateAsync(id);
    await phone.Request(d, "power", 1, "explode");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && power.Requested.Count == 0, "unknown action accepted");
    await phone.Request(d, "power", 2, "restart");
    Check((await d.Receive()).GetProperty("ok").GetBoolean() && power.Requested.SequenceEqual(["restart"]), "restart");
    Check(store.ListActivity(1)[0].Text == "Restarted from phone", "recorded");
    // The body is covered by the signature.
    await d.Send(new { type = "command", command = "power", seq = 3, body = "shutdown",
        signature = phone.Sign(Protocol.RequestPayload(d.Nonce, 3, "power", "sleep")) });
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && power.Requested.Count == 1, "tampered power command");
    server.RemoveDevice(id);
});

await Test("wrong-password photos: fetched by the paired phone, deleted, ids checked", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    const string photo = "00112233445566778899aabbccddeeff";
    photos.Files[photo] = [0xFF, 0xD8, 0xFF, 0xD9];
    ActivityLog.Record(store, ActivityKinds.Failed, "Wrong password", "On the lock screen");
    Photos.Attach(store, photo);
    Check(store.ListActivity(1)[0].Photo == photo, "attached");

    await phone.Request(d, "getPhoto", 1, photo);
    var got = await d.Receive();
    Check(got.GetProperty("type").GetString() == "photo" && Convert.FromBase64String(got.GetProperty("data").GetString()!).Length == 4, "fetched");
    await phone.Request(d, "getPhoto", 2, "../../remotelock.db");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "path accepted");

    await phone.Request(d, "deletePhoto", 3, photo);
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "delete ok");
    var list = await d.Receive();
    Check(list.GetProperty("type").GetString() == "activity" && !photos.Files.ContainsKey(photo) && store.ListActivity(1)[0].Photo is null, "deleted");
    server.RemoveDevice(id);
});

await Test("new activity is pushed to connected phones", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    ActivityLog.Record(store, ActivityKinds.Alert, "Push test", "detail");
    JsonElement pushed = default;
    for (var i = 0; i < 5; i++)
    {
        pushed = await d.ReceiveAny();
        if (pushed.GetProperty("type").GetString() == "activityAdded" &&
            pushed.GetProperty("entry").GetProperty("text").GetString() == "Push test") break;
    }
    Check(pushed.GetProperty("type").GetString() == "activityAdded" &&
          pushed.GetProperty("entry").GetProperty("text").GetString() == "Push test", "pushed");
    server.RemoveDevice(id);
});

await Test("messages go to the screen when unlocked and the lock screen when locked", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    if (!locks.Status.Locked) { await locks.LockAsync(); await d.Receive(); }

    await phone.Request(d, "sendMessage", 1, "{\"text\":\"On the lock screen\",\"keep\":true,\"sound\":true}");
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "locked send");
    Check((await d.Receive()).GetProperty("settings").GetProperty("phoneMessage").GetString() == "On the lock screen", "lock screen text");
    Check(screenMessages.Shown[^1] is { OnLockScreen: true, Sound: true }, "sound only while locked");

    await locks.UnlockAsync();
    await d.Receive();
    await phone.Request(d, "sendMessage", 2, "{\"text\":\"Dinner's ready\",\"keep\":true,\"sound\":false}");
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "unlocked send");
    Check((await d.Receive()).GetProperty("settings").GetProperty("screenMessage").GetString() == "Dinner's ready", "kept message in settings");
    Check(screenMessages.Shown[^1] is { Text: "Dinner's ready", Keep: true, Sound: false, OnLockScreen: false }, "shown on screen");
    Check(store.ListActivity(1)[0] is { Kind: "message", Detail: "Dinner's ready" }, "recorded");

    await phone.Request(d, "sendMessage", 3, "{\"text\":\"   \"}");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "empty accepted");
    await d.Receive();
    await phone.Request(d, "clearMessage", 4, null);
    await d.Receive();
    Check(!(await d.Receive()).GetProperty("settings").TryGetProperty("screenMessage", out _) && screenMessages.Cleared > 0, "cleared");
    await locks.LockAsync();
    await d.Receive();
    server.RemoveDevice(id);
});

{
    var outroStore = new MemoryStore();
    var outroSettings = new StoreSettingsService(outroStore);
    Check(outroSettings.Apply(new SettingsChange { OutroText = "  Hello again, boss  " }) is null &&
          outroSettings.Read().OutroText == "Hello again, boss", "unlock message saved");
    Check(outroSettings.Apply(new SettingsChange { OutroText = new string('x', 41) }) is not null, "unlock message too long");
    Check(outroSettings.Apply(new SettingsChange { OutroText = "" }) is null && outroSettings.Read().OutroText is null, "unlock message cleared");
    Check(SettingDefaults.Welcome("Iraac") == "Welcome back, Iraac", "default unlock message");
}
Check(IncomingFiles.SafeName("../../Windows/evil.exe") == "evil.exe", "folders stripped");
Check(IncomingFiles.SafeName("a<b>:c?.txt") == "a_b__c_.txt", "bad characters replaced");
Check(IncomingFiles.SafeName("CON.txt") == "_CON.txt", "device names avoided");
Check(IncomingFiles.SafeName("  ...  ") == "file" && IncomingFiles.SafeName(null) == "file", "empty names");
Check(IncomingFiles.SafeName("notes. ") == "notes", "trailing dots trimmed");
Check(IncomingFiles.SafeName(new string('x', 300) + ".pdf") is { Length: 150 } cut && cut.EndsWith(".pdf"), "long names cut");

await Test("files from the phone land in the folder only when complete and intact", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    var content = new byte[100_000];
    Random.Shared.NextBytes(content);
    var sha = Convert.ToHexStringLower(SHA256.HashData(content));
    var fileId = Guid.NewGuid().ToString("N");
    async Task SendAll(string fid, byte[] bytes)
    {
        for (var offset = 0; offset < bytes.Length; offset += IncomingFiles.ChunkBytes)
        {
            var part = bytes.AsSpan(offset, Math.Min(IncomingFiles.ChunkBytes, bytes.Length - offset)).ToArray();
            await d.Send(new { type = "fileChunk", id = fid, offset, data = Convert.ToBase64String(part) });
            var ack = await d.Receive();
            Check(ack.GetProperty("type").GetString() == "fileAck" && ack.GetProperty("received").GetInt64() == offset + part.Length, "acked");
        }
    }

    await phone.Request(d, "fileStart", 1, JsonSerializer.Serialize(new { id = fileId, name = "../photo.jpg", size = content.Length, sha256 = sha }));
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "started");
    await SendAll(fileId, content);
    Check(!File.Exists(Path.Combine(files.Folder, "photo.jpg")), "not visible before it's finished");
    await phone.Request(d, "fileEnd", 2, fileId);
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "finished");
    var saved = Path.Combine(files.Folder, "photo.jpg");
    Check(File.ReadAllBytes(saved).AsSpan().SequenceEqual(content), "same bytes");
    Check(files.Got[^1] is { Bytes: 100_000, From: "Test phone" } && files.Got[^1].Path == saved, "told the laptop");
    Check(store.ListActivity(1)[0] is { Kind: "file", Detail: "photo.jpg" }, "recorded");

    // Same name again gets (1); a damaged file never appears.
    var second = Guid.NewGuid().ToString("N");
    await phone.Request(d, "fileStart", 3, JsonSerializer.Serialize(new { id = second, name = "photo.jpg", size = content.Length, sha256 = sha }));
    await d.Receive();
    await SendAll(second, content);
    await phone.Request(d, "fileEnd", 4, second);
    Check((await d.Receive()).GetProperty("ok").GetBoolean() && File.Exists(Path.Combine(files.Folder, "photo (1).jpg")), "renamed");

    var bad = Guid.NewGuid().ToString("N");
    await phone.Request(d, "fileStart", 5, JsonSerializer.Serialize(new { id = bad, name = "bad.bin", size = content.Length, sha256 = new string('0', 64) }));
    await d.Receive();
    await SendAll(bad, content);
    await phone.Request(d, "fileEnd", 6, bad);
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && !File.Exists(Path.Combine(files.Folder, "bad.bin")), "damaged rejected");

    // Too big, and a piece out of order.
    await phone.Request(d, "fileStart", 7, JsonSerializer.Serialize(new { id = bad, name = "big.iso", size = IncomingFiles.MaxBytes + 1, sha256 = sha }));
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "too big refused");
    await phone.Request(d, "fileStart", 8, JsonSerializer.Serialize(new { id = bad, name = "gap.bin", size = content.Length, sha256 = sha }));
    await d.Receive();
    await d.Send(new { type = "fileChunk", id = bad, offset = 5, data = Convert.ToBase64String(new byte[10]) });
    Check((await d.Receive()).GetProperty("type").GetString() == "fileError", "gap refused");
    Check(Directory.GetFiles(files.Folder).Length == 2, "no leftovers");

    // An unfinished file is removed when the phone disconnects.
    await phone.Request(d, "fileStart", 9, JsonSerializer.Serialize(new { id = second, name = "half.bin", size = content.Length, sha256 = sha }));
    await d.Receive();
    await d.Send(new { type = "fileChunk", id = second, offset = 0, data = Convert.ToBase64String(content.AsSpan(0, 1000).ToArray()) });
    await d.Receive();
    server.RemoveDevice(id);
    for (var i = 0; i < 50 && Directory.GetFiles(files.Folder).Length > 2; i++) await Task.Delay(50);
    Check(Directory.GetFiles(files.Folder).Length == 2, "half file removed");
    Directory.Delete(files.Folder, true);
});

await Test("find my laptop rings, tells every phone, and stops", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    await phone.Request(d, "findStart", 1, null);
    JsonElement first = await d.Receive(), second = await d.Receive();
    var pushed = first.GetProperty("type").GetString() == "alarm" ? first : second;
    var result = first.GetProperty("type").GetString() == "result" ? first : second;
    Check(result.GetProperty("ok").GetBoolean() && pushed.GetProperty("ringing").GetBoolean(), "ringing pushed");
    Check(alarm.From == "Test phone" && store.ListActivity(1)[0].Text == "Find my laptop alarm", "recorded");

    // A phone connecting while it rings is told straight away.
    using (var late = await phone.AuthenticateAsync(id))
        Check((await late.Receive()).GetProperty("ringing").GetBoolean(), "late phone told");

    alarm.Stop(); // stopped on the laptop
    var stopped = await d.Receive();
    Check(stopped.GetProperty("type").GetString() == "alarm" && !stopped.GetProperty("ringing").GetBoolean(), "stop pushed");
    await phone.Request(d, "findStop", 2, null);
    Check((await d.Receive()).GetProperty("ok").GetBoolean(), "stop accepted");
    server.RemoveDevice(id);
});

await Test("media: now playing, play/pause, volume and mute", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    await phone.Request(d, "mediaGet", 1, null);
    var got = (await d.Receive()).GetProperty("media");
    Check(got.GetProperty("title").GetString() == "Midnight City" && got.GetProperty("cover").GetString() == "AAAA", "now playing");
    await phone.Request(d, "mediaGet", 2, "c1");
    Check(!(await d.Receive()).GetProperty("media").TryGetProperty("cover", out _), "known cover not resent");
    await phone.Request(d, "mediaControl", 3, "toggle");
    Check(!(await d.Receive()).GetProperty("media").GetProperty("playing").GetBoolean() && media.Actions[^1] == "toggle", "paused");
    await phone.Request(d, "mediaVolume", 4, "{\"change\":10}");
    Check((await d.Receive()).GetProperty("media").GetProperty("volume").GetInt32() == 50, "volume up");
    await phone.Request(d, "mediaVolume", 5, "{\"level\":5,\"mute\":true}");
    var after = (await d.Receive()).GetProperty("media");
    Check(after.GetProperty("volume").GetInt32() == 5 && after.GetProperty("muted").GetBoolean(), "level and mute");
    await phone.Request(d, "mediaControl", 6, "format c:");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "unknown action refused");
    await d.Receive();
    server.RemoveDevice(id);
});

Check(folders.Resolve(new FileRequest("downloads", "../" + Path.GetFileName(outside) + "/secret.txt")) is null, "no climbing out");
Check(folders.Resolve(new FileRequest("downloads", "escape/secret.txt")) is null, "no links out");
Check(folders.Resolve(new FileRequest("windows", "")) is null, "unknown root");
Check(folders.Resolve(new FileRequest("downloads", "C:/Windows")) is null, "no drive letters");
Check(folders.List(new FileRequest("downloads", ""))!.Value.Entries.Select(e => e.Name).SequenceEqual(["School", "a.txt"]), "folders first, links hidden");

await Test("status, screenshot, and files from the laptop", async () =>
{
    var token = server.BeginPairing(["127.0.0.1"]).Split("&t=")[1];
    string id;
    using (var c = await phone.ConnectAsync())
    {
        await phone.SendPair(c, token);
        id = (await c.Receive()).GetProperty("deviceId").GetString()!;
    }
    using var d = await phone.AuthenticateAsync(id);
    await phone.Request(d, "getStats", 1, null);
    var stats = (await d.Receive()).GetProperty("stats");
    Check(stats.GetProperty("battery").GetInt32() == 78 && stats.GetProperty("network").GetString() == "HomeNet", "stats");

    await phone.Request(d, "screenshot", 2, null);
    var shot = await d.Receive();
    Check(shot.GetProperty("type").GetString() == "screenshot" && shot.GetProperty("width").GetInt32() == 1920 && shots.Taken == 1, "screenshot");
    store.SetSetting(SettingKeys.CallEnabled, "off");
    await phone.Request(d, "screenshot", 3, null);
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean() && shots.Taken == 1, "no screenshot with live view off");
    store.SetSetting(SettingKeys.CallEnabled, null);

    await phone.Request(d, "listFiles", 4, "{\"root\":\"downloads\",\"path\":\"School\"}");
    var list = await d.Receive();
    Check(list.GetProperty("entries")[0].GetProperty("name").GetString() == "notes.bin", "listed");
    await phone.Request(d, "listFiles", 5, "{\"root\":\"downloads\",\"path\":\"..\"}");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "parent refused");

    await phone.Request(d, "getFile", 6, "{\"root\":\"downloads\",\"path\":\"School/notes.bin\"}");
    var start = await d.Receive();
    Check(start.GetProperty("type").GetString() == "fileDown" && start.GetProperty("size").GetInt64() == bigFile.Length, "download starts");
    var got = new MemoryStream();
    while (true)
    {
        var part = await d.Receive();
        if (part.GetProperty("type").GetString() == "fileDone")
        {
            Check(part.GetProperty("sha256").GetString() == Convert.ToHexStringLower(SHA256.HashData(bigFile)), "checksum");
            break;
        }
        Check(part.GetProperty("offset").GetInt64() == got.Length, "in order");
        got.Write(Convert.FromBase64String(part.GetProperty("data").GetString()!));
    }
    Check(got.ToArray().AsSpan().SequenceEqual(bigFile), "same bytes");
    await phone.Request(d, "getFile", 7, "{\"root\":\"downloads\",\"path\":\"escape/secret.txt\"}");
    Check(!(await d.Receive()).GetProperty("ok").GetBoolean(), "link refused");
    server.RemoveDevice(id);
    Directory.Delete(shared, true);
    Directory.Delete(outside, true);
});

await Test("web pages cannot open the socket", async () =>
{
    using var socket = phone.NewSocket();
    socket.Options.SetRequestHeader("Origin", "https://example.com");
    try { await socket.ConnectAsync(phone.Url, CancellationToken.None); throw new Exception("connected"); }
    catch (WebSocketException) { }
});

await Test("certificate survives a restart", () => Sync(() =>
{
    var again = ServerCertificate.Fingerprint(ServerCertificate.LoadOrCreate(store, new PlainProtector()));
    Check(again == server.Info.Fingerprint, "fingerprint changed");
}));

Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} test(s) failed.");
return failures == 0 ? 0 : 1;

sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class Connection(ClientWebSocket socket) : IDisposable
{
    public string Nonce = "";

    public Task Send(object message) => socket.SendAsync(
        JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The next reply, skipping activity pushes (only the push test wants those).</summary>
    public async Task<JsonElement> Receive()
    {
        while (true)
        {
            var message = await ReceiveAny();
            if (!message.TryGetProperty("type", out var type) || type.GetString() != "activityAdded") return message;
        }
    }

    public async Task<JsonElement> ReceiveAny()
    {
        var buffer = new byte[8192];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("closed");
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return JsonDocument.Parse(message.ToArray()).RootElement.Clone();
    }

    public void Dispose() => socket.Dispose();
}

sealed class Phone(RemoteLockServer server)
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string PublicKey => Base64Url.Encode(_key.ExportSubjectPublicKeyInfo());
    public Uri Url => new($"wss://127.0.0.1:{server.Info.Port}{Protocol.Path}");

    public string Sign(string payload) => Base64Url.Encode(_key.SignData(
        Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

    public ClientWebSocket NewSocket()
    {
        var socket = new ClientWebSocket();
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate is not null &&
            Base64Url.Encode(SHA256.HashData(certificate.GetRawCertData())) == server.Info.Fingerprint;
        return socket;
    }

    public async Task<Connection> ConnectAsync()
    {
        var socket = NewSocket();
        await socket.ConnectAsync(Url, CancellationToken.None);
        var connection = new Connection(socket);
        connection.Nonce = (await connection.Receive()).GetProperty("nonce").GetString()!;
        return connection;
    }

    public async Task<Connection> AuthenticateAsync(string deviceId)
    {
        var c = await ConnectAsync();
        await c.Send(new { type = "auth", deviceId, signature = Sign(Protocol.AuthPayload(c.Nonce, server.Info.Fingerprint, deviceId)) });
        var ready = await c.Receive();
        if (ready.GetProperty("type").GetString() != "ready") throw new Exception("auth failed");
        return c;
    }

    public Task SendPair(Connection c, string token) => c.Send(new
    {
        type = "pair", token, deviceName = "Test phone", publicKey = PublicKey,
        signature = Sign(Protocol.PairPayload(c.Nonce, server.Info.Fingerprint, token, PublicKey)),
    });

    public Task Request(Connection c, string command, long seq, string? body) =>
        c.Send(new { type = "command", command, seq, body, signature = Sign(Protocol.RequestPayload(c.Nonce, seq, command, body)) });

    public Task Command(Connection c, string command, long seq) =>
        c.Send(new { type = "command", command, seq, signature = Sign(Protocol.CommandPayload(c.Nonce, seq, command)) });
}
