using System.Net;
using System.Net.Sockets;

namespace Shared.Infrastructure.DemoVisits;

/// <summary>Whether an address is one of the public internet's, so that somebody could say where it is.</summary>
internal static class PublicAddresses
{
    /// <summary>The IPv4 ranges that are nobody's: this host, private networks, carriers' own, link-local, documentation, tests, multicast.</summary>
    private static readonly IPNetwork[] NotPublic =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24",
            "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        }.Select(IPNetwork.Parse),
    ];

    /// <summary>All of the public internet's IPv6 is in this one so far.</summary>
    private static readonly IPNetwork PublicV6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork DocumentationV6 = IPNetwork.Parse("2001:db8::/32");

    public static bool Contains(IPAddress address)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return plain.AddressFamily == AddressFamily.InterNetwork
            ? !NotPublic.Any(n => n.Contains(plain))
            : PublicV6.Contains(plain) && !DocumentationV6.Contains(plain);
    }
}
