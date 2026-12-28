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
    public sealed class Citation : LockableAggregateRoot<Citation>, IMultiTenant, IUnitOwned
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
                throw new DomainException("record.archived", "An archived citation cannot be moved to another unit.");
            EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Citation {RecordNumber}");

            var previous = OwningUnitId;
            OwningUnitId = unitId;
            AddDomainEvent(new RecordOwningUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, InvolvementOwnerTypes.Citation, RecordNumber, previous, unitId, unitName, previousUnitName));
        }
        public string Description { get; private set; }
        public bool IsFinalized { get; private set; }

        /// <summary>
        /// When the citation was last closed (roadmap 1.11, PR 4b): what its evidence's retention counts from
        /// (<see cref="ReportClosing.TimeAfter"/>). Null while it is neither closed nor archived.
        /// </summary>
        public DateTime? ClosedAtUtc { get; private set; }

        protected override void OnStatusChanged(RecordStatus newStatus) => ClosedAtUtc = ReportClosing.TimeAfter(ClosedAtUtc, newStatus, Clock);

        /// <summary>When the citation was issued, as the wall-clock time in the citation's own zone (<see cref="TimeZoneId"/>). Kept beside the #134 columns until step 5 drops it; readers use <see cref="IssuedAtUtc"/> and its offset, which name the same time.</summary>
        public DateTime IssueDate { get; private set; }

        /// <summary>
        /// <see cref="IssueDate"/> as a UTC instant, read in <see cref="TimeZoneId"/> (#134, option A). Written
        /// beside <see cref="IssueDate"/>; readers use this since #134 step 4. Null until backfilled.
        /// </summary>
        public DateTime? IssuedAtUtc { get; private set; }

        /// <summary>UTC offset in minutes at <see cref="IssuedAtUtc"/> in <see cref="TimeZoneId"/> (-300 for CDT).</summary>
        public short? IssuedAtOffsetMinutes { get; private set; }

        /// <summary>
        /// IANA id of the zone the citation was entered in. The record keeps it when the agency's
        /// <c>TimeZoneId</c> setting changes later (#196, question 2). Null until backfilled.
        /// </summary>
        public string? TimeZoneId { get; private set; }

        /// <summary>
        /// IANA id of the zone the court appearance (<c>CitationOffenseDetails.CourtAppearanceDateTime</c>) is in.
        /// A future appointment is kept as wall-clock time plus this zone, because the court sets the wall-clock
        /// time (#196, question 1). It starts as the citation's own zone. When the court date or time is entered
        /// or changed it becomes the zone the screen labelled it with (the entry zone passed to
        /// <see cref="UpdateDetails"/>); otherwise it is kept, even when the issue time is re-entered in another zone.
        /// </summary>
        public string? CourtAppearanceTimeZoneId { get; private set; }

        /// <summary>
        /// No time of day was entered for <see cref="IssueDate"/>, which then holds midnight (see
        /// <see cref="RecordTimeZone.IsTimeNotEntered"/>).
        /// </summary>
        public bool IssuedAtTimeUnknown { get; private set; }

        /// <summary>DB-generated auto-increment number. Use this in URLs and display; the GUID is for internal identity.</summary>
        public long RecordNumber { get; private set; }

        /// <summary>Agency-formatted citation number, e.g. "CT-2026-000001". Auto-generated on create.</summary>
        public string CitationNum { get; private set; } = string.Empty;

        /// <summary>Optional reference to the agency-configured Court picklist item.</summary>
        public Guid? CourtId { get; private set; }

        /// <summary>Optional reference to the defendant's Master Name Index record.</summary>
        public Guid? DefendantNameId { get; private set; }

        /// <summary>Optional reference to a Master Location Index record for the citation location.</summary>
        public Guid? LocationId { get; private set; }

        private static readonly CitationAuthorizationPolicy _authorizationPolicy = new();
        protected override IAuthorizationPolicy<Citation> AuthorizationPolicy => _authorizationPolicy;

        private static readonly TimeoutLockExpirationStrategy<Citation> _lockExpirationStrategy = new();
        protected override ILockExpirationStrategy<Citation> LockExpirationStrategy => _lockExpirationStrategy;

        private static readonly SystemClock _clock = new();
        protected override IClock Clock => _clock;

        public bool IsIssued { get; private set; }

        private Citation() { } // EF

        /// <param name="agencyTimeZone">
        /// The agency's zone at save time, which the citation keeps as its own (#134). Without it the UTC columns
        /// stay empty until the startup backfill fills them.
        /// </param>
        public Citation(Guid jurisdictionId, Guid agencyId, string description, DateTime issueDate, string citationNum, TimeZoneInfo? agencyTimeZone = null)
            : this(jurisdictionId, agencyId, description, issueDate, citationNum, agencyTimeZone, enteredTime: null, timeUnknown: null)
        {
        }

        /// <summary>
        /// A citation whose issue time the entry screen has already read (#134 step 4): <paramref name="issuedAt"/> holds
        /// the instant, its offset and the zone it was entered in, with any ambiguous or nonexistent wall-clock time
        /// settled under the agency's policy. <paramref name="timeUnknown"/> records that only a date was entered.
        /// </summary>
        public Citation(Guid jurisdictionId, Guid agencyId, string description, AgencyLocalTime issuedAt, bool timeUnknown, string citationNum)
            : this(jurisdictionId, agencyId, description, issuedAt.Local, citationNum, agencyTimeZone: null, enteredTime: issuedAt, timeUnknown: timeUnknown)
        {
        }

        private Citation(Guid jurisdictionId, Guid agencyId, string description, DateTime issueDate, string citationNum,
            TimeZoneInfo? agencyTimeZone, AgencyLocalTime? enteredTime, bool? timeUnknown)
        {
            Id = Guid.NewGuid();
            JurisdictionId = jurisdictionId;
            AgencyId = agencyId;
            Description = description;
            IssueDate = issueDate;
            CitationNum = citationNum;
            Status = RecordStatus.Draft;

            RecordIssueTime(agencyTimeZone, timeEntered: true, enteredTime, timeUnknown);

            AddDomainEvent(new CitationCreatedDomainEvent(
                Id, JurisdictionId, Description, IssueDate, CitationNum,
                IssuedAtUtc, IssuedAtOffsetMinutes, TimeZoneId, CourtAppearanceTimeZoneId, IssuedAtTimeUnknown));
        }

        public void Open(
            IModificationContext context,
            ILifecyclePolicy<Citation> lifecyclePolicy)
            => ChangeStatus(RecordStatus.Open, context, lifecyclePolicy);

        public void Close(
            IModificationContext context,
            ILifecyclePolicy<Citation> lifecyclePolicy,
            bool force = false)
            => ChangeStatus(RecordStatus.Closed, context, lifecyclePolicy, force);

        public void Archive(
            IModificationContext context,
            ILifecyclePolicy<Citation> lifecyclePolicy)
            => ChangeStatus(RecordStatus.Archived, context, lifecyclePolicy);

        /// <summary>
        /// What keeps this citation from being issued under the agency's <paramref name="policy"/>;
        /// empty when it can be issued. <paramref name="facts"/> describes the rows beside the
        /// aggregate (defendant snapshot, offense details, officer, vehicle).
        /// </summary>
        public IReadOnlyList<CitationIssueProblem> GetIssueProblems(CitationIssueFacts facts, CitationIssuePolicy policy)
            => CitationIssueRequirements.Evaluate(CourtId, IssueDate, facts, policy, IssuedAtTimeUnknown);

        /// <summary>
        /// Issues the citation: from now on it is the charging document the defendant holds. Refused
        /// until every element <see cref="CitationIssueRequirements"/> requires is present (issue #124).
        /// </summary>
        public void Issue(IModificationContext context, CitationIssueFacts facts, CitationIssuePolicy policy)
        {
            // Issuing cannot be undone: only the user editing the citation, holding its lock, issues it, as on the page
            // (1.25 slice C). Another user's lock is record.lock.ownership; none is record.lock.required.
            EnsureCanModify(context);
            EnsureUserOwnsLock(context.UserId);

            if (IsIssued)
                throw new DomainException("citation.issue.already_issued", $"Citation {CitationNum} has already been issued.");

            var problems = GetIssueProblems(facts, policy);
            if (problems.Count > 0)
                throw new CitationNotReadyToIssueException(CitationNum, problems);

            IsIssued = true;
            AddDomainEvent(new CitationIssuedDomainEvent(Id, context.UserId));
        }

        /// <param name="agencyTimeZone">
        /// The zone the entry screen showed: the agency's zone, as the screen loaded it (#134). When
        /// <paramref name="issueDate"/> changes it was entered now, in that zone, so it is read in that zone, which
        /// becomes the citation's. When it does not change the citation keeps its own zone, or takes this one if it
        /// has none yet.
        /// </param>
        /// <param name="courtAppearanceTimeEntered">
        /// The court appearance date or time was entered or changed in this save. Its zone then becomes
        /// <paramref name="agencyTimeZone"/> (see <see cref="CourtAppearanceTimeZoneId"/>).
        /// </param>
        /// <param name="enteredTime">
        /// The issue time as the entry screen read it, when it was entered or changed in this save (#134 step 4). It
        /// replaces <paramref name="issueDate"/> and becomes the citation's instant, offset and zone, and the time is then
        /// known. Null when the time was not entered: the citation keeps its own.
        /// </param>
        /// <param name="timeUnknown">Whether only the date is known (1.25, as an arrest's): true keeps a date-only citation
        /// date-only when its date is corrected, false records the time as known. Null: a time entered in this save is
        /// known, and an unchanged one keeps what it says.</param>
        /// <returns>Whether anything the citation says changed: its description, issue time, court, number or defendant.</returns>
        public bool UpdateDetails(
            string description,
            DateTime issueDate,
            Guid? courtId,
            string citationNum,
            Guid? defendantNameId,
            IModificationContext context,
            TimeZoneInfo? agencyTimeZone = null,
            bool courtAppearanceTimeEntered = false,
            AgencyLocalTime? enteredTime = null,
            bool? timeUnknown = null)
        {
            EnsureCanModify(context);

            // An issued citation is the charging document the defendant holds: it is corrected only under the editor's
            // own lock, though it stays a draft (1.25 slice C).
            if (Status != RecordStatus.Draft || IsIssued)
                EnsureUserOwnsLock(context.UserId);

            if (enteredTime is { } entered)
                issueDate = entered.Local;

            // What the citation says before this save, to tell a correction from a save that changed nothing.
            var before = (Description, IssueDate, IssuedAtUtc, IssuedAtTimeUnknown, CourtId, CitationNum, DefendantNameId);

            var timeEntered = enteredTime is not null || !RecordTimeZone.IsSameWallClock(issueDate, IssueDate, IssuedAtUtc, IssuedAtOffsetMinutes);
            Description = description;
            IssueDate   = issueDate;
            CourtId     = courtId;
            CitationNum = citationNum;
            DefendantNameId = defendantNameId;

            RecordIssueTime(agencyTimeZone, timeEntered, enteredTime, timeUnknown: enteredTime is null ? timeUnknown : timeUnknown ?? false);
            RecordCourtAppearanceZone(agencyTimeZone, courtAppearanceTimeEntered);

            AddDomainEvent(new CitationDetailsUpdatedDomainEvent(
                Id, Description, IssueDate, CourtId, CitationNum, DefendantNameId, LocationId, context.UserId,
                IssuedAtUtc, IssuedAtOffsetMinutes, TimeZoneId, CourtAppearanceTimeZoneId, IssuedAtTimeUnknown,
                CarriesRecordTime: true));

            return before != (Description, IssueDate, IssuedAtUtc, IssuedAtTimeUnknown, CourtId, CitationNum, DefendantNameId);
        }

        // -------------------------------------------------------
        // Corrections after issue (the owner's decision of 30 November 2026 on the write-flow audit's item 8)
        // -------------------------------------------------------

        private readonly List<CitationCorrection> _corrections = [];

        /// <summary>Every change saved to the citation after it was issued, oldest first.</summary>
        public IReadOnlyList<CitationCorrection> Corrections => _corrections.AsReadOnly();

        /// <summary>
        /// Records in the citation's history that a change was just saved to it after issue, with the reason given
        /// (trimmed; null when none). The save's handler calls it once, after the change, and only when the save changed
        /// something; whether a reason is required is the agency's setting, checked by the save's validator. A citation
        /// not yet issued is edited, not corrected, and is refused here.
        /// </summary>
        public CitationCorrection RecordCorrection(IModificationContext context, string? reason)
        {
            if (!IsIssued)
                throw new DomainException("citation.correction.not-issued", $"Citation {CitationNum} has not been issued, so a change to it is not a correction.");

            var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            if (text is { Length: > CitationCorrectionRules.MaxReasonLength })
                throw new DomainException("citation.correction.reason-too-long",
                    $"The reason can't be longer than {CitationCorrectionRules.MaxReasonLength} characters.");

            var correction = new CitationCorrection(Id, context.UserId, Clock.UtcNow, text);
            _corrections.Add(correction);
            AddDomainEvent(new CitationCorrectedDomainEvent(Id, correction.Id, context.UserId, text));
            return correction;
        }

        /// <summary>
        /// Writes <see cref="IssueDate"/> into the #134 columns beside it: the instant, its offset and the zone.
        /// A time just entered (<paramref name="timeEntered"/>) is read in the agency's zone, which the entry
        /// screen showed, and that zone becomes the citation's (see <see cref="RecordTimeZone.ForWrite"/>); an
        /// unchanged time keeps its instant and offset, or is read in the citation's own zone when it has none yet. The first zone the citation gets also becomes the
        /// court appearance's. Ambiguous and nonexistent times are read as the existing readers read them.
        /// </summary>
        /// <param name="enteredTime">A time the entry screen already read: it is stored as it is.</param>
        /// <param name="timeUnknown">
        /// Whether the officer said the time of day is unknown. Null for a caller that does not say: a time just
        /// entered at exactly midnight is then taken as unknown (<see cref="RecordTimeZone.IsTimeNotEntered"/>), and
        /// an unchanged time keeps its flag.
        /// </param>
        private void RecordIssueTime(TimeZoneInfo? agencyTimeZone, bool timeEntered, AgencyLocalTime? enteredTime = null, bool? timeUnknown = null)
        {
            if (enteredTime is { } entered)
            {
                IssueDate = entered.Local;
                IssuedAtUtc = entered.Utc;
                IssuedAtOffsetMinutes = entered.OffsetMinutes;
                TimeZoneId = entered.TimeZoneId;
                CourtAppearanceTimeZoneId ??= TimeZoneId;
                IssuedAtTimeUnknown = timeUnknown ?? false;
                return;
            }

            IssuedAtTimeUnknown = timeUnknown
                ?? (timeEntered ? RecordTimeZone.IsTimeNotEntered(IssueDate) : IssuedAtTimeUnknown);

            // An unchanged time keeps the instant and offset it has: reading its wall-clock time again would take the
            // standard-time reading of a repeated hour and undo the occurrence the user chose.
            if (!timeEntered && IssuedAtUtc is not null && IssuedAtOffsetMinutes is not null)
            {
                CourtAppearanceTimeZoneId ??= TimeZoneId;
                return;
            }

            var zone = RecordTimeZone.ForWrite(TimeZoneId, agencyTimeZone, timeEntered, out var recordTimeZoneId);
            TimeZoneId = recordTimeZoneId;
            if (zone is null)
            {
                // No zone to read the wall-clock time in: the backfill fills the instant on the next start.
                IssuedAtUtc = null;
                IssuedAtOffsetMinutes = null;
                return;
            }

            var time = AgencyLocalTime.FromLocal(IssueDate, zone);
            TimeZoneId ??= time.TimeZoneId;
            CourtAppearanceTimeZoneId ??= TimeZoneId;
            IssuedAtUtc = time.Utc;
            IssuedAtOffsetMinutes = time.OffsetMinutes;
        }

        /// <summary>
        /// A court date or time just entered was typed on a screen labelled with <paramref name="agencyTimeZone"/>,
        /// so that zone becomes the court appearance's. Without an agency zone the stored one is kept (the startup backfill
        /// fills an empty one with the citation's zone). An unchanged court time keeps its zone (#134).
        /// </summary>
        private void RecordCourtAppearanceZone(TimeZoneInfo? agencyTimeZone, bool courtAppearanceTimeEntered)
        {
            if (courtAppearanceTimeEntered && agencyTimeZone is not null)
                CourtAppearanceTimeZoneId = AgencyTimeZone.IanaId(agencyTimeZone);
        }

        /// <summary>
        /// Moves the citation's defendant link from one Master Name Index entry to another (a merge,
        /// an unmerge or a relink). The defendant snapshot printed on the citation is not changed.
        /// A citation someone else has open for editing is refused.
        /// </summary>
        public void MoveDefendantLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId, TimeSpan lockTimeout)
        {
            NameLinkRules.EnsureMove(DefendantNameId, fromNameId, toNameId, "citation");
            EnsureNotLockedByAnother(userId, lockTimeout, $"Citation {CitationNum}");

            DefendantNameId = toNameId;
            AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.Citation, Id, fromNameId, toNameId, mergeId, reason, userId));
        }

        /// <summary>
        /// Records, for the audit trail, that the court appearance time or the defendant's demand for an earlier
        /// hearing changed in this save (#219). Both are kept on <see cref="CitationOffenseDetails"/>, which is saved
        /// beside the citation and raises no events, so the change would otherwise leave no trace of what it was.
        /// Raises nothing when neither changed. Times are wall-clock times as entered, compared as stored. The event
        /// names the zone each is read in, so the audit entry can show it: the new time in the citation's zone now
        /// (<see cref="CourtAppearanceTimeZoneId"/>, else <see cref="TimeZoneId"/>), so call this after
        /// <see cref="UpdateDetails"/>, which may move it; the old time in <paramref name="previousTimeZoneId"/>, the
        /// zone read before that. A null previous zone (a citation the #134 backfill has not reached) is kept null, so
        /// the old time is shown without a zone rather than in one it was never in.
        /// </summary>
        public void RecordCourtAppearanceChange(
            DateTime? previousAppearance,
            DateTime? appearance,
            bool previousDemandedEarlierHearing,
            bool demandedEarlierHearing,
            string? previousTimeZoneId)
        {
            if (previousAppearance == appearance && previousDemandedEarlierHearing == demandedEarlierHearing)
                return;

            AddDomainEvent(new CitationCourtAppearanceChangedDomainEvent(
                Id, previousAppearance, appearance, previousDemandedEarlierHearing, demandedEarlierHearing,
                CourtAppearanceTimeZoneId ?? TimeZoneId, previousTimeZoneId));
        }

        /// <summary>Sets or clears the linked Master Location Index record for this citation.</summary>
        public void SetLocation(Guid? locationId, IModificationContext context)
        {
            EnsureCanModify(context);

            // An issued citation is the charging document the defendant holds: it is corrected only under the editor's
            // own lock, though it stays a draft (1.25 slice C).
            if (Status != RecordStatus.Draft || IsIssued)
                EnsureUserOwnsLock(context.UserId);

            LocationId = locationId;
        }

        // -------------------------------------------------------
        // NIBRS arrestee (roadmap 1.2): DE 45 to 52 as at the citation
        // -------------------------------------------------------

        /// <summary>NIBRS DE 45, the most serious offense the person was cited for.</summary>
        public string? NibrsArrestOffenseCode { get; private set; }

        /// <summary>NIBRS DE 46 as stored ("12,13A").</summary>
        public string? NibrsArmedWith { get; private set; }

        public string? NibrsAge { get; private set; }
        public string? NibrsSex { get; private set; }
        public string? NibrsRace { get; private set; }
        public string? NibrsEthnicity { get; private set; }
        public string? NibrsResidentStatus { get; private set; }
        public string? NibrsJuvenileDisposition { get; private set; }

        /// <summary>The NIBRS arrestee fields as one value. DE 43 is blank: a citation is always S.</summary>
        public NibrsArresteeDetails NibrsArrestee => new()
        {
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
        /// The citation's edit rules for its NIBRS data, which includes whether each incident link reports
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
        /// Whether the citation came from a motor vehicle stop (roadmap 1.17, amendment A4), asked where the state has stop data
        /// recorded; null while nobody answered, as on every citation made before it was asked. It says that a stop's data is due,
        /// and is no part of the printed citation.
        /// </summary>
        public bool? FromMotorVehicleStop { get; private set; }

        /// <summary>
        /// Answers <see cref="FromMotorVehicleStop"/>, under the citation's own edit rules. An answer can be corrected, not taken back.
        /// </summary>
        /// <returns>False when the citation already says so.</returns>
        public bool AnswerFromMotorVehicleStop(bool answer, IModificationContext context)
        {
            EnsureCanModify(context);
            if (Status != RecordStatus.Draft || IsIssued)
                EnsureUserOwnsLock(context.UserId);
            if (FromMotorVehicleStop == answer)
                return false;

            var previous = FromMotorVehicleStop;
            FromMotorVehicleStop = answer;
            AddDomainEvent(new CitationMotorVehicleStopAnsweredDomainEvent(Id, answer, previous, context.UserId));
            return true;
        }

        /// <summary>
        /// The citation's edit rules for its attachments (roadmap 1.8, D6), as an arrest's: free on a draft no one else holds,
        /// the editor's lock afterwards. Whether a closed, archived, void or deleted citation takes any is the caller's to
        /// refuse first: none does, whatever the editor may override.
        /// </summary>
        public void EnsureCanChangeAttachments(IModificationContext context) => EnsureCanChangeNibrs(context);

        /// <summary>
        /// Changes the NIBRS arrestee fields, under the citation's own edit rules: free on a draft, the
        /// editor's lock afterwards; an issued citation can still be corrected here, since these are
        /// reporting data, not the printed charging document. Refuses only what the FBI could never
        /// accept (<see cref="NibrsArresteeDetails.Normalized"/>); blanks are the check's to report.
        /// </summary>
        public void UpdateNibrsArrestee(NibrsArresteeDetails details, IModificationContext context)
        {
            EnsureCanChangeNibrs(context);

            var before = NibrsArrestee;
            var normalized = details.Normalized(allowTypeOfArrest: false);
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
                AddDomainEvent(new CitationNibrsArresteeUpdatedDomainEvent(Id, changed, context.UserId));
        }

        /// <summary>
        /// The arrestee fields' columns: saved by their own command (the NIBRS section), or refilled by the page's
        /// save along with the change that prompted it, so on their own they do not move the citation's content
        /// version (1.25 PR 5), as for the incident's administrative segment.
        /// </summary>
        private static readonly HashSet<string> NibrsArresteeColumns =
        [
            nameof(NibrsArrestOffenseCode), nameof(NibrsArmedWith), nameof(NibrsAge), nameof(NibrsSex), nameof(NibrsRace),
            nameof(NibrsEthnicity), nameof(NibrsResidentStatus), nameof(NibrsJuvenileDisposition),
        ];

        /// <inheritdoc />
        public override bool IsSavedSeparately(string column) => NibrsArresteeColumns.Contains(column);

        // -------------------------------------------------------
        // Soft delete overrides
        // -------------------------------------------------------
        /// <summary>
        /// Only a draft citation that has not been issued can be deleted, as only a draft incident can (the owner's rule,
        /// 2026-11-26; fixed, not a setting). A citation stays a draft once issued, and an issued citation is the charging
        /// document the defendant holds. A restore is not limited, so one deleted before the rule can be brought back.
        /// </summary>
        public override void SoftDelete(Guid userId)
        {
            if (IsDeleted)
                return;

            if (Status != RecordStatus.Draft || IsIssued)
            {
                throw new DomainException(
                    "citation.delete.not-draft",
                    "Only a draft citation that has not been issued can be deleted. An issued citation is the charging document the defendant holds.");
            }

            base.SoftDelete(userId);
            AddDomainEvent(new CitationSoftDeletedDomainEvent(Id, userId));
        }

        public override void Restore(Guid userId)
        {
            base.Restore(userId);
            AddDomainEvent(new CitationRestoredDomainEvent(Id, userId));
        }
    }
}
