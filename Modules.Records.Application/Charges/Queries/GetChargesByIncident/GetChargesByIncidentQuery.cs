using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetChargesByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<RecordChargeDto>>;
