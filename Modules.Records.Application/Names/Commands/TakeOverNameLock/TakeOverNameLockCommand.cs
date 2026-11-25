using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.TakeOverNameLock;

/// <summary>
/// Takes over the live lock another user holds on a name record, with a reason (issue #127).
/// The record writers' role check runs here; who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
public sealed record TakeOverNameLockCommand(Guid NameId, string Reason) : IRequest;
