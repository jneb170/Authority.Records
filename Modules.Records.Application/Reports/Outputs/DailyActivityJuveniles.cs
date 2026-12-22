using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Queries;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// Which rows of a daily activity report are a juvenile's (roadmap 1.21, D12, D15): withheld from its CSV whatever the
/// exporter holds, and marked <c>JUVENILE</c> on its PDF. A row is a juvenile's when its record carries 1.3's Juvenile
/// restriction (an incident; an arrest; a citation; a case through its incident), or, for an arrest or a citation, when
/// its person was under the agency's adult criminal age at the event: by 1.7's test, every known date of birth (the
/// record's own copy of the person, and the name record's) at the arrest date, the primary incident's occurred date
/// and its charges' earliest offense date, or at the issue date; or by the age entered on its NIBRS arrestee segment.
/// </summary>
/// <remarks>
/// The tests are <see cref="ExportJuveniles"/>'s, which a builder report's row-level file shares: read to decide, whatever
/// the caller's read permissions, only for records already on the report, never put in the output, and failing closed.
/// </remarks>
internal sealed class DailyActivityJuveniles
{
    private readonly HashSet<Guid> _incidents = [];
    private readonly HashSet<Guid> _arrests = [];
    private readonly HashSet<Guid> _citations = [];
    private readonly HashSet<Guid> _cases = [];

    public bool Incident(Guid id) => _incidents.Contains(id);
    public bool Arrest(Guid id) => _arrests.Contains(id);
    public bool Citation(Guid id) => _citations.Contains(id);
    public bool Case(Guid id) => _cases.Contains(id);

    /// <summary>True when any row of the report is a juvenile's.</summary>
    public bool Any => _incidents.Count + _arrests.Count + _citations.Count + _cases.Count > 0;

    public static async Task<DailyActivityJuveniles> DecideAsync(
        IApplicationDbContext db, Guid agencyId, DailyActivityDto report, TimeZoneInfo agencyZone, int adultCriminalAge,
        CancellationToken cancellationToken)
    {
        var decided = new DailyActivityJuveniles();
        var incidentIds = (report.Incidents ?? []).Select(i => i.IncidentId).ToList();
        var arrestIds = (report.Arrests ?? []).Select(a => a.ArrestId).Distinct().ToList();
        var citationIds = (report.Citations ?? []).Select(c => c.CitationId).Distinct().ToList();
        var caseIds = (report.Cases ?? []).Select(c => c.CaseId).Distinct().ToList();

        // A case follows its incident's restrictions (1.3): its fact row names the incident.
        var caseIncidents = caseIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.CaseFacts.AsNoTracking()
                .Where(f => f.AgencyId == agencyId && caseIds.Contains(f.CaseId))
                .Select(f => new { f.CaseId, f.IncidentId })
                .ToDictionaryAsync(f => f.CaseId, f => f.IncidentId, cancellationToken);

        var restricted = await ExportJuveniles.RestrictedAsync(db, agencyId,
            [.. incidentIds, .. arrestIds, .. citationIds, .. caseIncidents.Values], cancellationToken);
        decided._incidents.UnionWith(incidentIds.Where(restricted.Contains));
        decided._cases.UnionWith(caseIds.Where(id => !caseIncidents.TryGetValue(id, out var incident) || restricted.Contains(incident)));
        decided._arrests.UnionWith(await ExportJuveniles.ArrestsAsync(
            db, (report.Arrests ?? []).Select(a => (a.ArrestId, a.ArrestDate)).ToList(), restricted, agencyZone, adultCriminalAge, cancellationToken));
        decided._citations.UnionWith(await ExportJuveniles.CitationsAsync(
            db, (report.Citations ?? []).Select(c => (c.CitationId, c.IssueDate)).ToList(), restricted, adultCriminalAge, cancellationToken));

        return decided;
    }
}
