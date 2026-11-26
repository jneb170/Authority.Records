using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ArchiveIncident;

/// <summary>
/// Archives a closed incident. Archived reports are final: they can't be reopened or changed,
/// and they leave the working incidents list. A supervisory act, like reopen and void (issue #123).
/// Who may archive is whoever holds <c>incident.archive</c> in the agency: Supervisor and Admin by default, and
/// each agency can change that on the Roles page (roadmap 1.3), rather than through a one-off setting.
/// </summary>
[RequiresPermission(Permissions.IncidentArchive)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record ArchiveIncidentCommand(Guid IncidentId) : IRequest;
