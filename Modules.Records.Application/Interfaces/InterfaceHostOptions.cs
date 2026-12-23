namespace Modules.Records.Application.Interfaces;

/// <summary>
/// The interface engine's host configuration, section <c>Interfaces</c> (roadmap 1G.0, D5). Host configuration, not an
/// agency setting: the platform operator decides it, no agency administrator can.
/// </summary>
public sealed class InterfaceHostOptions
{
    public const string SectionName = "Interfaces";

    /// <summary>
    /// <c>Interfaces:LiveTraffic</c>: real traffic with outside systems, both ways (D5). Off by default, in the demo and
    /// until roadmap 1.6 (production readiness) is done. Off: a connection whose connector reaches a real system cannot
    /// go live (PR 1); a key can be made only for a simulator's connection (PR 3); outbound goes only to the simulators
    /// and the loopback connector (PR 12b, PR 13). The server enforces each part.
    /// </summary>
    public bool LiveTraffic { get; set; }

    /// <summary>
    /// <c>Interfaces:ApprovedAddresses</c>, by connection (PR 13; the specification's "Outbound addresses"): the only addresses this server calls. The
    /// key is the connection's id, with or without its hyphens. An agency administrator cannot enter one; read them through
    /// <see cref="Sending.InterfaceApprovedAddress.Find"/>.
    /// </summary>
    public Dictionary<string, InterfaceApprovedAddressOptions> ApprovedAddresses { get; set; } = [];
}

/// <summary>One approved address, as the platform operator wrote it.</summary>
public sealed class InterfaceApprovedAddressOptions
{
    /// <summary>The whole address messages are posted to: <c>https</c>, a host name, a path. No user, query or fragment.</summary>
    public string? Url { get; set; }

    /// <summary>
    /// The network ranges the host name may lead to (CIDR, or one address). A private one is called only when a range names it.
    /// </summary>
    public string[] Networks { get; set; } = [];

    /// <summary>
    /// Any public address will do: for a system whose addresses its operator does not say. Said in words, because a range written in the wrong place is not read, and no range
    /// at all must not mean the whole internet.
    /// </summary>
    public bool AnyPublicAddress { get; set; }
}
