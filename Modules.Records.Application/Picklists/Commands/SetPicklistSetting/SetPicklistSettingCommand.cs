using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.SetPicklistSetting;

/// <summary>Creates or updates the IsRequired setting for a picklist type for the current agency.</summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SetPicklistSettingCommand(string PicklistType, bool IsRequired) : IRequest;
