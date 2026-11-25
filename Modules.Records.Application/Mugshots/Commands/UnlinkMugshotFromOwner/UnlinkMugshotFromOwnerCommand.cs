using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record UnlinkMugshotFromOwnerCommand(
    Guid MugshotId,
    string OwnerType,
    Guid OwnerId) : IRequest;
