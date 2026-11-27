using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;

/// <summary>
/// Incidents in the user's agency that may be another report of the same call (roadmap 2.7): the
/// same CFS number, or the same location with an occurred time within the agency's
/// <c>IncidentDuplicateWindowMinutes</c> (default 60) either side. Only reads, and only warns:
/// two incidents at one place an hour apart can be two real events, so the user decides. Deleted
/// incidents are left out by the global filters, and voided ones because they are already marked
/// as written in error. <see cref="ExcludeIncidentId"/> leaves out the incident being edited.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.Search)]
public sealed record FindPossibleDuplicateIncidentsQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? CfsNumber,
    Guid? LocationId = null,
    DateTime? OccurredOnUtc = null,
    Guid? ExcludeIncidentId = null) : IRequest<IReadOnlyList<PossibleDuplicateIncidentDto>>
{
    /// <summary>The most candidates returned: enough to see the pattern, few enough to read.</summary>
    public const int MaxResults = 10;
}

/// <summary>An existing incident that may be the same call, and why.</summary>
/// <param name="SameCfsNumber">It has the same CFS number.</param>
/// <param name="SameLocationNearTime">It is at the same location, within the agency's window.</param>
/// <param name="MinutesApart">How far apart the occurred times are, when the location matches.</param>
/// <param name="Location">The location's short address, when it has one.</param>
public sealed record PossibleDuplicateIncidentDto(
    Guid IncidentId,
    long RecordNumber,
    string IncidentNum,
    string CfsNumber,
    string Status,
    DateTime? OccurredOnUtc,
    string? Location,
    bool SameCfsNumber,
    bool SameLocationNearTime,
    int? MinutesApart) : IAuditSubject
{
    /// <summary>The possible duplicate, for the audit row of the check that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Incident, IncidentId, RecordNumber);
}
