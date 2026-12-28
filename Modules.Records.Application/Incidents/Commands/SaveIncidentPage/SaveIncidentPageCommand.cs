using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.SaveIncidentPage;

[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SaveIncidentPageCommand(
    Guid IncidentId,
    IncidentDetails Details,
    Guid? LocationId = null,
    DateTime? OccurredOn = null,
    IReadOnlyCollection<Guid>? ChargeIdsToAdd = null,
    IReadOnlyCollection<Guid>? ChargeIdsToRemove = null,
    // #134: the zone the screen converted OccurredOn from wall-clock time with (an IANA id). The incident is
    // tagged with it, so its offset and zone describe the instant as it was entered even if the agency's
    // setting changed while the page was open. Null: the agency's current zone.
    string? OccurredOnTimeZoneId = null,
    // 1.25 PR 5: the version of the incident the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null,
    // Post-MVP item 1: the report's officers of record, the reporting officer and the assisting officers in order; null
    // leaves them as they are.
    IReadOnlyList<Modules.Records.Domain.Entities.OfficerChoice>? Officers = null,
    // Post-MVP item 2: the end of the time it occurred over and when it was reported, UTC instants the screen converted in
    // OccurredOnTimeZoneId's zone. Null leaves both as they are (a client written before they existed); given, both are
    // replaced.
    IncidentWhen? When = null) : IRequest, ITargetsRecords
{
    /// <summary>
    /// The suggestion this save accepts or undoes (roadmap 1G.0, D15, D16), which is answered, and the report's source kept, in
    /// the same save. Set by the suggestion's own handlers alone.
    /// </summary>
    internal Interfaces.Suggestions.SuggestionStep? Suggestion { get; init; }

    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}
