using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

[RequiresRole(RoleNames.Super)]
public sealed record GetSuperAuditLogsQuery(AuditLogSearchRequest Request) : IRequest<AuditLogQueryResult>;
