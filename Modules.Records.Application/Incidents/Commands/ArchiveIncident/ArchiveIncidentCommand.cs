using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ArchiveIncident;

/// <summary>
/// Archives a closed incident. Archived reports are final: they can't be reopened or changed,
/// and they leave the working incidents list. A supervisory act, like reopen and void (issue #123).
/// Who may archive uses the fixed role groups, like void, delete and restore, until roles
/// become agency data (roadmap 1.3 and 1.3R, decision D5); it moves to the agency's role editor
/// then rather than getting a one-off setting now.
/// </summary>
[RequiresPermission(Permissions.IncidentArchive)]
public sealed record ArchiveIncidentCommand(Guid IncidentId) : IRequest;
