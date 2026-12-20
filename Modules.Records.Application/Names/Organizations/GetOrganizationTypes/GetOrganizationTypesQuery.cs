using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations.GetOrganizationTypes;

/// <summary>
/// The organization types with their fixed labels (roadmap 1.13, D2), in order, so a screen shows the server's labels and
/// keeps no list of its own. The same in every agency: no agency can relabel a type.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.Reference)]
public sealed record GetOrganizationTypesQuery : IRequest<IReadOnlyList<OrganizationTypeDto>>;

/// <summary>An organization type: its code (what a save sends and a name carries) and its fixed label.</summary>
public sealed record OrganizationTypeDto(string Code, string Label);
