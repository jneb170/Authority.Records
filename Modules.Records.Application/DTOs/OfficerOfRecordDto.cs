using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// An officer named on a report (post-MVP item 1), as the report keeps them: <see cref="Role"/> is
/// <c>Reporting</c> or <c>Assisting</c>; <see cref="UserId"/> null for an officer of another agency, whose
/// <see cref="OtherAgency"/> says which. Name and badge are as they were when the officer was named.
/// </summary>
public sealed record OfficerOfRecordDto(Guid Id, string Role, Guid? UserId, string Name, string? BadgeNumber, string? OtherAgency);

/// <summary>Reads the officers named on incidents, the reporting officer first, then the assisting officers in order.</summary>
public static class OfficersOfRecordReader
{
    public static async Task<IReadOnlyList<OfficerOfRecordDto>> ForIncidentAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
        => (await ForIncidentsAsync(db, [incidentId], cancellationToken)).GetValueOrDefault(incidentId) ?? [];

    public static async Task<Dictionary<Guid, IReadOnlyList<OfficerOfRecordDto>>> ForIncidentsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return [];
        var ids = incidentIds.ToList();
        var rows = await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && ids.Contains(o.OwnerId))
            .Select(o => new { o.OwnerId, o.Id, o.Role, o.UserId, o.Name, o.BadgeNumber, o.OtherAgency, o.Position })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(o => o.OwnerId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OfficerOfRecordDto>)g
                .OrderBy(o => o.Role == OfficerOfRecordRoles.Reporting ? 0 : 1).ThenBy(o => o.Position)
                .Select(o => new OfficerOfRecordDto(o.Id, o.Role, o.UserId, o.Name, o.BadgeNumber, o.OtherAgency))
                .ToList());
    }
}
