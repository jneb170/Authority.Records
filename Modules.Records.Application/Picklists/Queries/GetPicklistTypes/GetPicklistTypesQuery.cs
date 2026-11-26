using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistTypes;

/// <summary>Returns the list of all known picklist type keys.</summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetPicklistTypesQuery : IRequest<IReadOnlyList<string>>;
