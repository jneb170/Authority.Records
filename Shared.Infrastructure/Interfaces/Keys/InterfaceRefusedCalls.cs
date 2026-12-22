using System.Net;
using System.Net.Sockets;

namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>
/// One audit row to write about refused calls: the first of its kind as it happens (<paramref name="Calls"/> 1), or how many
/// followed it before its minute was over.
/// </summary>
/// <param name="Address">Where they came from; null for the calls of the many addresses past <see cref="InterfaceRefusedCalls.MostAddresses"/>.</param>
public sealed record InterfaceRefusedCallsRow(
    InterfaceKeyNamed? Key, string? Address, bool First, int Calls, IReadOnlyList<InterfaceKeyRefusalReason> Reasons, DateTime FromUtc);

/// <summary>
/// Counts the calls refused at the systems routes' door, by address and minute (roadmap 1G.0, D28, D29): what goes in the
/// audit trail, and when an address has been told often enough that its key is not valid. In memory, for the one host that
/// serves the routes: a stop writes what is counted, a crash loses the counts of its last minute and never a first row.
/// </summary>
/// <remarks>
/// A minute begins with an address's first refused call. In it, each key the calls name (and "none of ours") gets a row at
/// once and a count of what followed, so a flood is two rows a key and minute, not one a call. A key is one that exists, so its
/// agency learns of every minute in which it was tried. One client can hold a whole
/// IPv6 /64, so those are one address here. The memory is bounded: past <see cref="MostAddresses"/> addresses in one minute the
/// rest are counted together.
/// </remarks>
public sealed class InterfaceRefusedCalls(int refusedPerMinute, TimeProvider clock)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>The most addresses counted apart in one minute.</summary>
    public const int MostAddresses = 10_000;

    /// <summary>The name under which the addresses past <see cref="MostAddresses"/> are counted together: no address reads so.</summary>
    private const string TheRest = "";

    private readonly int _limit = Math.Max(1, refusedPerMinute);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Minute> _minutes = [];

    /// <summary>
    /// Counts one refused call. Answers the rows to write now, and, once the address is past its limit for the minute, how long
    /// until it may ask again.
    /// </summary>
    public (IReadOnlyList<InterfaceRefusedCallsRow> Rows, TimeSpan? RetryAfter) Count(IPAddress? address, InterfaceKeyRefusal refusal)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var from = AddressOf(address);
        var rows = new List<InterfaceRefusedCallsRow>();
        lock (_gate)
        {
            if (!_minutes.ContainsKey(from) && _minutes.Count >= MostAddresses)
            {
                rows.AddRange(TakeOver(now));
                if (_minutes.Count >= MostAddresses)
                    from = TheRest;
            }
            if (_minutes.TryGetValue(from, out var minute) && minute.IsOver(now))
            {
                rows.AddRange(minute.Followed(NameOf(from)));
                _minutes.Remove(from);
                minute = null;
            }
            if (minute is null)
                _minutes[from] = minute = new Minute(now);

            // The address's limit is for calls without a key that works; a key past its own limit has been told so already.
            if (refusal.Reason != InterfaceKeyRefusalReason.TooManyCalls)
                minute.Calls++;
            // Past the limit too: a caller cannot hide its use of an agency's key behind calls that name none. Nor can it flood
            // the trail with keys, since only one that exists is named, and nobody can guess those.
            if (minute.Add(refusal.Key, refusal.Reason, now))
                rows.Add(new InterfaceRefusedCallsRow(refusal.Key, NameOf(from), First: true, 1, [refusal.Reason], now));
            return (rows, minute.Calls > _limit ? minute.EndsUtc - now : null);
        }
    }

    /// <summary>The rows of the minutes that are over, or, as the host stops, of every one; each is given once.</summary>
    public IReadOnlyList<InterfaceRefusedCallsRow> Take(bool all = false)
    {
        lock (_gate)
            return TakeOver(all ? DateTime.MaxValue : clock.GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// The address as it is counted: an IPv4 one in its own form however it arrived, an IPv6 one as its /64, and "unknown" for
    /// a call whose address is not known.
    /// </summary>
    public static string AddressOf(IPAddress? address)
    {
        if (address is null)
            return "unknown";
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4().ToString();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    private List<InterfaceRefusedCallsRow> TakeOver(DateTime now)
    {
        var over = _minutes.Where(m => m.Value.IsOver(now)).ToList();
        foreach (var (from, _) in over)
            _minutes.Remove(from);
        return over.SelectMany(m => m.Value.Followed(NameOf(m.Key))).ToList();
    }

    private static string? NameOf(string from) => from == TheRest ? null : from;

    private sealed class Minute(DateTime fromUtc)
    {
        public DateTime EndsUtc { get; } = fromUtc + Window;
        public int Calls { get; set; }

        /// <summary>By the key's id, empty for calls that named none of ours.</summary>
        public Dictionary<Guid, Counted> ByKey { get; } = [];

        public bool IsOver(DateTime now) => EndsUtc <= now;

        /// <summary>Counts the call under its key; true for the first there.</summary>
        public bool Add(InterfaceKeyNamed? key, InterfaceKeyRefusalReason reason, DateTime now)
        {
            if (!ByKey.TryGetValue(key?.KeyId ?? Guid.Empty, out var counted))
            {
                ByKey[key?.KeyId ?? Guid.Empty] = new Counted(key);
                return true;
            }
            if (counted.Followed++ == 0)
                counted.FromUtc = now;
            counted.Reasons.Add(reason);
            return false;
        }

        public IEnumerable<InterfaceRefusedCallsRow> Followed(string? address) =>
            ByKey.Values.Where(c => c.Followed > 0)
                .Select(c => new InterfaceRefusedCallsRow(c.Key, address, First: false, c.Followed, [.. c.Reasons], c.FromUtc));
    }

    private sealed class Counted(InterfaceKeyNamed? key)
    {
        public InterfaceKeyNamed? Key { get; } = key;
        public int Followed { get; set; }
        public DateTime FromUtc { get; set; }
        public SortedSet<InterfaceKeyRefusalReason> Reasons { get; } = [];
    }
}
