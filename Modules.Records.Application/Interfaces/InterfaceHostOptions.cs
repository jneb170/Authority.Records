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
}
