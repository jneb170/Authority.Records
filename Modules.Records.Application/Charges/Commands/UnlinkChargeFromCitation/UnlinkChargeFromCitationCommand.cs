using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromCitation;

[RequiresPermission(Permissions.CitationWrite)]
public sealed record UnlinkChargeFromCitationCommand(Guid CitationId, Guid ChargeId) : IRequest;
