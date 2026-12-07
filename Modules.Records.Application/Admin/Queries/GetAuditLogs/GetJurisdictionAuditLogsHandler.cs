using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

public sealed class GetJurisdictionAuditLogsHandler : IRequestHandler<GetJurisdictionAuditLogsQuery, AuditLogQueryResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IUserLookupService _userLookupService;
    private readonly ICurrentUserContext? _currentUser;

    public GetJurisdictionAuditLogsHandler(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        IUserLookupService userLookupService,
        ICurrentUserContext? currentUser = null)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _userLookupService = userLookupService;
        _currentUser = currentUser;
    }

    public Task<AuditLogQueryResult> Handle(
        GetJurisdictionAuditLogsQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var scopedRequest = request.Request with
        {
            Scope = AuditLogScopes.Jurisdiction,
            JurisdictionId = jurisdictionId
        };

        // An agency admin sees their active agency's trail plus jurisdiction-wide rows (shared
        // names and locations, system work), never another agency's incidents, arrests or
        // citations (issue #118).
        var agencyId = _tenantProvider.GetAgencyId();

        var query = _db.AuditLogReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId)
            .Where(x => x.AgencyId == null || x.AgencyId == agencyId);

        // Audit-read and integrity rows, and the audit settings' history, for those who manage the log (D20); none without a
        // user to ask.
        var managesAudit = _currentUser?.HasPermission(Permissions.AuditManage) == true;

        return AuditLogQueryExecutor.ExecuteAsync(
            _db, query, scopedRequest, _userLookupService, managesAudit, cancellationToken, linkAccess: _db.Access,
            currentUser: _currentUser);
    }
}
