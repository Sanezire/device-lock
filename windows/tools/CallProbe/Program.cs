// Diagnostic: does the laptop's call setup accept a typical Android WebRTC offer with this SIPSorcery version?
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Encoders;
using SIPSorceryMedia.Windows;
using SIPSorcery.Media;

var offer = string.Join("\r\n", [
    "v=0", "o=- 4611731400430051336 2 IN IP4 127.0.0.1", "s=-", "t=0 0",
    "a=group:BUNDLE 0 1 2", "a=extmap-allow-mixed", "a=msid-semantic: WMS phone",
    "m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9 0 8 13 110 126", "c=IN IP4 0.0.0.0", "a=rtcp:9 IN IP4 0.0.0.0",
    "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", "a=ice-options:trickle",
    "a=fingerprint:sha-256 7B:8B:F0:65:5F:78:E2:51:3B:AC:6F:F3:3F:46:1B:35:DC:B8:5F:64:1A:24:C2:43:F0:A1:58:D0:A1:2C:19:08",
    "a=setup:actpass", "a=mid:0", "a=sendrecv", "a=msid:phone mic", "a=rtcp-mux",
    "a=rtpmap:111 opus/48000/2", "a=fmtp:111 minptime=10;useinbandfec=1", "a=rtpmap:63 red/48000/2",
    "a=rtpmap:9 G722/8000", "a=rtpmap:0 PCMU/8000", "a=rtpmap:8 PCMA/8000", "a=rtpmap:13 CN/8000",
    "a=rtpmap:110 telephone-event/48000", "a=rtpmap:126 telephone-event/8000", "a=ssrc:1001 cname:phone",
    "m=video 9 UDP/TLS/RTP/SAVPF 96 97 98 99 35 36 100 101 127 103",
    "c=IN IP4 0.0.0.0", "a=rtcp:9 IN IP4 0.0.0.0", "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx",
    "a=ice-options:trickle",
    "a=fingerprint:sha-256 7B:8B:F0:65:5F:78:E2:51:3B:AC:6F:F3:3F:46:1B:35:DC:B8:5F:64:1A:24:C2:43:F0:A1:58:D0:A1:2C:19:08",
    "a=setup:actpass", "a=mid:1", "a=recvonly", "a=rtcp-mux", "a=rtcp-rsize",
    "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 goog-remb", "a=rtcp-fb:96 transport-cc", "a=rtcp-fb:96 ccm fir",
    "a=rtcp-fb:96 nack", "a=rtcp-fb:96 nack pli", "a=rtpmap:97 rtx/90000", "a=fmtp:97 apt=96",
    "a=rtpmap:98 VP9/90000", "a=fmtp:98 profile-id=0", "a=rtpmap:99 rtx/90000", "a=fmtp:99 apt=98",
    "a=rtpmap:35 AV1/90000", "a=rtpmap:36 rtx/90000", "a=fmtp:36 apt=35",
    "a=rtpmap:100 H264/90000", "a=fmtp:100 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f",
    "a=rtpmap:101 rtx/90000", "a=fmtp:101 apt=100", "a=rtpmap:127 red/90000", "a=rtpmap:103 ulpfec/90000",
    "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "c=IN IP4 0.0.0.0", "a=ice-ufrag:abcd",
    "a=ice-pwd:abcdefghijklmnopqrstuvwx", "a=ice-options:trickle",
    "a=fingerprint:sha-256 7B:8B:F0:65:5F:78:E2:51:3B:AC:6F:F3:3F:46:1B:35:DC:B8:5F:64:1A:24:C2:43:F0:A1:58:D0:A1:2C:19:08",
    "a=setup:actpass", "a=mid:2", "a=sctp-port:5000", "a=max-message-size:262144", ""]);

void Show(string label, IEnumerable<VideoFormat> formats) =>
    Console.WriteLine($"{label}: " + string.Join("; ", formats.Select(f => $"{f.Codec}/{f.FormatID}/{f.FormatName}/{f.ClockRate} fmtp='{f.Parameters}'")));

var encoder = new VpxVideoEncoder();
Show("VpxVideoEncoder.SupportedFormats", encoder.SupportedFormats);
var video = new WindowsVideoEndPoint(encoder);
Show("WindowsVideoEndPoint formats (before restrict)", video.GetVideoSourceFormats());
video.RestrictFormats(f => f.Codec == VideoCodecsEnum.VP8);
Show("WindowsVideoEndPoint formats (VP8 only)", video.GetVideoSourceFormats());

foreach (var variant in new[] { "app setup", "VP8 96 explicit" })
{
    var pc = new RTCPeerConnection(new RTCConfiguration());
    var audio = new WindowsAudioEndPoint(new AudioEncoder());
    audio.RestrictFormats(f => f.Codec == AudioCodecsEnum.PCMU);
    var formats = variant == "app setup" ? video.GetVideoSourceFormats()
        : [new VideoFormat(VideoCodecsEnum.VP8, 96)];
    pc.addTrack(new MediaStreamTrack(formats, MediaStreamStatusEnum.SendOnly));
    pc.addTrack(new MediaStreamTrack(audio.GetAudioSourceFormats(), MediaStreamStatusEnum.SendRecv));
    var result = pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer });
    Console.WriteLine($"[{variant}] setRemoteDescription: {result}");
    if (result == SetDescriptionResultEnum.OK)
    {
        var answer = pc.createAnswer(null);
        Console.WriteLine($"[{variant}] answer m-lines: " + string.Join(" | ", answer.sdp.Split("\r\n").Where(l => l.StartsWith("m=") || l.StartsWith("a=rtpmap"))));
    }
    pc.close();
}
