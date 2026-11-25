using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;

[RequiresPermission(Permissions.RecordsWrite)]
public sealed record SetPrimaryMugshotCommand(
    Guid MugshotId,
    string OwnerType,
    Guid OwnerId) : IRequest;
