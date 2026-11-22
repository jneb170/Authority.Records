using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

[RequiresRole(RoleNames.Admin)]
public sealed record GetJurisdictionAuditLogsQuery(AuditLogSearchRequest Request) : IRequest<AuditLogQueryResult>;
