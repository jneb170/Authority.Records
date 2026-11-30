using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

/// <summary>
/// Searches the agency's charge catalog. For a picker the answer lists the rows that cite a statute first, then the
/// rows that cite none (<c>ChargeDto.CitesStatute</c>), each part by offense name; with
/// <paramref name="StatuteFirst"/> off (admin browsing) it is by offense name alone. At most
/// <see cref="SearchChargesHandler.MaxResults"/> rows; for a picker, up to
/// <see cref="SearchChargesHandler.NoStatuteReserve"/> of them are kept for matching rows that cite no statute.
/// </summary>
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
/// <param name="StatuteFirst">
/// List the rows that cite a statute before the ones that cite none (pickers, the default). The admin catalog turns it
/// off, so its list stays alphabetical.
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
