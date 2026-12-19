using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.CreateIncident;

[CreatesRecord]
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change)]
/// <param name="ReportedOn">
/// When the incident was reported (post-MVP item 2), a UTC instant; null for the minute the report is started. The report
/// keeps the agency's zone, as it does for every time entered on it.
/// </param>
public sealed record CreateIncidentCommand(IncidentDetails Details, DateTime? ReportedOn = null) : IRequest<long>, IRateLimitedCommand;
