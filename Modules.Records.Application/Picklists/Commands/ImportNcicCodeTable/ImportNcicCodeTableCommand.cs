using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Ncic;

namespace Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable;

/// <summary>
/// Loads the NCIC code table for a picklist type (<see cref="NcicCodeTables"/>) into the
/// current agency's picklist. The system defaults are seeded first, so a list with defaults
/// keeps their wording. Then every NCIC code the list does not hold, active or not, is added
/// as a system item after the existing ones. Nothing is removed or relabelled. Safe to repeat.
/// The result also lists the agency's codes that are not in the NCIC table, for the
/// administrator to review.
/// </summary>
[RequiresPermission(Permissions.AdminCodeTables)]
[Audited(AuditKind.Admin)]
public sealed record ImportNcicCodeTableCommand(string PicklistType) : IRequest<NcicCodeTableImportResult>;

/// <param name="Added">NCIC codes added to the picklist.</param>
/// <param name="AlreadyPresent">NCIC codes the picklist already held, active or not.</param>
/// <param name="NotInTable">The picklist's items whose code is not in the NCIC table: NIBRS-only codes, local codes or mistakes.</param>
public sealed record NcicCodeTableImportResult(
    int Added,
    int AlreadyPresent,
    IReadOnlyList<NcicCodeNotInTable> NotInTable);

public sealed record NcicCodeNotInTable(string Value, string Label, bool IsActive);
