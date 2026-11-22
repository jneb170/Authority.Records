using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyConfigurations;

/// <summary>Returns all active configuration entries for the current agency.</summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetAgencyConfigurationsQuery : IRequest<IReadOnlyList<AgencyConfigurationDto>>;
