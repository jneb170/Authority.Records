using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;

/// <summary>
/// Seeds system default items for the given picklist type for the current agency,
/// skipping any that already exist (by Value). Safe to call multiple times.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Admin)]
public sealed record SeedDefaultPicklistItemsCommand(string PicklistType) : IRequest;
