using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNameLastReport;

public sealed class GetNameLastReportHandler : IRequestHandler<GetNameLastReportQuery, NameLastReportDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyModules _modules;
    private readonly IAgencyWallClock _clock;

    public GetNameLastReportHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyModules modules, IAgencyWallClock clock)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _modules = modules;
        _clock = clock;
    }

    public async Task<NameLastReportDto?> Handle(GetNameLastReportQuery request, CancellationToken cancellationToken)
    {
        var access = _db.Access;
        if (!_currentUser.HasPermission(Permissions.RecordsRead))
            throw PermissionRefusal.For(_modules, access.AgencyId, Permissions.RecordsRead);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // Through the filters, as the name's own read: a deleted name, or one that is only a juvenile subject the caller may not see
        // (roadmap 1.3, D15), is not found.
        if (await _db.Names.AsNoTracking()
                .Where(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId)
                .Select(n => new { n.FirstName, n.MiddleName, n.LastOrBusinessName, n.DateOfBirth })
                .FirstOrDefaultAsync(cancellationToken) is not { } name)
            return null;

        var last = await LastReports.OfNameAsync(
            _db, _currentUser, _clock, jurisdictionId, request.NameId,
            ScreenSubstitution.PrintedName(name.FirstName, name.MiddleName, name.LastOrBusinessName), name.DateOfBirth, cancellationToken);
        var readable = access.ReadableReportTypes;
        return new NameLastReportDto(last, LastReports.Types.Where(t => !readable.Contains(t)).ToList());
    }
}
