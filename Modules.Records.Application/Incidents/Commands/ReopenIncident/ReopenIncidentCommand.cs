using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReopenIncident;

/// <summary>
/// Returns a closed incident to Open with a reason (issue #123). A supervisory act, like void;
/// a request-and-approve flow comes with supervisor report review (roadmap 1.1).
/// Who may reopen uses the fixed role groups, like void, delete and restore, until roles
/// become agency data (roadmap 1.3 and 1.3R, decision D5); it moves to the agency's role editor
/// then rather than getting a one-off setting now.
/// </summary>
[RequiresPermission(Permissions.IncidentReopen)]
public sealed record ReopenIncidentCommand(Guid IncidentId, string Reason) : IRequest;
