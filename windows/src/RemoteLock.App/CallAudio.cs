using System.Runtime.InteropServices;
using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Windows.Media.Effects;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using WinRT;

namespace RemoteLock.App;

[ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal unsafe interface IMemoryBufferByteAccess
{
    void GetBuffer(out byte* buffer, out uint capacity);
}

/// <summary>
/// Call audio through Windows' communications audio path (what Teams and Zoom use), so Windows can remove the
/// laptop speakers' sound from its microphone: both sides can talk at once. Encodes with Opus when the phone
/// offers it (then G722, then PCMU). If Windows reports no echo cancelling for the microphone, the old gate is used:
/// the laptop sends silence while the phone's voice is playing.
/// </summary>
public sealed class CallAudio : IDisposable
{
    private const int GraphRate = 48000;
    private const int FrameSamples = GraphRate / 50; // 20 ms
    private const float SpeakingLevel = 0.03f;       // about -30 dBFS
    private static readonly TimeSpan EchoHold = TimeSpan.FromMilliseconds(300);
    private const int MaxQueuedSamples = GraphRate / 5; // 200 ms: drop older audio rather than drift behind

    private readonly AudioGraph _graph;
    private readonly AudioFrameOutputNode _captured;
    private readonly AudioFrameInputNode _playback;
    private readonly AudioEncoder _codec;
    private readonly bool _opusStereo;
    private readonly Action<uint, byte[]> _send;
    private readonly List<float> _outgoing = new(FrameSamples * 2);
    private readonly Queue<float> _incoming = new();
    private readonly Lock _gate = new();
    private AudioFormat _format;
    private DateTime _remoteSpeakingUntil;
    private bool _started;
    private int _disposed;

    /// <summary>Windows is cancelling echo on the microphone (otherwise the gate is used).</summary>
    public bool EchoCancelling { get; }

    /// <summary>Codecs offered to the phone, best first.</summary>
    public List<AudioFormat> Formats { get; }

    private CallAudio(AudioGraph graph, AudioFrameOutputNode captured, AudioFrameInputNode playback, AudioEncoder codec,
        bool opusStereo, bool echoCancelling, Action<uint, byte[]> send)
    {
        _graph = graph;
        _captured = captured;
        _playback = playback;
        _codec = codec;
        _opusStereo = opusStereo;
        EchoCancelling = echoCancelling;
        _send = send;
        Formats = new[] { AudioCodecsEnum.OPUS, AudioCodecsEnum.G722, AudioCodecsEnum.PCMU }
            .SelectMany(c => codec.SupportedFormats.Where(f => f.Codec == c)).ToList();
        _format = Formats.First();
        _graph.QuantumProcessed += (_, _) => OnCaptured();
        _playback.QuantumStarted += OnPlaybackNeeded;
    }

    /// <summary>Sets up the communications audio path, or returns null to use the basic one.</summary>
    public static async Task<CallAudio?> TryCreateAsync(Action<uint, byte[]> send)
    {
        AudioGraph? graph = null;
        try
        {
            var properties = AudioEncodingProperties.CreatePcm(GraphRate, 1, 32);
            properties.Subtype = MediaEncodingSubtypes.Float;
            var created = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Communications)
            {
                QuantumSizeSelectionMode = QuantumSizeSelectionMode.LowestLatency,
                EncodingProperties = properties,
            });
            if (created.Status != AudioGraphCreationStatus.Success) throw new InvalidOperationException($"audio graph: {created.Status}");
            graph = created.Graph;

            var mic = await graph.CreateDeviceInputNodeAsync(MediaCategory.Communications, properties);
            if (mic.Status != AudioDeviceNodeCreationStatus.Success) throw new InvalidOperationException($"microphone: {mic.Status}");
            var speaker = await graph.CreateDeviceOutputNodeAsync();
            if (speaker.Status != AudioDeviceNodeCreationStatus.Success) throw new InvalidOperationException($"speaker: {speaker.Status}");

            var captured = graph.CreateFrameOutputNode(properties);
            mic.DeviceInputNode.AddOutgoingConnection(captured);
            var playback = graph.CreateFrameInputNode(properties);
            playback.AddOutgoingConnection(speaker.DeviceOutputNode);

            var codec = new AudioEncoder(includeLinearFormats: false, includeOpus: true);
            var opus = codec.SupportedFormats.FirstOrDefault(f => f.Codec == AudioCodecsEnum.OPUS);
            var stereo = !opus.IsEmpty() && OpusIsStereo(codec, opus);
            var audio = new CallAudio(graph, captured, playback, codec, stereo, HasEchoCancelling(), send);
            Log.Info($"Call audio: Windows communications path, echo cancelling {(audio.EchoCancelling ? "on" : "not available (using the gate)")}, " +
                     $"offering {string.Join(", ", audio.Formats.Select(f => f.Codec))}");
            return audio;
        }
        catch (Exception e)
        {
            graph?.Dispose();
            Log.Error("Communications audio unavailable; using the basic audio path", e);
            return null;
        }
    }

    /// <summary>
    /// The codec agreed with the phone. The library can hand it back with its codec unrecognised ("Unknown"), so
    /// it's matched to our own list by payload number or name; our entry is what the encoder understands.
    /// </summary>
    public void SetFormat(AudioFormat negotiated)
    {
        var match = Formats.FirstOrDefault(f => f.Codec == negotiated.Codec && negotiated.Codec != AudioCodecsEnum.Unknown);
        if (match.IsEmpty())
            match = Formats.FirstOrDefault(f => string.Equals(f.FormatName, negotiated.FormatName, StringComparison.OrdinalIgnoreCase));
        if (match.IsEmpty()) match = Formats.FirstOrDefault(f => f.FormatID == negotiated.FormatID);
        _format = match.IsEmpty() ? Formats.First() : match;
        Log.Info($"Call audio codec: {_format.Codec} ({PcmRate(_format)} Hz); negotiated {negotiated.Codec}/{negotiated.FormatName}/{negotiated.FormatID}");
    }

    private int _encodeErrors;
    private int _decodeErrors;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _graph.Start();
    }

    /// <summary>One RTP payload of the phone's voice.</summary>
    public void Receive(byte[] payload)
    {
        if (payload.Length == 0 || _disposed != 0) return;
        short[] pcm;
        try { pcm = _codec.DecodeAudio(payload, _format); }
        catch (Exception e)
        {
            if (Interlocked.Increment(ref _decodeErrors) == 1) Log.Error($"Decoding the phone's audio failed ({_format.Codec})", e);
            return;
        }
        var rate = PcmRate(_format);
        if (_format.Codec == AudioCodecsEnum.OPUS && _opusStereo) pcm = Downmix(pcm);
        var samples = Upsample(pcm, rate);

        double sum = 0;
        foreach (var s in samples) sum += s * s;
        if (samples.Length > 0 && Math.Sqrt(sum / samples.Length) > SpeakingLevel) _remoteSpeakingUntil = DateTime.UtcNow + EchoHold;

        lock (_gate)
        {
            foreach (var s in samples) _incoming.Enqueue(s);
            while (_incoming.Count > MaxQueuedSamples) _incoming.Dequeue();
        }
    }

    private unsafe void OnCaptured()
    {
        if (_disposed != 0) return;
        using var frame = _captured.GetFrame();
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out var capacity);
        var floats = (float*)data;
        var count = (int)(buffer.Length / sizeof(float));
        for (var i = 0; i < count; i++) _outgoing.Add(floats[i]);
        while (_outgoing.Count >= FrameSamples)
        {
            var chunk = _outgoing.GetRange(0, FrameSamples);
            _outgoing.RemoveRange(0, FrameSamples);
            SendFrame(chunk);
        }
    }

    private void SendFrame(List<float> chunk)
    {
        // Without Windows' echo cancelling, mute the microphone while the phone's voice plays (the old gate).
        var muted = !EchoCancelling && DateTime.UtcNow < _remoteSpeakingUntil;
        var rate = PcmRate(_format);
        var pcm = Downsample(chunk, rate, muted);
        if (_format.Codec == AudioCodecsEnum.OPUS && _opusStereo) pcm = ToStereo(pcm);
        try
        {
            var encoded = _codec.EncodeAudio(pcm, _format);
            if (encoded is { Length: > 0 }) _send((uint)(_format.RtpClockRate / 50), encoded);
        }
        catch (Exception e)
        {
            // Once, not every 20 ms (that filled the log and pushed out what came before).
            if (Interlocked.Increment(ref _encodeErrors) == 1) Log.Error($"Encoding call audio failed ({_format.Codec})", e);
        }
    }

    private unsafe void OnPlaybackNeeded(AudioFrameInputNode node, FrameInputNodeQuantumStartedEventArgs args)
    {
        var needed = args.RequiredSamples;
        if (needed <= 0 || _disposed != 0) return;
        var frame = new AudioFrame((uint)(needed * sizeof(float)));
        using (var buffer = frame.LockBuffer(AudioBufferAccessMode.Write))
        using (var reference = buffer.CreateReference())
        {
            reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out _);
            var floats = (float*)data;
            lock (_gate)
            {
                for (var i = 0; i < needed; i++) floats[i] = _incoming.Count > 0 ? _incoming.Dequeue() : 0f;
            }
        }
        node.AddFrame(frame);
    }

    // ---- Formats and sample rates ----

    private static int PcmRate(AudioFormat format) => format.Codec switch
    {
        AudioCodecsEnum.OPUS => 48000,
        AudioCodecsEnum.G722 => 16000,
        _ => 8000,
    };

    /// <summary>48 kHz floats to the codec's rate (averaging, which also filters a little).</summary>
    private static short[] Downsample(List<float> source, int rate, bool silent)
    {
        var factor = GraphRate / rate;
        var result = new short[source.Count / factor];
        if (silent) return result;
        for (var i = 0; i < result.Length; i++)
        {
            float sum = 0;
            for (var j = 0; j < factor; j++) sum += source[i * factor + j];
            result[i] = (short)Math.Clamp(sum / factor * 32767f, short.MinValue, short.MaxValue);
        }
        return result;
    }

    /// <summary>The codec's rate to 48 kHz floats (linear interpolation).</summary>
    private static float[] Upsample(short[] source, int rate)
    {
        var factor = GraphRate / rate;
        var result = new float[source.Length * factor];
        for (var i = 0; i < source.Length; i++)
        {
            float a = source[i] / 32768f, b = (i + 1 < source.Length ? source[i + 1] : source[i]) / 32768f;
            for (var j = 0; j < factor; j++) result[i * factor + j] = a + (b - a) * j / factor;
        }
        return result;
    }

    private static short[] ToStereo(short[] mono)
    {
        var stereo = new short[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++) stereo[2 * i] = stereo[2 * i + 1] = mono[i];
        return stereo;
    }

    private static short[] Downmix(short[] stereo)
    {
        var mono = new short[stereo.Length / 2];
        for (var i = 0; i < mono.Length; i++) mono[i] = (short)((stereo[2 * i] + stereo[2 * i + 1]) / 2);
        return mono;
    }

    /// <summary>
    /// Whether the library's Opus codec works in interleaved stereo (the SDP says 2 channels, but its sample counts
    /// don't tell). A left-only tone survives a stereo round trip with a silent right channel.
    /// </summary>
    private static bool OpusIsStereo(AudioEncoder codec, AudioFormat opus)
    {
        short[] decoded = [];
        var t = 0;
        for (var frame = 0; frame < 5; frame++)
        {
            var pcm = new short[960];
            for (var i = 0; i < pcm.Length; i += 2, t++) pcm[i] = (short)(10000 * Math.Sin(2 * Math.PI * 440 * t / 48000.0));
            decoded = codec.DecodeAudio(codec.EncodeAudio(pcm, opus), opus);
        }
        double even = 0, odd = 0;
        for (var i = 0; i + 1 < decoded.Length; i += 2)
        {
            even += Math.Abs((double)decoded[i]);
            odd += Math.Abs((double)decoded[i + 1]);
        }
        var stereo = odd < even * 0.25;
        Log.Info($"Opus layout: {(stereo ? "stereo" : "mono")} (left {even:0}, right {odd:0})");
        return stereo;
    }

    private static bool HasEchoCancelling()
    {
        try
        {
            var device = MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Communications);
            if (string.IsNullOrEmpty(device)) return false;
            var effects = AudioEffectsManager.CreateAudioCaptureEffectsManager(device, MediaCategory.Communications, AudioProcessing.Default);
            return effects.GetAudioCaptureEffects().Any(e => e.AudioEffectType == AudioEffectType.AcousticEchoCancellation);
        }
        catch (Exception e)
        {
            Log.Error("Couldn't check for echo cancelling", e);
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        if (_encodeErrors > 1 || _decodeErrors > 1) Log.Info($"Call audio errors: {_encodeErrors} encoding, {_decodeErrors} decoding");
        try { _graph.Stop(); } catch (Exception) { }
        _graph.Dispose();
    }
}
