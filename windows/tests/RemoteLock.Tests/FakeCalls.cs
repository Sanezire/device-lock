using RemoteLock.Core;

/// <summary>Stands in for the webcam call so the signalling can be tested without hardware.</summary>
sealed class FakeCalls : ICallService
{
    public ICallPeer? Peer;
    public string? Offer;
    public readonly List<string> Candidates = [];
    public string? Ended;

    public Task<string> StartAsync(string offerSdp, string deviceName, ICallPeer peer)
    {
        if (offerSdp == "refuse") throw new CallRefusedException("Live view is turned off on the laptop.");
        Offer = offerSdp;
        Peer = peer;
        return Task.FromResult("v=0 answer");
    }

    public void AddIceCandidate(ICallPeer peer, string candidateJson) => Candidates.Add(candidateJson);
    public void End(ICallPeer peer, string reason) { if (peer == Peer) Ended = reason; }
    public void Lost(ICallPeer peer) { if (peer == Peer) Ended = "lost"; }
    public string View = "camera";
    public void SetView(ICallPeer peer, string view) { if (peer == Peer) View = view; }
    public bool Controlling;
    public string? StartControl(ICallPeer peer)
    {
        if (peer != Peer || View != "screen") return "Switch to the screen view first.";
        Controlling = true;
        return null;
    }
    public void StopControl(ICallPeer peer) { if (peer == Peer) Controlling = false; }
}
