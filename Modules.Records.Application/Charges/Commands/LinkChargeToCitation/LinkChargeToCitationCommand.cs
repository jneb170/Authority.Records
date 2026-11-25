using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.LinkChargeToCitation;

[RequiresPermission(Permissions.CitationWrite)]
public sealed record LinkChargeToCitationCommand(Guid CitationId, Guid ChargeId) : IRequest;
