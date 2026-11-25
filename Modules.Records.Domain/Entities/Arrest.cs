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

        public Arrest(Guid jurisdictionId, Guid agencyId, Guid? nameId, DateTime arrestedAt, string arrestNum, Guid? primaryIncidentId)
        {
            Id = Guid.NewGuid();
            JurisdictionId = jurisdictionId;
            AgencyId = agencyId;
            NameId = nameId;
            ArrestedAt = arrestedAt;
            ArrestNum  = arrestNum;
            PrimaryIncidentId = primaryIncidentId;

            Status = RecordStatus.Draft;

            AddDomainEvent(new ArrestCreatedDomainEvent(Id, JurisdictionId, NameId, ArrestedAt, ArrestNum, PrimaryIncidentId));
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

        public void UpdateDetails(Guid? nameId, DateTime arrestedAt, Guid? arrestTypeId, string arrestNum, Guid? primaryIncidentId, IModificationContext context)
        {
            // As for incidents and citations: past Draft, only the lock holder saves. Without this a
            // user whose lock was taken over (#127) would silently overwrite the new holder's work.
            EnsureCanModify(context);

            if (Status != RecordStatus.Draft)
                EnsureUserOwnsLock(context.UserId);

            NameId       = nameId;
            ArrestedAt   = arrestedAt;
            ArrestTypeId = arrestTypeId;
            ArrestNum    = arrestNum;
            PrimaryIncidentId = primaryIncidentId;

            AddDomainEvent(new ArrestDetailsUpdatedDomainEvent(
                Id,
                NameId,
                ArrestedAt,
                ArrestTypeId,
                ArrestNum,
                PrimaryIncidentId,
                LocationId,
                context.UserId));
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
