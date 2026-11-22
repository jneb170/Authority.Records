using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetArrestByRecordNumberQuery(long RecordNumber) : IRequest<ArrestDto?>;
