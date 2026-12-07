using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCaseByIncident;

/// <summary>The case on an incident (by the incident's record number), with its history, activity log and tasks; null when none is open.</summary>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentRecordNumber), OpensRecord = true)]
public sealed record GetCaseByIncidentQuery(long IncidentRecordNumber) : IRequest<CaseDetailDto?>
{
    /// <summary>
    /// The case as recorded, with no victim pseudonym honoured (roadmap 1.27): for the prints, which substitute
    /// pseudonyms themselves. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

public sealed class GetCaseByIncidentHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users,
    ICurrentUserContext currentUser) : IRequestHandler<GetCaseByIncidentQuery, CaseDetailDto?>
{
    public async Task<CaseDetailDto?> Handle(GetCaseByIncidentQuery request, CancellationToken cancellationToken)
    {
        var row = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(c => c.IncidentRecordNumber == request.IncidentRecordNumber, cancellationToken);
        if (row is null)
            return null;
        // Addressed by its incident's number, a case is not found by a reader who may not see that incident: one who sees the
        // case only through the unit it is assigned to (owner, 6 December 2026). The request names the incident (its audit
        // subject), so answering would record an open of a restricted incident they do not qualify for; they open the case
        // by its own id. The prints read it as recorded inside their own request, which decides this itself.
        if (!request.AsRecorded && await CaseVisibility.IsIncidentHiddenAsync(db, row.IncidentId, cancellationToken))
            return null;

        return await CaseDetailReader.ReadAsync(db, users, currentUser, row, cancellationToken, request.AsRecorded);
    }
}
