using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

public sealed class GetSuperAuditLogsHandler : IRequestHandler<GetSuperAuditLogsQuery, AuditLogQueryResult>
{
    private readonly IApplicationDbContext _db;
    private readonly IUserLookupService _userLookupService;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IInterfaceConnectorRegistry? _connectors;

    public GetSuperAuditLogsHandler(
        IApplicationDbContext db,
        IUserLookupService userLookupService,
        ICurrentUserContext? currentUser = null,
        IInterfaceConnectorRegistry? connectors = null)
    {
        _db = db;
        _userLookupService = userLookupService;
        _currentUser = currentUser;
        _connectors = connectors;
    }

    public Task<AuditLogQueryResult> Handle(
        GetSuperAuditLogsQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<AuditLogReadModel> query = _db.AuditLogReadModels
            .AsNoTracking();

        query = request.Request.Scope switch
        {
            AuditLogScopes.System => query.Where(x => x.JurisdictionId == null),
            AuditLogScopes.Jurisdiction when request.Request.JurisdictionId.HasValue
                => query.Where(x => x.JurisdictionId == request.Request.JurisdictionId),
            AuditLogScopes.Jurisdiction
                => query.Where(x => x.JurisdictionId != null),
            _ => query
        };

        // Super manages the trail outside any one agency with super.audit-manage (D20), as an agency's audit managers do theirs.
        var managesAudit = _currentUser?.HasPermission(Permissions.SuperAuditManage) == true;

        // No agency: every row tied to an incident with a victim pseudonym in force has its text withheld (roadmap 1.27 PR 3).
        return AuditLogQueryExecutor.ExecuteAsync(_db, query, request.Request, _userLookupService, managesAudit, cancellationToken,
            currentUser: _currentUser, connectors: _connectors);
    }
}
