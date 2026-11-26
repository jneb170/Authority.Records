using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Picklists.Commands.ConvertLegacyDescriptorCodes;

/// <summary>
/// Moves the current agency's race, hair and eye colour picklists from the codes the Test Data
/// page used to seed (<see cref="LegacyDescriptorCodes"/>) to the NCIC system defaults. Names,
/// the name read model and descriptor history that hold a retired code are pointed at its NCIC
/// replacement, and the retired item is deactivated so the two lists no longer show side by
/// side. A name whose legacy race was Hispanic gets race Unknown and, when it has none,
/// ethnicity Hispanic. Codes NCIC shares (W, BLK, BLU, ...) keep their item and take the NCIC
/// label. Only items that still carry the legacy code and label exactly are touched, so an item
/// an admin has edited is left alone. Arrest and citation name snapshots keep the value they
/// recorded. Idempotent. Returns the number of name records changed.
/// </summary>
[RequiresPermission(Permissions.AdminCodeTables)]
[Audited(AuditKind.Admin)]
public sealed record ConvertLegacyDescriptorCodesCommand : IRequest<int>;
