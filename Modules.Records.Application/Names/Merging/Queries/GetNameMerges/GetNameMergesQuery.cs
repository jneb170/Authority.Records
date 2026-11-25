using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Merging.Queries.GetNameMerges;

/// <summary>The merges a name took part in, as survivor or as the retired record, newest first.</summary>
[RequiresPermission(Permissions.NameRead)]
public sealed record GetNameMergesQuery(Guid NameId) : IRequest<IReadOnlyList<NameMergeSummaryDto>>;
