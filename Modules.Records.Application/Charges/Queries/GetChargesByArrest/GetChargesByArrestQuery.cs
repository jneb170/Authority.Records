using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByArrest;

[RequiresPermission(Permissions.ChargeRead)]
public sealed record GetChargesByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<RecordChargeDto>>;
