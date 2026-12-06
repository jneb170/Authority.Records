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

        return await CaseDetailReader.ReadAsync(db, users, currentUser, row, cancellationToken, request.AsRecorded);
    }
}
