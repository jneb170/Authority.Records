using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// What a report's row and its case's row say of the arrests and citations on the report, written again when one of those is sealed or a
/// seal is lifted (roadmap 1.20; 3.3 D25): the two counts, and the times of the arrests still to be filed. Nothing about the report or the
/// case changes then, so no event would have their rows written again. Run in the save that writes the mark, so the lists, their order and
/// their files never show a count with the sealed record in it afterwards.
/// </summary>
public static class SealedBesideReports
{
    /// <summary>
    /// Writes the rows of every report one of <paramref name="records"/> is linked to, or was when a filing named it, and of their cases, whoever saves. Asks for no user, agency
    /// or jurisdiction, as the rest of the save that marks a record does not: the start-up check after a restore seals with nobody signed in,
    /// and a report passed over here would go on counting the record.
    /// </summary>
    public static async Task RefreshAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return;
        // As the projections read: every record, not those of the person who carries out the order.
        using var asSystem = SystemAccess.Begin();
        string[] anyJurisdiction = [QueryFilterNames.Jurisdiction];
        var reports = await db.IncidentArrestLinks.IgnoreQueryFilters(anyJurisdiction).AsNoTracking()
            .Where(l => records.Contains(l.ArrestId)).Select(l => l.IncidentId)
            .Union(db.IncidentCitationLinks.IgnoreQueryFilters(anyJurisdiction).AsNoTracking()
                .Where(l => records.Contains(l.CitationId)).Select(l => l.IncidentId))
            // A filing goes with its arrest also where that has been taken off the report since: no link leads to the case then.
            .Union(db.CaseFilings.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.Jurisdiction]).AsNoTracking()
                .Where(f => f.ArrestId != null && records.Contains(f.ArrestId.Value)).Select(f => f.IncidentId))
            .ToListAsync(cancellationToken);
        if (reports.Count == 0)
            return;

        // Each row is written once before anything is counted, which holds it until this save ends. What another save links meanwhile is then either
        // counted here or written by its own projection afterwards. In one order, so that two saves that seal beside the same reports wait for each other.
        reports.Sort();
        foreach (var report in reports)
            await db.IncidentReadModels.Where(i => i.Id == report)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ArrestCount, i => i.ArrestCount), cancellationToken);
        var arrests = await LiveIncidentLinks.CountByIncidentAsync(
            LiveIncidentLinks.CountedArrests(db).IgnoreQueryFilters(anyJurisdiction).Where(l => reports.Contains(l.IncidentId)).Select(l => l.IncidentId), cancellationToken);
        var citations = await LiveIncidentLinks.CountByIncidentAsync(
            LiveIncidentLinks.CountedCitations(db).IgnoreQueryFilters(anyJurisdiction).Where(l => reports.Contains(l.IncidentId)).Select(l => l.IncidentId), cancellationToken);
        foreach (var report in reports)
        {
            var arrestCount = arrests.GetValueOrDefault(report);
            var citationCount = citations.GetValueOrDefault(report);
            await db.IncidentReadModels.Where(i => i.Id == report)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(i => i.ArrestCount, arrestCount).SetProperty(i => i.CitationCount, citationCount), cancellationToken);
        }

        var cases = await db.Cases.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.Jurisdiction]).AsNoTracking()
            .Where(c => reports.Contains(c.IncidentId))
            .OrderBy(c => c.Id)
            .Select(c => new CaseFilingClock.CaseKey(c.Id, c.IncidentId, c.AgencyId))
            .ToListAsync(cancellationToken);
        if (cases.Count == 0)
            return;
        foreach (var row in cases)
            await db.CaseReadModels.Where(c => c.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UnfiledArrestAtUtc, c => c.UnfiledArrestAtUtc), cancellationToken);
        foreach (var (id, filing) in await CaseFilingClock.ReadAsync(db, cases, anyJurisdiction: true, cancellationToken))
        {
            await db.CaseReadModels.Where(c => c.Id == id)
                .ExecuteUpdateAsync(
                    // The numbers too: a filing goes with its arrest once that is sealed (3.3 B15 g), and comes back with it.
                    s => s.SetProperty(c => c.UnfiledArrestAtUtc, filing.UnfiledArrestAtUtc)
                        .SetProperty(c => c.FilingInCustodySinceUtc, filing.InCustodySinceUtc)
                        .SetProperty(c => c.FilingDraftCount, filing.DraftCount)
                        .SetProperty(c => c.FilingsAwaitingDecision, filing.AwaitingDecisionCount)
                        .SetProperty(c => c.FilingNeedsRefiling, filing.NeedsRefiling)
                        .SetProperty(c => c.LatestFilingStatus, filing.LatestStatus),
                    cancellationToken);
        }
    }
}
