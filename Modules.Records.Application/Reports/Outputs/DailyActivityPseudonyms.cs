using Modules.Records.Application.Release.Pseudonyms;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Reports.Queries;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// The daily activity report as its files give it (roadmap 1.19 PR 6, D26): an arrestee with a victim pseudonym in force
/// on an incident their arrest is linked to is named by the pseudonym, a citation's description has the names of the
/// victims with a pseudonym on its linked incidents replaced, and an incident's address that is such a victim's is
/// withheld (<see cref="PrintPseudonyms"/>). Read to decide, whatever the
/// reader can see. The screen honours pseudonyms too (roadmap 1.27, <see cref="ScreenAsync"/>).
/// </summary>
internal static class DailyActivityPseudonyms
{
    /// <summary>
    /// The report as the screen shows it (roadmap 1.27): an arrestee who is a victim with a pseudonym in force on an
    /// incident their arrest is linked to is shown by it, and a citation's description has such victims' details replaced,
    /// unless the reader may see the true name (<see cref="ScreenPseudonyms"/>), which is audited.
    /// </summary>
    public static async Task<DailyActivityDto> ScreenAsync(
        IApplicationDbContext db, ICurrentUserContext user, DailyActivityDto report, CancellationToken cancellationToken)
    {
        var arrests = report.Arrests ?? [];
        var citations = report.Citations ?? [];
        if (arrests.Count == 0 && citations.Count == 0)
            return report;
        var arrestIncidents = await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrests.Select(a => a.ArrestId), cancellationToken);
        var citationIncidents = await PrintPseudonyms.IncidentsOfCitationsAsync(db, citations.Select(c => c.CitationId), cancellationToken);
        var screen = await ScreenPseudonyms.LoadAsync(db, user,
            arrestIncidents.Values.Concat(citationIncidents.Values).SelectMany(x => x).Select(x => (Guid?)x), cancellationToken);
        if (screen.IsEmpty)
            return report;

        var arrestIds = arrests.Select(a => a.ArrestId).ToList();
        var nameOf = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId })
            .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);
        var bornOf = (await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(db.Access)
                .Where(x => arrestIds.Contains(x.ArrestId))
                .Select(x => new { x.ArrestId, x.DateOfBirth })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.ArrestId).ToDictionary(g => g.Key, g => g.First().DateOfBirth);
        ScreenSubstitution For(IReadOnlyDictionary<Guid, List<Guid>> incidentsOf, Guid recordId) =>
            screen.For(incidentsOf.GetValueOrDefault(recordId, []).Select(x => (Guid?)x));

        return report with
        {
            Arrests = report.Arrests?.Select(a =>
                For(arrestIncidents, a.ArrestId).Person(nameOf.GetValueOrDefault(a.ArrestId), a.Arrestee, bornOf.GetValueOrDefault(a.ArrestId))
                    is { Hide: true } shown
                    ? a with { Arrestee = shown.NameCell }
                    : a).ToList(),
            Citations = report.Citations?.Select(c => c with { Description = For(citationIncidents, c.CitationId).Text(c.Description)! }).ToList(),
        };
    }

    /// <summary>The report as a file gives it: the pseudonyms of each row's own record, then the places as this caller is shown them (roadmap 1.12).</summary>
    public static async Task<DailyActivityDto> ApplyAsync(
        IApplicationDbContext db, ICurrentUserContext user, DailyActivityDto recorded, CancellationToken cancellationToken)
    {
        var report = await ApplyAsync(db, recorded, cancellationToken);
        if (recorded.Incidents is not { Count: > 0 } incidents)
            return report;
        var incidentIds = incidents.Where(i => i.Address is not null).Select(i => i.IncidentId).ToList();
        var placeOf = await db.Incidents.AsNoTracking().ReadToDecide(db.Access)
            .Where(i => incidentIds.Contains(i.Id))
            .Select(i => new { i.Id, i.LocationId })
            .ToDictionaryAsync(i => i.Id, i => i.LocationId, cancellationToken);
        var place = await ScreenPseudonyms.ForPlaceCellsAsync(db, user, placeOf.Values, cancellationToken);
        return report with
        {
            Incidents = report.Incidents!.Zip(incidents, (i, asRecorded) => asRecorded.Address is { } text
                ? i with { Address = place(placeOf.GetValueOrDefault(i.IncidentId), text, i.Address) }
                : i).ToList(),
        };
    }

    private static async Task<DailyActivityDto> ApplyAsync(IApplicationDbContext db, DailyActivityDto report, CancellationToken cancellationToken)
    {
        var arrests = report.Arrests ?? [];
        var citations = report.Citations ?? [];
        var incidents = report.Incidents ?? [];
        if (arrests.Count == 0 && citations.Count == 0 && incidents.Count == 0)
            return report;
        var arrestIncidents = await PrintPseudonyms.IncidentsOfArrestsAsync(db, arrests.Select(a => a.ArrestId), cancellationToken);
        var citationIncidents = await PrintPseudonyms.IncidentsOfCitationsAsync(db, citations.Select(c => c.CitationId), cancellationToken);
        var pseudonyms = await PrintPseudonyms.LoadAsync(db,
            arrestIncidents.Values.Concat(citationIncidents.Values).SelectMany(x => x).Concat(incidents.Select(i => i.IncidentId))
                .Select(x => (Guid?)x), cancellationToken);
        if (pseudonyms.IsEmpty)
            return report;

        var arrestIds = arrests.Select(a => a.ArrestId).ToList();
        var nameOf = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId })
            .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);
        // The arrest's own copy of the person's date of birth, which tells a namesake from the victim.
        var bornOf = (await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(db.Access)
                .Where(x => arrestIds.Contains(x.ArrestId))
                .Select(x => new { x.ArrestId, x.DateOfBirth })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.ArrestId).ToDictionary(g => g.Key, g => g.First().DateOfBirth);
        // A row holds its place as text alone, which is not enough to tell a victim's home that has a name or a description.
        var incidentIds = incidents.Select(i => i.IncidentId).ToList();
        var placeOf = await db.Incidents.AsNoTracking().ReadToDecide(db.Access)
            .Where(i => incidentIds.Contains(i.Id))
            .Select(i => new { i.Id, i.LocationId })
            .ToDictionaryAsync(i => i.Id, i => i.LocationId, cancellationToken);
        var printed = await PrintedPlace.ReaderAsync(db, placeOf.Values, cancellationToken);
        PseudonymSubstitution For(IReadOnlyDictionary<Guid, List<Guid>> incidentsOf, Guid recordId) =>
            pseudonyms.For(incidentsOf.GetValueOrDefault(recordId, []).Select(x => (Guid?)x));

        return report with
        {
            Incidents = report.Incidents?.Select(i => i.Address is null ? i : i with
            {
                Address = pseudonyms.For(i.IncidentId).PlaceCell(placeOf.GetValueOrDefault(i.IncidentId),
                    printed(placeOf.GetValueOrDefault(i.IncidentId), i.Address)),
            }).ToList(),
            Arrests = report.Arrests?.Select(a =>
                For(arrestIncidents, a.ArrestId).NameCell(nameOf.GetValueOrDefault(a.ArrestId), a.Arrestee, bornOf.GetValueOrDefault(a.ArrestId)) is { } name
                    ? a with { Arrestee = name }
                    : a).ToList(),
            Citations = report.Citations?.Select(c => c with { Description = For(citationIncidents, c.CitationId).Text(c.Description)! }).ToList(),
        };
    }
}
