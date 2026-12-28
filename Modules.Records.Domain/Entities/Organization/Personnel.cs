using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Organization;

/// <summary>Whether someone is a member of a unit or one of its supervisors (roadmap 1.3). A unit can have several supervisors.</summary>
public enum AssignmentPosition
{
    Member = 0,
    Supervisor = 1,
}

/// <summary>
/// A person's one primary assignment on a date, or one of any number of temporary ones (acting sergeant, loaned to a
/// task force, light duty), which expire on their own.
/// </summary>
public enum AssignmentKind
{
    Primary = 0,
    Temporary = 1,
}

/// <summary>
/// A user's place in one agency's structure over time (roadmap 1.3): their dated assignments to units. One per user per
/// agency, created with the first assignment. A user in several agencies has one in each, and an assignment in one
/// agency means nothing in another.
/// </summary>
/// <remarks>
/// Dates are agency-local calendar dates; an end date is the last day of the assignment. History is never rewritten:
/// an assignment that has started can only be ended, and only while it is still current or ends in the future; one
/// that has not started can be cancelled, which keeps it as cancelled. At most one primary assignment covers any date.
/// </remarks>
public sealed class Personnel : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary>The longest badge or ID number kept.</summary>
    public const int BadgeNumberMaxLength = 20;

    /// <summary>
    /// The person's badge or ID number in this agency (officers of record, post-MVP item 1), or null. Per agency, since a user
    /// in several agencies carries a different number in each. Copied onto a report when they are named one of its officers,
    /// so a later change here does not rewrite what an earlier report says.
    /// </summary>
    public string? BadgeNumber { get; private set; }

    private readonly List<UnitAssignment> _assignments = [];
    public IReadOnlyList<UnitAssignment> Assignments => _assignments.AsReadOnly();

    private Personnel() { } // EF

    public static Personnel Create(Guid jurisdictionId, Guid agencyId, Guid userId)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new DomainException("assignment.agency", "Assignments belong to an agency.");
        if (userId == Guid.Empty)
            throw new DomainException("assignment.user", "Assignments belong to a user.");

        return new Personnel { Id = Guid.NewGuid(), JurisdictionId = jurisdictionId, AgencyId = agencyId, UserId = userId };
    }

    /// <summary>
    /// Sets the person's badge or ID number in this agency (null or blank clears it). Letters, digits, spaces and
    /// <c>- / . #</c> only, at most <see cref="BadgeNumberMaxLength"/> characters. Unchanged, it raises nothing.
    /// </summary>
    public void SetBadgeNumber(string? badgeNumber, string? personName = null)
    {
        var normalized = NormalizeBadgeNumber(badgeNumber);
        if (string.Equals(normalized, BadgeNumber, StringComparison.Ordinal))
            return;
        var previous = BadgeNumber;
        BadgeNumber = normalized;
        var description = (previous, normalized) switch
        {
            (null, { } added) => $"Badge or ID number set to {added}",
            ({ } removed, null) => $"Badge or ID number {removed} cleared",
            _ => $"Badge or ID number changed from {previous} to {normalized}",
        };
        AddDomainEvent(new PersonnelBadgeChangedDomainEvent(Id, JurisdictionId, AgencyId, UserId, previous, normalized,
            string.IsNullOrWhiteSpace(personName) ? description : $"{personName}: {description}"));
    }

    /// <summary>
    /// A badge or ID number as kept: trimmed, inner runs of spaces made one, letters in capitals (so two spellings of one
    /// number are one number to the agency's uniqueness check), null when blank. Refuses one that is too long or
    /// holds anything but letters, digits, spaces and <c>- / . #</c>.
    /// </summary>
    public static string? NormalizeBadgeNumber(string? badgeNumber)
    {
        if (string.IsNullOrWhiteSpace(badgeNumber))
            return null;
        var collapsed = string.Join(' ', badgeNumber.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (collapsed.Length > BadgeNumberMaxLength)
            throw new DomainException("personnel.badge.length", $"A badge or ID number is at most {BadgeNumberMaxLength} characters.");
        if (collapsed.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '/' or '.' or '#')))
            throw new DomainException("personnel.badge.characters", "A badge or ID number holds letters, digits, spaces and - / . # only.");
        return collapsed.ToUpperInvariant();
    }

    /// <summary>
    /// Assigns the user to <paramref name="unit"/> from <paramref name="startsOn"/> to <paramref name="endsOn"/>
    /// (open-ended when null). The unit and the shift must be active and the agency's own.
    /// </summary>
    /// <param name="confirmed">The access the request confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    public UnitAssignment Assign(
        OrgUnit unit,
        AssignmentPosition position,
        AssignmentKind kind,
        Shift? shift,
        DateOnly startsOn,
        DateOnly? endsOn,
        Guid byUserId,
        DateTime nowUtc,
        string? personName = null,
        IReadOnlyCollection<string>? confirmed = null)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (unit.AgencyId != AgencyId || unit.JurisdictionId != JurisdictionId)
            throw new DomainException("assignment.unit-agency", "Assign people to their own agency's units.");
        if (!unit.IsActive)
            throw new DomainException("assignment.unit-inactive", "Nobody can be assigned to an inactive unit.");
        if (shift is not null && (shift.AgencyId != AgencyId || !shift.IsActive))
            throw new DomainException("assignment.shift", "The shift must be an active shift of the agency.");
        if (!Enum.IsDefined(position) || !Enum.IsDefined(kind))
            throw new DomainException("assignment.kind", "Choose a position and whether the assignment is primary or temporary.");
        if (endsOn is { } end && end < startsOn)
            throw new DomainException("assignment.dates", "An assignment ends on or after the day it starts.");
        if (kind == AssignmentKind.Primary && OverlappingPrimary(startsOn, endsOn, except: null) is { } overlap)
            throw new DomainException("assignment.primary-overlap",
                $"Someone has one primary assignment at a time; the one that starts {overlap.StartsOn:yyyy-MM-dd} covers these dates. End it first.");

        var assignment = new UnitAssignment(Id, unit.Id, position, kind, shift?.Id, startsOn, endsOn, byUserId, nowUtc);
        _assignments.Add(assignment);
        Raise(assignment, PersonnelAssignmentChanges.Assigned, personName,
            $"{(kind == AssignmentKind.Primary ? "Primary" : "Temporary")} {(position == AssignmentPosition.Supervisor ? "supervisor" : "member")} of {unit.Name} from {startsOn:yyyy-MM-dd}{(endsOn is { } e ? $" to {e:yyyy-MM-dd}" : "")}",
            confirmed);
        return assignment;
    }

    /// <summary>
    /// Ends an assignment on <paramref name="endsOn"/>, its last day. Refused before its start, for a cancelled one, and
    /// for one that already ended before <paramref name="today"/>, whose history stays as it is.
    /// </summary>
    /// <param name="confirmed">The access a later end confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    public void End(Guid assignmentId, DateOnly endsOn, DateOnly today, Guid byUserId, DateTime nowUtc,
        string? personName = null, string? unitName = null, IReadOnlyCollection<string>? confirmed = null)
    {
        var assignment = Find(assignmentId);
        if (assignment.IsCancelled)
            throw new DomainException("assignment.cancelled", "A cancelled assignment cannot be ended.");
        if (assignment.EndsOn is { } current && current < today)
            throw new DomainException("assignment.ended", "That assignment has already ended; its history is not changed.");
        if (endsOn < assignment.StartsOn)
            throw new DomainException("assignment.dates", "An assignment ends on or after the day it starts.");
        if (assignment.EndsOn == endsOn)
            return;
        if (assignment.Kind == AssignmentKind.Primary && OverlappingPrimary(assignment.StartsOn, endsOn, except: assignment) is { } overlap)
            throw new DomainException("assignment.primary-overlap",
                $"That would overlap the primary assignment that starts {overlap.StartsOn:yyyy-MM-dd}.");

        assignment.SetEnd(endsOn, byUserId, nowUtc);
        Raise(assignment, PersonnelAssignmentChanges.Ended, personName,
            $"Assignment{(unitName is null ? "" : $" to {unitName}")} ends {endsOn:yyyy-MM-dd}", confirmed);
    }

    /// <summary>
    /// Cancels an assignment that starts today or later. It stays in the history as cancelled. One that starts today can
    /// be withdrawn the same day, so a mistaken assignment does not give access until midnight.
    /// </summary>
    public void Cancel(Guid assignmentId, DateOnly today, Guid byUserId, DateTime nowUtc,
        string? personName = null, string? unitName = null)
    {
        var assignment = Find(assignmentId);
        if (assignment.IsCancelled)
            return;
        if (assignment.StartsOn < today)
            throw new DomainException("assignment.started", "That assignment started before today; end it instead.");

        assignment.MarkCancelled(byUserId, nowUtc);
        Raise(assignment, PersonnelAssignmentChanges.Cancelled, personName,
            $"Assignment{(unitName is null ? "" : $" to {unitName}")} from {assignment.StartsOn:yyyy-MM-dd} cancelled");
    }

    /// <summary>The assignments in force on <paramref name="date"/>.</summary>
    public IReadOnlyList<UnitAssignment> CurrentOn(DateOnly date) => _assignments.Where(a => a.IsCurrentOn(date)).ToArray();

    /// <summary>The primary assignment on <paramref name="date"/>, if any.</summary>
    public UnitAssignment? PrimaryOn(DateOnly date)
        => _assignments.FirstOrDefault(a => a.Kind == AssignmentKind.Primary && a.IsCurrentOn(date));

    private UnitAssignment? OverlappingPrimary(DateOnly startsOn, DateOnly? endsOn, UnitAssignment? except)
        => _assignments.FirstOrDefault(a => a != except && a.Kind == AssignmentKind.Primary && !a.IsCancelled && a.Overlaps(startsOn, endsOn));

    private UnitAssignment Find(Guid assignmentId)
        => _assignments.FirstOrDefault(a => a.Id == assignmentId)
           ?? throw new DomainException("assignment.not-found", "Assignment not found.");

    // The audit message names the person when the caller knows their name (the domain holds only the user id).
    private void Raise(
        UnitAssignment assignment, string change, string? personName, string description, IReadOnlyCollection<string>? confirmed = null)
        => AddDomainEvent(new PersonnelAssignmentChangedDomainEvent(
            Id, JurisdictionId, AgencyId, UserId, assignment.Id, assignment.UnitId, change,
            string.IsNullOrWhiteSpace(personName) ? description : $"{personName}: {description}",
            confirmed is { Count: > 0 } ? [.. confirmed] : null));
}

/// <summary>One dated assignment of a user to a unit. Ended or cancelled, never removed.</summary>
public sealed class UnitAssignment
{
    public Guid Id { get; private set; }
    public Guid PersonnelId { get; private set; }
    public Guid UnitId { get; private set; }
    public AssignmentPosition Position { get; private set; }
    public AssignmentKind Kind { get; private set; }
    public Guid? ShiftId { get; private set; }
    public DateOnly StartsOn { get; private set; }

    /// <summary>The last day of the assignment; null while open-ended.</summary>
    public DateOnly? EndsOn { get; private set; }

    public Guid AssignedByUserId { get; private set; }
    public DateTime AssignedAtUtc { get; private set; }
    public Guid? EndedByUserId { get; private set; }
    public DateTime? EndedAtUtc { get; private set; }
    public Guid? CancelledByUserId { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }

    public bool IsCancelled => CancelledAtUtc is not null;

    private UnitAssignment() { } // EF

    internal UnitAssignment(
        Guid personnelId, Guid unitId, AssignmentPosition position, AssignmentKind kind, Guid? shiftId,
        DateOnly startsOn, DateOnly? endsOn, Guid byUserId, DateTime nowUtc)
    {
        Id = Guid.NewGuid();
        PersonnelId = personnelId;
        UnitId = unitId;
        Position = position;
        Kind = kind;
        ShiftId = shiftId;
        StartsOn = startsOn;
        EndsOn = endsOn;
        AssignedByUserId = byUserId;
        AssignedAtUtc = nowUtc;
    }

    /// <summary>True when the assignment is in force on <paramref name="date"/>.</summary>
    public bool IsCurrentOn(DateOnly date) => !IsCancelled && StartsOn <= date && (EndsOn is null || date <= EndsOn);

    /// <summary>True when the assignment covers any day from <paramref name="startsOn"/> to <paramref name="endsOn"/>.</summary>
    public bool Overlaps(DateOnly startsOn, DateOnly? endsOn)
        => !IsCancelled && (EndsOn is null || startsOn <= EndsOn) && (endsOn is null || StartsOn <= endsOn);

    internal void SetEnd(DateOnly endsOn, Guid byUserId, DateTime nowUtc)
    {
        EndsOn = endsOn;
        EndedByUserId = byUserId;
        EndedAtUtc = nowUtc;
    }

    internal void MarkCancelled(Guid byUserId, DateTime nowUtc)
    {
        CancelledByUserId = byUserId;
        CancelledAtUtc = nowUtc;
    }
}
