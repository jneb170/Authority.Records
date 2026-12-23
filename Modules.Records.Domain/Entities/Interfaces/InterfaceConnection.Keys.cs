using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// A connection's keys (roadmap 1G.0 PR 3, D28, D29). Each act changes the connection's version, writes its audit row and adds a
/// row to its history, so two at once are a conflict and no key is made or stopped without a trace (CJIS AC-2(4)). The callers
/// give the connection's keys they loaded: at most two work at a time for each mode, the current one and, after a rotation, the
/// one before it for the agency's grace period.
/// </summary>
public sealed partial class InterfaceConnection
{
    /// <summary>
    /// The modes a key may be made for now: a test key until the connection goes live (it would never work after), and a live
    /// one from the start of testing, so that the other party can have it before the day.
    /// </summary>
    public static IReadOnlyList<InterfaceKeyMode> KeyModesFor(InterfaceConnectionStatus status) => status switch
    {
        InterfaceConnectionStatus.Setup => [InterfaceKeyMode.Test],
        InterfaceConnectionStatus.Test => [InterfaceKeyMode.Test, InterfaceKeyMode.Live],
        InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused => [InterfaceKeyMode.Live],
        _ => [],
    };

    /// <summary>
    /// Makes the connection's key for <paramref name="mode"/>, where <paramref name="held"/> (all its keys) has no current one.
    /// </summary>
    public InterfaceKey MakeKey(
        IReadOnlyCollection<InterfaceKey> held, InterfaceKeyMode mode, string identifier, byte[] secretHash, string lastFour,
        string? allowedNetworks, int lifetimeDays, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (!KeyModesFor(Status).Contains(mode))
            throw mode == InterfaceKeyMode.Test
                ? new DomainException("interface.key.mode", "This connection has gone live, so a test key would never work. Make a live key.")
                : new DomainException("interface.key.mode", "Start testing the connection before making its live key.");
        if (held.Any(k => k.ConnectionId == Id && k.Mode == mode && k.IsCurrentAt(atUtc, Status)))
            throw new DomainException("interface.key.exists",
                $"This connection already has a {Word(mode)} key. Replace it, or revoke it first.");
        return Add(mode, identifier, secretHash, lastFour, allowedNetworks, lifetimeDays, replaces: null, byUserId, atUtc);
    }

    /// <summary>
    /// Makes a new key in the place of <paramref name="key"/>, the current one of its mode, which goes on working for
    /// <paramref name="graceHours"/> so that the other party has time to change it. A third key never works: where an earlier
    /// one is still in its grace period, it stops now, unless <paramref name="key"/> was never used (its text was lost before
    /// it reached the other party, say), when that one stops now and the one the other system still calls with keeps its time.
    /// </summary>
    public InterfaceKey ReplaceKey(
        IReadOnlyCollection<InterfaceKey> held, InterfaceKey key, string identifier, byte[] secretHash, string lastFour,
        string? allowedNetworks, int lifetimeDays, int graceHours, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        EnsureMine(key);
        ArgumentOutOfRangeException.ThrowIfNegative(graceHours);
        if (!key.IsCurrentAt(atUtc, Status))
            throw new DomainException("interface.key.stopped",
                "That key has been replaced or no longer works. Make a new one instead.");

        var earlier = held.Where(k => k.ConnectionId == Id && k.Id != key.Id && k.Mode == key.Mode && k.IsInGraceAt(atUtc)).ToList();
        var made = Add(key.Mode, identifier, secretHash, lastFour, allowedNetworks, lifetimeDays, key, byUserId, atUtc);
        var neverUsed = key.LastUsedUtc is null && earlier.Count > 0;
        StopKey(key, InterfaceKeyStop.Replaced, neverUsed ? atUtc : atUtc.AddHours(graceHours), byUserId, atUtc);
        if (!neverUsed)
            foreach (var old in earlier)
                StopKey(old, InterfaceKeyStop.Replaced, atUtc, byUserId, atUtc);
        return made;
    }

    /// <summary>Stops <paramref name="key"/> at once, in its grace period too. One that has already stopped for good is refused.</summary>
    public void RevokeKey(InterfaceKey key, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        EnsureMine(key);
        if (!key.CanBeStoppedAt(atUtc, Status))
            throw new DomainException("interface.key.stopped", "That key no longer works, so there is nothing to revoke.");
        StopKey(key, InterfaceKeyStop.Revoked, atUtc, byUserId, atUtc);
    }

    /// <summary>
    /// Marks a key that was not used for <see cref="InterfaceKey.UnusedDays"/> days as disabled, by the system (D29; CJIS
    /// AC-2(3)): it has already stopped working, and this puts it in the audit trail and the history. False, changing nothing,
    /// for one that something else stopped first, its connection's going live (a test key) or retirement among them.
    /// </summary>
    public bool DisableUnusedKey(InterfaceKey key, DateTime atUtc)
    {
        EnsureMine(key);
        if (key.StopReason != InterfaceKeyStop.None || key.StateAt(atUtc, Status) != InterfaceKeyState.Unused)
            return false;
        StopKey(key, InterfaceKeyStop.Unused, atUtc, InterfaceConnectionChange.TheSystem, atUtc);
        return true;
    }

    private InterfaceKey Add(
        InterfaceKeyMode mode, string identifier, byte[] secretHash, string lastFour, string? allowedNetworks, int lifetimeDays,
        InterfaceKey? replaces, Guid byUserId, DateTime atUtc)
    {
        var key = InterfaceKey.Make(this, mode, identifier, secretHash, lastFour, allowedNetworks, lifetimeDays, byUserId, atUtc);
        var ranges = InterfaceKeyNetworks.List(allowedNetworks).Count;
        AddDomainEvent(new InterfaceKeyMadeDomainEvent(Id, AgencyId, Name, key.Id, key.Identifier, mode, key.ExpiresUtc, ranges, replaces?.Identifier));
        var days = (int)Math.Round((key.ExpiresUtc - key.MadeUtc).TotalDays);
        Record(InterfaceConnectionChangeKinds.KeyMade,
            $"{Title(mode)} key {key.Identifier} made{(replaces is null ? "" : $" in place of {replaces.Identifier}")}, for at most {days} days"
            + (ranges == 0 ? "." : $", to call from {ranges} network {(ranges == 1 ? "range" : "ranges")} only."), byUserId, atUtc);
        return key;
    }

    private void StopKey(InterfaceKey key, InterfaceKeyStop why, DateTime stopsUtc, Guid byUserId, DateTime atUtc)
    {
        key.Stop(why, stopsUtc);
        var worksForHours = Math.Max(0, (int)Math.Ceiling((key.StopsUtc!.Value - atUtc).TotalHours));
        AddDomainEvent(new InterfaceKeyStoppedDomainEvent(Id, AgencyId, Name, key.Id, key.Identifier, key.Mode, why, key.StopsUtc.Value, worksForHours));
        Record(InterfaceConnectionChangeKinds.KeyStopped, $"{Title(key.Mode)} key {key.Identifier} {DescribeStop(why, worksForHours)}.", byUserId, atUtc);
    }

    /// <summary>What stopped a key, and when, in plain words: after "key 0123456789abcdef".</summary>
    public static string DescribeStop(InterfaceKeyStop why, int worksForHours) => why switch
    {
        InterfaceKeyStop.Revoked => "revoked: it stopped at once",
        InterfaceKeyStop.Unused => $"disabled: it was not used for {InterfaceKey.UnusedDays} days",
        _ when worksForHours <= 0 => "replaced: it stopped at once",
        _ => $"replaced: it can be used for {worksForHours} more {(worksForHours == 1 ? "hour" : "hours")}",
    };

    private void EnsureMine(InterfaceKey key)
    {
        if (key.ConnectionId != Id)
            throw new ArgumentException("The key is another connection's.", nameof(key));
    }

    private static string Word(InterfaceKeyMode mode) => mode == InterfaceKeyMode.Test ? "test" : "live";
    private static string Title(InterfaceKeyMode mode) => mode == InterfaceKeyMode.Test ? "Test" : "Live";
}
