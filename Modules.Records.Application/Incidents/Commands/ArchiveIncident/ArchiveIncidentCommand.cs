using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ArchiveIncident;

/// <summary>
/// Archives a closed incident. Archived reports are final: they can't be reopened or changed,
/// and they leave the working incidents list. A supervisory act, like reopen and void (issue #123).
/// </summary>
[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record ArchiveIncidentCommand(Guid IncidentId) : IRequest;
