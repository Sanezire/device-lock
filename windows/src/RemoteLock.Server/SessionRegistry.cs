using System.Collections.Concurrent;
using RemoteLock.Core;

namespace RemoteLock.Server;

/// <summary>Authenticated phones: receives status pushes and can be disconnected.</summary>
public sealed class SessionRegistry : IDisposable
{
    private readonly ConcurrentDictionary<ClientSession, bool> _sessions = new();
    private readonly ILockController _locks;

    public SessionRegistry(ILockController locks)
    {
        _locks = locks;
        locks.StatusChanged += Broadcast;
    }

    public event Action? Changed;

    public IReadOnlyCollection<string> ConnectedDeviceIds =>
        _sessions.Keys.Select(s => s.Device!.Id).Distinct().ToList();

    public void Add(ClientSession session) { _sessions[session] = true; Changed?.Invoke(); }

    public void Remove(ClientSession session)
    {
        if (_sessions.TryRemove(session, out _)) Changed?.Invoke();
    }

    public void Disconnect(string deviceId)
    {
        foreach (var session in _sessions.Keys.Where(s => s.Device!.Id == deviceId)) session.Abort();
    }

    private void Broadcast(LockStatus status)
    {
        foreach (var session in _sessions.Keys) _ = SendSafely(session, status);
    }

    /// <summary>Sends a new activity entry to every connected phone (for alerts).</summary>
    public void BroadcastActivity(ActivityEntry entry)
    {
        foreach (var session in _sessions.Keys) _ = SendActivitySafely(session, entry);
    }

    private static async Task SendActivitySafely(ClientSession session, ActivityEntry entry)
    {
        try { await session.SendActivityAsync(entry); }
        catch (Exception) { session.Abort(); }
    }

    private static async Task SendSafely(ClientSession session, LockStatus status)
    {
        try { await session.SendStatusAsync(status); }
        catch (Exception) { session.Abort(); }
    }

    public void Dispose() => _locks.StatusChanged -= Broadcast;
}
