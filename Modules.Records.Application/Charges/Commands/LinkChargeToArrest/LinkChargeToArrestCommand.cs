using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.LinkChargeToArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record LinkChargeToArrestCommand(Guid ArrestId, Guid ChargeId) : IRequest;
