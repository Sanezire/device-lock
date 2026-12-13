using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RemoteLock.Core;

namespace RemoteLock.Server;

/// <summary>One phone connection: challenge, then pair or authenticate, then signed commands.</summary>
public sealed class ClientSession(
    WebSocket socket, IStore store, PairingService pairing, ILockController locks,
    SessionRegistry registry, ServerInfo info, ISettingsService settings, ICallService? calls, IPowerControl? power, IPhotoStore? photos, IScreenMessages? screenMessages, IFileInbox? files, IAlarm? alarm, IMedia? media, ILaptopInfo? info2, IScreenshots? screenshots, LaptopFolders? folders, ILogger logger) : ICallPeer
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly string _nonce = Base64Url.Encode(RandomNumberGenerator.GetBytes(32));
    private long _lastSeq;
    private IncomingFile? _incoming;
    private CancellationTokenSource? _outgoing;
    private string? _outgoingId;

    public PairedDevice? Device { get; private set; }

    public string PeerId => Device?.Id ?? "";

    public async Task RunAsync(CancellationToken stopping)
    {
        try
        {
            await SendAsync(new ChallengeMessage(_nonce));
            var hello = await ReceiveAsync(HandshakeTimeout, stopping);
            if (hello is null) return;

            Device = hello.Type switch { "pair" => Pair(hello), "auth" => Authenticate(hello), _ => null };
            if (Device is null)
            {
                await SendAsync(new ErrorMessage(
                    hello.Type == "pair" ? "pairing_failed" : "unauthorized",
                    hello.Type == "pair" ? "That pairing code has expired. Show a new one on the laptop."
                                         : "This phone is not paired with the laptop."));
                await CloseAsync();
                return;
            }

            store.TouchDevice(Device.Id, DateTimeOffset.UtcNow);
            registry.Add(this);
            var status = locks.Status;
            await SendAsync(new ReadyMessage(Device.Id, info.LaptopName, status.Locked, status.WindowsLocked,
                LocalNetwork.Addresses().Select(a => a.Address.ToString()).Take(4).ToList(), LocalNetwork.WakeAddresses()));
            // The state may have changed between reading it and registering for pushes.
            if (locks.Status != status) await SendStatusAsync(locks.Status);
            if (alarm is not null)
            {
                alarm.Changed += OnAlarmChanged;
                if (alarm.RingingSince is not null) OnAlarmChanged();
            }

            while (await ReceiveAsync(IdleTimeout, stopping) is { } message)
            {
                // Removal on the laptop takes effect even if the socket has not closed yet.
                if (store.GetDevice(Device.Id) is null) break;
                if (message.Type == "ping") await SendAsync(new PongMessage());
                else if (message.Type == "command") await ExecuteAsync(message);
                else if (message.Type == "fileChunk") await ReceiveChunkAsync(message);
            }
            await CloseAsync();
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException
                                      or JsonException or ObjectDisposedException)
        {
            logger.LogDebug(e, "Phone connection ended");
        }
        finally
        {
            calls?.Lost(this);
            if (alarm is not null) alarm.Changed -= OnAlarmChanged;
            _incoming?.Dispose();
            _outgoing?.Cancel();
            registry.Remove(this);
        }
    }

    private PairedDevice? Pair(ClientMessage m)
    {
        if (m.Token is null || m.PublicKey is null || m.Signature is null) return null;
        if (!DeviceSignature.IsValidPublicKey(m.PublicKey)) return null;
        var payload = Protocol.PairPayload(_nonce, info.Fingerprint, m.Token, m.PublicKey);
        if (!DeviceSignature.Verify(m.PublicKey, payload, m.Signature)) return null;
        if (!pairing.TryConsume(m.Token)) return null;

        var name = string.IsNullOrWhiteSpace(m.DeviceName) ? "Android phone" : m.DeviceName.Trim();
        // Pairing the same phone again replaces its old entry.
        foreach (var old in store.ListDevices().Where(d => d.PublicKey == m.PublicKey)) store.RemoveDevice(old.Id);
        var device = new PairedDevice(Guid.NewGuid().ToString("N"), name[..Math.Min(name.Length, 60)],
            m.PublicKey, DateTimeOffset.UtcNow, null);
        store.AddDevice(device);
        pairing.NotifyPaired(device);
        return device;
    }

    private PairedDevice? Authenticate(ClientMessage m)
    {
        if (m.DeviceId is null || m.Signature is null) return null;
        var device = store.GetDevice(m.DeviceId);
        if (device is null) return null;
        var payload = Protocol.AuthPayload(_nonce, info.Fingerprint, device.Id);
        return DeviceSignature.Verify(device.PublicKey, payload, m.Signature) ? device : null;
    }

    private static readonly string[] Commands =
        ["lock", "unlock", "getSettings", "setSettings", "removePhone", "callStart", "callIce", "callEnd", "callView",
         "getActivity", "showMessage", "clearMessage", "controlStart", "controlStop", "power", "getPhoto", "deletePhoto", "sendMessage",
         "fileStart", "fileEnd", "fileCancel", "findStart", "findStop",
         "mediaGet", "mediaControl", "mediaVolume",
         "getStats", "screenshot", "listFiles", "getFile", "fileStop"];

    private async Task ExecuteAsync(ClientMessage m)
    {
        if (m.Command is null || !Commands.Contains(m.Command) || m.Signature is null || m.Seq <= _lastSeq ||
            !DeviceSignature.Verify(Device!.PublicKey, Protocol.RequestPayload(_nonce, m.Seq, m.Command, m.Body), m.Signature))
        {
            await SendAsync(new ResultMessage(m.Seq, false, "The laptop rejected the command."));
            return;
        }

        _lastSeq = m.Seq;
        // The media screen asks every couple of seconds; that would drown the log.
        if (m.Command is not ("mediaGet" or "getStats" or "listFiles")) logger.LogInformation("{Command} requested by {Device}", m.Command, Device.Name);
        try
        {
            switch (m.Command)
            {
                case "lock":
                case "unlock":
                    var wasLocked = locks.Status.Locked;
                    var outcome = await (m.Command == "lock" ? locks.LockAsync()
                        : locks.UnlockAsync($"UNLOCKED FROM {Device.Name.ToUpperInvariant()}"));
                    if (outcome.Ok && wasLocked != (m.Command == "lock"))
                        ActivityLog.Record(store, m.Command == "lock" ? ActivityKinds.Locked : ActivityKinds.Unlocked,
                            m.Command == "lock" ? "Locked from phone" : "Unlocked from phone", Device.Name);
                    await SendAsync(new ResultMessage(m.Seq, outcome.Ok, outcome.Error));
                    break;
                case "getActivity":
                    await SendAsync(new ActivityMessage(m.Seq, store.ListActivity(ActivityLog.Keep)));
                    break;
                case "showMessage":
                    var shown = locks.Status.Locked ? PhoneMessage.Show(store, m.Body)
                        : "The laptop isn't locked. Lock it first to show a message.";
                    await SendAsync(new ResultMessage(m.Seq, shown is null, shown));
                    await SendAsync(new SettingsMessage(m.Seq, CurrentSettings()));
                    break;
                case "sendMessage":
                    var send = m.Body is null ? null : JsonSerializer.Deserialize<SendMessage>(m.Body, Protocol.Json);
                    var text = send?.Text?.Trim().ReplaceLineEndings(" ") ?? "";
                    var locked = locks.Status.Locked || locks.Status.WindowsLocked;
                    string? sendError = text.Length == 0 ? "Type a message first."
                        : text.Length > PhoneMessage.MaxLength ? $"Keep the message to {PhoneMessage.MaxLength} characters."
                        : locked ? PhoneMessage.Show(store, text)
                        : screenMessages is null ? "This laptop can't show messages on its screen." : null;
                    if (sendError is null)
                    {
                        if (!locked) store.SetSetting(SettingKeys.ScreenMessage, send!.Keep ? text : null);
                        screenMessages?.Show(text, send!.Keep, send.Sound, locked);
                        ActivityLog.Record(store, ActivityKinds.Message, locked ? "Message on the lock screen" : "Message on the screen", text);
                    }
                    await SendAsync(new ResultMessage(m.Seq, sendError is null, sendError));
                    await SendAsync(new SettingsMessage(m.Seq, CurrentSettings()));
                    break;
                case "clearMessage":
                    PhoneMessage.Clear(store);
                    store.SetSetting(SettingKeys.ScreenMessage, null);
                    screenMessages?.Clear();
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    await SendAsync(new SettingsMessage(m.Seq, CurrentSettings()));
                    break;
                case "getSettings":
                    await SendAsync(new SettingsMessage(m.Seq, CurrentSettings()));
                    break;
                case "setSettings":
                    var change = m.Body is null ? null : JsonSerializer.Deserialize<SettingsChange>(m.Body, Protocol.Json);
                    var error = change is null ? "Nothing to change." : settings.Apply(change);
                    await SendAsync(new ResultMessage(m.Seq, error is null, error));
                    await SendAsync(new SettingsMessage(m.Seq, CurrentSettings()));
                    break;
                case "callStart":
                    if (calls is null || m.Body is null)
                    {
                        await SendAsync(new ResultMessage(m.Seq, false, "Live view isn't available on this laptop."));
                        break;
                    }
                    try
                    {
                        var answer = await calls.StartAsync(m.Body, Device.Name, this);
                        await SendAsync(new CallAnswerMessage(m.Seq, answer));
                    }
                    catch (CallRefusedException refused)
                    {
                        await SendAsync(new ResultMessage(m.Seq, false, refused.Message));
                    }
                    break;
                case "callIce":
                    if (m.Body is not null) calls?.AddIceCandidate(this, m.Body);
                    break;
                case "callView":
                    if (m.Body is "camera" or "screen") calls?.SetView(this, m.Body);
                    break;
                case "controlStart":
                    var controlError = calls is null ? "Remote control isn't available on this laptop."
                        : locks.Status.Locked || locks.Status.WindowsLocked ? "Unlock the laptop first; it can't be controlled while locked."
                        : calls.StartControl(this);
                    await SendAsync(new ResultMessage(m.Seq, controlError is null, controlError));
                    break;
                case "power":
                    var powerError = power is null ? "This laptop can't be switched off from the phone."
                        : m.Body is not { } action || !PowerActions.All.Contains(action) ? "Unknown power command."
                        : power.Request(action, Device.Name);
                    if (powerError is null) ActivityLog.Record(store, ActivityKinds.Alert, PowerActions.Activity(m.Body!), Device.Name);
                    await SendAsync(new ResultMessage(m.Seq, powerError is null, powerError));
                    break;
                case "getPhoto":
                    if (photos is not null && Photos.IsValidId(m.Body) && photos.Read(m.Body!) is { } jpeg)
                        await SendAsync(new PhotoMessage(m.Seq, m.Body!, Convert.ToBase64String(jpeg)));
                    else await SendAsync(new ResultMessage(m.Seq, false, "That photo has been deleted."));
                    break;
                case "deletePhoto":
                    if (photos is not null && Photos.IsValidId(m.Body))
                    {
                        photos.Delete(m.Body!);
                        Photos.Detach(store, m.Body!);
                    }
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    await SendAsync(new ActivityMessage(m.Seq, store.ListActivity(ActivityLog.Keep)));
                    break;
                case "fileStart":
                    _incoming?.Dispose();
                    _incoming = null;
                    string? startError;
                    if (files is null) startError = "This laptop can't receive files.";
                    else
                    {
                        (_incoming, startError) = IncomingFiles.Begin(files.Folder,
                            m.Body is null ? null : JsonSerializer.Deserialize<FileStart>(m.Body, Protocol.Json));
                    }
                    await SendAsync(new ResultMessage(m.Seq, startError is null, startError));
                    break;
                case "fileEnd":
                    var finishing = _incoming;
                    _incoming = null;
                    string? endError;
                    if (finishing is null || finishing.Id != m.Body) endError = "That file was cancelled. Send it again.";
                    else
                    {
                        (var saved, endError) = finishing.Finish();
                        finishing.Dispose();
                        if (saved is not null)
                        {
                            ActivityLog.Record(store, ActivityKinds.File, "File received", Path.GetFileName(saved));
                            files!.Received(saved, finishing.Size, Device.Name);
                        }
                    }
                    await SendAsync(new ResultMessage(m.Seq, endError is null, endError));
                    break;
                case "fileCancel":
                    if (_incoming is not null && _incoming.Id == m.Body) { _incoming.Dispose(); _incoming = null; }
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    break;
                case "findStart":
                    var findError = alarm is null ? "This laptop can't ring." : alarm.Start(Device.Name);
                    if (findError is null) ActivityLog.Record(store, ActivityKinds.Alert, "Find my laptop alarm", Device.Name);
                    await SendAsync(new ResultMessage(m.Seq, findError is null, findError));
                    break;
                case "findStop":
                    alarm?.Stop();
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    break;
                case "getStats":
                    if (info2 is null) await SendAsync(new ResultMessage(m.Seq, false, "This laptop can't report its status."));
                    else await SendAsync(new StatsMessage(m.Seq, info2.Read()));
                    break;
                case "screenshot":
                    if (screenshots is null) { await SendAsync(new ResultMessage(m.Seq, false, "This laptop can't take screenshots.")); break; }
                    // Screenshots follow the live view switch: off means the phone can't see the screen at all.
                    if (store.GetSetting(SettingKeys.CallEnabled) == "off")
                    {
                        await SendAsync(new ResultMessage(m.Seq, false, "Live view is turned off on the laptop, so screenshots are too."));
                        break;
                    }
                    var shot = await screenshots.CaptureAsync();
                    if (shot is null) { await SendAsync(new ResultMessage(m.Seq, false, "The screen couldn't be captured right now.")); break; }
                    ActivityLog.Record(store, ActivityKinds.Screenshot, "Screenshot taken", Device.Name);
                    await SendAsync(new ScreenshotMessage(m.Seq, Convert.ToBase64String(shot.Jpeg), shot.Width, shot.Height, DateTimeOffset.UtcNow));
                    break;
                case "listFiles":
                {
                    var request = m.Body is null ? null : JsonSerializer.Deserialize<FileRequest>(m.Body, Protocol.Json);
                    var listed = folders?.List(request);
                    if (listed is null) await SendAsync(new ResultMessage(m.Seq, false, "That folder isn't available."));
                    else await SendAsync(new FileListMessage(m.Seq, request!.Root!, (request.Path ?? "").Trim('/'), listed.Value.Entries, listed.Value.More));
                    break;
                }
                case "getFile":
                {
                    var request = m.Body is null ? null : JsonSerializer.Deserialize<FileRequest>(m.Body, Protocol.Json);
                    var path = folders?.Resolve(request);
                    var file = path is null ? null : new FileInfo(path);
                    if (file is null || !file.Exists) { await SendAsync(new ResultMessage(m.Seq, false, "That file isn't available.")); break; }
                    if (file.Length > LaptopFolders.MaxBytes) { await SendAsync(new ResultMessage(m.Seq, false, "Files can be up to 500 MB.")); break; }
                    _outgoing?.Cancel();
                    var cancel = new CancellationTokenSource();
                    _outgoing = cancel;
                    var downloadId = Guid.NewGuid().ToString("N");
                    _outgoingId = downloadId;
                    await SendAsync(new FileDownStart(m.Seq, downloadId, file.Name, file.Length));
                    ActivityLog.Record(store, ActivityKinds.File, "File sent to phone", file.Name);
                    // In the background, so pings and other commands keep flowing during a long download.
                    _ = Task.Run(async () =>
                    {
                        var sha = await LaptopFolders.StreamAsync(file.FullName,
                            (offset, buffer, length) => SendAsync(new FileDataMessage(downloadId, offset, Convert.ToBase64String(buffer, 0, length))),
                            cancel.Token);
                        if (cancel.IsCancellationRequested) return;
                        if (sha is null) await SendAsync(new FileErrorMessage(downloadId, "The laptop couldn't read the file."));
                        else await SendAsync(new FileDoneMessage(downloadId, sha));
                    }).ContinueWith(t => { if (t.IsFaulted && !cancel.IsCancellationRequested) socket.Abort(); }, TaskScheduler.Default);
                    break;
                }
                case "fileStop":
                    if (_outgoingId == m.Body) { _outgoing?.Cancel(); _outgoingId = null; }
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    break;
                case "mediaGet":
                case "mediaControl":
                case "mediaVolume":
                    if (media is null) { await SendAsync(new ResultMessage(m.Seq, false, "This laptop can't control media.")); break; }
                    string? mediaError = null;
                    var known = m.Command == "mediaGet" ? m.Body : null;
                    if (m.Command == "mediaControl")
                        mediaError = m.Body is { } act && MediaActions.All.Contains(act) ? await media.ControlAsync(act) : "Unknown media command.";
                    else if (m.Command == "mediaVolume")
                        mediaError = m.Body is null ? "Nothing to change."
                            : media.SetVolume(JsonSerializer.Deserialize<MediaVolume>(m.Body, Protocol.Json) ?? new MediaVolume(null, null, null));
                    if (mediaError is not null) await SendAsync(new ResultMessage(m.Seq, false, mediaError));
                    // A moment for the player to react, so the phone sees the new state.
                    if (m.Command == "mediaControl" && mediaError is null) await Task.Delay(300);
                    await SendAsync(new MediaMessage(m.Seq, await media.ReadAsync(known)));
                    break;
                case "controlStop":
                    calls?.StopControl(this);
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    break;
                case "callEnd":
                    calls?.End(this, "Ended from the phone.");
                    break;
                case "removePhone":
                    if (m.Body is { } id && store.GetDevice(id) is not null)
                    {
                        store.RemoveDevice(id);
                        registry.Disconnect(id); // may be this very phone; the socket then just closes
                        settings.NotifyPhonesChanged();
                    }
                    await SendAsync(new ResultMessage(m.Seq, true, null));
                    await SendAsync(new SettingsMessage(m.Seq, CurrentSettings()));
                    break;
            }
        }
        catch (Exception e) when (e is not (WebSocketException or OperationCanceledException or ObjectDisposedException))
        {
            logger.LogError(e, "{Command} failed", m.Command);
            await SendAsync(new ResultMessage(m.Seq, false, "The laptop could not complete that."));
        }
    }

    private readonly byte[] _chunk = new byte[IncomingFiles.ChunkBytes];

    private async Task ReceiveChunkAsync(ClientMessage m)
    {
        var file = _incoming;
        if (file is null || m.Id != file.Id) return; // cancelled or finished; late pieces are dropped
        string? error;
        try
        {
            error = m.Data is null || !Convert.TryFromBase64String(m.Data, _chunk, out var length) ? "Part of the file was unreadable."
                : file.Write(m.Offset, _chunk.AsSpan(0, length));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "Writing a file from the phone failed");
            error = "The laptop couldn't save the file. Its disk may be full.";
        }
        if (error is null) await SendAsync(new FileAckMessage(file.Id, file.Received));
        else
        {
            file.Dispose();
            _incoming = null;
            await SendAsync(new FileErrorMessage(file.Id, error));
        }
    }

    private LaptopSettings CurrentSettings()
    {
        var online = registry.ConnectedDeviceIds;
        var phones = store.ListDevices()
            .Select(d => new PhoneView(d.Id, d.Name, online.Contains(d.Id), d.LastSeen, d.Id == Device!.Id))
            .ToList();
        return settings.Read() with { Phones = phones };
    }

    private void OnAlarmChanged()
    {
        var since = alarm?.RingingSince;
        _ = Task.Run(async () =>
        {
            try { await SendAsync(new AlarmMessage(since is not null, since)); }
            catch (Exception) { socket.Abort(); }
        });
    }

    public Task SendIceCandidateAsync(string candidateJson) => SendAsync(new CallIceMessage(candidateJson));

    public Task SendCallEndedAsync(string reason) => SendAsync(new CallEndedMessage(reason));

    public Task SendActivityAsync(ActivityEntry entry) => SendAsync(new ActivityAddedMessage(entry));

    public Task SendStatusAsync(LockStatus status) => SendAsync(new StatusMessage(status.Locked, status.WindowsLocked));

    public void Abort() => socket.Abort();

    private async Task SendAsync<T>(T message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Protocol.Json);
        await _sending.WaitAsync();
        try
        {
            if (socket.State != WebSocketState.Open) return;
            using var timeout = new CancellationTokenSource(SendTimeout);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token);
        }
        finally { _sending.Release(); }
    }

    private async Task<ClientMessage?> ReceiveAsync(TimeSpan limit, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(limit);
        var buffer = new byte[Protocol.MaxMessageBytes];
        var length = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), timeout.Token);
            if (result.MessageType != WebSocketMessageType.Text) return null;
            length += result.Count;
            if (result.EndOfMessage) break;
            if (length == buffer.Length) return null; // oversized
        }
        return JsonSerializer.Deserialize<ClientMessage>(buffer.AsSpan(0, length), Protocol.Json);
    }

    private async Task CloseAsync()
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        using var timeout = new CancellationTokenSource(SendTimeout);
        await _sending.WaitAsync();
        try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token); }
        finally { _sending.Release(); }
    }
}
