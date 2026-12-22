using System.Reflection;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Names.Commands.TakeOverNameLock;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;

/// <summary>
/// Whether the caller may take over the lock on this record now: the take-over command's permission, then every check
/// its handler makes (<see cref="LockTakeover.EnsureAllowedAsync{T}"/>: the agency's takeover roles, the holder's
/// agency for a shared record, the record's state and its lock). The lock-refusal 409 and the pages' takeover button
/// ask it, so they never offer a takeover the server then refuses. False, not an error, for a record the caller cannot
/// find. <see cref="CanTakeOverLocks.CanTakeOverLocksQuery"/> answers the roles alone.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record CanTakeOverRecordLockQuery(LockableRecord Record, Guid RecordId) : IRequest<bool>;

public sealed class CanTakeOverRecordLockHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext modification,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<CanTakeOverRecordLockQuery, bool>
{
    /// <summary>The take-over command of each record type, whose permission the pipeline checks before its handler.</summary>
    internal static Type CommandOf(LockableRecord record) => record switch
    {
        LockableRecord.Incident => typeof(TakeOverIncidentLockCommand),
        LockableRecord.Arrest => typeof(TakeOverArrestLockCommand),
        LockableRecord.Citation => typeof(TakeOverCitationLockCommand),
        LockableRecord.Name => typeof(TakeOverNameLockCommand),
        LockableRecord.Location => typeof(TakeOverLocationLockCommand),
        LockableRecord.Narrative => typeof(TakeOverNarrativeLockCommand),
        LockableRecord.PropertyItem => typeof(TakeOverPropertyItemLockCommand),
        LockableRecord.ProtectionOrder => typeof(TakeOverProtectionOrderLockCommand),
        LockableRecord.Warrant => typeof(TakeOverWarrantLockCommand),
        LockableRecord.Vehicle => typeof(TakeOverVehicleLockCommand),
        LockableRecord.FieldContact => typeof(TakeOverFieldContactLockCommand),
        _ => throw new ArgumentOutOfRangeException(nameof(record), record, null),
    };

    /// <summary>The record a take-over command names (<see cref="ITargetsRecords"/>), for the records a scope narrows.</summary>
    private static RecordTarget? Scoped(LockableRecord record, Guid id) => record switch
    {
        LockableRecord.Incident => RecordTarget.Incident(id),
        LockableRecord.Arrest => RecordTarget.Arrest(id),
        LockableRecord.Citation => RecordTarget.Citation(id),
        LockableRecord.Narrative => RecordTarget.Narrative(id),
        LockableRecord.FieldContact => RecordTarget.FieldContact(id),
        _ => null,
    };

    public async Task<bool> Handle(CanTakeOverRecordLockQuery request, CancellationToken cancellationToken)
    {
        var permission = CommandOf(request.Record).GetCustomAttribute<RequiresPermissionAttribute>()?.Permission;
        if (permission is not null && !currentUser.HasPermission(permission))
            return false;

        var services = new LockTakeoverServices(db, tenant, modification, currentUser, users);
        var id = request.RecordId;
        try
        {
            return request.Record switch
            {
                LockableRecord.Incident => await AllowedAsync(await LockTakeover.FindAsync(db.Incidents, id, tenant, cancellationToken)),
                LockableRecord.Arrest => await AllowedAsync(await LockTakeover.FindAsync(db.Arrests, id, tenant, cancellationToken)),
                LockableRecord.Citation => await AllowedAsync(await LockTakeover.FindAsync(db.Citations, id, tenant, cancellationToken)),
                LockableRecord.Name => await AllowedAsync(await LockTakeover.FindAsync(db.Names, id, tenant, cancellationToken)),
                LockableRecord.Location => await AllowedAsync(await LockTakeover.FindAsync(db.Locations, id, tenant, cancellationToken)),
                LockableRecord.Narrative => await AllowedAsync(await LockTakeover.FindAsync(db.Narratives, id, tenant, cancellationToken)),
                LockableRecord.PropertyItem => await AllowedAsync(await LockTakeover.FindAsync(db.PropertyItems, id, tenant, cancellationToken)),
                // As the takeover finds it (ProtectionOrderRules.FindAsync): the caller's agency's, visible to them.
                LockableRecord.ProtectionOrder => await AllowedAsync(
                    await db.ProtectionOrders.WhereVisibleTo(db.Access).FirstOrDefaultAsync(o => o.Id == id, cancellationToken)),
                // As the takeover finds it (WarrantRules.FindAsync): the caller's agency's, and a sealed one only for a
                // reader of sealed warrants (D21).
                LockableRecord.Warrant => await AllowedAsync(
                    await db.Warrants.WhereVisibleTo(db.Access).FirstOrDefaultAsync(w => w.Id == id, cancellationToken)),
                // As the takeover finds it (VehicleRules.FindAsync): in the jurisdiction, through the query filters, so another
                // agency's unidentified vehicle is not there (1.9 D1).
                LockableRecord.Vehicle => await AllowedAsync(await LockTakeover.FindAsync(db.Vehicles, id, tenant, cancellationToken)),
                // As the takeover finds it (FieldContactRules.FindAsync): the caller's agency's, visible to them.
                LockableRecord.FieldContact => await AllowedAsync(
                    await db.FieldContacts.WhereVisibleTo(db.Access).FirstOrDefaultAsync(c => c.Id == id, cancellationToken)),
                _ => false,
            };
        }
        // The refusals a takeover answers with: not permitted (403) or a rule of the record's (409 or 422).
        catch (Exception ex) when (ex is UnauthorizedAccessException or DomainException)
        {
            return false;
        }
        // A narrative the caller cannot reach, which its access check and guard refuse as not found (404). Any other
        // InvalidOperationException is a fault, not an answer, and is not hidden as "no".
        catch (InvalidOperationException) when (request.Record == LockableRecord.Narrative)
        {
            return false;
        }

        async Task<bool> AllowedAsync<T>(T? record) where T : LockableAggregateRoot<T>
        {
            if (record is null)
                return false;
            // The take-over command's permission at a scope that covers the record (roadmap 1.3, PR 5), as its pipeline checks.
            if (permission is not null && Scoped(request.Record, record.Id) is { } target
                && !await RecordScopeCheck.CoversAsync(db, permission, target, cancellationToken))
                return false;
            await LockTakeover.EnsureAllowedAsync(record, services, expectedHolderUserId: null, cancellationToken);
            return true;
        }
    }
}
