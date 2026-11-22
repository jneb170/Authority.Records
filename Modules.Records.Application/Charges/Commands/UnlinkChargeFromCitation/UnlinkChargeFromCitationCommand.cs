using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.UnlinkChargeFromCitation;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record UnlinkChargeFromCitationCommand(Guid CitationId, Guid ChargeId) : IRequest;
