using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;

/// <summary>
/// What keeps a citation from being issued, by the same rule <c>IssueCitationCommand</c> enforces.
/// Empty when it can be issued. For an issued citation it lists only what the law requires and the
/// record lacks today (a citation issued before the rule existed), which the printed form marks as not
/// valid; the agency's current settings are not applied to it, see <see cref="CitationIssuePolicy.LegalMinimum"/>.
/// Null when the citation is not found.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetCitationIssueProblemsQuery(Guid CitationId) : IRequest<IReadOnlyList<CitationIssueProblem>?>;
