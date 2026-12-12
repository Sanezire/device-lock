namespace RemoteLock.Core;

/// <summary>
/// Live view and talk: the laptop's webcam and microphone go to the phone, the phone's voice plays on the
/// laptop. The phone never sends video. Signalling travels over the authenticated phone connection.
/// </summary>
public interface ICallService
{
    /// <summary>Answers the phone's WebRTC offer. Throws <see cref="CallRefusedException"/> when a call can't start.</summary>
    Task<string> StartAsync(string offerSdp, string deviceName, ICallPeer peer);
    /// <summary>An ICE candidate from the phone, as JSON {candidate, sdpMid, sdpMLineIndex}.</summary>
    void AddIceCandidate(ICallPeer peer, string candidateJson);
    void End(ICallPeer peer, string reason);
    /// <summary>
    /// The phone's connection dropped. The call is held for a few seconds so the phone can reconnect and pick it
    /// up again instead of it ending.
    /// </summary>
    void Lost(ICallPeer peer);
    /// <summary>"camera" or "screen".</summary>
    void SetView(ICallPeer peer, string view);
    /// <summary>
    /// Lets the phone's input (sent over the call's encrypted data channel) move the mouse and type, while it is
    /// viewing the screen and the laptop is unlocked. Returns an error to show, or null.
    /// </summary>
    string? StartControl(ICallPeer peer);
    void StopControl(ICallPeer peer);
}

/// <summary>The phone end of a call, as seen by the laptop.</summary>
public interface ICallPeer
{
    /// <summary>Which paired phone this is, the same across reconnects.</summary>
    string PeerId { get; }
    Task SendIceCandidateAsync(string candidateJson);
    Task SendCallEndedAsync(string reason);
}

public sealed class CallRefusedException(string message) : Exception(message);

public sealed record CallAnswerMessage(long Seq, string Sdp, string Type = "callAnswer");
public sealed record CallIceMessage(string Candidate, string Type = "callIce");
public sealed record CallEndedMessage(string Reason, string Type = "callEnded");
