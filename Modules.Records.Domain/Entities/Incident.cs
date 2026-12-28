using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using System.ComponentModel.DataAnnotations.Schema;

namespace Modules.Records.Domain.Entities;

public sealed partial class Incident
    : LockableAggregateRoot<Incident>, IMultiTenant, IUnitOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The unit the record belongs to: its author's primary unit on the day it was created (roadmap 1.3).</summary>
    public Guid? OwningUnitId { get; private set; }

    void IUnitOwned.StampOwningUnit(Guid unitId) => OwningUnitId ??= unitId;

    /// <summary>
    /// Moves the record to another of the agency's units (roadmap 1.3). It changes nothing the record says, so it needs no
    /// lock, but it is refused while another user has the record open, so their save cannot race it.
    /// </summary>
    public void ChangeOwningUnit(Guid unitId, string unitName, IModificationContext context, TimeSpan lockTimeout, string? previousUnitName = null)
    {
        if (OwningUnitId == unitId)
            return;
        // An archived record is the permanent record; it stays where it was when it was archived.
        if (Status == RecordStatus.Archived)
            throw new DomainException("record.archived", "An archived incident cannot be moved to another unit.");
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Incident {RecordNumber}");

        var previous = OwningUnitId;
        OwningUnitId = unitId;
        AddDomainEvent(new RecordOwningUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, RecordNumber, previous, unitId, unitName, previousUnitName));
    }

    /// <summary>DB-generated auto-increment number. Use this in URLs and display; the GUID is for internal identity.</summary>
    public long RecordNumber { get; private set; }

    /// <summary>Optional reference to a Master Location Index record for the incident location.</summary>
    public Guid? LocationId { get; private set; }

    /// <summary>Date and time the incident occurred (distinct from when the record was created), in UTC.</summary>
    public DateTime? OccurredOn { get; private set; }

    /// <summary>
    /// UTC offset in minutes at <see cref="OccurredOn"/> in <see cref="TimeZoneId"/> (-300 for CDT), so the
    /// time can be shown as it was entered whatever the agency's zone is later (#134). Null when
    /// <see cref="OccurredOn"/> is, or until the record is backfilled; readers then use the agency's zone.
    /// </summary>
    public short? OccurredOnOffsetMinutes { get; private set; }

    /// <summary>
    /// The end of the time the incident occurred over (post-MVP item 2, "When it happened"), in UTC: a burglary found
    /// hours after the entry occurred from <see cref="OccurredOn"/> to this. Null when it happened at one time or the end
    /// is not known. Never without <see cref="OccurredOn"/> and never before it (<see cref="EnsureTimesInOrder"/>).
    /// </summary>
    public DateTime? OccurredToUtc { get; private set; }

    /// <summary>UTC offset in minutes at <see cref="OccurredToUtc"/> when it was entered (#134), as for <see cref="OccurredOnOffsetMinutes"/>.</summary>
    public short? OccurredToOffsetMinutes { get; private set; }

    /// <summary>
    /// When the incident was reported to the agency (post-MVP item 2), in UTC: by default the minute the report was
    /// started, which its writer can change. Never before <see cref="OccurredOn"/>. NIBRS DE 3 reports its date, with
    /// Report Date Indicator R, when the occurrence date is not known. Null on a report from before the field existed.
    /// </summary>
    public DateTime? ReportedOnUtc { get; private set; }

    /// <summary>UTC offset in minutes at <see cref="ReportedOnUtc"/> when it was entered (#134), as for <see cref="OccurredOnOffsetMinutes"/>.</summary>
    public short? ReportedOnOffsetMinutes { get; private set; }

    /// <summary>
    /// IANA id of the zone the incident was entered in. The record keeps it when the agency's
    /// <c>TimeZoneId</c> setting changes later (#196, question 2). Null until backfilled.
    /// </summary>
    public string? TimeZoneId { get; private set; }

    /// <summary>Maximum length of the reason given when an incident is voided.</summary>
    public const int VoidReasonMaxLength = 500;

    /// <summary>Why the incident was voided. Null unless <see cref="Status"/> is Voided.</summary>
    public string? VoidReason { get; private set; }

    /// <summary>When the incident was voided (UTC).</summary>
    public DateTime? VoidedAtUtc { get; private set; }

    /// <summary>The user who voided the incident.</summary>
    public Guid? VoidedByUserId { get; private set; }

    public const int ReopenReasonMaxLength = 500;

    /// <summary>Why the incident was last reopened after being closed. Null if it never was.</summary>
    public string? ReopenReason { get; private set; }

    /// <summary>When the incident was last reopened (UTC).</summary>
    public DateTime? ReopenedAtUtc { get; private set; }

    /// <summary>Who last reopened the incident.</summary>
    public Guid? ReopenedByUserId { get; private set; }

    /// <summary>
    /// When the incident first left Draft (UTC), by <see cref="Open"/> or by an approval that opened it: the day it
    /// became part of the record, which the daily activity report and the media blotter date it by (roadmap 1.21, D3).
    /// Set once and never moved by a later reopen or approval. Null for an incident still in Draft, and for one opened
    /// before the column existed (no backfill: readers fall back to its first approval, else its creation).
    /// </summary>
    public DateTime? FirstOpenedAtUtc { get; private set; }

    /// <summary>
    /// When the incident was last closed (roadmap 1.11, PR 4b): what its evidence's retention counts from
    /// (<see cref="ReportClosing.TimeAfter"/>). Null while it is neither closed nor archived.
    /// </summary>
    public DateTime? ClosedAtUtc { get; private set; }

    protected override void OnStatusChanged(RecordStatus newStatus) => ClosedAtUtc = ReportClosing.TimeAfter(ClosedAtUtc, newStatus, Clock);

    private void NoteFirstOpened() => FirstOpenedAtUtc ??= Clock.UtcNow;

    // Flat EF-mapped columns— kept separate so no migration is needed
    public string IncidentNum { get; private set; } = string.Empty;
    public string LocalNum { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public string CFSNum      { get; private set; } = string.Empty;

    /// <summary>Computed VO that groups editable fields. Not stored in DB.</summary>
    [NotMapped]
    public IncidentDetails Details => new() {
        IncidentNum = IncidentNum, 
        LocalNum = LocalNum,
        Description = Description, 
        CFSNum = CFSNum };

    // EF Core requires a parameterless constructor for materialization
    private Incident() { }

    // -------------------------------------------------------
    // Aggregate construction via factory
    // -------------------------------------------------------
    internal Incident(CreateIncidentRequest request)
    {
        request.Details.Validate();

        Id             = Guid.NewGuid();
        JurisdictionId = request.JurisdictionId;
        AgencyId       = request.AgencyId;
        IncidentNum    = request.Details.IncidentNum;
        LocalNum       = request.Details.LocalNum;
        Description    = request.Details.Description;
        CFSNum         = request.Details.CFSNum;
        LocationId     = request.LocationId;
        TimeZoneId     = request.TimeZone is null ? null : AgencyTimeZone.IanaId(request.TimeZone);

        // Post-MVP item 2: when it was reported, with its offset in the zone the incident keeps.
        if (request.ReportedOnUtc is { } reported)
        {
            ReportedOnUtc = Utc(reported);
            ReportedOnOffsetMinutes = request.TimeZone is null ? null : AgencyLocalTime.FromUtc(ReportedOnUtc.Value, request.TimeZone).OffsetMinutes;
        }

        Status = RecordStatus.Draft;

        // Roadmap 4.13, entry by type (E5): the type it begins from, an aid to entry that nothing else reads.
        if (request.EntryType is { } entryType)
            BeginFrom(entryType);

        AddDomainEvent(new IncidentCreatedDomainEvent(Id, Guid.Empty, ReportedOnUtc, ReportedOnOffsetMinutes, LocationId));
    }

    // -------------------------------------------------------
    // State transition methods
    // -------------------------------------------------------
    /// <summary>
    /// Opens the report without review: the caller has checked that the agency needs no approval for incidents
    /// (roadmap 1.1). Where it does, the report is opened by <see cref="ApproveReport"/> instead.
    /// </summary>
    /// <param name="lockTimeout">
    /// The agency's lock timeout. Given, the incident is not opened while another user holds a live lock on it: the
    /// page offers Open only to the user editing the report, and opening it under someone else's edit would lose it.
    /// </param>
    public void Open(
        IModificationContext context,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        TimeSpan? lockTimeout = null)
    {
        EnsureNotAwaitingReview("opened");
        EnsureNotBeingEditedByAnother(context, lockTimeout, "opened");
        var wasDraft = Status == RecordStatus.Draft;
        ChangeStatus(RecordStatus.Open, context, lifecyclePolicy);
        if (wasDraft)
        {
            ReviewStatus = ReviewStatuses.NotRequired;
            NoteFirstOpened();
            // Where the agency does not review incident reports there is no submit: opening the draft is the check of the
            // answers the entry page filled in (roadmap 4.13, entry by type, E14 and E23).
            NoteStateAnswersChecked(context.UserId);
        }
    }

    /// <param name="lockTimeout">As for <see cref="Open"/>: not closed while another user holds a live lock on it.</param>
    /// <param name="approvalRequiredNow">
    /// Whether the agency requires approval for incidents now (roadmap 1.1). While it does, a report that still
    /// awaits approval (reopened, returned, amended) can't close; <paramref name="force"/> never skips this. A
    /// report waiting for review never closes.
    /// </param>
    public void Close(
        IModificationContext context,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        bool force = false,
        TimeSpan? lockTimeout = null,
        bool approvalRequiredNow = true)
    {
        EnsureReviewAllowsClose(approvalRequiredNow);
        EnsureNotBeingEditedByAnother(context, lockTimeout, "closed");
        ChangeStatus(RecordStatus.Closed, context, lifecyclePolicy, force);
    }

    private void EnsureNotBeingEditedByAnother(IModificationContext context, TimeSpan? lockTimeout, string done)
    {
        if (lockTimeout is { } timeout &&
            IsLocked &&
            LockedByUserId != context.UserId &&
            !context.CanOverrideLocks &&
            LockExpirationStrategy.IsLockActive(this, timeout, Clock))
        {
            throw new DomainException(
                "record.locked",
                $"This incident is being edited by another user. It can't be {done} until they release it.");
        }
    }
    /// <remarks>Refused while a request to reopen the report waits for a decision (1.1 PR 8): an archived report is final.</remarks>
    public void Archive(
        IModificationContext context,
        ILifecyclePolicy<Incident> lifecyclePolicy)
    {
        EnsureNoPendingReopenRequest("archived");
        ChangeStatus(RecordStatus.Archived, context, lifecyclePolicy);
    }

    // -------------------------------------------------------
    // Behavior methods
    // -------------------------------------------------------

    /// <summary>
    /// Updates all editable details in one call. The incident number must come back as it is: <see cref="CorrectIncidentNumber"/> changes it.
    /// Add new text fields to <see cref="IncidentDetails"/>; the times are the parameters beside it.
    /// </summary>
    /// <param name="agencyTimeZone">
    /// The agency's zone at save time (#134). When Occurred from changes it was entered now, on a screen that shows the
    /// agency's zone, so that zone becomes the incident's. Otherwise the incident keeps its own zone, or takes this one
    /// if it has none yet. Every time's offset is taken in the zone the incident keeps.
    /// </param>
    /// <param name="when">
    /// The end of the occurrence and when it was reported (post-MVP item 2), as UTC instants. Null leaves both as they
    /// are, as a caller written before they existed expects.
    /// </param>
    /// <exception cref="DomainException">The times are out of order (<see cref="EnsureTimesInOrder"/>).</exception>
    public void UpdateDetails(
        IncidentDetails details, DateTime? occurredOn, IModificationContext context, TimeZoneInfo? agencyTimeZone = null,
        IncidentWhen? when = null)
    {
        details.Validate();
        EnsureCanModify(context);

        if (Status != RecordStatus.Draft)
            EnsureUserOwnsLock(context.UserId);
        EnsureNumberUnchanged(details);

        var occurredTo = when is null ? OccurredToUtc : AsUtc(when.OccurredTo);
        var reportedOn = when is null ? ReportedOnUtc : AsUtc(when.ReportedOn);
        EnsureTimesInOrder(occurredOn, occurredTo, reportedOn);

        Description = details.Description;
        CFSNum      = details.CFSNum;
        LocalNum    = details.LocalNum;
        var occurredOnEntered = occurredOn != OccurredOn;
        OccurredOn    = occurredOn;
        OccurredToUtc = occurredTo;
        ReportedOnUtc = reportedOn;
        RecordTimeOffsets(agencyTimeZone, occurredOnEntered);

        AddDomainEvent(new IncidentDetailsUpdatedDomainEvent(
            Id, Details, OccurredOn, LocationId, context.UserId, OccurredOnOffsetMinutes, TimeZoneId, CarriesRecordTime: true,
            OccurredToUtc, OccurredToOffsetMinutes, ReportedOnUtc, ReportedOnOffsetMinutes));
    }

    /// <summary>
    /// The order the times of an incident keep (post-MVP item 2): an end only with a start and not before it, and a report
    /// not before the start. Comparisons are between UTC instants to the minute, as the times are entered: a report whose
    /// time was taken as the minute it was started is not before a start typed with seconds later in that minute. A report
    /// taken while the incident was still going on is allowed (it may end after it was reported).
    /// </summary>
    public static void EnsureTimesInOrder(DateTime? occurredOn, DateTime? occurredTo, DateTime? reportedOn)
    {
        if (occurredTo is { } to)
        {
            if (occurredOn is not { } from)
                throw new DomainException(OccurredToNeedsStartCode, "Enter when it occurred from before when it occurred to.");
            if (Minute(to) < Minute(from))
                throw new DomainException(OccurredToBeforeStartCode, "Occurred to can't be before occurred from.");
        }

        if (reportedOn is { } reported && occurredOn is { } start && Minute(reported) < Minute(start))
            throw new DomainException(ReportedBeforeStartCode, "Reported on can't be before occurred from.");
    }

    public const string OccurredToNeedsStartCode = "incident.occurred-to.needs-start";
    public const string OccurredToBeforeStartCode = "incident.occurred-to.before-start";
    public const string ReportedBeforeStartCode = "incident.reported-on.before-start";

    /// <summary>The UTC instant to the minute, seconds dropped: the order of the incident's times compares these.</summary>
    public static DateTime Minute(DateTime value)
    {
        var utc = Utc(value);
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMinute));
    }

    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? AsUtc(DateTime? value) => value is { } v ? Utc(v) : null;

    /// <summary>
    /// Writes the offset of each of the incident's times (UTC instants) into the #134 column beside it, all in the zone
    /// the record keeps, so every time it shows is read in one zone. The zone moves only when Occurred from is entered or
    /// changed, as before post-MVP item 2: that time was typed on a screen showing the agency's current zone, which becomes
    /// the incident's (see <see cref="RecordTimeZone.ForWrite"/>). The span's end and the report time follow the record's
    /// zone, so a save that enters only them, or nothing, leaves Occurred from's offset (which NIBRS DE 3 and the juvenile
    /// restriction read) as it was.
    /// </summary>
    private void RecordTimeOffsets(TimeZoneInfo? agencyTimeZone, bool occurredOnEntered)
    {
        // Without a zone the offsets and the zone are left empty: the backfill fills the occurrence's on the next start,
        // and readers take the others in the agency's zone until a save with a zone writes them.
        var zone = RecordTimeZone.ForWrite(TimeZoneId, agencyTimeZone, occurredOnEntered, out var recordTimeZoneId);
        TimeZoneId = recordTimeZoneId;
        OccurredOnOffsetMinutes = Offset(OccurredOn);
        OccurredToOffsetMinutes = Offset(OccurredToUtc);
        ReportedOnOffsetMinutes = Offset(ReportedOnUtc);

        short? Offset(DateTime? utc) => zone is null || utc is not { } at ? null : AgencyLocalTime.FromUtc(at, zone).OffsetMinutes;
    }

    /// <summary>
    /// Records that the save changed the report's officers of record (post-MVP item 1), whose rows are kept beside it: the
    /// report gets a new content version, as for its charges, and an audit row saying who was named and taken off.
    /// </summary>
    public void NoteOfficersChanged(string description)
    {
        MarkContentChanged();
        AddDomainEvent(new OfficersOfRecordChangedDomainEvent(RestrictableRecordTypes.Incident, Id, JurisdictionId, AgencyId, description));
    }

    /// <summary>Sets or clears the linked Master Location Index record for this incident.</summary>
    public void SetLocation(Guid? locationId, IModificationContext context)
    {
        EnsureCanModify(context);

        if (Status != RecordStatus.Draft)
            EnsureUserOwnsLock(context.UserId);

        LocationId = locationId;
    }

    // -------------------------------------------------------
    // Delete (issue #122)
    // -------------------------------------------------------

    /// <summary>
    /// Deletes a draft incident. Once an incident is opened it is part of the record and can't
    /// be deleted. Deleting also respects another user's active lock, as editing does, so a
    /// record can't disappear from under someone who is working on it.
    /// </summary>
    public void Delete(IModificationContext context, TimeSpan lockTimeout)
    {
        if (IsDeleted)
            return;

        EnsureNotAwaitingReview("deleted");

        if (Status != RecordStatus.Draft)
        {
            throw new DomainException(
                "incident.delete.not-draft",
                "Only draft incidents can be deleted. Open, closed and archived incidents are part of the record.");
        }

        if (IsLocked &&
            LockedByUserId != context.UserId &&
            !context.CanOverrideLocks &&
            LockExpirationStrategy.IsLockActive(this, lockTimeout, Clock))
        {
            throw new DomainException(
                "record.locked",
                "This incident is being edited by another user. It can't be deleted until they release it.");
        }

        // Don't leave the deleter's own lock behind on the deleted record.
        if (IsLocked && LockedByUserId == context.UserId)
            ReleaseLock(context);

        SoftDelete(context.UserId);
    }

    // -------------------------------------------------------
    // Void (issue #122)
    // -------------------------------------------------------

    /// <summary>
    /// Voids an incident that is already part of the record (Open, Closed or Archived), for
    /// example a duplicate report or one opened for the wrong call. Unlike delete, the record
    /// keeps its number and stays visible, read-only, with the reason, who voided it and when.
    /// Drafts are deleted instead. Voiding respects another user's active lock, as delete does.
    /// </summary>
    public void Void(string reason, IModificationContext context, TimeSpan lockTimeout)
    {
        if (Status == RecordStatus.Voided)
            return;

        if (IsDeleted)
        {
            throw new DomainException(
                "incident.void.deleted",
                "Deleted incidents can't be voided.");
        }

        if (Status == RecordStatus.Draft)
        {
            throw new DomainException(
                "incident.void.draft",
                "Draft incidents aren't part of the record yet. Delete the draft instead of voiding it.");
        }

        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (trimmedReason.Length == 0)
        {
            throw new DomainException(
                "incident.void.reason-required",
                "A reason is required to void an incident.");
        }

        if (trimmedReason.Length > VoidReasonMaxLength)
        {
            throw new DomainException(
                "incident.void.reason-too-long",
                $"The void reason can't be longer than {VoidReasonMaxLength} characters.");
        }

        if (IsLocked &&
            LockedByUserId != context.UserId &&
            !context.CanOverrideLocks &&
            LockExpirationStrategy.IsLockActive(this, lockTimeout, Clock))
        {
            throw new DomainException(
                "record.locked",
                "This incident is being edited by another user. It can't be voided until they release it.");
        }

        // A voided incident can't be locked, so no lock may outlive the void: not the voider's
        // own, an expired one, or one a supervisor is overriding.
        if (IsLocked)
        {
            LockedByUserId = null;
            LockedAtUtc    = null;
            AddDomainEvent(new LockReleasedDomainEvent<Incident>(Id, context.UserId));
        }
        // The amendment the report was edited under ends with its lock (1.1 PR 3).
        EndOpenAmendments(Clock.UtcNow);

        // Voiding is a supervisory act, so it ends a pending review rather than waiting for one (1.1), and a request to
        // reopen the report too (1.1 PR 8).
        WithdrawPendingOnVoid(context);
        WithdrawPendingReopenRequestOnVoid(context);

        var previousStatus = Status;

        Status         = RecordStatus.Voided;
        VoidReason     = trimmedReason;
        VoidedAtUtc    = Clock.UtcNow;
        VoidedByUserId = context.UserId;
        OnStatusChanged(Status);

        AddDomainEvent(new IncidentVoidedDomainEvent(Id, context.UserId, trimmedReason, previousStatus));
    }

    // -------------------------------------------------------
    // Reopen (issue #123)
    // -------------------------------------------------------

    /// <summary>
    /// Returns a closed incident to Open, for example when a report was closed with a mistake
    /// or new information has to go into the report itself rather than a supplement. A reason
    /// is required and kept, with who reopened it and when, and the audit trail records every
    /// reopen. Archived incidents are final and are not reopened. Like voiding, reopening
    /// respects another user's active lock.
    /// </summary>
    /// <param name="approvalRequired">
    /// Whether the agency requires approval for incidents now (roadmap 1.1). The reopened report then needs
    /// re-approval before it closes again (<see cref="ReviewStatuses.Reopened"/>); otherwise it behaves as before
    /// review existed. Either way its own narratives can be changed again.
    /// </param>
    /// <remarks>A request to reopen the report still waiting for a decision (1.1 PR 8) ends with the reopen: approved,
    /// or withdrawn where its own requester reopens it.</remarks>
    public void Reopen(string reason, IModificationContext context, TimeSpan lockTimeout, bool approvalRequired = false)
        => Reopen(reason, context, lockTimeout, approvalRequired, approving: null);

    /// <param name="approving">The request being approved (<see cref="ApproveReopenRequest"/>), whose reason this is.</param>
    private void Reopen(string reason, IModificationContext context, TimeSpan lockTimeout, bool approvalRequired, IncidentReopenRequest? approving)
    {
        EnsureReopenable();

        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (trimmedReason.Length == 0)
        {
            throw new DomainException(
                "incident.reopen.reason-required",
                "A reason is required to reopen an incident.");
        }

        if (trimmedReason.Length > ReopenReasonMaxLength)
        {
            throw new DomainException(
                "incident.reopen.reason-too-long",
                $"The reopen reason can't be longer than {ReopenReasonMaxLength} characters.");
        }

        if (IsLocked &&
            LockedByUserId != context.UserId &&
            !context.CanOverrideLocks &&
            LockExpirationStrategy.IsLockActive(this, lockTimeout, Clock))
        {
            throw new DomainException(
                "record.locked",
                "This incident is being edited by another user. It can't be reopened until they release it.");
        }

        var previousStatus = Status;

        Status           = RecordStatus.Open;
        ReviewStatus     = approvalRequired ? ReviewStatuses.Reopened : ReviewStatuses.NotRequired;
        ReopenReason     = trimmedReason;
        ReopenedAtUtc    = Clock.UtcNow;
        ReopenedByUserId = context.UserId;
        OnStatusChanged(Status);

        AddDomainEvent(new LifecycleStatusChangedDomainEvent<Incident>(
            aggregateId: Id,
            previousStatus: previousStatus,
            newStatus: RecordStatus.Open,
            changedByUserId: context.UserId,
            isForced: false));
        AddDomainEvent(new IncidentReopenedDomainEvent(Id, context.UserId, trimmedReason));
        EndPendingReopenRequestOnReopen(context, approving);
    }

    // -------------------------------------------------------
    // Soft delete overrides
    // -------------------------------------------------------
    public override void SoftDelete(Guid userId)
    {
        base.SoftDelete(userId);
        // The delete clears the lock, so the amendment it was held under ends too (1.1 PR 3).
        EndOpenAmendments(Clock.UtcNow);
        AddDomainEvent(new IncidentSoftDeletedDomainEvent(Id, userId));
    }

    public override void Restore(Guid userId)
    {
        base.Restore(userId);
        AddDomainEvent(new IncidentRestoredDomainEvent(Id, userId));
    }

    // -------------------------------------------------------
    // Authorization and locking strategies
    // -------------------------------------------------------
    private static readonly IncidentAuthorizationPolicy _authorizationPolicy
        = new();
    protected override IAuthorizationPolicy<Incident> AuthorizationPolicy
        => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<Incident> _lockExpirationStrategy
        = new();
    protected override ILockExpirationStrategy<Incident> LockExpirationStrategy
        => _lockExpirationStrategy;

    private static readonly SystemClock _clock
        = new();
    protected override IClock Clock
        => _clock;

    // -------------------------------------------------------
    // Locking Overrides to enforce additional rules if needed
    // -------------------------------------------------------
    protected override void EnsureCanModify(IModificationContext context)
    {
        base.EnsureCanModify(context);
    }

    protected override void EnsureCanLock(IModificationContext context)
    {
        base.EnsureCanLock(context);
    }


}
