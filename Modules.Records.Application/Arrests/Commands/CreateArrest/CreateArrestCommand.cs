using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.CreateArrest;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateArrestCommand(
    Guid NameId,
    DateTime ArrestedAt,
    IReadOnlyList<long> IncidentRecordNumbers,
    string ArrestNum = "",
    Guid? PrimaryIncidentId = null,
    Guid? LocationId = null,
    // #134 step 4: the zone the screen showed the time in (an IANA id; null: the agency's), the user's answer when the
    // time happened twice as the clocks went back, and whether the officer entered a date with no time of day.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? ArrestedAtChoice = null,
    bool ArrestedAtTimeUnknown = false,
    // 1.25 PR 8: the arrest type and the charges, so a create is one call and cannot half-succeed. The same checks as
    // the save: one of the agency's active arrest types; active charges offered to the agency.
    Guid? ArrestTypeId = null,
    IReadOnlyList<Guid>? ChargeIds = null) : IRequest<long>, IRateLimitedCommand;
