using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// Which rows of a builder report's row-level file are a juvenile's or a child's (roadmap 1.21, D12; 1.28): withheld from
/// its CSV and its PDF whatever the exporter holds, and counted. A row is withheld when
/// <list type="bullet">
/// <item>its record carries 1.3's Juvenile restriction: an incident's row, each offense or victim row of a restricted
/// incident (an incident with a juvenile suspect, offender or arrestee), an arrest's or a charge's, a citation's or a
/// violation's, and a case's through its incident;</item>
/// <item>an arrest or charge row whose arrestee, or a citation or violation row whose defendant, was under the adult criminal
/// age at the event by 1.7's test;</item>
/// <item>a victim row whose victim was a child: under the larger of the adult criminal age and the state's child victim age,
/// by every known date of birth or the age on the NIBRS victim segment.</item>
/// </list>
/// The tests are <see cref="ExportJuveniles"/>'s, read to decide and failing closed; a row of a kind not listed is withheld.
/// </summary>
internal sealed class BuilderJuveniles
{
    private readonly HashSet<Guid> _records = [];
    private readonly HashSet<Guid> _victims = [];

    /// <summary>Whether <paramref name="row"/> is withheld from a file.</summary>
    public bool Withholds(BuilderRecord row) => row.Fact switch
    {
        VictimFact v => _records.Contains(v.IncidentId) || _victims.Contains(v.VictimId),
        IncidentFactColumns i => _records.Contains(i.IncidentId),
        ArrestFactColumns a => _records.Contains(a.ArrestId),
        CitationFactColumns c => _records.Contains(c.CitationId),
        CaseFact k => _records.Contains(k.IncidentId),
        _ => true,
    };

    /// <param name="adultCriminalAge">The agency's adult criminal age (<c>AdultCriminalAge</c>).</param>
    /// <param name="childVictimAge">The state's child victim age (<c>StateProfile.ChildVictimAge</c>); the larger of the two is a victim's.</param>
    public static async Task<BuilderJuveniles> DecideAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyList<BuilderRecord> rows, TimeZoneInfo agencyZone,
        int adultCriminalAge, int childVictimAge, CancellationToken cancellationToken)
    {
        var decided = new BuilderJuveniles();
        var facts = rows.Select(r => r.Fact).ToList();
        var incidents = facts.OfType<IncidentFactColumns>().Select(f => f.IncidentId)
            .Concat(facts.OfType<CaseFact>().Select(f => f.IncidentId))
            .ToHashSet();
        var arrests = facts.OfType<ArrestFactColumns>().Select(f => (f.ArrestId, f.ArrestDate)).Distinct().ToList();
        var citations = facts.OfType<CitationFactColumns>().Select(f => (f.CitationId, f.IssueDate)).Distinct().ToList();

        var restricted = await ExportJuveniles.RestrictedAsync(db, agencyId,
            [.. incidents, .. arrests.Select(a => a.ArrestId), .. citations.Select(c => c.CitationId)], cancellationToken);
        decided._records.UnionWith(incidents.Where(restricted.Contains));
        decided._records.UnionWith(await ExportJuveniles.ArrestsAsync(db, arrests, restricted, agencyZone, adultCriminalAge, cancellationToken));
        decided._records.UnionWith(await ExportJuveniles.CitationsAsync(db, citations, restricted, adultCriminalAge, cancellationToken));

        // D12: a victim against the larger of the adult age and the child victim age, dated by the incident's occurrence
        // (the facts' occurred date: the reported date, else the entered date, where the occurrence is unknown, as DE 3).
        var victims = facts.OfType<VictimFact>().Select(f => (f.VictimId, f.IncidentId, f.OccurredDate)).Distinct().ToList();
        decided._victims.UnionWith(await ExportJuveniles.ChildVictimsAsync(
            db, victims, agencyZone, Math.Max(adultCriminalAge, childVictimAge), cancellationToken));
        return decided;
    }
}
