using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ArchiveIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record ArchiveIncidentCommand(Guid IncidentId) : IRequest;
