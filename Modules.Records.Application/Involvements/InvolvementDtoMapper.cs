using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements;

/// <summary>
/// Resolves report numbers and role labels for a page of involvement rows. A report that is
/// deleted, or not visible to the reader's agency, resolves to no number
/// (<see cref="InvolvementDto.OwnerRecordNumber"/> is null). The incident read model keeps
/// deleted incidents, so they are excluded here to match arrests and citations, whose read
/// models drop them.
/// </summary>
internal static class InvolvementDtoMapper
{
    public static async Task<IReadOnlyList<InvolvementDto>> ToDtosAsync(
        IApplicationDbContext db,
        IReadOnlyList<InvolvementReadModel> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];

        var owners = new Dictionary<Guid, (long RecordNumber, string Number)>();

        var incidentIds = OwnerIds(rows, InvolvementOwnerTypes.Incident);
        if (incidentIds.Count > 0)
        {
            foreach (var x in await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                         .Where(i => incidentIds.Contains(i.Id) && !i.IsDeleted)
                         .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum })
                         .ToListAsync(cancellationToken))
                owners[x.Id] = (x.RecordNumber, x.IncidentNum);
        }

        var arrestIds = OwnerIds(rows, InvolvementOwnerTypes.Arrest);
        if (arrestIds.Count > 0)
        {
            foreach (var x in await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                         .Where(a => arrestIds.Contains(a.Id))
                         .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum })
                         .ToListAsync(cancellationToken))
                owners[x.Id] = (x.RecordNumber, x.ArrestNum);
        }

        var citationIds = OwnerIds(rows, InvolvementOwnerTypes.Citation);
        if (citationIds.Count > 0)
        {
            foreach (var x in await db.CitationReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                         .Where(c => citationIds.Contains(c.Id))
                         .Select(c => new { c.Id, c.RecordNumber, c.CitationNum })
                         .ToListAsync(cancellationToken))
                owners[x.Id] = (x.RecordNumber, x.CitationNum);
        }

        var roleIds = rows.Select(r => r.RoleId).Distinct().ToList();
        var roles = await db.PicklistItems.AsNoTracking()
            .Where(p => roleIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Value, p.Label })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        return rows.Select(r =>
        {
            var hasOwner = owners.TryGetValue(r.OwnerId, out var owner);
            roles.TryGetValue(r.RoleId, out var role);
            return new InvolvementDto(
                r.Id,
                r.IndexType,
                r.IndexEntryId,
                r.OwnerType,
                r.OwnerId,
                hasOwner ? owner.RecordNumber : null,
                hasOwner && !string.IsNullOrEmpty(owner.Number) ? owner.Number : null,
                r.RoleId,
                role?.Value,
                role?.Label,
                r.SequenceNumber,
                r.InvolvedOn,
                r.LinkedAtUtc);
        }).ToList();
    }

    /// <summary>
    /// The rows of <paramref name="query"/> as DTOs, newest first, without those on a deleted report (no number), which
    /// come back if it is restored. Sorted after loading (every row is loaded anyway): InvolvedOn is a calendar date and
    /// LinkedAtUtc an instant, which PostgreSQL stores as timestamp without and with time zone and refuses to coalesce in
    /// one expression (roadmap 1.6D). In memory the two compare by their digits, as SQLite compared them.
    /// </summary>
    public static async Task<IReadOnlyList<InvolvementDto>> ListNewestFirstAsync(
        IApplicationDbContext db,
        IQueryable<InvolvementReadModel> query,
        CancellationToken cancellationToken)
    {
        var rows = (await query.ToListAsync(cancellationToken))
            .OrderByDescending(x => x.InvolvedOn ?? x.LinkedAtUtc)
            .ThenByDescending(x => x.LinkedAtUtc)
            .ToList();
        var dtos = await ToDtosAsync(db, rows, cancellationToken);
        return dtos.Where(x => x.OwnerRecordNumber is not null).ToList();
    }

    private static List<Guid> OwnerIds(IEnumerable<InvolvementReadModel> rows, string ownerType) =>
        rows.Where(r => r.OwnerType == ownerType).Select(r => r.OwnerId).Distinct().ToList();
}
