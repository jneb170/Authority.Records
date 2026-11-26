using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

[RequiresPermission(Permissions.SuperAuditRead)]
[Audited(AuditKind.AuditRead)]
public sealed record GetSuperAuditLogsQuery(AuditLogSearchRequest Request) : IRequest<AuditLogQueryResult>;
