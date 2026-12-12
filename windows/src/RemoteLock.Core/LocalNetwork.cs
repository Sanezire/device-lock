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
        var tailnet = new List<LanAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var props = nic.GetIPProperties();
            var gateway = props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any));
            foreach (var unicast in props.UnicastAddresses)
            {
                var ip = unicast.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                var index = 0;
                try { index = props.GetIPv4Properties().Index; } catch (NetworkInformationException) { }
                var address = new LanAddress(ip, nic.Name, nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, gateway, index);
                // Tailscale gives every device a stable 100.64.0.0/10 address that works from any network.
                if (IsTailnet(ip)) tailnet.Add(address with { Interface = "Tailscale" });
                else if (nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel && IsPrivateLan(ip)) found.Add(address);
            }
        }
        // Virtual adapters (Hyper-V, WSL, VMs) usually have no gateway; skip them when a real one exists.
        var routed = found.Where(a => a.HasGateway).ToList();
        return (routed.Count > 0 ? routed : found).OrderByDescending(a => a.Wireless).Concat(tailnet).ToList();
    }

    /// <summary>
    /// Hardware addresses of the laptop's real Ethernet and Wi-Fi adapters (connected or not), for waking it
    /// with a wake-on-LAN packet. Virtual, VPN and Bluetooth adapters are left out.
    /// </summary>
    public static IReadOnlyList<string> WakeAddresses()
    {
        string[] skip = ["virtual", "hyper-v", "vmware", "virtualbox", "tap-", "tailscale", "wintun", "bluetooth", "loopback", "wan miniport"];
        var found = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)) continue;
            var description = (nic.Description + " " + nic.Name).ToLowerInvariant();
            if (skip.Any(description.Contains)) continue;
            var mac = nic.GetPhysicalAddress().GetAddressBytes();
            if (mac.Length != 6 || mac.All(b => b == 0) || (mac[0] & 0x02) != 0) continue; // locally administered = virtual
            found.Add(string.Join(":", mac.Select(b => b.ToString("X2"))));
        }
        return found.Distinct().Take(4).ToList();
    }

    /// <summary>Tailscale's address range (shared CGNAT space, 100.64.0.0/10).</summary>
    public static bool IsTailnet(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    private static bool IsPrivateLan(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) ||
               (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>
    /// <see cref="IsLocal"/>, and a Tailscale-range sender must have reached us on our own Tailscale address:
    /// on some networks (carrier or hotspot NAT) ordinary neighbours use the same 100.64.0.0/10 range.
    /// </summary>
    public static bool IsAllowed(IPAddress remote, IPAddress? local)
    {
        if (!IsLocal(remote)) return false;
        return !IsTailnet(remote) || (local is not null && (IsTailnet(local) || IPAddress.IsLoopback(local)));
    }

    /// <summary>
    /// The server refuses anything that did not come from this machine, the local network or the owner's
    /// Tailscale network. (Who may actually do anything is still decided by the phone's signature.)
    /// </summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal; // Tailscale IPv6 is unique-local too
        return IsPrivateLan(address) || IsTailnet(address);
    }
}
