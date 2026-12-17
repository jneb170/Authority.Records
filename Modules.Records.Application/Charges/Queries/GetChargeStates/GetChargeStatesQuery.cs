using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Queries.GetChargeStates;

/// <summary>
/// What the Charges screen needs to know about states (classic retirement B5b): the agency's state and whether it publishes
/// the DPS offense code list (<see cref="StateProfile.HasDpsOffenseCodeList"/>), every offense level with its label, and
/// for each state the levels a charge under its law may carry (<see cref="StateProfile.OffenseLevels"/>). The catalog
/// lists every state's rows, so a row is edited with its own state's levels. Nothing here is a record: the same for every
/// caller in the agency.
/// </summary>
/// <remarks>
/// Needs only <see cref="Permissions.ConfigRead"/>, which every role holds by default, as the client settings do: the
/// classic page read the state with no permission at all, and the screen admits a holder of <c>admin.charges</c> or
/// <c>charge.seed</c> whether or not they hold <c>charge.read</c> (an agency's own role may hold <c>admin.charges</c>
/// alone, and still add a charge and run the imports, which need nothing more).
/// </remarks>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetChargeStatesQuery : IRequest<ChargeStatesDto>;

/// <param name="State">The agency's state code, such as TX.</param>
/// <param name="StateName">Its name, such as Texas.</param>
/// <param name="HasDpsOffenseCodeList">The agency's state publishes the DPS offense code list (Texas): its two imports,
/// the DPS codes and the rows a later list closed are offered.</param>
/// <param name="Levels">Every offense level, in the catalog's order, with its label.</param>
/// <param name="States">Every state, by code, with the levels its charges may carry.</param>
public sealed record ChargeStatesDto(
    string State,
    string StateName,
    bool HasDpsOffenseCodeList,
    IReadOnlyList<OffenseLevelDto> Levels,
    IReadOnlyList<ChargeStateDto> States);

/// <summary>An offense level and what the screens call it, such as "Class B misdemeanor".</summary>
/// <param name="Code">Its code in the DPS offense code list's "L/D" column (FX, F1 to F3, FS, F*, MA to MC, M*), which
/// also names it for a row stored before levels were recorded.</param>
public sealed record OffenseLevelDto(OffenseLevel Level, string Code, string Label);

/// <summary>A state and the levels a charge under its law may carry.</summary>
public sealed record ChargeStateDto(string Code, string Name, IReadOnlyList<OffenseLevel> Levels);
