using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// The tests a report's file applies to withhold a juvenile's row (roadmap 1.21, D12), shared by the daily activity report
/// (D15) and a builder report's row-level file (1.28): 1.3's Juvenile restriction on a record; an arrestee's or cited
/// person's age at the event against the agency's adult criminal age by 1.7's test; and a victim's against the larger of that
/// age and the state's child victim age, by every known date of birth and the age on the NIBRS victim segment.
/// </summary>
/// <remarks>
/// A protective check must not get weaker because the caller can see less (the rule book's protective-check rule): the
/// dates, ages and restrictions are read to decide (<c>ReadToDecide</c>, the restriction rows of the active agency),
/// whatever the caller's read permissions, only for records already in the file, and are never put in the output. A record
/// that cannot be read to decide is withheld: each test fails closed.
/// </remarks>
internal static class ExportJuveniles
{
    /// <summary>The records among <paramref name="ids"/> that carry the Juvenile restriction in the active agency.</summary>
    public static async Task<HashSet<Guid>> RestrictedAsync(
        IApplicationDbContext db, Guid agencyId, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0)
            return [];
        const int juvenile = (int)RecordRestrictions.Juvenile;
        var rows = await db.RestrictedRecords.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && (r.Restrictions & juvenile) != 0 && wanted.Contains(r.RecordId))
            .Select(r => r.RecordId)
            .ToListAsync(cancellationToken);
        return rows.ToHashSet();
    }

    /// <summary>
    /// The arrests among <paramref name="arrests"/> (each with its arrest date) that are a juvenile's: restricted as juvenile,
    /// or of a person under <paramref name="adultCriminalAge"/> by 1.7's test, every known date of birth (the arrest's own copy
    /// of the person and the name record's) at the arrest date and the primary incident's occurred date, since juvenile
    /// status follows the age at the conduct.
    /// </summary>
    public static async Task<HashSet<Guid>> ArrestsAsync(
        IApplicationDbContext db, IReadOnlyCollection<(Guid ArrestId, DateOnly ArrestDate)> arrests, IReadOnlySet<Guid> restricted,
        TimeZoneInfo agencyZone, int adultCriminalAge, CancellationToken cancellationToken)
    {
        var juveniles = new HashSet<Guid>();
        var ids = arrests.Select(a => a.ArrestId).Distinct().ToList();
        if (ids.Count == 0)
            return juveniles;
        var access = db.Access;
        var names = await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId })
            .ToDictionaryAsync(a => a.Id, a => a.NameId, cancellationToken);
        var copies = (await db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access)
                .Where(s => ids.Contains(s.ArrestId))
                .Select(s => new { s.ArrestId, s.DateOfBirth })
                .ToListAsync(cancellationToken))
            .ToLookup(s => s.ArrestId, s => s.DateOfBirth);
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync(names.Values, [], cancellationToken, ids);
        foreach (var (id, date) in arrests)
        {
            // An arrest that cannot be read to decide is withheld: the check fails closed.
            if (!names.TryGetValue(id, out var name) || restricted.Contains(id) || ExportContext.WasJuvenile(
                    [.. copies[id], facts.BirthOf(name)],
                    [date.ToDateTime(TimeOnly.MinValue), facts.OccurredOnOfArrest(id, agencyZone)],
                    adultCriminalAge))
                juveniles.Add(id);
        }
        return juveniles;
    }

    /// <summary>
    /// The citations among <paramref name="citations"/> (each with its issue date) that are a juvenile's: restricted as
    /// juvenile, or of a defendant under <paramref name="adultCriminalAge"/> at the issue date by every known date of birth.
    /// </summary>
    public static async Task<HashSet<Guid>> CitationsAsync(
        IApplicationDbContext db, IReadOnlyCollection<(Guid CitationId, DateOnly IssueDate)> citations, IReadOnlySet<Guid> restricted,
        int adultCriminalAge, CancellationToken cancellationToken)
    {
        var juveniles = new HashSet<Guid>();
        var ids = citations.Select(c => c.CitationId).Distinct().ToList();
        if (ids.Count == 0)
            return juveniles;
        var access = db.Access;
        var names = await db.Citations.AsNoTracking().ReadToDecide(access)
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.DefendantNameId })
            .ToDictionaryAsync(c => c.Id, c => c.DefendantNameId, cancellationToken);
        var copies = (await db.CitationNameSnapshots.AsNoTracking().ReadToDecide(access)
                .Where(s => ids.Contains(s.CitationId))
                .Select(s => new { s.CitationId, s.DateOfBirth })
                .ToListAsync(cancellationToken))
            .ToLookup(s => s.CitationId, s => s.DateOfBirth);
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync(names.Values, [], cancellationToken);
        foreach (var (id, issued) in citations)
        {
            // A citation is written at the offense, so the issue date is the conduct date (as the citations export).
            if (!names.TryGetValue(id, out var name) || restricted.Contains(id) || ExportContext.WasJuvenile(
                    [.. copies[id], facts.BirthOf(name)],
                    [issued.ToDateTime(TimeOnly.MinValue)],
                    adultCriminalAge))
                juveniles.Add(id);
        }
        return juveniles;
    }

    /// <summary>
    /// The victims among <paramref name="victims"/> (each with its incident and the date its row is placed by) who were a
    /// child at the incident (D12): under <paramref name="childAge"/>, the larger of the adult criminal age and the state's
    /// child victim age (<see cref="StateProfile.ChildVictimAge"/>), by
    /// <list type="bullet">
    /// <item>every known date of birth: the name record the victim segment links, and the copy of that person on the
    /// incident's involvement, at the incident's occurred date (in its own zone, and as the facts date it);</item>
    /// <item>or the age entered on the NIBRS victim segment (DE 26): an age, or the top of a range, under the age, or an
    /// infant's code;</item>
    /// <item>or the age estimated on that person's involvement in the incident, by its top.</item>
    /// </list>
    /// A victim segment that cannot be read to decide (removed since the facts were built) is withheld: the check fails
    /// closed. A victim with no known date of birth and an unknown age is not a child by this test, as 1.7's is not.
    /// </summary>
    public static async Task<HashSet<Guid>> ChildVictimsAsync(
        IApplicationDbContext db, IReadOnlyCollection<(Guid VictimId, Guid IncidentId, DateOnly Dated)> victims,
        TimeZoneInfo agencyZone, int childAge, CancellationToken cancellationToken)
    {
        var children = new HashSet<Guid>();
        if (victims.Count == 0)
            return children;
        var access = db.Access;
        var incidentIds = victims.Select(v => v.IncidentId).Distinct().ToList();
        var victimIds = victims.Select(v => v.VictimId).Distinct().ToList();
        var segments = await db.Incidents.AsNoTracking().ReadToDecide(access)
            .Where(i => incidentIds.Contains(i.Id))
            .SelectMany(i => i.Victims)
            .Where(v => victimIds.Contains(v.Id))
            .Select(v => new { v.Id, v.IncidentId, v.NameId, v.Age })
            .ToDictionaryAsync(v => v.Id, cancellationToken);
        var nameIds = segments.Values.Select(v => v.NameId).OfType<Guid>().Distinct().ToList();
        // The incident's own copy of each victim's person, however the involvement stands now: a date of birth once
        // recorded for them is still theirs (a protective check reads more, never less).
        var copies = nameIds.Count == 0
            ? []
            : await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(x.OwnerId) && nameIds.Contains(x.NameId))
                .Select(x => new { x.OwnerId, x.NameId, Born = x.Snapshot != null ? x.Snapshot.DateOfBirth : null, x.EstimatedAgeHigh })
                .ToListAsync(cancellationToken);
        var involvements = copies.ToLookup(x => (x.OwnerId, x.NameId));
        var facts = new LinkedRecordFacts(db);
        await facts.LoadAsync(nameIds.Cast<Guid?>(), incidentIds.Cast<Guid?>(), cancellationToken);

        foreach (var (victimId, incidentId, dated) in victims)
        {
            if (!segments.TryGetValue(victimId, out var segment) || segment.IncidentId != incidentId)
            {
                children.Add(victimId);
                continue;
            }
            var involved = segment.NameId is { } name ? involvements[(incidentId, name)].ToList() : [];
            DateTime?[] births = segment.NameId is { } named ? [facts.BirthOf(named), .. involved.Select(x => x.Born)] : [];
            DateTime?[] at = [facts.OccurredOn(incidentId, agencyZone), dated.ToDateTime(TimeOnly.MinValue)];
            // An estimated age on the person's involvement is read by its top, as 1.3 and the release copy read it.
            if (ExportContext.WasJuvenile(births, at, childAge) || ChildByReportedAge(segment.Age, childAge)
                || involved.Any(x => x.EstimatedAgeHigh is { } high && high < childAge))
                children.Add(victimId);
        }
        return children;
    }

    /// <summary>
    /// Whether the age on a NIBRS victim segment (DE 26) says a child under <paramref name="childAge"/>: an infant's code
    /// (under one day, one to six days, seven to 364 days), an age under it, or a range whose top is under it. An unknown age
    /// ("00") or one that cannot be read says nothing.
    /// </summary>
    internal static bool ChildByReportedAge(string? age, int childAge) =>
        NibrsAge.TryParse(age, allowInfantCodes: true, out var parsed, out _)
        && parsed is { IsUnknown: false }
        && (parsed.IsInfant || parsed.High is { } high && high < childAge);
}
