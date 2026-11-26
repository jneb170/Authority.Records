using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.CreateCitation;

[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateCitationCommand(
    string Description,
    DateTime IssueDate,
    IReadOnlyList<long> IncidentRecordNumbers,
    string CitationNum = "",
    // #134 step 4: the zone the screen showed the time in (an IANA id; null: the agency's), the user's answer when the
    // time happened twice as the clocks went back, and whether the officer entered a date with no time of day.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? IssueDateChoice = null,
    bool IssueTimeUnknown = false) : IRequest<long>, IRateLimitedCommand;
