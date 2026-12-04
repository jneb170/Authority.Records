using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;

public sealed class GetInvolvementsByOwnerHandler
    : IRequestHandler<GetInvolvementsByOwnerQuery, IReadOnlyList<InvolvementDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetInvolvementsByOwnerHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<InvolvementDto>> Handle(
        GetInvolvementsByOwnerQuery request,
        CancellationToken cancellationToken)
    {
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken))
            return [];

        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var query = _dbContext.InvolvementReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId
                        && x.OwnerType == request.OwnerType
                        && x.OwnerId == request.OwnerId)
            .WhereVisibleTo(_dbContext.Access, _dbContext);

        if (!string.IsNullOrWhiteSpace(request.IndexType))
            query = query.Where(x => x.IndexType == request.IndexType);

        var rows = await query.ToListAsync(cancellationToken);
        rows = await WithoutDeletedEntriesAsync(rows, cancellationToken);
        var dtos = await InvolvementDtoMapper.ToDtosAsync(_dbContext, rows, cancellationToken);

        return dtos
            .OrderBy(x => x.IndexType, StringComparer.Ordinal)
            .ThenBy(x => x.RoleLabel ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.SequenceNumber)
            .ToList();
    }

    /// <summary>
    /// A deleted name or location is out of the index until it is restored. Its involvements
    /// are kept, so a restore brings them back, but the report does not list them meanwhile.
    /// The index tables' soft-delete filter hides the deleted entries here.
    /// </summary>
    private async Task<List<InvolvementReadModel>> WithoutDeletedEntriesAsync(
        List<InvolvementReadModel> rows,
        CancellationToken cancellationToken)
    {
        var nameIds = EntryIds(rows, MasterIndexTypes.Name);
        var locationIds = EntryIds(rows, MasterIndexTypes.Location);
        var propertyIds = EntryIds(rows, MasterIndexTypes.Property);
        var vehicleIds = EntryIds(rows, MasterIndexTypes.Vehicle);

        HashSet<Guid> liveNames = nameIds.Count == 0
            ? []
            : (await _dbContext.Names.AsNoTracking()
                .Where(n => nameIds.Contains(n.Id))
                .Select(n => n.Id)
                .ToListAsync(cancellationToken)).ToHashSet();
        HashSet<Guid> liveLocations = locationIds.Count == 0
            ? []
            : (await _dbContext.Locations.AsNoTracking()
                .Where(l => locationIds.Contains(l.Id))
                .Select(l => l.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        // Property items through their filters too: deleted ones, and another agency's items that
        // cannot be told apart, are left out (roadmap 1.10, D6).
        HashSet<Guid> liveProperty = propertyIds.Count == 0
            ? []
            : (await _dbContext.PropertyItems.AsNoTracking()
                .Where(p => propertyIds.Contains(p.Id))
                .Select(p => p.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        // Vehicles through their filters too: deleted ones, and another agency's unidentified ones (roadmap 1.9, D1).
        HashSet<Guid> liveVehicles = vehicleIds.Count == 0
            ? []
            : (await _dbContext.Vehicles.AsNoTracking()
                .Where(v => vehicleIds.Contains(v.Id))
                .Select(v => v.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        return rows.Where(r => r.IndexType switch
        {
            MasterIndexTypes.Property => liveProperty.Contains(r.IndexEntryId),
            MasterIndexTypes.Vehicle => liveVehicles.Contains(r.IndexEntryId),
            MasterIndexTypes.Name => liveNames.Contains(r.IndexEntryId),
            MasterIndexTypes.Location => liveLocations.Contains(r.IndexEntryId),
            _ => true
        }).ToList();
    }

    private static List<Guid> EntryIds(IEnumerable<InvolvementReadModel> rows, string indexType) =>
        rows.Where(r => r.IndexType == indexType).Select(r => r.IndexEntryId).Distinct().ToList();
}
