using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;

/// <summary>
/// Applies the DPS Texas UCR Offense Code Table (<c>txucroffensecodetable.xlsx</c>, NIBRS Technical
/// Documentation page) to the current DPS rows of the agency's charge catalog: each DPS offense code gets
/// the NIBRS offense code or codes DPS assigns to it.
/// </summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin)]
public sealed record ImportDpsNibrsMappingCommand(byte[] Content) : IRequest<DpsNibrsMappingImportResult>;

/// <param name="Mapped">Current DPS rows whose NIBRS mapping was set or changed.</param>
/// <param name="Unchanged">Current DPS rows that already carried the same mapping.</param>
/// <param name="NotInCatalog">Table rows whose DPS code has no current row in the catalog (import the offense code list first).</param>
/// <param name="CatalogRowsWithoutMapping">Current DPS rows the table does not cover.</param>
/// <param name="Conflicts">Table rows not applied, with the reason.</param>
/// <param name="Notes">Rows applied although the table spells the literal differently from the catalog row.</param>
public sealed record DpsNibrsMappingImportResult(
    string SheetName,
    int RowsRead,
    int Mapped,
    int Unchanged,
    int NotInCatalog,
    int CatalogRowsWithoutMapping,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Notes);
