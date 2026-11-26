using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.AuditRead)]
public sealed record GetJurisdictionAuditLogsQuery(AuditLogSearchRequest Request) : IRequest<AuditLogQueryResult>;
