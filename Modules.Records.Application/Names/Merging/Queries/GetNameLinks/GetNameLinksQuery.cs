using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Merging.Queries.GetNameLinks;

/// <summary>
/// The reader's agency's records that point at a name and can be moved to another name: arrests,
/// citations, prosecutor filings and report involvements. Another agency's records are not listed
/// (issue #118).
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetNameLinksQuery(Guid NameId) : IRequest<IReadOnlyList<NameLinkDto>>;
