using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UnlinkMugshotFromOwnerCommand(
    Guid MugshotId,
    string OwnerType,
    Guid OwnerId) : IRequest;
