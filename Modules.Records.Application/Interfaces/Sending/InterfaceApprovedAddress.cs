using System.Net;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Sending;

/// <summary>
/// The one address a connection may call (roadmap 1G.0 PR 13; the specification's "Outbound addresses"; CJIS SC-7): the platform operator writes it in host
/// configuration for that connection, and no agency can.
/// </summary>
/// <param name="Url">Where messages are posted: <c>https</c>, with no user, query or fragment.</param>
/// <param name="Networks">The network ranges its host name may lead to; empty for any public address.</param>
public sealed record InterfaceApprovedAddress(Uri Url, IReadOnlyList<IPNetwork> Networks)
{
    /// <summary>
    /// The address approved for <paramref name="connectionId"/>; or, with none, <c>Problem</c>: what is wrong with the entry, null when there is no entry. An entry with a mistake
    /// approves nothing.
    /// </summary>
    public static (InterfaceApprovedAddress? Address, string? Problem) Find(InterfaceHostOptions host, Guid connectionId)
    {
        var entries = host.ApprovedAddresses.Where(e => Guid.TryParse(e.Key, out var id) && id == connectionId).Select(e => e.Value).ToList();
        if (entries.Count == 0)
            return (null, null);
        if (entries.Count > 1)
            return (null, "the connection is there twice");
        var entry = entries[0];
        if (!Uri.TryCreate(entry?.Url?.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.Host.Length == 0)
            return (null, "it is not an https address");
        if (url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0)
            return (null, "it has a user, a query or a fragment, which an address may not have");
        if ((entry!.Networks.Length > 0) == entry.AnyPublicAddress)
            return (null, "it must name the network ranges the address may lead to, or say that any public address will do, and not both");
        try
        {
            return (new InterfaceApprovedAddress(url, InterfaceKeyNetworks.List(InterfaceKeyNetworks.Checked(entry.Networks)).Select(n => IPNetwork.Parse(n)).ToList()), null);
        }
        catch (DomainException)
        {
            return (null, $"each network range must be one, as 203.0.113.0/24, and none every address, {InterfaceKeyNetworks.Max} at most");
        }
    }

    /// <summary>
    /// Whether a connection may be made to <paramref name="address"/>, which the host name led to a moment ago. Never to an address that is only this network's
    /// own (link-local, where a cloud host's credentials are read), nor to one that hides another inside; to a private one, this machine's among them, only
    /// when the operator named a range that holds it; with ranges named, to nothing outside them.
    /// </summary>
    public bool Allows(IPAddress address)
    {
        var to = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (Never.Any(n => n.Contains(to)))
            return false;
        if (Networks.Count > 0)
            return Networks.Any(n => n.Contains(to));
        return to.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            ? !NotPublicV4.Any(n => n.Contains(to))
            : PublicV6.Contains(to) && !NotPublicV6.Any(n => n.Contains(to));
    }

    /// <summary>Refused whatever the operator wrote.</summary>
    private static readonly IPNetwork[] Never = Ranges(
        "0.0.0.0/8",          // "this host"
        "169.254.0.0/16",     // link-local: the metadata service of most clouds
        "100.100.100.200/32", // the metadata service of Alibaba Cloud
        "168.63.129.16/32",   // the host agent of Azure
        "192.0.0.192/32",     // the metadata service of Oracle Cloud
        "224.0.0.0/4", "240.0.0.0/4", // multicast, reserved, broadcast
        "::/128", "fe80::/10", "ff00::/8",
        "fd00:ec2::254/128", "fd20:ce::254/128", // the metadata services of AWS and Google Cloud over IPv6
        "64:ff9b::/96", "64:ff9b:1::/48", "2002::/16", "2001::/32"); // an IPv4 address inside an IPv6 one (NAT64, 6to4, Teredo)

    private static readonly IPNetwork[] NotPublicV4 = Ranges(
        "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15",
        "198.51.100.0/24", "203.0.113.0/24");

    private static readonly IPNetwork PublicV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] NotPublicV6 = Ranges("2001::/23", "2001:db8::/32", "3fff::/20");

    private static IPNetwork[] Ranges(params string[] ranges) => ranges.Select(r => IPNetwork.Parse(r)).ToArray();
}
