using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// Whether a connection's other system takes what it is sent (roadmap 1G.0 PR 12b, D27): one row per connection, written by the delivery worker when a
/// try ends. Three failures in a row, whichever records they were of, and the system is "not answering"; one refusal of us (our credential, or
/// "slow down") is enough, since every other record would be told the same. Its records then wait, and one of them goes out per wait to see
/// (<see cref="MaySend"/>). The first answer ends it, a refusal of a record among them: the system is there.
/// </summary>
/// <remarks>
/// It is a row of its own and not read off the records' send states, because "in a row" is about the connection: a send state forgets its tries
/// when its record changes. Nor is it on the connection, whose version is its administrators'. It names no record and no person, and says how
/// a system answers and nothing of what it was sent.
/// </remarks>
public sealed class InterfaceConnectionHealth : IMultiTenant, IAgencyOwned
{
    /// <summary>How many failures in a row make a system one that is not answering (D27).</summary>
    public const int FailuresBeforeNotAnswering = 3;

    public Guid ConnectionId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>Tries that failed since the last answer.</summary>
    public int FailuresInRow { get; private set; }

    /// <summary>Why the last of them did.</summary>
    public InterfaceFailureCause Cause { get; private set; }

    /// <summary>When the first of them did.</summary>
    public DateTime? FailingSinceUtc { get; private set; }

    /// <summary>When one record goes out to see whether the system answers again; null while the connection has no problem.</summary>
    public DateTime? NextProbeUtc { get; private set; }

    /// <summary>When the last problem ended: what waited for it is only now being taken.</summary>
    public DateTime? AnsweredAgainUtc { get; private set; }

    /// <summary>Counts its changes: two tries that end at once do not lose one of them.</summary>
    public long Revision { get; private set; }

    /// <summary>Its records wait for it.</summary>
    public bool HasProblem => NextProbeUtc is not null;

    private InterfaceConnectionHealth() { } // EF Core materialization.

    public static InterfaceConnectionHealth Of(Guid connectionId, Guid jurisdictionId, Guid agencyId) =>
        connectionId == Guid.Empty || jurisdictionId == Guid.Empty || agencyId == Guid.Empty
            ? throw new ArgumentException("A connection's health is of an agency's connection.")
            : new InterfaceConnectionHealth { ConnectionId = connectionId, JurisdictionId = jurisdictionId, AgencyId = agencyId };

    /// <summary>
    /// Whether <paramref name="cause"/> tells of the other system and not of the record. An error on our side tells of neither: it neither makes a problem
    /// of the connection's nor ends one.
    /// </summary>
    public static bool IsTheConnections(InterfaceFailureCause cause) => cause is InterfaceFailureCause.NoAnswer or InterfaceFailureCause.TimedOut
        or InterfaceFailureCause.ServerError or InterfaceFailureCause.CredentialRefused or InterfaceFailureCause.SlowDown;

    /// <summary>Whether a record may be sent now: always while there is no problem, and one at a time once each wait is over while there is.</summary>
    public bool MaySend(DateTime nowUtc) => NextProbeUtc is null || NextProbeUtc <= nowUtc;

    /// <summary>
    /// A try failed for a cause that is the connection's. The next goes out after what <paramref name="waitAfter"/> says of so many failures, and never sooner than an earlier one
    /// said: another message that was on its way then may fail with a shorter wait.
    /// </summary>
    public void Failed(InterfaceFailureCause cause, Func<int, TimeSpan> waitAfter, DateTime nowUtc)
    {
        if (!IsTheConnections(cause))
            throw new ArgumentException($"{cause} says nothing of the other system.", nameof(cause));
        FailuresInRow++;
        Cause = cause;
        FailingSinceUtc ??= nowUtc;
        if (HasProblem || FailuresInRow >= FailuresBeforeNotAnswering || cause is InterfaceFailureCause.CredentialRefused or InterfaceFailureCause.SlowDown)
        {
            var next = nowUtc + waitAfter(FailuresInRow);
            NextProbeUtc = NextProbeUtc > next ? NextProbeUtc : next;
        }
        Revision++;
    }

    /// <summary>The other system took a record, or refused one: it answers.</summary>
    public void Answered(DateTime nowUtc)
    {
        if (FailuresInRow == 0)
            return;
        if (HasProblem)
            AnsweredAgainUtc = nowUtc;
        FailuresInRow = 0;
        Cause = InterfaceFailureCause.None;
        FailingSinceUtc = null;
        NextProbeUtc = null;
        Revision++;
    }
}
