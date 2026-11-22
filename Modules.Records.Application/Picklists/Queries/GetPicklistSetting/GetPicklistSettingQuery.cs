using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistSetting;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetPicklistSettingQuery(string PicklistType) : IRequest<PicklistSettingDto?>;
