using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;

/// <summary>
/// Seeds system default items for the given picklist type for the current agency,
/// skipping any that already exist (by Value). Safe to call multiple times. Where the agency's region publishes the list, an
/// agency with no item of it is given the region's instead (roadmap 3.11, D31), and one that has some, or was given the
/// list before the region stopped publishing it, is left as it is.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Admin)]
public sealed record SeedDefaultPicklistItemsCommand(string PicklistType) : IRequest;
