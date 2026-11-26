using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

/// <param name="Term">
/// Words matched against the literal, statute citation, DPS offense code, NIBRS code and level; every
/// word must match. "PC 30.02" style terms match a statute and section.
/// </param>
/// <param name="EffectiveOn">
/// Offense date: only rows in effect on that date. When null, only current rows (no end date) are
/// returned, unless <paramref name="IncludeHistorical"/> is set.
/// </param>
/// <param name="IncludeHistorical">Also return DPS rows closed by a later list (admin browsing).</param>
/// <param name="IncludeOtherStates">
/// Also return rows that follow another state's law than the agency's (admin browsing, after the agency changed
/// state). Pickers leave it off, because such rows cannot be linked to new records.
/// </param>
[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.Reference)]
public sealed record SearchChargesQuery(
    string? Term = null,
    bool IncludeInactive = false,
    bool CitationEligibleOnly = false,
    DateOnly? EffectiveOn = null,
    bool IncludeHistorical = false,
    bool IncludeOtherStates = false) : IRequest<IReadOnlyList<ChargeDto>>;
