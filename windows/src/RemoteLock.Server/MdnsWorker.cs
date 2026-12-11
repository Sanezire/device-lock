using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RemoteLock.Core;

namespace RemoteLock.Server;

/// <summary>Worker that advertises the laptop on the local network and follows network changes.</summary>
public sealed class MdnsWorker(IStore store, ServerInfo info, ILogger<MdnsWorker> logger) : BackgroundService
{
    private const uint Ttl = 120;

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var id = store.LaptopId();
        var label = new string(info.LaptopName.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(30).ToArray());
        var service = new Mdns.Service($"RemoteLock-{id[..8]}", Protocol.ServiceType,
            $"remotelock-{id[..8]}", (ushort)info.Port,
            [$"id={id}", $"v={Protocol.Version}", $"name={(label.Length > 0 ? label : "Laptop")}"]);

        while (!stopping.IsCancellationRequested)
        {
            using var changed = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            void OnChange(object? s, EventArgs e) { try { changed.Cancel(); } catch (ObjectDisposedException) { } }
            NetworkAddressChangedEventHandler handler = OnChange;
            NetworkChange.NetworkAddressChanged += handler;
            try
            {
                await ServeAsync(service, changed.Token, stopping);
                // Let a flurry of adapter events settle before rebinding.
                await Task.Delay(TimeSpan.FromSeconds(2), stopping);
            }
            catch (OperationCanceledException) { }
            catch (SocketException e)
            {
                // Discovery is a convenience: phones still have the address from pairing.
                logger.LogWarning(e, "mDNS unavailable, retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(30), stopping); } catch (OperationCanceledException) { }
            }
            finally { NetworkChange.NetworkAddressChanged -= handler; }
        }
    }

    private async Task ServeAsync(Mdns.Service service, CancellationToken restart, CancellationToken stopping)
    {
        var addresses = LocalNetwork.Addresses();
        if (addresses.Count == 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(15), restart);
            return;
        }

        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.Bind(new IPEndPoint(IPAddress.Any, Mdns.Port));
        foreach (var a in addresses)
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                new MulticastOption(Mdns.Group, a.Address));
        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);

        var sending = new SemaphoreSlim(1, 1);
        async Task Announce(uint ttl)
        {
            await sending.WaitAsync();
            try
            {
                foreach (var a in addresses)
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, a.Address.GetAddressBytes());
                    await socket.SendToAsync(Mdns.BuildResponse(service, a.Address, ttl), new IPEndPoint(Mdns.Group, Mdns.Port));
                }
            }
            finally { sending.Release(); }
        }

        try
        {
            await Announce(Ttl);
            var buffer = new byte[9000];
            var lastReply = DateTime.MinValue;
            while (true)
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), restart);
                var packet = buffer.AsMemory(0, received.ReceivedBytes);
                if (!Mdns.IsQueryFor(packet.Span, service)) continue;
                var from = (IPEndPoint)received.RemoteEndPoint;
                if (from.Port != Mdns.Port)
                {
                    // One-shot resolvers want a direct reply with their query id.
                    var queryId = (ushort)((buffer[0] << 8) | buffer[1]);
                    await socket.SendToAsync(Mdns.BuildResponse(service, addresses[0].Address, 10, queryId), from);
                }
                else if (DateTime.UtcNow - lastReply > TimeSpan.FromMilliseconds(500))
                {
                    lastReply = DateTime.UtcNow;
                    await Announce(Ttl);
                }
            }
        }
        finally
        {
            if (stopping.IsCancellationRequested)
            {
                try { await Announce(0); } catch (SocketException) { }
            }
        }
    }
}
