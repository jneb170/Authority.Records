using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Queries.GetMyLocks;

/// <summary>
/// Reads <see cref="GetMyLocksQuery"/>: the lock columns of the user's own records (the aggregates, the only place that
/// keeps when a lock was taken), then each record's number and status from its read model through
/// <c>WhereVisibleTo</c>, so a type the user cannot read, a switched-off module and a restricted record they may not
/// see are left out as on the lists.
/// </summary>
public sealed class GetMyLocksHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<GetMyLocksQuery, MyLocksDto>
{
    public async Task<MyLocksDto> Handle(GetMyLocksQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        // No user, no locks: never anyone else's.
        if (me == Guid.Empty)
            return new MyLocksDto([]);

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        var access = db.Access;
        var timeout = await LockTimeoutResolver.ResolveAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        // A lock older than this has lapsed: free for the next user and cleared by the sweep.
        var oldestLive = now - timeout;

        // The contexts are not thread-safe, so every read runs after the one before.
        var incidentLocks = await db.Incidents.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var arrestLocks = await db.Arrests.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var citationLocks = await db.Citations.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var nameLocks = await db.Names.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);

        MyLockDto Row(string type, Guid id, long number, string identifier, string? description, string? status,
            IReadOnlyDictionary<Guid, DateTime> at) =>
            new(type, id, number, identifier, description, status, at[id], at[id] + timeout);

        var rows = new List<MyLockDto>();
        if (incidentLocks.Count > 0)
        {
            var at = incidentLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.IncidentNum, r.Description, r.Status })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Incident", r.Id, r.RecordNumber, NumberOr(r.IncidentNum, r.RecordNumber), r.Description, r.Status, at)));
        }
        if (arrestLocks.Count > 0)
        {
            var at = arrestLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.ArrestNum, r.Status })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Arrest", r.Id, r.RecordNumber, NumberOr(r.ArrestNum, r.RecordNumber), null, r.Status, at)));
        }
        if (citationLocks.Count > 0)
        {
            var at = citationLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.CitationReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.CitationNum, r.Description, r.IsIssued })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Citation", r.Id, r.RecordNumber, NumberOr(r.CitationNum, r.RecordNumber), r.Description,
                    r.IsIssued ? "Issued" : "Pending", at)));
        }
        if (nameLocks.Count > 0)
        {
            var at = nameLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.NameReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && r.MergedIntoNameId == null && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.NameType, r.FirstName, r.LastOrBusinessName })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Name", r.Id, r.RecordNumber, NameIdentifier(r.NameType, r.FirstName, r.LastOrBusinessName, r.RecordNumber),
                    null, null, at)));
        }

        return new MyLocksDto(rows.OrderBy(l => l.LockedAtUtc).ThenBy(l => l.RecordType, StringComparer.Ordinal)
            .ThenBy(l => l.RecordNumber).ToList());
    }

    private static string NumberOr(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number.Trim();

    private static string NameIdentifier(string nameType, string? first, string last, long recordNumber)
    {
        last = last.Trim();
        if (string.IsNullOrWhiteSpace(last))
            return $"#{recordNumber}";
        if (nameType.Equals("Business", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(first))
            return last;
        return $"{last}, {first.Trim()}";
    }

    private sealed record HeldLock(Guid Id, DateTime AtUtc);
}
