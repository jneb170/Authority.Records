using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;

/// <summary>
/// Takes over the live lock another user holds on an arrest record, with a reason (issue #127).
/// The record writers' role check runs here; who may take over is the agency's
/// <c>LockTakeoverRoles</c> setting, which the handler enforces.
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
public sealed record TakeOverArrestLockCommand(Guid ArrestId, string Reason) : IRequest;
