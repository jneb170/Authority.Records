using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>
/// Why a call from an outside system was refused (roadmap 1G.0, D28). For the audit trail alone: the caller gets one answer
/// whatever the reason, so it learns nothing about a key by trying it.
/// </summary>
public enum InterfaceKeyRefusalReason
{
    /// <summary>The call carried no key.</summary>
    NoKey = 0,

    /// <summary>What it carried is not a key's shape.</summary>
    NotAKey,

    /// <summary>It came over plain HTTP.</summary>
    NotSecure,

    UnknownKey,
    WrongSecret,
    Revoked,
    Replaced,
    Expired,
    Unused,
    TestingIsOver,
    WaitingForConnection,
    ConnectionRetired,

    /// <summary>It came from outside the key's network ranges.</summary>
    WrongNetwork,

    /// <summary>The connection's connector is gone from this release, or its system does not call in.</summary>
    ConnectorUnavailable,

    /// <summary>The connector reaches a real system and this server allows no real traffic (D5).</summary>
    LiveTrafficOff,

    /// <summary>The connection is to a practice system inside this server, and the call came from elsewhere (D5).</summary>
    NotThisServer,

    /// <summary>The agency has switched the module off.</summary>
    ModuleOff,

    AgencyInactive,

    /// <summary>The key works, and has made more calls this minute than one key may.</summary>
    TooManyCalls,

    /// <summary>The key works, and has as many calls under way as one key may.</summary>
    TooManyAtOnce,

    /// <summary>The key works, and its system has handed in more today than one connection's may.</summary>
    TooMuchSent,
}

/// <summary>The key a refused call named, where it named one we know: whose audit trail the refusal goes in.</summary>
public sealed record InterfaceKeyNamed(Guid JurisdictionId, Guid AgencyId, Guid ConnectionId, Guid KeyId, string Identifier)
{
    internal static InterfaceKeyNamed Of(InterfaceKey key) =>
        new(key.JurisdictionId, key.AgencyId, key.ConnectionId, key.Id, key.Identifier);

    internal static InterfaceKeyNamed Of(InterfaceCall call) =>
        new(call.JurisdictionId, call.AgencyId, call.ConnectionId, call.KeyId, call.KeyIdentifier);
}

/// <summary>A refused call: why, and the key it named when it is one of ours.</summary>
public sealed record InterfaceKeyRefusal(InterfaceKeyRefusalReason Reason, InterfaceKeyNamed? Key = null)
{
    /// <summary>Whether the key was a good one, turned away only for how much is done with it.</summary>
    public bool KeyWorks => Reason is InterfaceKeyRefusalReason.TooManyCalls or InterfaceKeyRefusalReason.TooManyAtOnce or InterfaceKeyRefusalReason.TooMuchSent;

    /// <summary>Why, in the words of an audit row.</summary>
    public static string Words(InterfaceKeyRefusalReason reason) => reason switch
    {
        InterfaceKeyRefusalReason.NoKey => "it carried no key",
        InterfaceKeyRefusalReason.NotAKey => "what it carried is not a key",
        InterfaceKeyRefusalReason.NotSecure => "it did not come over HTTPS",
        InterfaceKeyRefusalReason.UnknownKey => "there is no such key",
        InterfaceKeyRefusalReason.WrongSecret => "the key named is ours, but its secret was wrong",
        InterfaceKeyRefusalReason.Revoked => "the key is revoked",
        InterfaceKeyRefusalReason.Replaced => "the key was replaced and its last hours are over",
        InterfaceKeyRefusalReason.Expired => "the key has expired",
        InterfaceKeyRefusalReason.Unused => $"the key was not used for {InterfaceKey.UnusedDays} days",
        InterfaceKeyRefusalReason.TestingIsOver => "it is a test key and the connection has gone live",
        InterfaceKeyRefusalReason.WaitingForConnection => "the connection is not yet in the state the key is for",
        InterfaceKeyRefusalReason.ConnectionRetired => "the connection is retired",
        InterfaceKeyRefusalReason.WrongNetwork => "the key may not be used from that network",
        InterfaceKeyRefusalReason.ConnectorUnavailable => "the connection's connector takes no calls in this release",
        InterfaceKeyRefusalReason.LiveTrafficOff => "this server allows no real traffic with outside systems",
        InterfaceKeyRefusalReason.NotThisServer => "the connection is for practice on this server, and the call came from outside it",
        InterfaceKeyRefusalReason.ModuleOff => "the agency has switched interfaces off",
        InterfaceKeyRefusalReason.AgencyInactive => "the agency is not active",
        InterfaceKeyRefusalReason.TooManyCalls => "the key made more calls in a minute than one key may",
        InterfaceKeyRefusalReason.TooManyAtOnce => "the key had as many calls under way as one key may",
        InterfaceKeyRefusalReason.TooMuchSent => "its system handed in more in a day than one connection's may",
        _ => reason.ToString(),
    };

    internal static InterfaceKeyRefusalReason Of(InterfaceKeyState state) => state switch
    {
        InterfaceKeyState.Revoked => InterfaceKeyRefusalReason.Revoked,
        InterfaceKeyState.Replaced => InterfaceKeyRefusalReason.Replaced,
        InterfaceKeyState.Expired => InterfaceKeyRefusalReason.Expired,
        InterfaceKeyState.Unused => InterfaceKeyRefusalReason.Unused,
        InterfaceKeyState.TestingIsOver => InterfaceKeyRefusalReason.TestingIsOver,
        InterfaceKeyState.WaitingForConnection or InterfaceKeyState.ReplacedWaiting => InterfaceKeyRefusalReason.WaitingForConnection,
        InterfaceKeyState.ConnectionRetired => InterfaceKeyRefusalReason.ConnectionRetired,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "The key works."),
    };
}

/// <summary>What the check of a call's key found: the call it lets in, or why it is refused.</summary>
public sealed record InterfaceKeyCheck
{
    public InterfaceCall? Call { get; private init; }
    public InterfaceKeyRefusal? Refusal { get; private init; }

    /// <summary>True when the key's kept last use is old enough to write again (<see cref="InterfaceKeyAuthenticator.LastUsedEvery"/>).</summary>
    public bool UseIsStale { get; private init; }

    internal static InterfaceKeyCheck LetIn(InterfaceCall call, bool useIsStale) => new() { Call = call, UseIsStale = useIsStale };

    internal static InterfaceKeyCheck Refused(InterfaceKeyRefusalReason reason, InterfaceKey? key = null) =>
        new() { Refusal = new InterfaceKeyRefusal(reason, key is null ? null : InterfaceKeyNamed.Of(key)) };
}
