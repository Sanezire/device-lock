using System.Net;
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

    /// <summary>Raised from a background thread: (call active, viewing the screen).</summary>
    public event Action<bool, bool>? ActiveChanged;

    public async Task<string> StartAsync(string offerSdp, string deviceName, ICallPeer peer)
    {
        if (store.GetSetting(SettingKeys.CallEnabled) == "off")
            throw new CallRefusedException("Live view is turned off in the laptop's settings.");

        Call? previous;
        lock (_gate) { previous = _call; _call = null; }
        previous?.Close("Another phone started a call.");

        var call = new Call(peer, deviceName, OnEnded);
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
        ActiveChanged?.Invoke(true, false);
        Log.Info($"Live view started by {deviceName}");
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

    private void OnEnded(Call call)
    {
        if (call.Live && Interlocked.Exchange(ref call.Recorded, 1) == 0)
        {
            var minutes = Math.Max(1, (int)Math.Round((DateTime.UtcNow - call.Started).TotalMinutes));
            ActivityLog.Record(store, ActivityKinds.Call, $"Live view, {minutes} min",
                call.UsedScreen ? "Camera, then screen" : "Camera");
        }
        lock (_gate) if (_call == call) _call = null;
        bool idle;
        lock (_gate) idle = _call is null;
        if (!idle) return;
        _active.Reset();
        _screen.Reset();
        ActiveChanged?.Invoke(false, false);
        Log.Info("Live view ended");
    }

    public void SetView(ICallPeer peer, string view)
    {
        Call? call;
        lock (_gate) call = _call;
        if (call?.Peer != peer) return;
        var screen = view == "screen";
        call.SetView(screen);
        if (screen) call.UsedScreen = true;
        if (screen) _screen.Set(); else _screen.Reset();
        ActiveChanged?.Invoke(true, screen);
        Log.Info($"Live view switched to the {view}");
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

    private sealed class Call(ICallPeer peer, string deviceName, Action<Call> ended)
    {
        public readonly DateTime Started = DateTime.UtcNow;
        public bool UsedScreen, Live;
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

            _audio = new WindowsAudioEndPoint(new AudioEncoder());
            _audio.RestrictFormats(f => f.Codec == AudioCodecsEnum.PCMU); // simple to measure for the echo gate

            _pc.addTrack(new MediaStreamTrack(_video.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly));
            _pc.addTrack(new MediaStreamTrack(_audio.GetAudioSourceFormats(), MediaStreamStatusEnum.SendRecv));

            // One view at a time: camera frames are only sent while the phone is on the camera view.
            _video.OnVideoSourceEncodedSample += (duration, sample) => { if (!_showScreen) _pc.SendVideo(duration, sample); };
            _screenSource = new ScreenSource((duration, sample) => { if (_showScreen) _pc.SendVideo(duration, sample); });
            _audio.OnAudioSourceEncodedSample += SendMicrophone;
            _pc.OnVideoFormatsNegotiated += formats => _video.SetVideoSourceFormat(formats.First());
            _pc.OnAudioFormatsNegotiated += formats =>
            {
                _audio.SetAudioSourceFormat(formats.First());
                _audio.SetAudioSinkFormat(formats.First());
            };
            _pc.OnRtpPacketReceived += OnRtp;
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
                        await _audio.Start();
                        await _video.StartVideo();
                    }
                    else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                        Close(state == RTCPeerConnectionState.failed ? "The connection to the phone dropped." : null);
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
            if (media != SDPMediaTypesEnum.audio || _audio is null) return;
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

        public void Close(string? reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;
            if (reason is not null) _ = Peer.SendCallEndedAsync(reason);
            try { _screenSource?.Dispose(); } catch (Exception e) { Log.Error("Screen capture close failed", e); }
            try { _video?.CloseVideo().Wait(2000); } catch (Exception e) { Log.Error("Camera close failed", e); }
            Log.Info($"Call audio: {_phonePackets} packets from the phone, loudest {_phoneLoudest:0} (of 32767)");
            try { _audio?.Close().Wait(2000); } catch (Exception e) { Log.Error("Audio close failed", e); }
            try { _pc.close(); } catch (Exception e) { Log.Error("Call close failed", e); }
            ended(this);
            _ = deviceName;
        }
    }
}
