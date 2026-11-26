using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;

/// <summary>
/// Warnings about a citation that has already been issued, which do not make it invalid and do not
/// change what prints (<see cref="CitationIssueRequirements.IssuedWarnings"/>): today, a court appearance
/// sooner than the state's floor, for a citation issued before that floor was enforced. Empty for a
/// citation not yet issued, where issuing refuses the same appearance (see
/// <c>GetCitationIssueProblemsQuery</c>). Null when the citation is not found.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetCitationIssueWarningsQuery(Guid CitationId) : IRequest<IReadOnlyList<CitationIssueProblem>?>;
