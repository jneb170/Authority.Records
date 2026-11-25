using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities
{
    public sealed class Arrest : LockableAggregateRoot<Arrest>, IMultiTenant, IAgencyOwned
    {
        public Guid JurisdictionId { get; private set; }
        public Guid AgencyId { get; private set; }
        public Guid? NameId { get; private set; }
        /// <summary>When the arrest was made, in the agency's local wall-clock time, as entered on the record screens (not UTC, unlike <c>CreatedAt</c>/<c>ModifiedAt</c>). Display and print it as stored; do not convert it with the agency time zone.</summary>
        public DateTime ArrestedAt { get; private set; }

        /// <summary>
        /// <see cref="ArrestedAt"/> as a UTC instant, read in <see cref="TimeZoneId"/> (#134, option A). Written
        /// beside <see cref="ArrestedAt"/>, which readers still use until #134 step 4. Null until backfilled.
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
        public Arrest(Guid jurisdictionId, Guid agencyId, Guid? nameId, DateTime arrestedAt, string arrestNum, Guid? primaryIncidentId, TimeZoneInfo? agencyTimeZone = null)
        {
            Id = Guid.NewGuid();
            JurisdictionId = jurisdictionId;
            AgencyId = agencyId;
            NameId = nameId;
            ArrestedAt = arrestedAt;
            ArrestNum  = arrestNum;
            PrimaryIncidentId = primaryIncidentId;

            Status = RecordStatus.Draft;
            RecordArrestTime(agencyTimeZone, timeEntered: true);

            AddDomainEvent(new ArrestCreatedDomainEvent(
                Id, JurisdictionId, NameId, ArrestedAt, ArrestNum, PrimaryIncidentId,
                ArrestedAtUtc, ArrestedAtOffsetMinutes, TimeZoneId, ArrestedAtTimeUnknown));
        }

        // ----------------------------------------------------
        // Domain Behavior
        // ----------------------------------------------------
        public void Open(
            IModificationContext context,
            ILifecyclePolicy<Arrest> lifecyclePolicy)
            => ChangeStatus(RecordStatus.Open, context, lifecyclePolicy);

        public void Close(
            IModificationContext context,
            ILifecyclePolicy<Arrest> lifecyclePolicy,
            bool force = false)
            => ChangeStatus(RecordStatus.Closed, context, lifecyclePolicy, force);
        public void Archive(
            IModificationContext context,
            ILifecyclePolicy<Arrest> lifecyclePolicy)
            => ChangeStatus(RecordStatus.Archived, context, lifecyclePolicy);

        public void Finalize() => IsFinalized = true;

        /// <param name="agencyTimeZone">
        /// The agency's zone at save time. When <paramref name="arrestedAt"/> changes it was entered now, on a
        /// screen that shows the agency's zone, so it is read in that zone, which becomes the arrest's. When it
        /// does not change the arrest keeps its own zone, or takes this one if it has none yet.
        /// </param>
        public void UpdateDetails(Guid? nameId, DateTime arrestedAt, Guid? arrestTypeId, string arrestNum, Guid? primaryIncidentId, IModificationContext context, TimeZoneInfo? agencyTimeZone = null)
        {
            // As for incidents and citations: past Draft, only the lock holder saves. Without this a
            // user whose lock was taken over (#127) would silently overwrite the new holder's work.
            EnsureCanModify(context);

            if (Status != RecordStatus.Draft)
                EnsureUserOwnsLock(context.UserId);

            var timeEntered = arrestedAt != ArrestedAt;
            NameId       = nameId;
            ArrestedAt   = arrestedAt;
            ArrestTypeId = arrestTypeId;
            ArrestNum    = arrestNum;
            PrimaryIncidentId = primaryIncidentId;
            RecordArrestTime(agencyTimeZone, timeEntered);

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
        /// unchanged time is read in the arrest's own zone. A time in the repeated fall-back hour is read as
        /// standard time and one in the spring-forward gap is moved forward, as the existing readers of
        /// <see cref="ArrestedAt"/> do, so both columns name the same instant.
        /// </summary>
        private void RecordArrestTime(TimeZoneInfo? agencyTimeZone, bool timeEntered)
        {
            ArrestedAtTimeUnknown = RecordTimeZone.IsTimeNotEntered(ArrestedAt);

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

        /// <summary>Sets or clears the linked Master Location Index record for this arrest.</summary>
        public void SetLocation(Guid? locationId, IModificationContext context)
        {
            LocationId = locationId;
        }

        // -------------------------------------------------------
        // Soft delete overrides
        // -------------------------------------------------------
        public override void SoftDelete(Guid userId)
        {
            base.SoftDelete(userId);
            AddDomainEvent(new ArrestSoftDeletedDomainEvent(Id, userId));
        }

        public override void Restore(Guid userId)
        {
            base.Restore(userId);
            AddDomainEvent(new ArrestRestoredDomainEvent(Id, userId));
        }

    }


}
