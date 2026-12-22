using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities
{
    public sealed partial class Arrest : LockableAggregateRoot<Arrest>, IMultiTenant, IUnitOwned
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
                throw new DomainException("record.archived", "An archived arrest cannot be moved to another unit.");
            EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Arrest {RecordNumber}");

            var previous = OwningUnitId;
            OwningUnitId = unitId;
            AddDomainEvent(new RecordOwningUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, InvolvementOwnerTypes.Arrest, RecordNumber, previous, unitId, unitName, previousUnitName));
        }
        public Guid? NameId { get; private set; }
        /// <summary>When the arrest was made, as the wall-clock time in the arrest's own zone (<see cref="TimeZoneId"/>). Kept beside the #134 columns until step 5 drops it; readers use <see cref="ArrestedAtUtc"/> and its offset, which name the same time.</summary>
        public DateTime ArrestedAt { get; private set; }

        /// <summary>
        /// <see cref="ArrestedAt"/> as a UTC instant, read in <see cref="TimeZoneId"/> (#134, option A). Written
        /// beside <see cref="ArrestedAt"/>; readers use this since #134 step 4. Null until backfilled.
        /// </summary>
        public DateTime? ArrestedAtUtc { get; private set; }

        /// <summary>UTC offset in minutes at <see cref="ArrestedAtUtc"/> in <see cref="TimeZoneId"/> (-300 for CDT).</summary>
        public short? ArrestedAtOffsetMinutes { get; private set; }

        /// <summary>
        /// IANA id of the zone the arrest was entered in. The record keeps it when the agency's
        /// <c>TimeZoneId</c> setting changes later (#196, question 2). Null until backfilled.
        /// </summary>
        public string? TimeZoneId { get; private set; }

        /// <summary>
        /// No time of day was entered for <see cref="ArrestedAt"/>, which then holds midnight (see
        /// <see cref="RecordTimeZone.IsTimeNotEntered"/>). NIBRS and the custody clocks must not read it as 00:00.
        /// </summary>
        public bool ArrestedAtTimeUnknown { get; private set; }

        public bool IsFinalized { get; private set; }

        /// <summary>
        /// When the arrest was last closed (roadmap 1.11, PR 4b): what its evidence's retention counts from
        /// (<see cref="ReportClosing.TimeAfter"/>). Null while it is neither closed nor archived.
        /// </summary>
        public DateTime? ClosedAtUtc { get; private set; }

        protected override void OnStatusChanged(RecordStatus newStatus) => ClosedAtUtc = ReportClosing.TimeAfter(ClosedAtUtc, newStatus, Clock);

        /// <summary>DB-generated auto-increment number. Use this in URLs and display; the GUID is for internal identity.</summary>
        public long RecordNumber { get; private set; }

        /// <summary>Agency-formatted arrest number, e.g. "AR-2026-000001". Auto-generated on create.</summary>
        public string ArrestNum { get; private set; } = string.Empty;

        /// <summary>Optional reference to the agency-configured ArrestType picklist item.</summary>
        public Guid? ArrestTypeId { get; private set; }

        /// <summary>Optional reference to the primary incident this arrest belongs to.</summary>
        public Guid? PrimaryIncidentId { get; private set; }

        /// <summary>Optional reference to a Master Location Index record for the arrest location.</summary>
        public Guid? LocationId { get; private set; }

        private static readonly ArrestAuthorizationPolicy _authorizationPolicy
            = new();
        protected override IAuthorizationPolicy<Arrest> AuthorizationPolicy
            => _authorizationPolicy;

        private static readonly TimeoutLockExpirationStrategy<Arrest> _lockExpirationStrategy
            = new();
        protected override ILockExpirationStrategy<Arrest> LockExpirationStrategy
            => _lockExpirationStrategy;

        private static readonly SystemClock _clock
            = new();
        protected override IClock Clock
            => _clock;

        // -------------------------------
        // Constructor
        // -------------------------------
        private Arrest() { } // EF Core materialization — must NOT raise domain events

        /// <param name="agencyTimeZone">
        /// The agency's zone at save time, which the arrest keeps as its own (#134). Without it the UTC columns
        /// stay empty until the startup backfill fills them.
        /// </param>
        /// <param name="arrestTypeId">The arrest type given with the create (1.25 PR 8), if any.</param>
        public Arrest(Guid jurisdictionId, Guid agencyId, Guid? nameId, DateTime arrestedAt, string arrestNum, Guid? primaryIncidentId, TimeZoneInfo? agencyTimeZone = null,
            Guid? arrestTypeId = null)
            : this(jurisdictionId, agencyId, nameId, arrestedAt, arrestNum, primaryIncidentId, agencyTimeZone, enteredTime: null, timeUnknown: null, arrestTypeId)
        {
        }

        /// <summary>
        /// An arrest whose time the entry screen has already read (#134 step 4): <paramref name="arrestedAt"/> holds the
        /// instant, its offset and the zone it was entered in, with any ambiguous or nonexistent wall-clock time settled
        /// under the agency's policy. <paramref name="timeUnknown"/> records that the officer entered a date with no
        /// time of day, which is then midnight in the zone. <paramref name="arrestTypeId"/> is the arrest type given with
        /// the create (1.25 PR 8), if any, recorded on the created event so the change trail shows it.
        /// </summary>
        public Arrest(Guid jurisdictionId, Guid agencyId, Guid? nameId, AgencyLocalTime arrestedAt, bool timeUnknown, string arrestNum, Guid? primaryIncidentId,
            Guid? arrestTypeId = null)
            : this(jurisdictionId, agencyId, nameId, arrestedAt.Local, arrestNum, primaryIncidentId, agencyTimeZone: null, enteredTime: arrestedAt, timeUnknown: timeUnknown, arrestTypeId)
        {
        }

        private Arrest(Guid jurisdictionId, Guid agencyId, Guid? nameId, DateTime arrestedAt, string arrestNum, Guid? primaryIncidentId,
            TimeZoneInfo? agencyTimeZone, AgencyLocalTime? enteredTime, bool? timeUnknown, Guid? arrestTypeId)
        {
            Id = Guid.NewGuid();
            JurisdictionId = jurisdictionId;
            AgencyId = agencyId;
            NameId = nameId;
            ArrestedAt = arrestedAt;
            ArrestNum  = arrestNum;
            PrimaryIncidentId = primaryIncidentId;
            ArrestTypeId = arrestTypeId;

            Status = RecordStatus.Draft;
            RecordArrestTime(agencyTimeZone, timeEntered: true, enteredTime, timeUnknown);

            AddDomainEvent(new ArrestCreatedDomainEvent(
                Id, JurisdictionId, NameId, ArrestedAt, ArrestNum, PrimaryIncidentId,
                ArrestedAtUtc, ArrestedAtOffsetMinutes, TimeZoneId, ArrestedAtTimeUnknown, ArrestTypeId));
        }

        // ----------------------------------------------------
        // Domain Behavior
        // ----------------------------------------------------
        /// <summary>
        /// Opens the arrest without review: the caller has checked that the agency does not review arrest reports now
        /// (roadmap 1.1 PR 7). Where it does, the arrest is opened by <see cref="ApproveReport"/> instead. Never while a
        /// review is pending.
        /// </summary>
        public void Open(
            IModificationContext context,
            ILifecyclePolicy<Arrest> lifecyclePolicy)
        {
            EnsureNotAwaitingReview("opened");
            var wasDraft = Status == RecordStatus.Draft;
            ChangeStatus(RecordStatus.Open, context, lifecyclePolicy);
            if (wasDraft)
                ReviewStatus = ReviewStatuses.NotRequired;
        }

        /// <param name="approvalRequiredNow">
        /// Whether the agency reviews arrest reports now (roadmap 1.1 PR 7). While it does, an open arrest that still
        /// awaits approval (returned, or changed after approval where re-approval is required) can't close;
        /// <paramref name="force"/> never skips this. An arrest waiting for review never closes.
        /// </param>
        public void Close(
            IModificationContext context,
            ILifecyclePolicy<Arrest> lifecyclePolicy,
            bool force = false,
            bool approvalRequiredNow = false)
        {
            EnsureReviewAllows(approvalRequiredNow, "closed");
            ChangeStatus(RecordStatus.Closed, context, lifecyclePolicy, force);
        }
        /// <summary>
        /// Archives the arrest, once it is final (1.25 PR 6). An archived arrest cannot be finalized, and an incident
        /// closes only once its arrests are final, so archiving one that is not would leave its incidents unable to close.
        /// </summary>
        public void Archive(
            IModificationContext context,
            ILifecyclePolicy<Arrest> lifecyclePolicy)
        {
            if (!IsFinalized)
                throw new DomainException(
                    ArchiveNotFinalCode,
                    "Finalize the arrest before archiving it. Its incidents can close only once it is final, and an archived arrest can't be finalized.");

            ChangeStatus(RecordStatus.Archived, context, lifecyclePolicy);
        }

        /// <summary>The refusal of <see cref="Archive"/> for an arrest that is not final.</summary>
        public const string ArchiveNotFinalCode = "arrest.archive.not-final";

        /// <summary>
        /// Makes the arrest final, and records it with <see cref="ArrestFinalizedDomainEvent"/> (roadmap 1.4 PR 4c). An
        /// arrest that is already final stays so, and raises nothing: nothing changed.
        /// <para>
        /// Finalizing is the officer's statement that the arrest record is complete, so its incidents may close; approval
        /// (roadmap 1.1 PR 7) is a supervisor's that it is right. Where the agency reviews arrest reports
        /// (<paramref name="approvalRequiredNow"/>), an open arrest is finalized only once approved, as it is closed; one
        /// waiting for review never is. Approval does not finalize it.
        /// </para>
        /// </summary>
        public void Finalize(bool approvalRequiredNow = false)
        {
            if (IsFinalized)
                return;

            EnsureReviewAllows(approvalRequiredNow, "finalized");

            IsFinalized = true;
            AddDomainEvent(new ArrestFinalizedDomainEvent(Id, JurisdictionId, AgencyId));
        }

        /// <param name="agencyTimeZone">
        /// The agency's zone at save time. When <paramref name="arrestedAt"/> changes it was entered now, on a
        /// screen that shows the agency's zone, so it is read in that zone, which becomes the arrest's. When it
        /// does not change the arrest keeps its own zone, or takes this one if it has none yet.
        /// </param>
        /// <param name="enteredTime">
        /// The arrest time as the entry screen read it, when it was entered or changed in this save (#134 step 4). It
        /// replaces <paramref name="arrestedAt"/> and becomes the arrest's instant, offset and zone, and the arrest's
        /// time is then known. Null when the time was not entered: the arrest keeps its own.
        /// </param>
        /// <param name="timeUnknown">
        /// Whether only a date is known (1.25 PR 8), as on create: true keeps the arrest date-only when its date is
        /// corrected, false records the time of day as known. Null, for a caller that does not say, keeps the rules of
        /// <see cref="RecordArrestTime"/>: a time just entered is known, an unchanged one keeps its flag.
        /// </param>
        public void UpdateDetails(Guid? nameId, DateTime arrestedAt, Guid? arrestTypeId, string arrestNum, Guid? primaryIncidentId, IModificationContext context, TimeZoneInfo? agencyTimeZone = null, AgencyLocalTime? enteredTime = null, bool? timeUnknown = null)
        {
            // As for incidents and citations: past Draft, only the lock holder saves. Without this a
            // user whose lock was taken over (#127) would silently overwrite the new holder's work.
            EnsureCanModify(context);

            if (Status != RecordStatus.Draft)
                EnsureUserOwnsLock(context.UserId);

            if (enteredTime is { } entered)
                arrestedAt = entered.Local;

            var timeEntered = enteredTime is not null || !RecordTimeZone.IsSameWallClock(arrestedAt, ArrestedAt, ArrestedAtUtc, ArrestedAtOffsetMinutes);
            NameId       = nameId;
            ArrestedAt   = arrestedAt;
            ArrestTypeId = arrestTypeId;
            ArrestNum    = arrestNum;
            PrimaryIncidentId = primaryIncidentId;
            RecordArrestTime(agencyTimeZone, timeEntered, enteredTime, timeUnknown: enteredTime is null ? timeUnknown : timeUnknown ?? false);

            AddDomainEvent(new ArrestDetailsUpdatedDomainEvent(
                Id,
                NameId,
                ArrestedAt,
                ArrestTypeId,
                ArrestNum,
                PrimaryIncidentId,
                LocationId,
                context.UserId,
                ArrestedAtUtc,
                ArrestedAtOffsetMinutes,
                TimeZoneId,
                ArrestedAtTimeUnknown,
                CarriesRecordTime: true));
        }

        /// <summary>
        /// Writes <see cref="ArrestedAt"/> into the #134 columns beside it: the instant, its offset and the zone.
        /// A time just entered (<paramref name="timeEntered"/>) is read in the agency's zone, which the entry
        /// screen showed, and that zone becomes the arrest's (see <see cref="RecordTimeZone.ForWrite"/>); an
        /// unchanged time keeps its instant and offset, or is read in the arrest's own zone when it has none yet. A time in the repeated fall-back hour is read as
        /// standard time and one in the spring-forward gap is moved forward, as the existing readers of
        /// <see cref="ArrestedAt"/> do, so both columns name the same instant.
        /// </summary>
        /// <param name="enteredTime">A time the entry screen already read: it is stored as it is.</param>
        /// <param name="timeUnknown">
        /// Whether the officer said the time of day is unknown. Null for a caller that does not say: a time just
        /// entered at exactly midnight is then taken as unknown (<see cref="RecordTimeZone.IsTimeNotEntered"/>), and
        /// an unchanged time keeps its flag.
        /// </param>
        private void RecordArrestTime(TimeZoneInfo? agencyTimeZone, bool timeEntered, AgencyLocalTime? enteredTime = null, bool? timeUnknown = null)
        {
            if (enteredTime is { } entered)
            {
                ArrestedAt = entered.Local;
                ArrestedAtUtc = entered.Utc;
                ArrestedAtOffsetMinutes = entered.OffsetMinutes;
                TimeZoneId = entered.TimeZoneId;
                ArrestedAtTimeUnknown = timeUnknown ?? false;
                return;
            }

            ArrestedAtTimeUnknown = timeUnknown
                ?? (timeEntered ? RecordTimeZone.IsTimeNotEntered(ArrestedAt) : ArrestedAtTimeUnknown);

            // An unchanged time keeps the instant and offset it has: reading its wall-clock time again would take the
            // standard-time reading of a repeated hour and undo the occurrence the user chose.
            if (!timeEntered && ArrestedAtUtc is not null && ArrestedAtOffsetMinutes is not null)
                return;

            var zone = RecordTimeZone.ForWrite(TimeZoneId, agencyTimeZone, timeEntered, out var recordTimeZoneId);
            TimeZoneId = recordTimeZoneId;
            if (zone is null)
            {
                // No zone to read the wall-clock time in: the backfill fills the instant on the next start.
                ArrestedAtUtc = null;
                ArrestedAtOffsetMinutes = null;
                return;
            }

            var time = AgencyLocalTime.FromLocal(ArrestedAt, zone);
            TimeZoneId ??= time.TimeZoneId;
            ArrestedAtUtc = time.Utc;
            ArrestedAtOffsetMinutes = time.OffsetMinutes;
        }

        /// <summary>
        /// Moves the arrest's link to the Master Name Index from one name to another (a merge, an
        /// unmerge or a relink of a wrongly chosen person). The arrest's snapshot of the person as
        /// arrested is not changed, and the record's lifecycle does not block it, but a record
        /// someone else has open for editing is refused.
        /// </summary>
        public void MoveNameLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId, TimeSpan lockTimeout)
        {
            NameLinkRules.EnsureMove(NameId, fromNameId, toNameId, "arrest");
            EnsureNotLockedByAnother(userId, lockTimeout, $"Arrest {ArrestNum}");

            NameId = toNameId;
            AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.Arrest, Id, fromNameId, toNameId, mergeId, reason, userId));
        }

        /// <summary>
        /// Records that the save changed the arrest's officers of record (post-MVP item 1, PR 2), whose rows are kept beside
        /// it: the arrest gets a new content version, as for its charges, and an audit row saying who was named and taken off.
        /// </summary>
        public void NoteOfficersChanged(string description)
        {
            MarkContentChanged();
            AddDomainEvent(new OfficersOfRecordChangedDomainEvent(RestrictableRecordTypes.Arrest, Id, JurisdictionId, AgencyId, description));
        }

        /// <summary>Sets or clears the linked Master Location Index record for this arrest.</summary>
        public void SetLocation(Guid? locationId, IModificationContext context)
        {
            LocationId = locationId;
        }


        // -------------------------------------------------------
        // NIBRS arrestee (roadmap 1.2): DE 43, 45 to 52 as at the arrest
        // -------------------------------------------------------

        /// <summary>NIBRS DE 43 (O, S, T, or X for another agency's arrest). See <see cref="NibrsArresteeDetails"/>.</summary>
        public string? NibrsTypeOfArrest { get; private set; }

        /// <summary>NIBRS DE 45, the most serious offense the person was arrested for.</summary>
        public string? NibrsArrestOffenseCode { get; private set; }

        /// <summary>NIBRS DE 46 as stored ("12,13A").</summary>
        public string? NibrsArmedWith { get; private set; }

        public string? NibrsAge { get; private set; }
        public string? NibrsSex { get; private set; }
        public string? NibrsRace { get; private set; }
        public string? NibrsEthnicity { get; private set; }
        public string? NibrsResidentStatus { get; private set; }
        public string? NibrsJuvenileDisposition { get; private set; }

        /// <summary>The NIBRS arrestee fields as one value.</summary>
        public NibrsArresteeDetails NibrsArrestee => new()
        {
            TypeOfArrest = NibrsTypeOfArrest,
            ArrestOffenseCode = NibrsArrestOffenseCode,
            ArmedWith = NibrsArresteeDetails.ParseArmedWith(NibrsArmedWith),
            Age = NibrsAge,
            Sex = NibrsSex,
            Race = NibrsRace,
            Ethnicity = NibrsEthnicity,
            ResidentStatus = NibrsResidentStatus,
            JuvenileDisposition = NibrsJuvenileDisposition,
        };

        /// <summary>
        /// Whether the arrest came from a motor vehicle stop (roadmap 1.17, amendment A4), asked where the state has stop data
        /// recorded; null while nobody answered, as on every arrest made before it was asked. It says that a stop's data is due,
        /// and is no part of the printed arrest.
        /// </summary>
        public bool? FromMotorVehicleStop { get; private set; }

        /// <summary>
        /// Answers <see cref="FromMotorVehicleStop"/>, under the arrest's own edit rules. An answer can be corrected, not taken back.
        /// </summary>
        /// <returns>False when the arrest already says so.</returns>
        public bool AnswerFromMotorVehicleStop(bool answer, IModificationContext context)
        {
            EnsureCanModify(context);
            if (Status != RecordStatus.Draft)
                EnsureUserOwnsLock(context.UserId);
            if (FromMotorVehicleStop == answer)
                return false;

            var previous = FromMotorVehicleStop;
            FromMotorVehicleStop = answer;
            AddDomainEvent(new ArrestMotorVehicleStopAnsweredDomainEvent(Id, answer, previous, context.UserId));
            return true;
        }

        /// <summary>
        /// The arrest's edit rules for its photos (1.25 PR 12b): its NIBRS data's (<see cref="EnsureCanChangeNibrs"/>).
        /// The arrest page offers upload, primary and remove only while the user edits the arrest.
        /// </summary>
        public void EnsureCanChangePhotos(IModificationContext context) => EnsureCanChangeNibrs(context);

        /// <summary>
        /// The arrest's edit rules for its attachments (roadmap 1.8, D6), as for its photos: free on a draft no one else holds,
        /// the editor's lock afterwards. Whether a closed, archived, void or deleted arrest takes any is the caller's to refuse
        /// first: none does, whatever the editor may override.
        /// </summary>
        public void EnsureCanChangeAttachments(IModificationContext context) => EnsureCanChangeNibrs(context);

        /// <summary>
        /// The arrest's edit rules for its NIBRS data, which includes whether each incident link reports
        /// it as the arrestee: free on a draft, the editor's lock afterwards, a supervisor's override
        /// once closed.
        /// </summary>
        public void EnsureCanChangeNibrs(IModificationContext context)
        {
            EnsureCanModify(context);

            if (Status != RecordStatus.Draft)
                EnsureUserOwnsLock(context.UserId);
        }

        /// <summary>
        /// Changes the NIBRS arrestee fields, under the arrest's own edit rules: free on a draft, the
        /// editor's lock afterwards, a supervisor's override once closed. Refuses only what the FBI could
        /// never accept (<see cref="NibrsArresteeDetails.Normalized"/>); blanks are the check's to report.
        /// </summary>
        public void UpdateNibrsArrestee(NibrsArresteeDetails details, IModificationContext context)
        {
            EnsureCanChangeNibrs(context);

            var before = NibrsArrestee;
            var normalized = details.Normalized(allowTypeOfArrest: true);
            NibrsTypeOfArrest = normalized.TypeOfArrest;
            NibrsArrestOffenseCode = normalized.ArrestOffenseCode;
            NibrsArmedWith = normalized.ArmedWith.Count == 0 ? null : normalized.ArmedWithText;
            NibrsAge = normalized.Age;
            NibrsSex = normalized.Sex;
            NibrsRace = normalized.Race;
            NibrsEthnicity = normalized.Ethnicity;
            NibrsResidentStatus = normalized.ResidentStatus;
            NibrsJuvenileDisposition = normalized.JuvenileDisposition;

            var changed = NibrsArresteeDetails.ChangedElements(before, NibrsArrestee);
            if (changed.Count > 0)
                AddDomainEvent(new ArrestNibrsArresteeUpdatedDomainEvent(Id, changed, context.UserId));
        }

        /// <summary>
        /// The arrestee fields' columns: saved by their own command (the NIBRS section), or refilled by the page's
        /// save along with the change that prompted it, so on their own they do not move the arrest's content
        /// version (1.25 PR 5), as for the incident's administrative segment.
        /// </summary>
        private static readonly HashSet<string> NibrsArresteeColumns =
        [
            nameof(NibrsTypeOfArrest), nameof(NibrsArrestOffenseCode), nameof(NibrsArmedWith), nameof(NibrsAge), nameof(NibrsSex),
            nameof(NibrsRace), nameof(NibrsEthnicity), nameof(NibrsResidentStatus), nameof(NibrsJuvenileDisposition),
        ];

        /// <summary>
        /// The review columns (roadmap 1.1 PR 7): a review step, or a change after approval sending the arrest back
        /// (Amended), says nothing new about the arrest, so it does not move the content version a page edit was opened
        /// on. A narrative added while the arrest is being edited would otherwise refuse the editor's own save.
        /// </summary>
        private static readonly HashSet<string> ReviewColumns =
        [
            nameof(ReviewStatus), nameof(ApprovedAtUtc), nameof(ApprovedByUserId), nameof(ApprovalWasSelf),
        ];

        /// <inheritdoc />
        public override bool IsSavedSeparately(string column) => NibrsArresteeColumns.Contains(column) || ReviewColumns.Contains(column);

        // -------------------------------------------------------
        // Soft delete overrides
        // -------------------------------------------------------
        /// <summary>The delete's refusal past Draft, as an incident's (<c>incident.delete.not-draft</c>).</summary>
        public const string DeleteNotDraftCode = "arrest.delete.not-draft";

        /// <summary>
        /// Deletes a draft arrest (the owner's rule of 26 Nov 2026, 1.25 PR 8). Once opened, an arrest is part of the
        /// record, as an incident is (and an issued citation, with the citations slice), so it is never deleted: fixed,
        /// not an agency setting. Never
        /// under another user's live lock either, as the page offers the delete only to the user editing the arrest. A
        /// restore is not restricted, so an arrest deleted before the rule can still be brought back.
        /// </summary>
        public void Delete(Guid userId, TimeSpan lockTimeout)
        {
            if (IsDeleted)
                return;

            // Withdrawn first (roadmap 1.1 PR 7), so a restored draft is never waiting for review.
            EnsureNotAwaitingReview("deleted");

            if (Status != RecordStatus.Draft)
                throw new DomainException(
                    DeleteNotDraftCode,
                    "Only a draft arrest can be deleted. An opened arrest is part of the record.");

            if (IsLockedByAnother(userId, lockTimeout))
                throw new DomainException(
                    "record.locked",
                    "This arrest is being edited by another user. It can't be deleted until they release it.");

            SoftDelete(userId);
        }

        public override void SoftDelete(Guid userId)
        {
            base.SoftDelete(userId);
            // The delete clears the lock, so the amendment it was held under ends too (#501).
            EndOpenAmendments(Clock.UtcNow);
            AddDomainEvent(new ArrestSoftDeletedDomainEvent(Id, userId));
        }

        public override void Restore(Guid userId)
        {
            base.Restore(userId);
            AddDomainEvent(new ArrestRestoredDomainEvent(Id, userId));
        }

    }


}
