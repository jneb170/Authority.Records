using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;

[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetMugshotsByOwnerQuery(
    string OwnerType,
    Guid OwnerId) : IRequest<IReadOnlyList<MugshotDto>>;
