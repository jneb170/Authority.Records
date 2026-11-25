using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromIncident;

[RequiresPermission(Permissions.IncidentWrite)]
public sealed record UnlinkChargeFromIncidentCommand(Guid IncidentId, Guid ChargeId) : IRequest;
