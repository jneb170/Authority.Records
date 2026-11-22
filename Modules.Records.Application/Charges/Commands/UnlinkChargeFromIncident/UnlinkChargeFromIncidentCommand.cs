using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UnlinkChargeFromIncidentCommand(Guid IncidentId, Guid ChargeId) : IRequest;
