using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyConfiguration;

/// <summary>Returns a single configuration entry by key for the current agency, or null if not set.</summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAgencyConfigurationQuery(string Key) : IRequest<AgencyConfigurationDto?>;
