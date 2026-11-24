using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReopenIncident;

/// <summary>
/// Returns a closed incident to Open with a reason (issue #123). A supervisory act, like void;
/// a request-and-approve flow comes with supervisor report review (roadmap 1.1).
/// </summary>
[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record ReopenIncidentCommand(Guid IncidentId, string Reason) : IRequest;
