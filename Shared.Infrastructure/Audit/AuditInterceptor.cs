using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Shared.Infrastructure.Audit;

public sealed class AuditInterceptor : SaveChangesInterceptor
{
    private readonly IModificationContext _modificationContext;

    public AuditInterceptor(IModificationContext modificationContext)
    {
        _modificationContext = modificationContext;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        var context = eventData.Context;
        if (context is null)
            return base.SavingChangesAsync(eventData, result, cancellationToken);

        var now    = DateTime.UtcNow;
        var userId = _modificationContext.UserId;

        foreach (var entry in context.ChangeTracker.Entries<AggregateRoot>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.SetCreatedAudit(userId, now);
            }
            else if (IsEdit(entry))
            {
                entry.Entity.SetModifiedAudit(userId, now);
            }
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>
    /// True when the save of a modified record is an edit, which makes the saving user its last modifier. Opening an
    /// amendment with the lock (1.1 PR 3) is taking the lock, not an edit: it leaves "modified by" alone. A save that
    /// only moves the concurrency token (IApplicationDbContext.TouchConcurrencyToken) is not an edit either. The per-user
    /// change store (<c>UserRecordChangeRecorder</c>) asks the same, then leaves out a step of a report's review and a
    /// record of another agency, so a user's recent changes are those saves less these.
    /// </summary>
    internal static bool IsEdit(EntityEntry<AggregateRoot> entry) =>
        entry.State == EntityState.Modified &&
        !IsLockOnlyChange(entry, IsAmendmentStart) &&
        !IsConcurrencyOnlyChange(entry) &&
        !IsReopenRequestOnlyChange(entry) &&
        !IsContactHoldOnlyChange(entry) &&
        !IsVerificationOnlyChange(entry) &&
        !IsOrderTakingOver(entry);

    /// <summary>
    /// The event of an approved report taken for editing with a reason: an incident's (1.1 PR 3) or an arrest's (the
    /// owner's ruling on #501). It comes with taking the lock, so a save raising only it and the lock's events takes the lock.
    /// </summary>
    internal static bool IsAmendmentStart(IDomainEvent e) =>
        e is Modules.Records.Domain.DomainEvents.IncidentAmendmentStartedDomainEvent
            or Modules.Records.Domain.DomainEvents.ArrestAmendmentStartedDomainEvent;

    /// <summary>
    /// True when the save asks for an incident report to be reopened, or declines or withdraws that request (1.1 PR 8):
    /// the request is a row of its own, and the report's row moves only its concurrency columns.
    /// </summary>
    private static bool IsReopenRequestOnlyChange(EntityEntry<AggregateRoot> entry) =>
        entry.Entity is Modules.Records.Domain.Entities.Incident incident
        && Shared.Infrastructure.Persistence.IncidentReviewFreeze.IsReopenRequestOnly(incident)
        && entry.Properties.Where(p => p.IsModified).All(p => ConcurrencyColumns.Contains(p.Metadata.Name));

    /// <summary>
    /// True when the save places or releases a hold on a field contact (roadmap 1.17, D19): the hold is a row of its own, and the
    /// contact's row moves only its concurrency columns. It changes nothing the contact says, so it is no part in it either.
    /// </summary>
    internal static bool IsContactHoldOnlyChange(EntityEntry<AggregateRoot> entry) =>
        entry.Entity is Modules.Records.Domain.Entities.FieldContact { DomainEvents.Count: > 0 } contact
        && contact.DomainEvents.All(e => e is Modules.Records.Domain.DomainEvents.FieldContactHoldPlacedDomainEvent
            or Modules.Records.Domain.DomainEvents.FieldContactHoldReleasedDomainEvent)
        && MovesOnlyConcurrencyColumns(entry);

    /// <summary>
    /// True when the save only records that a person checked a location (roadmap 1.12, D8). It changes nothing the location says, so "modified by" keeps
    /// naming the last to change that: every agency of the jurisdiction reads it on the location, which does not tell them who verified the place.
    /// </summary>
    private static bool IsVerificationOnlyChange(EntityEntry<AggregateRoot> entry) =>
        entry.Entity is Modules.Records.Domain.Entities.Location { DomainEvents.Count: > 0 } location
        && location.DomainEvents.All(e => e is Modules.Records.Domain.DomainEvents.LocationVerifiedDomainEvent)
        && entry.Properties.Where(p => p.IsModified).All(p => VerificationColumns.Contains(p.Metadata.Name) || ConcurrencyColumns.Contains(p.Metadata.Name));

    /// <summary>
    /// True when a court order only takes over what a lifted order kept of a name (roadmap 1.20 PR 7b-2). Nobody edited it, and the user who lifted the
    /// other order can be another agency's, of whom this order says nothing (D21): "modified by" keeps naming the last to change it.
    /// </summary>
    private static bool IsOrderTakingOver(EntityEntry<AggregateRoot> entry) =>
        entry.Entity is Modules.Records.Domain.Entities.CourtOrder { DomainEvents.Count: > 0 } order
        && order.DomainEvents.All(e => e is Modules.Records.Domain.DomainEvents.CourtOrderChangedDomainEvent
            { What: Modules.Records.Domain.DomainEvents.CourtOrderChangedDomainEvent.TookOver });

    private static readonly HashSet<string> VerificationColumns =
    [
        nameof(Modules.Records.Domain.Entities.Location.VerificationStatus),
        nameof(Modules.Records.Domain.Entities.Location.VerifiedAtUtc),
        nameof(Modules.Records.Domain.Entities.Location.VerifiedByUserId),
    ];

    // What a lock acquire, renew, release or takeover writes to the record's own row, besides the
    // concurrency columns every save moves.
    /// <summary>The lock's columns, on every lockable record (and the locking agency on a location or narrative).</summary>
    internal static readonly IReadOnlySet<string> LockColumns = new HashSet<string> { "LockedByUserId", "LockedAtUtc", "LockedByAgencyId" };

    /// <summary>The concurrency tokens and the event counter, which every save or lock step moves.</summary>
    internal static readonly IReadOnlySet<string> ConcurrencyColumns = new HashSet<string> { "Version", "RowVersion", "ContentVersion" };

    private static readonly HashSet<Type> LockEventTypes =
    [
        typeof(LockAcquiredDomainEvent<>),
        typeof(LockReleasedDomainEvent<>),
        typeof(LockOverriddenDomainEvent<>),
    ];

    /// <summary>
    /// True when the save only takes, renews, releases or takes over the record's lock. Opening a
    /// record for editing is not an edit: ModifiedBy and ModifiedAt keep naming the last change to
    /// what the record says, so "Modified by" on the record page, and the
    /// read-model rebuild that copies them, don't name whoever last pressed Modify. The audit log
    /// still records every lock event.
    /// </summary>
    internal static bool IsLockOnlyChange(EntityEntry<AggregateRoot> entry) => IsLockOnlyChange(entry, _ => false);

    /// <summary>
    /// As <see cref="IsLockOnlyChange(EntityEntry{AggregateRoot})"/>, counting the events <paramref name="alsoLock"/>
    /// accepts as part of taking the lock too (an amendment opened with it, roadmap 1.1 PR 3).
    /// </summary>
    internal static bool IsLockOnlyChange(EntityEntry<AggregateRoot> entry, Func<IDomainEvent, bool> alsoLock)
    {
        if (!entry.Entity.DomainEvents.All(e => IsLockEvent(e) || alsoLock(e)))
            return false;

        var modified = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).ToList();
        return modified.Any(LockColumns.Contains)
            && modified.All(name => LockColumns.Contains(name) || ConcurrencyColumns.Contains(name))
            && !entry.References.Any(r => r.TargetEntry is { State: EntityState.Added or EntityState.Modified or EntityState.Deleted });
    }

    /// <summary>True when the save moves only the record's concurrency columns and raises nothing: another record's write
    /// holding this one as it read it (<c>TouchConcurrencyToken</c>).</summary>
    internal static bool IsConcurrencyOnlyChange(EntityEntry<AggregateRoot> entry) =>
        entry.Entity.DomainEvents.Count == 0 && MovesOnlyConcurrencyColumns(entry);

    private static bool MovesOnlyConcurrencyColumns(EntityEntry<AggregateRoot> entry) =>
        entry.Properties.Where(p => p.IsModified).All(p => ConcurrencyColumns.Contains(p.Metadata.Name))
        && !entry.References.Any(r => r.TargetEntry is { State: EntityState.Added or EntityState.Modified or EntityState.Deleted });

    private static bool IsLockEvent(IDomainEvent domainEvent)
    {
        var type = domainEvent.GetType();
        return type.IsGenericType && LockEventTypes.Contains(type.GetGenericTypeDefinition());
    }
}
