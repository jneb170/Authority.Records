using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

public sealed class GetJurisdictionAuditLogsHandler : IRequestHandler<GetJurisdictionAuditLogsQuery, AuditLogQueryResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IUserLookupService _userLookupService;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IAuditIdentifierTokenLookup? _identifierLookup;
    private readonly AuditIdentifierLookupLimiter? _lookupLimiter;
    private readonly IInterfaceConnectorRegistry? _connectors;

    public GetJurisdictionAuditLogsHandler(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        IUserLookupService userLookupService,
        ICurrentUserContext? currentUser = null,
        IAuditIdentifierTokenLookup? identifierLookup = null,
        AuditIdentifierLookupLimiter? lookupLimiter = null,
        IInterfaceConnectorRegistry? connectors = null)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _userLookupService = userLookupService;
        _currentUser = currentUser;
        _identifierLookup = identifierLookup;
        _lookupLimiter = lookupLimiter;
        _connectors = connectors;
    }

    public async Task<AuditLogQueryResult> Handle(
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

        // The identifier lookup (roadmap 1.4 PR 6b2): its tokens under every readable identifier key, within the user's hourly
        // limit. The value is used here and nowhere else: the row this search writes holds its token (AuditLogSearchRequest).
        var identifierTokens = string.IsNullOrWhiteSpace(request.Request.Identifier)
            ? null
            : await IdentifierTokensAsync(request.Request, agencyId, cancellationToken);

        return await AuditLogQueryExecutor.ExecuteAsync(
            _db, query, scopedRequest, _userLookupService, managesAudit, cancellationToken, linkAccess: _db.Access,
            currentUser: _currentUser, identifierTokens: identifierTokens, connectors: _connectors);
    }

    /// <summary>
    /// The tokens of the identifier looked up, once the user is found within the agency's hourly limit
    /// (<c>AuditIdentifierLookupsPerHour</c>): a different identifier past it is refused, the same one again within its hour
    /// is not counted twice. The value is tokenized before the limit is checked only to name it to the limiter by its token.
    /// </summary>
    private async Task<IReadOnlyList<string>> IdentifierTokensAsync(
        AuditLogSearchRequest request, Guid agencyId, CancellationToken cancellationToken)
    {
        if (_identifierLookup is null || _lookupLimiter is null)
            throw new InvalidOperationException("The identifier lookup is not available on this host.");
        if (!AuditIdentifierLookups.TryParseKind(request.IdentifierKind, out var kind))
            throw new InvalidOperationException("The identifier lookup needs a kind of identifier it takes.");
        var userId = _tenantProvider.GetUserId();
        if (userId == Guid.Empty)
            throw new UnauthorizedAccessException("The identifier lookup is made by a signed-in user.");

        var tokens = await _identifierLookup.TokensForAsync(kind, request.Identifier!, cancellationToken);
        if (tokens.Count == 0)
            throw new InvalidOperationException("No identifier key can be read, so nothing can be looked up.");

        var limit = (await AuditSettings.ReadAsync(_db, agencyId, cancellationToken)).IdentifierLookupsPerHour;
        if (!_lookupLimiter.TryTake(userId, tokens[0], limit, out var retryAfter))
            throw new AuditLookupLimitExceededException(limit, retryAfter);
        return tokens;
    }
}
