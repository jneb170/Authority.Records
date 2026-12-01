using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// Which rows of a daily activity report are a juvenile's (roadmap 1.21, D12, D15): withheld from its CSV whatever the
/// exporter holds, and marked <c>JUVENILE</c> on its PDF. A row is a juvenile's when its record carries 1.3's Juvenile
/// restriction (an incident; an arrest; a citation; a case through its incident), or, for an arrest or a citation, when
/// its person was under the agency's adult criminal age at the event by 1.7's test: every known date of birth (the
/// record's own copy of the person, and the name record's) at the arrest date and the primary incident's occurred date,
/// or at the issue date.
/// </summary>
/// <remarks>
/// A protective check must not get weaker because the caller can see less (the rule book's protective-check rule): the
/// dates and the restrictions are read to decide (<c>ReadToDecide</c>, the restriction rows of the active agency),
/// whatever the caller's read permissions, only for records already on the report, and are never put in the output.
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
        var access = db.Access;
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

        var restricted = await RestrictedAsync(db, agencyId,
            [.. incidentIds, .. arrestIds, .. citationIds, .. caseIncidents.Values], cancellationToken);
        decided._incidents.UnionWith(incidentIds.Where(restricted.Contains));
        decided._cases.UnionWith(caseIds.Where(id => !caseIncidents.TryGetValue(id, out var incident) || restricted.Contains(incident)));

        if (arrestIds.Count > 0)
        {
            var arrests = await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => arrestIds.Contains(a.Id))
                .Select(a => new { a.Id, a.NameId })
                .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);
            var copies = await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access)
                .Where(s => arrestIds.Contains(s.ArrestId))
                .Select(s => new { s.ArrestId, s.DateOfBirth })
                .ToListAsync(cancellationToken);
            var facts = new LinkedRecordFacts(db);
            await facts.LoadAsync(arrests.Values, [], cancellationToken, arrestIds);
            foreach (var row in report.Arrests!)
            {
                var name = arrests.GetValueOrDefault(row.ArrestId);
                // An arrest that cannot be read to decide is withheld: the check fails closed.
                var juvenile = !arrests.ContainsKey(row.ArrestId) || restricted.Contains(row.ArrestId) || ExportContext.WasJuvenile(
                    [.. copies.Where(c => c.ArrestId == row.ArrestId).Select(c => c.DateOfBirth), facts.BirthOf(name)],
                    [row.ArrestDate.ToDateTime(TimeOnly.MinValue), facts.OccurredOnOfArrest(row.ArrestId, agencyZone)],
                    adultCriminalAge);
                if (juvenile)
                    decided._arrests.Add(row.ArrestId);
            }
        }

        if (citationIds.Count > 0)
        {
            var citations = await db.Citations.AsNoTracking().ReadToDecide(access)
                .Where(c => citationIds.Contains(c.Id))
                .Select(c => new { c.Id, c.DefendantNameId })
                .ToDictionaryAsync(c => c.Id, c => c.DefendantNameId, cancellationToken);
            var copies = await db.CitationNameSnapshots.AsNoTracking().ReadToDecide(access)
                .Where(s => citationIds.Contains(s.CitationId))
                .Select(s => new { s.CitationId, s.DateOfBirth })
                .ToListAsync(cancellationToken);
            var facts = new LinkedRecordFacts(db);
            await facts.LoadAsync(citations.Values, [], cancellationToken);
            foreach (var row in report.Citations!)
            {
                // A citation is written at the offense, so the issue date is the conduct date (as the citations export).
                var juvenile = !citations.ContainsKey(row.CitationId) || restricted.Contains(row.CitationId) || ExportContext.WasJuvenile(
                    [.. copies.Where(c => c.CitationId == row.CitationId).Select(c => c.DateOfBirth), facts.BirthOf(citations.GetValueOrDefault(row.CitationId))],
                    [row.IssueDate.ToDateTime(TimeOnly.MinValue)],
                    adultCriminalAge);
                if (juvenile)
                    decided._citations.Add(row.CitationId);
            }
        }

        return decided;
    }

    /// <summary>The records among <paramref name="ids"/> that carry the Juvenile restriction in the active agency.</summary>
    private static async Task<HashSet<Guid>> RestrictedAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];
        var wanted = ids.Distinct().ToList();
        const int juvenile = (int)RecordRestrictions.Juvenile;
        var rows = await db.RestrictedRecords.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && (r.Restrictions & juvenile) != 0 && wanted.Contains(r.RecordId))
            .Select(r => r.RecordId)
            .ToListAsync(cancellationToken);
        return rows.ToHashSet();
    }
}
