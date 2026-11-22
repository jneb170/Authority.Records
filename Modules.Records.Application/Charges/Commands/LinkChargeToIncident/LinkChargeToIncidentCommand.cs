using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.LinkChargeToIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record LinkChargeToIncidentCommand(Guid IncidentId, Guid ChargeId) : IRequest;
