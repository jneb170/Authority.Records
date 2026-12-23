using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Picklists.Commands.AddMissingPicklistDefaults;

/// <summary>
/// Adds the default items the agency's list lacks (<see cref="MissingPicklistDefaults"/>), after its own. Nothing it has is
/// changed, moved or switched on. Refused for a list the region has locked. Safe to repeat.
/// </summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record AddMissingPicklistDefaultsCommand(string PicklistType) : IRequest<AddMissingPicklistDefaultsResult>;

/// <param name="Added">The items added, in order; none when the list already had every one.</param>
public sealed record AddMissingPicklistDefaultsResult(IReadOnlyList<PicklistDefaultDto> Added);
