using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UnlinkChargeFromArrestCommand(Guid ArrestId, Guid ChargeId) : IRequest;
