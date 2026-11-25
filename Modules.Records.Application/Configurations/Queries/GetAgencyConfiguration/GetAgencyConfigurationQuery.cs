using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyConfiguration;

/// <summary>Returns a single configuration entry by key for the current agency, or null if not set.</summary>
[RequiresPermission(Permissions.ConfigRead)]
public sealed record GetAgencyConfigurationQuery(string Key) : IRequest<AgencyConfigurationDto?>;
