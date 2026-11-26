using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Commands.CorrectChargeCodes;

/// <summary>
/// Updates already-seeded charges in the current agency that still carry the stale values listed in
/// <see cref="SeedCharges.ChargeCodeCorrections"/> to the corrected entry in the seed file. Rows are
/// updated in place, so incidents, arrests and citations already linked to them keep their link.
/// Only the classification (offense name, UCR code, UCR category, NIBRS group, crime against) changes;
/// charge level, state class, citation eligibility and active state are left as they are. A row that
/// no longer matches its stale values exactly (for example an admin edited it) is left alone.
/// Idempotent. Returns the number of charges changed.
/// </summary>
[RequiresPermission(Permissions.AdminCharges)]
[Audited(AuditKind.Admin)]
public sealed record CorrectChargeCodesCommand(string JsonContent) : IRequest<int>;
