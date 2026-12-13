using System.Net;
using System.Net.Sockets;

namespace Northstar.Api.Auth;

public static class ClientIp
{
    /// <summary>
    /// Rate-limit partition key for the caller: IPv4 as-is, IPv6 masked to its /64 (a single host usually owns a whole
    /// /64, so per-address keys would be trivially rotated). Returns null when the address is unknown; callers must
    /// reject such requests rather than put them in a shared bucket. Relies on UseForwardedHeaders having run.
    /// </summary>
    public static string? PartitionKey(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
