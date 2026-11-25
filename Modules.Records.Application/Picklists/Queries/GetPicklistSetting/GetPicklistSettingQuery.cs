using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Queries.GetPicklistSetting;

[RequiresPermission(Permissions.PicklistRead)]
public sealed record GetPicklistSettingQuery(string PicklistType) : IRequest<PicklistSettingDto?>;
