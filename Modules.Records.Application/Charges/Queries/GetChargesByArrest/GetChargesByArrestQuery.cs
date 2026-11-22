using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByArrest;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetChargesByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<RecordChargeDto>>;
