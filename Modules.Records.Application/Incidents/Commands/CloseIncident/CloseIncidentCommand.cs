using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.CloseIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record CloseIncidentCommand(Guid IncidentId, bool Force = false) : IRequest;
