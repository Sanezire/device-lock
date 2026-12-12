using System.Net;
using System.Text;
using System.Text.Json;
using RemoteLock.Core;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Encoders;
using SIPSorceryMedia.Windows;

namespace RemoteLock.App;

/// <summary>
/// Live view and talk over WebRTC: webcam and microphone to the phone, the phone's voice to the speakers.
/// One call at a time. The phone never sends video.
/// </summary>
public sealed class CallService(IStore store) : ICallService, IDisposable
{
    public const string ActiveEventName = @"Local\RemoteLock-call";
    /// <summary>Set while the phone is viewing the screen rather than the camera.</summary>
    public const string ScreenEventName = @"Local\RemoteLock-call-screen";

    private readonly Lock _gate = new();
    private readonly EventWaitHandle _active = new(false, EventResetMode.ManualReset, ActiveEventName);
    private readonly EventWaitHandle _screen = new(false, EventResetMode.ManualReset, ScreenEventName);
    private Call? _call;

    /// <summary>Raised from a background thread: (call active, viewing the screen, being controlled).</summary>
    public event Action<bool, bool, bool>? ActiveChanged;

    /// <summary>True when input may be sent: the laptop is unlocked and the normal desktop is showing.</summary>
    public Func<bool> CanControl { get; set; } = () => false;

    private const int ControlFramesPerSecond = 18;

    public async Task<string> StartAsync(string offerSdp, string deviceName, ICallPeer peer)
    {
        if (store.GetSetting(SettingKeys.CallEnabled) == "off")
            throw new CallRefusedException("Live view is turned off in the laptop's settings.");

        Call? previous, lingering;
        lock (_gate)
        {
            previous = _call;
            _call = null;
            lingering = _lingering;
            _lingering = null;
        }
        // The same phone calling again within a few seconds of a drop is the same call picking up again.
        var resumedFrom = new[] { previous, lingering }.FirstOrDefault(c => c is not null && c.PeerId == peer.PeerId);
        if (previous is not null)
        {
            previous.Superseded = true;
            previous.Resumed = previous == resumedFrom;
            previous.Close(previous.Resumed ? null : "Another phone started a call.");
        }
        if (lingering is not null && lingering != resumedFrom) Record(lingering);

        var call = new Call(peer, deviceName, OnEnded, () => CanControl(), OnControlStopped);
        if (resumedFrom is not null)
        {
            call.Started = resumedFrom.Started;
            call.UsedScreen = resumedFrom.UsedScreen;
            Interlocked.Exchange(ref resumedFrom.Recorded, 1); // recorded once, by the call that carries on
        }
        string answer;
        try { answer = await call.AnswerAsync(offerSdp); }
        catch (CallRefusedException) { call.Close(null); throw; }
        catch (Exception e)
        {
            Log.Error("Call failed to start", e);
            call.Close(null);
            throw new CallRefusedException("The laptop couldn't start the camera and microphone.");
        }
        call.Live = true;
        lock (_gate) _call = call;
        _screen.Reset();
        _active.Set();
        ActiveChanged?.Invoke(true, false, false);
        Log.Info(resumedFrom is null ? $"Live view started by {deviceName}" : $"Live view picked up again by {deviceName}");
        return answer;
    }

    public void AddIceCandidate(ICallPeer peer, string candidateJson)
    {
        Call? call;
        lock (_gate) call = _call;
        if (call?.Peer == peer) call.AddIceCandidate(candidateJson);
    }

    public void End(ICallPeer peer, string reason)
    {
        Call? call;
        lock (_gate)
        {
            if (_call?.Peer != peer) return;
            call = _call;
            _call = null;
        }
        call!.Close(null);
    }

    public void Lost(ICallPeer peer)
    {
        Call? call;
        lock (_gate)
        {
            if (_call?.Peer != peer) return;
            call = _call;
            _call = null;
        }
        call!.Close(null, dropped: true);
    }

    /// <summary>How long a dropped call waits for the phone to come back.</summary>
    public static readonly TimeSpan ReconnectWindow = TimeSpan.FromSeconds(15);
    private Call? _lingering;

    private void OnEnded(Call call)
    {
        if (call.Superseded)
        {
            // Replaced by a new call: by the same phone reconnecting (one call, nothing to record yet) or another phone.
            if (!call.Resumed) Record(call);
            return;
        }
        bool idle;
        lock (_gate)
        {
            if (_call == call) _call = null;
            idle = _call is null;
        }
        if (!idle) return;
        if (call.Dropped && call.Live)
        {
            // Keep the indicator up and wait for the phone to come back.
            lock (_gate) _lingering = call;
            Log.Info("Live view connection dropped; waiting for the phone to reconnect");
            _ = Task.Delay(ReconnectWindow).ContinueWith(_ =>
            {
                lock (_gate)
                {
                    if (_lingering != call) return;
                    _lingering = null;
                    if (_call is not null) { Record(call); return; }
                }
                Record(call);
                GoIdle();
            });
            return;
        }
        Record(call);
        GoIdle();
    }

    private void Record(Call call)
    {
        if (!call.Live || Interlocked.Exchange(ref call.Recorded, 1) != 0) return;
        var minutes = Math.Max(1, (int)Math.Round((DateTime.UtcNow - call.Started).TotalMinutes));
        ActivityLog.Record(store, ActivityKinds.Call, $"Live view, {minutes} min", call.UsedScreen ? "Camera, then screen" : "Camera");
    }

    private void GoIdle()
    {
        try
        {
            _active.Reset();
            _screen.Reset();
        }
        catch (ObjectDisposedException) { return; } // the app is closing
        ActiveChanged?.Invoke(false, false, false);
        Log.Info("Live view ended");
    }

    public void SetView(ICallPeer peer, string view)
    {
        Call? call;
        lock (_gate) call = _call;
        if (call?.Peer != peer) return;
        var screen = view == "screen";
        if (!screen) call.StopControl("Control stops on the camera view.");
        call.SetView(screen);
        if (screen) call.UsedScreen = true;
        if (screen) _screen.Set(); else _screen.Reset();
        ActiveChanged?.Invoke(true, screen, false);
        Log.Info($"Live view switched to the {view}");
    }

    public string? StartControl(ICallPeer peer)
    {
        Call? call;
        lock (_gate) call = _call;
        if (call?.Peer != peer) return "Start live view first.";
        if (store.GetSetting(SettingKeys.ControlEnabled) == "off") return "Remote control is turned off in the laptop's settings.";
        if (!call.ShowingScreen) return "Switch to the screen view first.";
        if (!CanControl()) return "Unlock the laptop first; it can't be controlled while locked.";
        if (!call.StartControl(ControlFramesPerSecond)) return "The control link to the phone isn't ready yet. Try again in a moment.";
        ActiveChanged?.Invoke(true, true, true);
        Log.Info($"Remote control started by {call.DeviceName}");
        return null;
    }

    public void StopControl(ICallPeer peer)
    {
        Call? call;
        lock (_gate) call = _call;
        if (call?.Peer == peer) call.StopControl(null);
    }

    /// <summary>Ends remote control for any phone, for example when the laptop locks.</summary>
    public void StopControlAll(string reason)
    {
        Call? call;
        lock (_gate) call = _call;
        call?.StopControl(reason);
    }

    private void OnControlStopped(Call call, TimeSpan length)
    {
        var minutes = Math.Max(1, (int)Math.Round(length.TotalMinutes));
        ActivityLog.Record(store, ActivityKinds.Call, $"Controlled from phone, {minutes} min", call.DeviceName);
        Log.Info("Remote control ended");
        bool live;
        lock (_gate) live = _call == call;
        if (live) ActiveChanged?.Invoke(true, call.ShowingScreen, false);
    }

    public void Dispose()
    {
        Call? call;
        lock (_gate) { call = _call; _call = null; }
        call?.Close("The laptop app closed.");
        _active.Reset();
        _screen.Reset();
        _active.Dispose();
        _screen.Dispose();
    }

    private sealed class Call(ICallPeer peer, string deviceName, Action<Call> ended, Func<bool> canControl,
        Action<Call, TimeSpan> controlStopped)
    {
        public string DeviceName => deviceName;
        public bool ShowingScreen => _showScreen;

        // ---- Remote control: input arrives on the call's encrypted data channel ----
        private RTCDataChannel? _channel;
        private readonly RemoteInput _input = new();
        private FocusWatcher? _focus;
        private volatile bool _controlling;
        private DateTime _controlSince;
        private readonly Lock _controlGate = new();

        public bool StartControl(int fps)
        {
            lock (_controlGate)
            {
                if (_controlling) return true;
                if (_channel is not { readyState: RTCDataChannelState.open } || _screenSource is null) return false;
                _controlling = true;
                _controlSince = DateTime.UtcNow;
                _screenSource.FramesPerSecond = fps;
                _focus = new FocusWatcher();
                _focus.Changed += (editable, field, app) =>
                    SendControl(new { t = "focus", edit = editable, field, app });
                _focus.Start();
            }
            SendControl(new { t = "started" });
            return true;
        }

        /// <param name="reason">Shown on the phone; null when the phone asked for it.</param>
        public void StopControl(string? reason)
        {
            TimeSpan length;
            lock (_controlGate)
            {
                if (!_controlling) return;
                _controlling = false;
                _input.ReleaseAll();
                _focus?.Dispose();
                _focus = null;
                if (_screenSource is not null) _screenSource.FramesPerSecond = 8;
                length = DateTime.UtcNow - _controlSince;
            }
            SendControl(new { t = "stopped", reason });
            controlStopped(this, length);
        }

        private void OnControlMessage(RTCDataChannel channel, DataChannelPayloadProtocols protocol, byte[] data)
        {
            if (!_controlling) return; // input before a signed controlStart is ignored
            if (!canControl())
            {
                StopControl("The laptop locked, so control stopped.");
                return;
            }
            var json = Encoding.UTF8.GetString(data);
            lock (_controlGate)
            {
                if (!_controlling) return;
                if (!ClipboardBridge.TryHandle(json, _input, SendControl)) _input.Apply(json);
            }
        }

        private void SendControl(object message)
        {
            try
            {
                if (_channel is { readyState: RTCDataChannelState.open } channel)
                    channel.send(JsonSerializer.Serialize(message));
            }
            catch (Exception e) { Log.Error("Sending to the phone's control link failed", e); }
        }

        public DateTime Started = DateTime.UtcNow;
        public bool UsedScreen, Live;
        /// <summary>Ended because the connection dropped, rather than by either side.</summary>
        public bool Dropped;
        /// <summary>A newer call took over; <see cref="Resumed"/> when it was the same phone reconnecting.</summary>
        public volatile bool Superseded, Resumed;
        public string PeerId => Peer.PeerId;
        public int Recorded;
        // While the phone's voice is playing, the laptop sends silence instead of its microphone, so you don't
        // hear yourself echo back from the laptop's speakers (Windows has no built-in echo cancelling here).
        private static readonly TimeSpan EchoHold = TimeSpan.FromMilliseconds(300);
        private const double SpeakingLevel = 700;

        private readonly RTCPeerConnection _pc = new(new RTCConfiguration());
        private readonly VpxVideoEncoder _cameraEncoder = new();
        private ScreenSource? _screenSource;
        private volatile bool _showScreen;
        private WindowsVideoEndPoint? _video;
        private WindowsAudioEndPoint? _audio;
        private CallAudio? _voice;
        private DateTime _remoteSpeakingUntil;
        private long _phonePackets;
        private double _phoneLoudest;
        private int _closed;

        public ICallPeer Peer { get; } = peer;

        public async Task<string> AnswerAsync(string offer)
        {
            _video = new WindowsVideoEndPoint(_cameraEncoder);
            _video.RestrictFormats(f => f.Codec == VideoCodecsEnum.VP8);
            if (!await _video.InitialiseVideoSourceDevice())
                throw new CallRefusedException("The laptop's camera is busy or blocked in Windows privacy settings.");

            // Windows' communications audio (echo cancelling, Opus) when available; otherwise the basic path below.
            _voice = await CallAudio.TryCreateAsync((duration, sample) => _pc.SendAudio(duration, sample));
            if (_voice is null)
            {
                _audio = new WindowsAudioEndPoint(new AudioEncoder());
                _audio.RestrictFormats(f => f.Codec == AudioCodecsEnum.PCMU); // simple to measure for the echo gate
                Log.Info("Call audio: basic path (PCMU with the echo gate)");
            }

            _pc.addTrack(new MediaStreamTrack(_video.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly));
            _pc.addTrack(_voice is not null
                ? new MediaStreamTrack(_voice.Formats, MediaStreamStatusEnum.SendRecv)
                : new MediaStreamTrack(_audio!.GetAudioSourceFormats(), MediaStreamStatusEnum.SendRecv));

            // One view at a time: camera frames are only sent while the phone is on the camera view.
            _video.OnVideoSourceEncodedSample += (duration, sample) => { if (!_showScreen) _pc.SendVideo(duration, sample); };
            _screenSource = new ScreenSource((duration, sample) => { if (_showScreen) _pc.SendVideo(duration, sample); });
            if (_audio is not null) _audio.OnAudioSourceEncodedSample += SendMicrophone;
            _pc.OnVideoFormatsNegotiated += formats => _video.SetVideoSourceFormat(formats.First());
            _pc.OnAudioFormatsNegotiated += formats =>
            {
                if (_voice is not null) { _voice.SetFormat(formats.First()); return; }
                _audio!.SetAudioSourceFormat(formats.First());
                _audio.SetAudioSinkFormat(formats.First());
            };
            _pc.OnRtpPacketReceived += OnRtp;
            _pc.ondatachannel += channel =>
            {
                if (channel.label != "control") return;
                _channel = channel;
                channel.onmessage += OnControlMessage;
            };
            _pc.onicecandidate += candidate =>
            {
                if (candidate is not null) _ = Peer.SendIceCandidateAsync(candidate.toJSON());
            };
            _pc.onconnectionstatechange += async state =>
            {
                try
                {
                    if (state == RTCPeerConnectionState.connected)
                    {
                        // Start() runs both the microphone and the speaker. StartAudio() alone only starts
                        // the microphone, which is why the phone's voice was never played.
                        if (_voice is not null) _voice.Start();
                        else await _audio!.Start();
                        await _video.StartVideo();
                    }
                    else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                        // A failed connection is held open for the phone to reconnect, so nothing is sent to it.
                        Close(null, dropped: state == RTCPeerConnectionState.failed);
                }
                catch (Exception e)
                {
                    Log.Error("Call media failed", e);
                    Close("The laptop's camera or microphone stopped.");
                }
            };

            var result = _pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer });
            if (result != SetDescriptionResultEnum.OK) throw new CallRefusedException($"The phone's call request was invalid ({result}).");
            var answer = _pc.createAnswer(null);
            await _pc.setLocalDescription(answer);
            return answer.sdp;
        }

        public void SetView(bool screen)
        {
            if (screen == _showScreen || _video is null || _screenSource is null) return;
            _showScreen = screen;
            try
            {
                if (screen)
                {
                    _screenSource.Start();
                    _video.PauseVideo().Wait(2000); // the camera (and its light) turns off while showing the screen
                }
                else
                {
                    _screenSource.Stop();
                    _cameraEncoder.ForceKeyFrame(); // the phone needs a full picture to switch back
                    _video.ResumeVideo().Wait(2000);
                }
            }
            catch (Exception e) { Log.Error("Switching the live view failed", e); }
        }

        public void AddIceCandidate(string json)
        {
            try
            {
                var candidate = JsonSerializer.Deserialize<RTCIceCandidateInit>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (candidate?.candidate is { Length: > 0 }) _pc.addIceCandidate(candidate);
            }
            catch (Exception e) { Log.Error("Bad ICE candidate from the phone", e); }
        }

        private void OnRtp(IPEndPoint from, SDPMediaTypesEnum media, RTPPacket packet)
        {
            if (media != SDPMediaTypesEnum.audio) return;
            if (_voice is not null)
            {
                _phonePackets++;
                _voice.Receive(packet.Payload);
                return;
            }
            if (_audio is null) return;
            var loudness = Loudness(packet.Payload);
            _phonePackets++;
            if (loudness > _phoneLoudest) _phoneLoudest = loudness;
            if (loudness > SpeakingLevel) _remoteSpeakingUntil = DateTime.UtcNow + EchoHold;
            _audio.GotAudioRtp(from, packet.Header.SyncSource, packet.Header.SequenceNumber, packet.Header.Timestamp,
                packet.Header.PayloadType, packet.Header.MarkerBit == 1, packet.Payload);
        }

        private void SendMicrophone(uint duration, byte[] sample)
        {
            if (DateTime.UtcNow < _remoteSpeakingUntil) Array.Fill(sample, (byte)0xFF); // μ-law silence
            _pc.SendAudio(duration, sample);
        }

        /// <summary>Average loudness of a μ-law (PCMU) payload, on a 0 to 32767 scale.</summary>
        private static double Loudness(byte[] payload)
        {
            if (payload.Length == 0) return 0;
            long sum = 0;
            foreach (var b in payload) sum += Math.Abs(MuLaw(b));
            return (double)sum / payload.Length;
        }

        private static int MuLaw(byte value)
        {
            value = (byte)~value;
            var magnitude = ((((value & 0x0F) << 3) + 0x84) << ((value >> 4) & 7)) - 0x84;
            return (value & 0x80) != 0 ? -magnitude : magnitude;
        }

        public void Close(string? reason, bool dropped = false)
        {
            if (dropped) Dropped = true;
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;
            StopControl(null);
            if (reason is not null) _ = Peer.SendCallEndedAsync(reason);
            try { _screenSource?.Dispose(); } catch (Exception e) { Log.Error("Screen capture close failed", e); }
            try { _video?.CloseVideo().Wait(2000); } catch (Exception e) { Log.Error("Camera close failed", e); }
            Log.Info($"Call audio: {_phonePackets} packets from the phone, loudest {_phoneLoudest:0} (of 32767)");
            try { _audio?.Close().Wait(2000); } catch (Exception e) { Log.Error("Audio close failed", e); }
            try { _voice?.Dispose(); } catch (Exception e) { Log.Error("Call audio close failed", e); }
            try { _pc.close(); } catch (Exception e) { Log.Error("Call close failed", e); }
            ended(this);
            _ = deviceName;
        }
    }
}
