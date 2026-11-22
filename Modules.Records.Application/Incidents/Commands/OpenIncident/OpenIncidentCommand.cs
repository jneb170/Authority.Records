using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.OpenIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record OpenIncidentCommand(Guid IncidentId) : IRequest;
