using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCaseById;

/// <summary>
/// A case by its own id, as <c>GetCaseByIncidentQuery</c> reads it: its history, activity log and tasks (1.25 slice
/// D, so a client can read a case back after changing it). Null when the case is not found or the caller cannot see
/// it.
/// </summary>
[RequiresPermission(Permissions.CaseRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId), OpensRecord = true)]
public sealed record GetCaseByIdQuery(Guid CaseId) : IRequest<CaseDetailDto?>
{
    /// <summary>
    /// The case as recorded, with no victim pseudonym honoured (roadmap 1.27): for the prints, which substitute
    /// pseudonyms themselves. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

public sealed class GetCaseByIdHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users,
    ICurrentUserContext currentUser) : IRequestHandler<GetCaseByIdQuery, CaseDetailDto?>
{
    public async Task<CaseDetailDto?> Handle(GetCaseByIdQuery request, CancellationToken cancellationToken)
    {
        var row = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(c => c.Id == request.CaseId, cancellationToken);

        return row is null ? null : await CaseDetailReader.ReadAsync(db, users, currentUser, row, cancellationToken, request.AsRecorded);
    }
}
