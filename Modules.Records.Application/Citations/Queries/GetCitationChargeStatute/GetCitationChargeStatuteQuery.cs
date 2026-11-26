using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;

/// <summary>
/// The statute and section the citation's linked charges give (see <see cref="CitationChargeStatutes"/>),
/// which the Texas citation prints when the citation's own section is blank and which the issue rule
/// counts for the statute element. Null when no linked charge gives one or the citation is not found.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetCitationChargeStatuteQuery(Guid CitationId) : IRequest<CitationChargeStatuteDto?>;
