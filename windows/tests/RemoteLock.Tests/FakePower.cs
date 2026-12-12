using RemoteLock.Core;

sealed class FakePower : IPowerControl
{
    public readonly List<string> Requested = [];
    public string? Request(string action, string requestedBy)
    {
        Requested.Add(action);
        return null;
    }
}
