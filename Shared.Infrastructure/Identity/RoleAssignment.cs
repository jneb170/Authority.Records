using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// A role somebody holds in one agency for dates (roadmap 1.3R PR 5b, R11): agency-local days, the last one included, open-ended
/// when <see cref="EndsOn"/> is null. In the accounts database beside the standing roles and memberships, so
/// <see cref="AccountAuditInterceptor"/> records every change and the demo's nightly reset keeps it. The role is named by its key,
/// with no foreign key (the roles are in the records database): a key the agency does not have, or one it retired, grants nothing.
/// </summary>
/// <remarks>
/// History is never rewritten: a start is today or later, an end only comes nearer and never before today, and what was ended,
/// revoked or cancelled is kept. A longer period is a new assignment, so that every day of access is one somebody checked and
/// gave. Who may do any of it is the application's to decide (<c>RoleAssignmentRequests</c>).
/// </remarks>
public sealed class RoleAssignment
{
    private RoleAssignment() { }

    public Guid Id { get; private set; }
    public string UserId { get; private set; } = string.Empty;
    public Guid AgencyId { get; private set; }

    /// <summary>The role's key: a default role's, or one of the agency's own (R1).</summary>
    public string RoleKey { get; private set; } = string.Empty;

    public DateOnly StartsOn { get; private set; }

    /// <summary>The last day; null for good.</summary>
    public DateOnly? EndsOn { get; private set; }

    public Guid AssignedByUserId { get; private set; }
    public DateTime AssignedAtUtc { get; private set; }

    /// <summary>Who last set <see cref="EndsOn"/> nearer, and when; null while the end is the one it was given with.</summary>
    public Guid? EndedByUserId { get; private set; }

    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>Set when it was stopped at once: it grants nothing from that moment, on its last day too.</summary>
    public DateTime? RevokedAtUtc { get; private set; }

    public Guid? RevokedByUserId { get; private set; }

    /// <summary>Set when it was called off before it started, or on the day it did.</summary>
    public DateTime? CancelledAtUtc { get; private set; }

    public Guid? CancelledByUserId { get; private set; }

    /// <summary>Grows with every change; a change sent with an older one is refused.</summary>
    public long Version { get; private set; }

    /// <summary>What the audit row of the change being saved says beside the columns; not stored here.</summary>
    internal RoleAssignmentNote? Note { get; set; }

    /// <summary>Whether it was called off or stopped at once: it grants nothing.</summary>
    public bool IsWithdrawn => CancelledAtUtc is not null || RevokedAtUtc is not null;

    /// <summary>Whether it grants the role on <paramref name="day"/> or on any later one.</summary>
    public bool LastsUntil(DateOnly day) => !IsWithdrawn && (EndsOn is null || EndsOn >= day);

    /// <summary>Whether any day from <paramref name="from"/> to <paramref name="to"/> (for good when null) is one of its days.</summary>
    public bool Overlaps(DateOnly from, DateOnly? to) => LastsUntil(from) && (to is null || StartsOn <= to);

    public static RoleAssignment Give(
        string userId, Guid agencyId, string roleKey, DateOnly startsOn, DateOnly? endsOn, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (startsOn < today)
            throw new DomainException("role-assignment.past-start",
                $"A role is given from today or a later day ({today:yyyy-MM-dd} in the agency's time), so the record of who held it when stays true.");
        if (endsOn < startsOn)
            throw new DomainException("role-assignment.dates", "The last day is the first one or a later one.");
        return new RoleAssignment
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            AgencyId = agencyId,
            RoleKey = roleKey,
            StartsOn = startsOn,
            EndsOn = endsOn,
            AssignedByUserId = byUserId,
            AssignedAtUtc = nowUtc,
            Version = 1,
        };
    }

    /// <summary>
    /// Makes <paramref name="endsOn"/> its last day: today or later, not before it starts, and no later than its last day now. The
    /// same day changes nothing.
    /// </summary>
    public void End(DateOnly endsOn, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ThrowIfOver(today);
        if (endsOn < today)
            throw new DomainException("role-assignment.past-end",
                "A role's last day is today or later. To stop it at once, revoke it.");
        if (endsOn < StartsOn)
            throw new DomainException("role-assignment.dates", "The last day is the first one or a later one. To call it off, cancel it.");
        if (EndsOn is { } last && endsOn > last)
            throw new DomainException("role-assignment.later-end",
                $"A role's last day only comes nearer than it is ({last:yyyy-MM-dd}). To give the role for longer, give it again from the day after.");
        if (EndsOn == endsOn)
            return;
        EndsOn = endsOn;
        EndedByUserId = byUserId;
        EndedAtUtc = nowUtc;
        Version++;
    }

    /// <summary>Stops it now, not at midnight: it grants nothing from this save, and today is its last day.</summary>
    public void Revoke(DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ThrowIfOver(today);
        if (StartsOn > today)
            throw new DomainException("role-assignment.not-started", "This role has not started yet. Cancel it instead.");
        EndsOn = today;
        RevokedByUserId = byUserId;
        RevokedAtUtc = nowUtc;
        Version++;
    }

    /// <summary>Calls it off: before it starts, or on the day it does.</summary>
    public void Cancel(DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ThrowIfOver(today);
        if (StartsOn < today)
            throw new DomainException("role-assignment.started", "This role started before today. Revoke it or set its last day instead.");
        CancelledByUserId = byUserId;
        CancelledAtUtc = nowUtc;
        Version++;
    }

    /// <summary>Stops it whether it has started or not (R29): cancelled when it has yet to start, revoked when it has.</summary>
    public void Withdraw(DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        if (StartsOn > today)
            Cancel(today, byUserId, nowUtc);
        else
            Revoke(today, byUserId, nowUtc);
    }

    private void ThrowIfOver(DateOnly today)
    {
        if (CancelledAtUtc is not null)
            throw new DomainException("role-assignment.over", "This role was cancelled. What is over is not changed.");
        if (RevokedAtUtc is not null)
            throw new DomainException("role-assignment.over", "This role was already revoked. What is over is not changed.");
        if (EndsOn < today)
            throw new DomainException("role-assignment.over", $"This role ended on {EndsOn:yyyy-MM-dd}. What is over is not changed.");
    }
}
