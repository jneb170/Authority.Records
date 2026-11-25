using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByIncident;

[RequiresPermission(Permissions.ChargeRead)]
public sealed record GetChargesByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<RecordChargeDto>>;
