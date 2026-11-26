using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

/// <summary>
/// Imports the Texas DPS offense code workbook into the current agency's charge catalog.
/// </summary>
/// <param name="Content">The workbook bytes, as downloaded from DPS.</param>
/// <param name="EffectiveFrom">
/// First offense date the list applies to. Optional for versions in <see cref="DpsOffenseCodeListVersions"/>.
/// Use the revision date when importing a corrected reissue of a version already loaded.
/// </param>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin)]
public sealed record ImportDpsOffenseCodesCommand(byte[] Content, DateOnly? EffectiveFrom = null)
    : IRequest<DpsOffenseCodeImportResult>;

/// <param name="Added">Codes new to the catalog.</param>
/// <param name="Unchanged">Codes already current with the same literal, statute and level.</param>
/// <param name="Superseded">Codes whose literal, statute or level changed: old row closed, new row added.</param>
/// <param name="Retired">Current codes absent from the file: closed.</param>
/// <param name="Conflicts">Rows not applied, with the reason.</param>
public sealed record DpsOffenseCodeImportResult(
    int Version,
    DateOnly EffectiveFrom,
    int RowsRead,
    int Added,
    int Unchanged,
    int Superseded,
    int Retired,
    IReadOnlyList<string> Conflicts)
{
    public bool ChangedCatalog => Added + Superseded + Retired > 0;
}
