using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Reports.Queries;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// The daily activity report as its files give it (roadmap 1.19 PR 6, D26): an arrestee with a victim pseudonym in force
/// on an incident their arrest is linked to is named by the pseudonym, and a citation's description has the names of the
/// victims with a pseudonym on its linked incidents replaced (<see cref="PrintPseudonyms"/>). Read to decide, whatever the
/// reader can see; the screen's own read is unchanged (internal screens show the true name, D26).
/// </summary>
internal static class DailyActivityPseudonyms
{
    public static async Task<DailyActivityDto> ApplyAsync(IApplicationDbContext db, DailyActivityDto report, CancellationToken cancellationToken)
    {
        var arrests = report.Arrests ?? [];
        var citations = report.Citations ?? [];
        if (arrests.Count == 0 && citations.Count == 0)
            return report;
        var arrestIncidents = await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrests.Select(a => a.ArrestId), cancellationToken);
        var citationIncidents = await PrintPseudonyms.IncidentsOfCitationsAsync(db, citations.Select(c => c.CitationId), cancellationToken);
        var pseudonyms = await PrintPseudonyms.LoadAsync(db,
            arrestIncidents.Values.Concat(citationIncidents.Values).SelectMany(x => x).Select(x => (Guid?)x), cancellationToken);
        if (pseudonyms.IsEmpty)
            return report;

        var arrestIds = arrests.Select(a => a.ArrestId).ToList();
        var nameOf = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId })
            .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);
        PseudonymSubstitution For(IReadOnlyDictionary<Guid, List<Guid>> incidentsOf, Guid recordId) =>
            pseudonyms.For(incidentsOf.GetValueOrDefault(recordId, []).Select(x => (Guid?)x));

        return report with
        {
            Arrests = report.Arrests?.Select(a =>
                For(arrestIncidents, a.ArrestId).PseudonymOf(nameOf.GetValueOrDefault(a.ArrestId)) is { } pseudonym
                    ? a with { Arrestee = PseudonymSubstitution.Named(pseudonym) }
                    : a).ToList(),
            Citations = report.Citations?.Select(c => c with { Description = For(citationIncidents, c.CitationId).Text(c.Description)! }).ToList(),
        };
    }
}
