using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record SearchChargesQuery(
    string? Term = null,
    bool IncludeInactive = false,
    bool CitationEligibleOnly = false) : IRequest<IReadOnlyList<ChargeDto>>;
