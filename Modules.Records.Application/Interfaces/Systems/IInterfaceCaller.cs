using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Systems;

/// <summary>
/// An outside system's call that a key let in (roadmap 1G.0, D25, D28): the connection it stands for, whose agency and
/// jurisdiction the call works in, and the key. It carries no user and holds no permission.
/// </summary>
/// <param name="KeyStopsUtc">When the key stops working at the latest: its expiry, or the end of its grace period.</param>
public sealed record InterfaceCall(
    Guid JurisdictionId, Guid AgencyId, Guid ConnectionId, Guid KeyId, string KeyIdentifier, InterfaceKeyMode Mode, DateTime KeyStopsUtc);

/// <summary>
/// The outside system this scope works for, from its key alone, never from anything else in the call; null for everything that
/// is not a call on the systems routes. <c>AuthorizationBehavior</c> lets a scope with one send only the requests marked
/// <see cref="InterfaceCallerRequestAttribute"/>, and only a scope with one send those.
/// </summary>
public interface IInterfaceCaller
{
    InterfaceCall? Call { get; }
}

/// <summary>A host with no systems routes, background work and tests: nobody calls in.</summary>
public sealed class NoInterfaceCaller : IInterfaceCaller
{
    public static readonly NoInterfaceCaller Instance = new();
    public InterfaceCall? Call => null;
}

/// <summary>
/// Marks a MediatR request an outside system sends with its key (roadmap 1G.0, D25), in place of
/// <see cref="Abstractions.RequiresPermissionAttribute"/>: it has no user, so nothing about a person can allow it, and the
/// connection its key stands for does (<see cref="IInterfaceCaller"/>). The request names no connection, agency or key: those
/// are the caller's. Which requests carry it is a closed list in <c>CommandAuthorizationCoverageTests</c>.
/// </summary>
/// <param name="why">What the system may do with it, for whoever reads the request.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class InterfaceCallerRequestAttribute(string why) : Attribute
{
    public string Why { get; } = why;
}
