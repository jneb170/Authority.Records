using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

/// <summary>
/// Searches the agency's charge catalog. For a picker the answer is found and ordered by <see cref="ChargeRanking"/>
/// (<c>Documents/specs/charge-search.md</c>, "Order"): the statute or code typed, then what a shorthand finds, then names; within
/// each the agency's own order, then the rows that cite a statute (<c>ChargeDto.CitesStatute</c>) before those that cite none.
/// With <paramref name="StatuteFirst"/> off (admin browsing) it is by offense name alone. At most
/// <see cref="SearchChargesHandler.MaxResults"/> rows; for a picker, up to
/// <see cref="SearchChargesHandler.NoStatuteReserve"/> of them are kept for matching rows that cite no statute.
/// </summary>
/// <param name="Term">
/// Words matched against the literal, statute citation, DPS offense code, NIBRS code and level; every
/// word must match. "PC 30.02" style terms match a statute and section. For a picker also a shorthand ("BMV") and a value
/// ("theft 450").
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
/// <param name="StatuteFirst">
/// Find and order as a picker does (the default). The admin catalog turns it off: its search reads no shorthand and no value,
/// and its list stays alphabetical.
/// </param>
[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.Reference)]
public sealed record SearchChargesQuery(
    string? Term = null,
    bool IncludeInactive = false,
    bool CitationEligibleOnly = false,
    DateOnly? EffectiveOn = null,
    bool IncludeHistorical = false,
    bool IncludeOtherStates = false,
    bool StatuteFirst = true) : IRequest<IReadOnlyList<ChargeDto>>;
