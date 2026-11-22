using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.LinkChargeToIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record LinkChargeToIncidentCommand(Guid IncidentId, Guid ChargeId) : IRequest;
