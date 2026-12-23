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

namespace Modules.Records.Application.PropertyItems.Queries.GetPropertyItemReports;

/// <summary>
/// The reports a property item is on, newest first, limited to the caller's agency and to reports the caller can see
/// (<c>WhereVisibleTo</c>): the item is shared by the jurisdiction, but another agency's reports are not (roadmap 1.10).
/// Null when the item is not visible to the caller. Needs <see cref="Permissions.RecordsRead"/> as well, as every
/// report's people and property do: without it the request is refused before the item is looked up, never answered
/// with none. Each report type the caller cannot read is withheld, never shown as none, as on a vehicle's reports (#515):
/// <see cref="PropertyItemReportsDto.Involvements"/> is null when the caller can read no report type, and each report
/// type an item can be on (incidents, arrests and citations) that the caller cannot read is named in
/// <see cref="PropertyItemReportsDto.WithheldReportTypes"/>, so a list without its entries is not taken for none.
/// A report that shows the vehicle this item is only as one that leads back to a victim with a pseudonym (the owner's ruling of 23
/// December 2026) is left out, and nothing says so, as on the vehicle's own page.
/// </summary>
[RequiresPermission(Permissions.PropertyRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record GetPropertyItemReportsQuery(Guid PropertyItemId) : IRequest<PropertyItemReportsDto?>;

/// <param name="Involvements">
/// The item's entries on the caller's agency's reports; null, withheld, when the caller can read no report type.
/// </param>
/// <param name="WithheldReportTypes">
/// The report types whose entries the list leaves out because the caller cannot read them (<c>Incident</c>,
/// <c>Arrest</c>, <c>Citation</c>), in that order; empty when nothing is withheld.
/// </param>
public sealed record PropertyItemReportsDto(
    IReadOnlyList<InvolvementDto>? Involvements,
    IReadOnlyList<string> WithheldReportTypes);

public sealed class GetPropertyItemReportsHandler : IRequestHandler<GetPropertyItemReportsQuery, PropertyItemReportsDto?>
{
    private static readonly IReadOnlyList<string> ReportTypes =
        [InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation];

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyModules _modules;

    public GetPropertyItemReportsHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyModules modules)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _modules = modules;
    }

    public async Task<PropertyItemReportsDto?> Handle(GetPropertyItemReportsQuery request, CancellationToken cancellationToken)
    {
        // What hangs off a report (its people and property) needs records.read, as the index entry's reports always have:
        // refused before the item is looked up, so a role without it learns nothing of the item here.
        var access = _db.Access;
        if (!_currentUser.HasPermission(Permissions.RecordsRead))
            throw PermissionRefusal.For(_modules, access.AgencyId, Permissions.RecordsRead);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // Through the filters, as the item's own read: a deleted item, or another agency's that cannot be told apart, is
        // not found.
        if (await _db.PropertyItems.AsNoTracking()
                .Where(p => p.Id == request.PropertyItemId && p.JurisdictionId == jurisdictionId)
                .Select(p => new { p.VehicleId }).FirstOrDefaultAsync(cancellationToken) is not { } item)
            return null;

        var readable = access.ReadableReportTypes;
        var involvements = readable.Count > 0
            ? await InvolvementDtoMapper.ListNewestFirstAsync(_db, _db.InvolvementReadModels.AsNoTracking()
                .Where(x => x.JurisdictionId == jurisdictionId
                            && x.IndexType == MasterIndexTypes.Property
                            && x.IndexEntryId == request.PropertyItemId)
                .WhereVisibleTo(access, _db), cancellationToken)
            : null;
        if (involvements is not null && item.VehicleId is { } vehicleId)
        {
            var hiding = await ScreenPseudonyms.ReportsHidingVehicleAsync(
                _db, _currentUser, vehicleId, involvements.Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);
            if (hiding.Count > 0)
                involvements = involvements.Where(i => !hiding.Contains((i.OwnerType, i.OwnerId))).ToList();
        }

        var withheld = ReportTypes.Where(t => !readable.Contains(t)).ToList();
        return new PropertyItemReportsDto(involvements, withheld);
    }
}
