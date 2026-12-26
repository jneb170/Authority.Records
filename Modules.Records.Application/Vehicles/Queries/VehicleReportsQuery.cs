using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.Queries;

/// <summary>
/// The reports a vehicle is on, newest first, limited to the caller's agency and to reports the caller can see
/// (<c>WhereVisibleTo</c>): the vehicle is shared by the jurisdiction, but another agency's reports are not (roadmap 1.9,
/// D20). Null when the vehicle is not visible to the caller. Each record type the caller cannot read is withheld, never
/// shown as none (#515): the vehicle's entries are null when the caller can read none of the report types a vehicle is put
/// on (incidents and arrests), the property entries of items naming the vehicle (D24) are null without
/// <see cref="Permissions.PropertyRead"/> or a readable report type, and each report type the lists could hold that the
/// caller cannot read is named in <see cref="VehicleReportsDto.WithheldReportTypes"/>, so a list without its entries is not
/// taken for none. The issued citations linked to the vehicle (PR 7, D16) are listed with <see cref="Permissions.CitationRead"/>
/// and null, withheld, without it. A report that shows this vehicle to the caller only as one that leads back to a victim with a
/// pseudonym (the owner's ruling of 23 December 2026) is left out, and nothing says so: the vehicle says whose it is.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record GetVehicleReportsQuery(Guid VehicleId) : IRequest<VehicleReportsDto?>;

/// <param name="Involvements">
/// The vehicle's involvements on the caller's agency's reports; null, withheld, when the caller can read none of the report
/// types a vehicle is put on.
/// </param>
/// <param name="PropertyInvolvements">
/// Property entries of items naming the vehicle (stolen, recovered ...); null without the property read, or when the caller
/// can read no report type.
/// </param>
/// <param name="WithheldReportTypes">
/// The report types whose entries the lists leave out because the caller cannot read them (<c>Incident</c>, <c>Arrest</c>,
/// <c>Citation</c>), in that order; empty when nothing is withheld.
/// </param>
/// <param name="CitationLinks">
/// The caller's agency's citations whose vehicle is linked to this vehicle (D16), newest link first; null, withheld, without
/// the citation read.
/// </param>
/// <param name="LastReport">
/// The newest report in these lists, by the report's own date (roadmap 4.13); null when they hold none.
/// </param>
public sealed record VehicleReportsDto(
    IReadOnlyList<InvolvementDto>? Involvements,
    IReadOnlyList<InvolvementDto>? PropertyInvolvements,
    IReadOnlyList<string> WithheldReportTypes,
    IReadOnlyList<VehicleCitationLinkDto>? CitationLinks = null,
    LastReportDto? LastReport = null);

/// <summary>An issued citation whose vehicle is linked to the vehicle (roadmap 1.9, D16). Never the plate the link read.</summary>
/// <param name="LinkedBy"><c>Indexer</c> or <c>User</c>.</param>
public sealed record VehicleCitationLinkDto(
    Guid CitationId,
    string CitationNumber,
    DateTime? IssuedAtUtc,
    string LinkedBy,
    DateTime LinkedAtUtc);

public sealed class GetVehicleReportsHandler : IRequestHandler<GetVehicleReportsQuery, VehicleReportsDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _clock;

    public GetVehicleReportsHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyWallClock clock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<VehicleReportsDto?> Handle(GetVehicleReportsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // Through the filters: a deleted vehicle, or another agency's unidentified one (D1), is not found.
        if (!await _db.Vehicles.AsNoTracking().AnyAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken))
            return null;

        var access = _db.Access;
        var readable = access.ReadableReportTypes;
        var vehicleReports = VehicleInvolvement.OwnerTypes;
        IReadOnlyList<InvolvementDto>? involvements = vehicleReports.Any(readable.Contains)
            ? await InvolvementDtoMapper.ListNewestFirstAsync(_db, _db.InvolvementReadModels.AsNoTracking()
                .Where(x => x.JurisdictionId == jurisdictionId && x.IndexType == MasterIndexTypes.Vehicle && x.IndexEntryId == request.VehicleId)
                .WhereVisibleTo(access, _db), cancellationToken)
            : null;

        IReadOnlyList<InvolvementDto>? property = null;
        var canReadProperty = _currentUser.HasPermission(Permissions.PropertyRead);
        if (canReadProperty && readable.Count > 0)
        {
            // Items through their filters: a deleted item, or another agency's that cannot be told apart, is left out.
            var items = _db.PropertyItems.AsNoTracking().Where(p => p.VehicleId == request.VehicleId).Select(p => p.Id);
            property = await InvolvementDtoMapper.ListNewestFirstAsync(_db, _db.InvolvementReadModels.AsNoTracking()
                .Where(x => x.JurisdictionId == jurisdictionId && x.IndexType == MasterIndexTypes.Property && items.Contains(x.IndexEntryId))
                .WhereVisibleTo(access, _db), cancellationToken);
        }

        var hiding = await ScreenPseudonyms.ReportsHidingVehicleAsync(_db, _currentUser, request.VehicleId,
            (involvements ?? []).Concat(property ?? []).Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);
        if (hiding.Count > 0)
        {
            involvements = involvements?.Where(i => !hiding.Contains((i.OwnerType, i.OwnerId))).ToList();
            property = property?.Where(i => !hiding.Contains((i.OwnerType, i.OwnerId))).ToList();
        }

        // Citation links (D16): the agency's own (the agency filter), each through its citation's visibility.
        IReadOnlyList<VehicleCitationLinkDto>? citations = null;
        if (readable.Contains(InvolvementOwnerTypes.Citation))
        {
            var visible = _db.Citations.AsNoTracking().WhereVisibleTo(access);
            citations = await (
                    from l in _db.CitationVehicleLinks.AsNoTracking()
                    where l.VehicleId == request.VehicleId && l.State == CitationVehicleLinkStates.Linked
                    join c in visible on l.CitationId equals c.Id
                    orderby l.LinkedAtUtc descending, l.Id
                    select new VehicleCitationLinkDto(c.Id, c.CitationNum, c.IssuedAtUtc, l.LinkedBy, l.LinkedAtUtc))
                .ToListAsync(cancellationToken);
        }

        // Among what the lists hold, so nothing left out of them above is told of here.
        var last = await LastReports.AmongAsync(_db, _clock,
            (involvements ?? []).Concat(property ?? []).Select(i => (i.OwnerType, i.OwnerId))
                .Concat((citations ?? []).Select(c => (InvolvementOwnerTypes.Citation, c.CitationId))),
            cancellationToken);

        // Every report type the lists could hold (a citation through its links, and as a property entry), less those the
        // caller reads.
        var withheld = LastReports.Types.Where(t => !readable.Contains(t)).ToList();
        return new VehicleReportsDto(involvements, property, withheld, citations, last);
    }
}
