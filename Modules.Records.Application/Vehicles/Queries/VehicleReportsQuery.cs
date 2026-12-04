using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Vehicles.Queries;

/// <summary>
/// The reports a vehicle is on, newest first, limited to the caller's agency and to reports the caller can see
/// (<c>WhereVisibleTo</c>): the vehicle is shared by the jurisdiction, but another agency's reports are not (roadmap 1.9,
/// D20). Null when the vehicle is not visible to the caller. Each record type the caller cannot read is withheld (null),
/// never shown as none: the property entries of items naming the vehicle (D24) need <see cref="Permissions.PropertyRead"/>.
/// Citation links come with PR 7.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record GetVehicleReportsQuery(Guid VehicleId) : IRequest<VehicleReportsDto?>;

/// <param name="Involvements">The vehicle's involvements on the caller's agency's reports.</param>
/// <param name="PropertyInvolvements">Property entries of items naming the vehicle (stolen, recovered ...); null without the property read.</param>
public sealed record VehicleReportsDto(
    IReadOnlyList<InvolvementDto> Involvements,
    IReadOnlyList<InvolvementDto>? PropertyInvolvements);

public sealed class GetVehicleReportsHandler : IRequestHandler<GetVehicleReportsQuery, VehicleReportsDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetVehicleReportsHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<VehicleReportsDto?> Handle(GetVehicleReportsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // Through the filters: a deleted vehicle, or another agency's unidentified one (D1), is not found.
        if (!await _db.Vehicles.AsNoTracking().AnyAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken))
            return null;

        var access = _db.Access;
        var involvements = await ListAsync(_db.InvolvementReadModels.AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.IndexType == MasterIndexTypes.Vehicle && x.IndexEntryId == request.VehicleId)
            .WhereVisibleTo(access, _db), cancellationToken);

        IReadOnlyList<InvolvementDto>? property = null;
        if (_currentUser.HasPermission(Permissions.PropertyRead))
        {
            // Items through their filters: a deleted item, or another agency's that cannot be told apart, is left out.
            var items = _db.PropertyItems.AsNoTracking().Where(p => p.VehicleId == request.VehicleId).Select(p => p.Id);
            property = await ListAsync(_db.InvolvementReadModels.AsNoTracking()
                .Where(x => x.JurisdictionId == jurisdictionId && x.IndexType == MasterIndexTypes.Property && items.Contains(x.IndexEntryId))
                .WhereVisibleTo(access, _db), cancellationToken);
        }

        return new VehicleReportsDto(involvements, property);
    }

    /// <summary>
    /// Newest first, sorted after loading: InvolvedOn is a calendar date and LinkedAtUtc an instant, which PostgreSQL will
    /// not coalesce in one expression. A deleted report drops out (no number), as on a name's reports.
    /// </summary>
    private async Task<IReadOnlyList<InvolvementDto>> ListAsync(
        IQueryable<ReadModels.InvolvementReadModel> query, CancellationToken cancellationToken)
    {
        var rows = (await query.ToListAsync(cancellationToken))
            .OrderByDescending(x => x.InvolvedOn ?? x.LinkedAtUtc)
            .ThenByDescending(x => x.LinkedAtUtc)
            .ToList();
        var dtos = await InvolvementDtoMapper.ToDtosAsync(_db, rows, cancellationToken);
        return dtos.Where(x => x.OwnerRecordNumber is not null).ToList();
    }
}
