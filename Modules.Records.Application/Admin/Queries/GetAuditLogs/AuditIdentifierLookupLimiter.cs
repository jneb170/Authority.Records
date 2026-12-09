using System.Collections.Concurrent;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// How many different identifiers each user may look up in the audit log in an hour (roadmap 1.4 PR 6b2, the owner's ruling
/// of 6 December 2026; the agency's <c>AuditIdentifierLookupsPerHour</c>), in this process. A lookup makes the application
/// tokenize a value of the reader's choosing and test it against the whole trail, so the limit bounds how fast anyone can
/// try guesses at a number with few possible values (a date of birth, a phone number in a known exchange).
/// </summary>
/// <remarks>
/// An identifier is counted once in its hour, by its token under the current key (never the value): the next page of the same
/// lookup, another sort or another filter beside it does not count again, and a guess at another value always does. The hour
/// runs from the first lookup of each identifier. The count is kept in memory: a restart (a deploy, a rollback, a crash)
/// begins it again, and two hosts would each keep their own, which the single-host deployment does not have. Every lookup is
/// recorded in the audit log all the same, the refused ones included, so a reader who outpaces the limit that way is seen.
/// The limit bounds lookups that run, not tokens made: a refused lookup's row keeps its token as any refused search keeps its
/// criteria, and the name searches tokenize what they are given (the spec's known limits).
/// </remarks>
public sealed class AuditIdentifierLookupLimiter(TimeProvider? time = null)
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, Dictionary<string, DateTime>> _users = new();

    /// <summary>
    /// True, and the identifier counted, when <paramref name="userId"/> may look up the identifier whose token is
    /// <paramref name="token"/>: they already did in the last hour, or they looked up fewer than <paramref name="limit"/>
    /// different ones. Otherwise false, with how long until the oldest leaves the hour (none when <paramref name="limit"/>
    /// is 0: the lookup is off).
    /// </summary>
    public bool TryTake(Guid userId, string token, int limit, out TimeSpan? retryAfter)
    {
        ArgumentNullException.ThrowIfNull(token);
        // Off: none at all, an identifier looked up before it was switched off included.
        if (limit <= 0)
        {
            retryAfter = null;
            return false;
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var taken = _users.GetOrAdd(userId, static _ => new Dictionary<string, DateTime>(StringComparer.Ordinal));
        lock (taken)
        {
            foreach (var (key, at) in taken.ToList())
            {
                if (now - at >= Window)
                    taken.Remove(key);
            }

            if (taken.ContainsKey(token))
            {
                retryAfter = null;
                return true;
            }

            if (taken.Count < limit)
            {
                taken[token] = now;
                retryAfter = null;
                return true;
            }

            // When enough leave the hour to bring the count under the limit: the oldest alone, unless the limit was lowered
            // below the count since.
            var counted = taken.Values.Order().ToList();
            retryAfter = counted[counted.Count - limit] + Window - now;
            return false;
        }
    }
}
