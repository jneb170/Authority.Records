using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// An officer named on a report (post-MVP item 1), as the report keeps them: <see cref="Role"/> is <c>Reporting</c> or
/// <c>Assisting</c> on an incident, <c>Arresting</c>, <c>Transporting</c> or <c>Assisting</c> on an arrest (PR 2);
/// <see cref="UserId"/> null for an officer of another agency, whose <see cref="OtherAgency"/> says which. Name and badge
/// are as they were when the officer was named.
/// </summary>
public sealed record OfficerOfRecordDto(Guid Id, string Role, Guid? UserId, string Name, string? BadgeNumber, string? OtherAgency);

/// <summary>
/// Reads the officers named on incidents and arrests, the officer who answers for the record first (the reporting or
/// arresting officer), then an arrest's transporting officer, then the assisting officers in order.
/// </summary>
public static class OfficersOfRecordReader
{
    public static async Task<IReadOnlyList<OfficerOfRecordDto>> ForIncidentAsync(IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
        => (await ForIncidentsAsync(db, [incidentId], cancellationToken)).GetValueOrDefault(incidentId) ?? [];

    public static Task<Dictionary<Guid, IReadOnlyList<OfficerOfRecordDto>>> ForIncidentsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
        => ForAsync(db, RestrictableRecordTypes.Incident, incidentIds, cancellationToken);

    public static async Task<IReadOnlyList<OfficerOfRecordDto>> ForArrestAsync(IApplicationDbContext db, Guid arrestId, CancellationToken cancellationToken)
        => (await ForArrestsAsync(db, [arrestId], cancellationToken)).GetValueOrDefault(arrestId) ?? [];

    public static Task<Dictionary<Guid, IReadOnlyList<OfficerOfRecordDto>>> ForArrestsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken)
        => ForAsync(db, RestrictableRecordTypes.Arrest, arrestIds, cancellationToken);

    /// <summary>A field contact's officers (roadmap 1.17, A6): the reporting officer, then the others present.</summary>
    public static Task<Dictionary<Guid, IReadOnlyList<OfficerOfRecordDto>>> ForFieldContactsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken)
        => ForAsync(db, RestrictableRecordTypes.FieldContact, contactIds, cancellationToken);

    private static async Task<Dictionary<Guid, IReadOnlyList<OfficerOfRecordDto>>> ForAsync(
        IApplicationDbContext db, string ownerType, IReadOnlyCollection<Guid> ownerIds, CancellationToken cancellationToken)
    {
        if (ownerIds.Count == 0)
            return [];
        var ids = ownerIds.ToList();
        var rows = await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == ownerType && ids.Contains(o.OwnerId))
            .Select(o => new { o.OwnerId, o.Id, o.Role, o.UserId, o.Name, o.BadgeNumber, o.OtherAgency, o.Position })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(o => o.OwnerId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OfficerOfRecordDto>)g
                .OrderBy(o => RecordOfficers.RoleOrder(o.Role)).ThenBy(o => o.Position)
                .Select(o => new OfficerOfRecordDto(o.Id, o.Role, o.UserId, o.Name, o.BadgeNumber, o.OtherAgency))
                .ToList());
    }
}
