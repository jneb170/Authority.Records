using System.Net;
using System.Net.Sockets;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>Which traffic a key is for (roadmap 1G.0, D28). Stored by name.</summary>
public enum InterfaceKeyMode
{
    /// <summary>Works only while its connection is in test, and never again once it has gone live.</summary>
    Test = 0,

    /// <summary>Works once its connection has gone live.</summary>
    Live,
}

/// <summary>Why a key stopped before it expired. Stored by name; a new one is appended.</summary>
public enum InterfaceKeyStop
{
    /// <summary>It has not been stopped: it works until it expires.</summary>
    None = 0,

    /// <summary>A person revoked it: it stopped at once.</summary>
    Revoked,

    /// <summary>A new key took its place: it works until the agency's grace period ends (<see cref="InterfaceKey.StopsUtc"/>).</summary>
    Replaced,

    /// <summary>It was not used for <see cref="InterfaceKey.UnusedDays"/> days (CJIS AC-2(3)).</summary>
    Unused,
}

/// <summary>What a key is good for at one moment, from its own row and its connection's status (<see cref="InterfaceKey.StateAt"/>).</summary>
public enum InterfaceKeyState
{
    Working = 0,

    /// <summary>Replaced, and still working until the grace period ends.</summary>
    WorkingUntilReplaced,

    /// <summary>Made ahead of time: its connection is not in test yet (a test key), or not live yet (a live one).</summary>
    WaitingForConnection,

    /// <summary>Replaced while it waited: it works for what is left of its grace period if its connection gets there in time.</summary>
    ReplacedWaiting,

    Revoked,
    Replaced,
    Expired,
    Unused,

    /// <summary>A test key whose connection has gone live.</summary>
    TestingIsOver,

    ConnectionRetired,
}

/// <summary>
/// A key an outside system calls in with (roadmap 1G.0, D25, D28, D29; CJIS IA-3, IA-5): it stands for one connection, hands
/// that connection's messages over and does nothing else. Only its identifier, a SHA-256 hash of its 256 random bits and its
/// last four characters are kept: the key itself is shown once, when it is made, and is nowhere in the system. Its row is
/// never deleted, so an identifier is never used again (CJIS IA-4 d).
/// </summary>
/// <remarks>
/// Made, replaced and stopped only through its connection (<see cref="InterfaceConnection.MakeKey"/> and beside it), which
/// raises the audit event and adds the row to the connection's history. What works is always asked of
/// <see cref="StateAt"/>, so a key past its time stops whether or not any job has marked it. It ceases at the latest
/// <see cref="MaxLifetimeDays"/> after it was made, and <see cref="UnusedDays"/> after it was last used: neither is a setting.
/// </remarks>
public sealed class InterfaceKey : IMultiTenant, IAgencyOwned
{
    /// <summary>The longest any key lives (CJIS IA-5 f: authenticators are changed at least every year). An agency may choose less.</summary>
    public const int MaxLifetimeDays = 365;

    /// <summary>A key not used for this long is disabled (CJIS AC-2(3)).</summary>
    public const int UnusedDays = 90;

    public const int IdentifierLength = 16;
    public const int HashLength = 32;
    public const int LastFourLength = 4;
    public const int ModeMaxLength = 8;
    public const int StopReasonMaxLength = 16;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }

    /// <summary>The part of the key that names it: 16 hexadecimal digits, unique, no secret.</summary>
    public string Identifier { get; private set; } = string.Empty;

    public InterfaceKeyMode Mode { get; private set; }

    /// <summary>SHA-256 of the secret part. A random 256-bit secret needs no slow hash (D28).</summary>
    public byte[] SecretHash { get; private set; } = [];

    /// <summary>The key's last four characters, so a person can tell which one the other system holds.</summary>
    public string LastFour { get; private set; } = string.Empty;

    /// <summary>The network ranges it may call from, as <see cref="InterfaceKeyNetworks"/> writes them; null for anywhere.</summary>
    public string? AllowedNetworks { get; private set; }

    public DateTime MadeUtc { get; private set; }
    public Guid MadeByUserId { get; private set; }
    public DateTime ExpiresUtc { get; private set; }

    /// <summary>When it last let a call in, to within a few minutes; null until it is first used.</summary>
    public DateTime? LastUsedUtc { get; private set; }

    public InterfaceKeyStop StopReason { get; private set; }

    /// <summary>When it stopped, or will (<see cref="InterfaceKeyStop.Replaced"/>); null while nothing has stopped it.</summary>
    public DateTime? StopsUtc { get; private set; }

    private InterfaceKey() { } // EF Core materialization.

    internal static InterfaceKey Make(
        InterfaceConnection connection, InterfaceKeyMode mode, string identifier, byte[] secretHash, string lastFour,
        string? allowedNetworks, int lifetimeDays, Guid byUserId, DateTime atUtc)
    {
        if (identifier is not { Length: IdentifierLength } || !identifier.All(char.IsAsciiHexDigitLower))
            throw new ArgumentException("A key's identifier is 16 hexadecimal digits.", nameof(identifier));
        if (secretHash is not { Length: HashLength })
            throw new ArgumentException("A key's secret is kept as its SHA-256 hash.", nameof(secretHash));
        if (lastFour is not { Length: LastFourLength })
            throw new ArgumentException("A key is told by its last four characters.", nameof(lastFour));
        ArgumentOutOfRangeException.ThrowIfLessThan(lifetimeDays, 1);
        return new InterfaceKey
        {
            Id = Guid.NewGuid(),
            JurisdictionId = connection.JurisdictionId,
            AgencyId = connection.AgencyId,
            ConnectionId = connection.Id,
            Identifier = identifier,
            Mode = mode,
            SecretHash = secretHash,
            LastFour = lastFour,
            AllowedNetworks = allowedNetworks,
            MadeUtc = atUtc,
            MadeByUserId = byUserId,
            // The ceiling is the policy's, whatever a setting says.
            ExpiresUtc = atUtc.AddDays(Math.Min(lifetimeDays, MaxLifetimeDays)),
        };
    }

    /// <summary>What it is good for at <paramref name="nowUtc"/> while its connection is <paramref name="connection"/>.</summary>
    public InterfaceKeyState StateAt(DateTime nowUtc, InterfaceConnectionStatus connection)
    {
        if (StopsUtc <= nowUtc)
            return StopReason switch
            {
                InterfaceKeyStop.Replaced => InterfaceKeyState.Replaced,
                InterfaceKeyStop.Unused => InterfaceKeyState.Unused,
                _ => InterfaceKeyState.Revoked,
            };
        if (ExpiresUtc <= nowUtc)
            return InterfaceKeyState.Expired;
        // Done for good by what became of its connection: that it is not used either says nothing more.
        if (connection == InterfaceConnectionStatus.Retired)
            return InterfaceKeyState.ConnectionRetired;
        var live = connection is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused;
        if (Mode == InterfaceKeyMode.Test && live)
            return InterfaceKeyState.TestingIsOver;
        if (IsUnusedAt(nowUtc))
            return InterfaceKeyState.Unused;
        if (Mode == InterfaceKeyMode.Live ? !live : connection != InterfaceConnectionStatus.Test)
            return StopReason == InterfaceKeyStop.Replaced ? InterfaceKeyState.ReplacedWaiting : InterfaceKeyState.WaitingForConnection;
        return StopReason == InterfaceKeyStop.Replaced ? InterfaceKeyState.WorkingUntilReplaced : InterfaceKeyState.Working;
    }

    /// <summary>True for a state in which a call is let in.</summary>
    public static bool Works(InterfaceKeyState state) => state is InterfaceKeyState.Working or InterfaceKeyState.WorkingUntilReplaced;

    /// <summary>
    /// The connection's key of its mode now, or the one it will be: it works or waits for its connection, and no new key has taken
    /// its place. At most one a mode.
    /// </summary>
    public bool IsCurrentAt(DateTime nowUtc, InterfaceConnectionStatus connection) =>
        StopReason == InterfaceKeyStop.None
        && StateAt(nowUtc, connection) is InterfaceKeyState.Working or InterfaceKeyState.WaitingForConnection;

    /// <summary>Replaced, and still inside its grace period.</summary>
    public bool IsInGraceAt(DateTime nowUtc) =>
        StopReason == InterfaceKeyStop.Replaced && StopsUtc > nowUtc && ExpiresUtc > nowUtc && !IsUnusedAt(nowUtc);

    /// <summary>
    /// Whether there is something to revoke: it works or will, and its connection is not retired. A test key whose connection
    /// has gone live is done for good.
    /// </summary>
    public bool CanBeStoppedAt(DateTime nowUtc, InterfaceConnectionStatus connection) =>
        StateAt(nowUtc, connection)
            is InterfaceKeyState.Working or InterfaceKeyState.WorkingUntilReplaced
                or InterfaceKeyState.WaitingForConnection or InterfaceKeyState.ReplacedWaiting;

    /// <summary>Not used for <see cref="UnusedDays"/> days, counted from when it was made while it never was.</summary>
    public bool IsUnusedAt(DateTime nowUtc) => UnusedFromUtc <= nowUtc;

    private DateTime UnusedFromUtc => (LastUsedUtc ?? MadeUtc).AddDays(UnusedDays);

    /// <summary>When it stops, or stopped, if nothing more happens to it: at its end, or sooner where nothing calls with it.</summary>
    public DateTime EndsUtc => StopsUtc ?? (UnusedFromUtc < ExpiresUtc ? UnusedFromUtc : ExpiresUtc);

    internal void Stop(InterfaceKeyStop why, DateTime stopsUtc)
    {
        StopReason = why;
        StopsUtc = stopsUtc < ExpiresUtc ? stopsUtc : ExpiresUtc;
    }
}

/// <summary>
/// The network ranges a key may call from (D28), written as CIDR blocks (<c>203.0.113.0/24</c>, <c>2001:db8::/32</c>) or
/// single addresses, and kept as one line of text.
/// </summary>
public static class InterfaceKeyNetworks
{
    /// <summary>The most ranges one key may name.</summary>
    public const int Max = 20;

    /// <summary>The kept text's width: twenty of the longest ranges and the spaces between them.</summary>
    public const int StoredMaxLength = 1000;

    /// <summary>
    /// The ranges as one line to keep, or null for none given. Refuses text that is no range (a blank among them: dropping it could
    /// leave a key held to nothing where its maker meant a network), a range with bits set past its
    /// prefix (it is probably not the range meant), one that is every address (it would say the key is held to a network when
    /// it is not) and more than <see cref="Max"/>.
    /// </summary>
    public static string? Checked(IReadOnlyCollection<string>? ranges)
    {
        if (ranges is not { Count: > 0 })
            return null;
        if (ranges.Any(string.IsNullOrWhiteSpace))
            throw new DomainException("interface.key.networks", "A network range is blank. Fill it in, or take it out.");
        var networks = ranges.Select(r => Parse(r.Trim())).Distinct().Select(n => n.ToString()).ToList();
        if (networks.Count > Max)
            throw new DomainException("interface.key.networks", $"A key may name at most {Max} network ranges.");
        return string.Join(' ', networks);
    }

    /// <summary>The kept ranges, one by one.</summary>
    public static IReadOnlyList<string> List(string? stored) =>
        string.IsNullOrEmpty(stored) ? [] : stored.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Whether a call from <paramref name="address"/> is inside the kept ranges: always when there are none, never from an
    /// address that is not known. An IPv4 address that arrives in its IPv6 form is the IPv4 address.
    /// </summary>
    public static bool Allows(string? stored, IPAddress? address)
    {
        if (string.IsNullOrEmpty(stored))
            return true;
        if (address is null)
            return false;
        var from = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return List(stored).Any(range => IPNetwork.TryParse(range, out var network) && network.Contains(from));
    }

    private static IPNetwork Parse(string text)
    {
        // A single address is a range of one.
        var range = text.Contains('/', StringComparison.Ordinal) ? text : text + (text.Contains(':', StringComparison.Ordinal) ? "/128" : "/32");
        if (!IPNetwork.TryParse(range, out var network) || !IsWrittenInFull(range, network.BaseAddress))
            throw Refused(text, "is not a network range. Write one as 203.0.113.0/24, or a single address");
        if (network.BaseAddress.IsIPv4MappedToIPv6)
            throw Refused(text, "is an IPv4 range in IPv6 form. Write it as IPv4");
        if (network.PrefixLength == 0)
            throw Refused(text, "is every address. Leave the ranges out to let the key call from anywhere");
        return network;
    }

    /// <summary>
    /// False for a range with bits set past its prefix (parsing drops them, and would keep a wider range than its writer may
    /// mean), an IPv4 short form, which reads as another address than it looks ("10.1" is 10.0.0.1), and an address with a zone.
    /// </summary>
    private static bool IsWrittenInFull(string range, IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6
            // An IPv6 address has several spellings, so it is the address that is compared, its zone with it.
            ? address.ScopeId == 0 && IPAddress.TryParse(range[..range.LastIndexOf('/')], out var written) && written.Equals(address)
            : range.StartsWith(address + "/", StringComparison.Ordinal);

    private static DomainException Refused(string text, string why) =>
        new("interface.key.networks", $"\"{(text.Length <= 64 ? text : text[..64])}\" {why}.");
}
