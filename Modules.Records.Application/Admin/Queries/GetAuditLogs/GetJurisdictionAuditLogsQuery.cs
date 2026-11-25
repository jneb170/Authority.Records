using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

[RequiresPermission(Permissions.AuditRead)]
public sealed record GetJurisdictionAuditLogsQuery(AuditLogSearchRequest Request) : IRequest<AuditLogQueryResult>;
