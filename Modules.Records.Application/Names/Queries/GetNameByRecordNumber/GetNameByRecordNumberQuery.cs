using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNameByRecordNumber;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetNameByRecordNumberQuery(long RecordNumber) : IRequest<NameDto?>;
