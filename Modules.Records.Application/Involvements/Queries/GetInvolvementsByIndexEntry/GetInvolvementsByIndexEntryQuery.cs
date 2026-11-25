using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;

/// <summary>
/// Every report an index entry appears in, newest first, limited to the reader's agency:
/// the entry is shared by the jurisdiction, but another agency's reports are not (issue #118).
/// Involvements on a deleted report are left out until the report is restored.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetInvolvementsByIndexEntryQuery(string IndexType, Guid IndexEntryId)
    : IRequest<IReadOnlyList<InvolvementDto>>;
