using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

[RequiresPermission(Permissions.SuperAuditRead)]
public sealed record GetSuperAuditLogsQuery(AuditLogSearchRequest Request) : IRequest<AuditLogQueryResult>;
