using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RemoteLock.Core;

public sealed record LanAddress(IPAddress Address, string Interface, bool Wireless, bool HasGateway, int Index);

public static class LocalNetwork
{
    /// <summary>Private IPv4 addresses of live adapters, Wi-Fi first.</summary>
    public static IReadOnlyList<LanAddress> Addresses()
    {
        var found = new List<LanAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = nic.GetIPProperties();
            var gateway = props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any));
            foreach (var unicast in props.UnicastAddresses)
            {
                var ip = unicast.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || !IsLocal(ip) || IPAddress.IsLoopback(ip)) continue;
                var index = 0;
                try { index = props.GetIPv4Properties().Index; } catch (NetworkInformationException) { }
                found.Add(new(ip, nic.Name, nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, gateway, index));
            }
        }
        // Virtual adapters (Hyper-V, WSL, VMs) usually have no gateway; skip them when a real one exists.
        var routed = found.Where(a => a.HasGateway).ToList();
        return (routed.Count > 0 ? routed : found).OrderByDescending(a => a.Wireless).ToList();
    }

    /// <summary>The server refuses anything that did not come from this machine or the local network.</summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) ||
               (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
}
