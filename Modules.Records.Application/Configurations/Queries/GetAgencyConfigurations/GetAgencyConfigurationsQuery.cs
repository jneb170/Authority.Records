using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyConfigurations;

/// <summary>Returns all active configuration entries for the current agency.</summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAgencyConfigurationsQuery : IRequest<IReadOnlyList<AgencyConfigurationDto>>;
