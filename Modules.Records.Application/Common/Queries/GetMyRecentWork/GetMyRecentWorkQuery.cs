using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Queries.GetMyRecentWork;

/// <summary>
/// The signed-in user's own work for the home page (roadmap 2.2): their unfinished reports (the incidents, arrests and
/// citations they started that are still drafts, and the incident reports returned to them) and the last records they
/// created or changed, whoever changed them since. Only the user's own: unlike the classic home's activity feed (removed
/// in classic retirement A1) it never falls back to the agency's latest records, and no row says what a colleague did.
/// </summary>
/// <remarks>
/// It takes nothing: the user, the agency and the jurisdiction are the session's, and each section holds at most
/// <see cref="RowsPerSection"/> rows, so a client can neither choose whose work it reads nor widen what the audit row
/// names. Each record type is read only by holders of its read permission, its module switched on, and record
/// restrictions apply as on the lists (<c>WhereVisibleTo</c>). Audited as a list naming exactly the rows it returns.
/// </remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetMyRecentWorkQuery : IRequest<MyRecentWorkDto>
{
    /// <summary>The most rows each section returns, and the home page shows.</summary>
    public const int RowsPerSection = 10;
}
