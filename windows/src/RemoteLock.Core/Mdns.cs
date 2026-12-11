using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace RemoteLock.Core;

/// <summary>Just enough DNS wire format to advertise one service over multicast DNS.</summary>
public static class Mdns
{
    public const int Port = 5353;
    public static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    private const ushort TypeA = 1, TypePtr = 12, TypeTxt = 16, TypeSrv = 33, TypeAny = 255;
    private const ushort ClassIn = 1, CacheFlush = 0x8000;
    private const string MetaQuery = "_services._dns-sd._udp.local";

    public sealed record Service(string Instance, string Type, string Host, ushort Port, IReadOnlyList<string> Txt)
    {
        public string TypeName => Type + ".local";
        public string InstanceName => Instance + "." + TypeName;
        public string HostName => Host + ".local";
    }

    /// <summary>True when the packet is a query that this service should answer.</summary>
    public static bool IsQueryFor(ReadOnlySpan<byte> packet, Service service)
    {
        if (packet.Length < 12 || (packet[2] & 0x80) != 0) return false;
        int count = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        var offset = 12;
        for (var i = 0; i < count; i++)
        {
            if (!TryReadName(packet, ref offset, out var name) || offset + 4 > packet.Length) return false;
            var type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            offset += 4;
            bool Is(string candidate) => name.Equals(candidate, StringComparison.OrdinalIgnoreCase);
            if ((Is(service.TypeName) || Is(MetaQuery)) && type is TypePtr or TypeAny) return true;
            if (Is(service.InstanceName) && type is TypeSrv or TypeTxt or TypeAny) return true;
            if (Is(service.HostName) && type is TypeA or TypeAny) return true;
        }
        return false;
    }

    /// <summary>A full announcement. A TTL of zero tells listeners the service has gone.</summary>
    public static byte[] BuildResponse(Service service, IPAddress address, uint ttl, ushort id = 0)
    {
        var o = new MemoryStream();
        U16(o, id); U16(o, 0x8400); U16(o, 0); U16(o, 5); U16(o, 0); U16(o, 0);

        Record(o, MetaQuery, TypePtr, ClassIn, ttl, b => Name(b, service.TypeName));
        Record(o, service.TypeName, TypePtr, ClassIn, ttl, b => Name(b, service.InstanceName));
        Record(o, service.InstanceName, TypeSrv, ClassIn | CacheFlush, ttl, b =>
        {
            U16(b, 0); U16(b, 0); U16(b, service.Port); Name(b, service.HostName);
        });
        Record(o, service.InstanceName, TypeTxt, ClassIn | CacheFlush, ttl, b =>
        {
            foreach (var entry in service.Txt)
            {
                var bytes = Encoding.UTF8.GetBytes(entry);
                b.WriteByte((byte)bytes.Length);
                b.Write(bytes);
            }
        });
        Record(o, service.HostName, TypeA, ClassIn | CacheFlush, ttl, b => b.Write(address.GetAddressBytes()));
        return o.ToArray();
    }

    private static void Record(Stream o, string name, ushort type, int cls, uint ttl, Action<MemoryStream> data)
    {
        Name(o, name);
        U16(o, type);
        U16(o, (ushort)cls);
        U16(o, (ushort)(ttl >> 16));
        U16(o, (ushort)ttl);
        var body = new MemoryStream();
        data(body);
        U16(o, (ushort)body.Length);
        body.WriteTo(o);
    }

    private static void U16(Stream o, ushort value)
    {
        o.WriteByte((byte)(value >> 8));
        o.WriteByte((byte)value);
    }

    private static void Name(Stream o, string name)
    {
        foreach (var label in name.Split('.'))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            o.WriteByte((byte)bytes.Length);
            o.Write(bytes);
        }
        o.WriteByte(0);
    }

    private static bool TryReadName(ReadOnlySpan<byte> packet, ref int offset, out string name)
    {
        var labels = new List<string>();
        name = "";
        int position = offset, jumps = 0, end = -1;
        while (position < packet.Length)
        {
            int length = packet[position];
            if (length == 0)
            {
                offset = end >= 0 ? end : position + 1;
                name = string.Join('.', labels);
                return true;
            }
            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= packet.Length || ++jumps > 16) return false;
                if (end < 0) end = position + 2;
                position = ((length & 0x3F) << 8) | packet[position + 1];
                continue;
            }
            if (length > 63 || position + 1 + length > packet.Length || labels.Count > 32) return false;
            labels.Add(Encoding.UTF8.GetString(packet.Slice(position + 1, length)));
            position += 1 + length;
        }
        return false;
    }
}
