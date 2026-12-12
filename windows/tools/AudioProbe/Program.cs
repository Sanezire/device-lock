// Diagnostic: what SIPSorcery 8's AudioEncoder does with Opus (formats, frame layout).
using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;

var encoder = new AudioEncoder(includeLinearFormats: false, includeOpus: true);
Console.WriteLine("Version: " + typeof(AudioEncoder).Assembly.GetName().Version);
Console.WriteLine("Constructors: " + string.Join(" | ", typeof(AudioEncoder).GetConstructors().Select(c => "(" + string.Join(", ", c.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")")));
Console.WriteLine("Formats: " + string.Join("; ", encoder.SupportedFormats.Select(f => $"{f.Codec}/{f.FormatID}/{f.FormatName}/{f.ClockRate}/{f.RtpClockRate}/ch{f.ChannelCount} '{f.Parameters}'")));
var opus = encoder.SupportedFormats.FirstOrDefault(f => f.Codec == AudioCodecsEnum.OPUS);
if (opus.IsEmpty()) { Console.WriteLine("No Opus"); return; }
foreach (var samples in new[] { 960, 1920 })
{
    try
    {
        var pcm = new short[samples];
        for (var i = 0; i < samples; i++) pcm[i] = (short)(8000 * Math.Sin(i * 2 * Math.PI * 440 / 48000));
        var encoded = encoder.EncodeAudio(pcm, opus);
        var decoded = encoder.DecodeAudio(encoded, opus);
        Console.WriteLine($"Opus: {samples} samples in -> {encoded.Length} bytes -> {decoded.Length} samples out");
    }
    catch (Exception e) { Console.WriteLine($"Opus {samples}: {e.GetType().Name} {e.Message}"); }
}
