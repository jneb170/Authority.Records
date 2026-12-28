using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>What the case read model needs from a case's filings and the arrests on its incident.</summary>
/// <param name="DraftCount">Filings not yet sent.</param>
/// <param name="AwaitingDecisionCount">Filings sent and waiting for the prosecutor's answer.</param>
/// <param name="NeedsRefiling">A filing the prosecutor returned has not been refiled.</param>
/// <param name="UnfiledArrestAtUtc">The earliest arrest linked to the incident with no filing for it or its person.</param>
/// <param name="InCustodySinceUtc">The earliest arrest of a draft filing whose defendant is in custody.</param>
/// <param name="LatestStatus">The status of the most recent filing, discarded drafts aside.</param>
public sealed record CaseFilingState(
    int DraftCount,
    int AwaitingDecisionCount,
    bool NeedsRefiling,
    DateTime? UnfiledArrestAtUtc,
    DateTime? InCustodySinceUtc,
    string? LatestStatus)
{
    public static readonly CaseFilingState None = new(0, 0, false, null, null, null);
}

/// <summary>
/// The case's place in the "To file" queue: drafts, returned filings not refiled, and arrests with no
/// filing at all, with the time in custody that makes them urgent. Shared by the projection and the
/// rebuild, which must agree, and by <see cref="CaseArrestTimes"/>, which works it out again for a reader who may not
/// open one of the arrests. It reads the arrests through their Visibility filter: every one for the projection and the
/// rebuild, which run as the system, and for a reader those they may open.
/// </summary>
/// <remarks>
/// A sealed arrest is left out for everybody (roadmap 1.20; 3.3 D25): the row in the case list is one for all, and there is
/// nothing left to file. So is the filing that names it (B15 g, <see cref="CaseFilingSeals"/>): it would count among the case's drafts and
/// filings, be its latest status, and stand as the filing of the same person's other arrests on the report. The save that seals or lifts a seal
/// works the row out again (<c>SealedBesideReports</c>).
/// </remarks>
internal static class CaseFilingClock
{
    private sealed record FilingRow(Guid Id, Guid CaseId, int Number, string Status, Guid DefendantNameId, Guid? ArrestId, string CustodyStatus, Guid? RefilesFilingId);

    /// <param name="ArrestedAtUtc">The arrest's instant (#134); null only on a row the startup backfill has not reached.</param>
    /// <param name="ArrestedAt">The old wall-clock column, read only while <paramref name="ArrestedAtUtc"/> is empty.</param>
    private sealed record ArrestRow(Guid IncidentId, Guid ArrestId, Guid? NameId, DateTime? ArrestedAtUtc, DateTime ArrestedAt);

    public static async Task<CaseFilingState> ReadAsync(IApplicationDbContext db, Case source, CancellationToken cancellationToken)
    {
        var filings = await db.CaseFilings.AsNoTracking().WhereArrestNotSealed(db)
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(f => f.CaseId == source.Id)
            .Select(f => new FilingRow(f.Id, f.CaseId, f.Number, f.Status, f.DefendantNameId, f.ArrestId, f.CustodyStatus, f.RefilesFilingId))
            .ToListAsync(cancellationToken);

        var arrests = await ArrestsAsync(db, db.IncidentArrestLinks.AsNoTracking().Where(l => l.IncidentId == source.IncidentId), anyJurisdiction: false, cancellationToken);

        // Arrest times are UTC instants (#134 step 4). The agency's zone is read only for a row not yet backfilled.
        var zone = arrests.All(a => a.ArrestedAtUtc is not null)
            ? TimeZoneInfo.Utc
            : (await CaseCommandSupport.GetClockAsync(db, source.AgencyId, DateTime.UtcNow, cancellationToken)).TimeZone;

        return Compute(filings, arrests, zone);
    }

    /// <summary>Filing state for every case in the jurisdiction, in two queries (for the rebuild).</summary>
    public static Task<IReadOnlyDictionary<Guid, CaseFilingState>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<Case> cases, Guid jurisdictionId, CancellationToken cancellationToken) =>
        ReadAsync(db, cases.Select(c => new CaseKey(c.Id, c.IncidentId, c.AgencyId)).ToList(), f => f.JurisdictionId == jurisdictionId,
            l => l.JurisdictionId == jurisdictionId, anyJurisdiction: false, cancellationToken);

    /// <summary>Filing state for some cases, as whoever reads may see it (<see cref="CaseArrestTimes"/>).</summary>
    /// <param name="anyJurisdiction">For the save that marks a record, which asks for no jurisdiction (<c>SealedBesideReports</c>).</param>
    public static Task<IReadOnlyDictionary<Guid, CaseFilingState>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<CaseKey> cases, bool anyJurisdiction, CancellationToken cancellationToken)
    {
        var ids = cases.Select(c => c.Id).ToList();
        var incidents = cases.Select(c => c.IncidentId).Distinct().ToList();
        return ReadAsync(db, cases, f => ids.Contains(f.CaseId), l => incidents.Contains(l.IncidentId), anyJurisdiction, cancellationToken);
    }

    /// <summary>What the clock needs to know of a case.</summary>
    public sealed record CaseKey(Guid Id, Guid IncidentId, Guid AgencyId);

    private static async Task<IReadOnlyDictionary<Guid, CaseFilingState>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<CaseKey> cases, Expression<Func<CaseFiling, bool>> filingsOf,
        Expression<Func<IncidentArrestLink, bool>> linksOf, bool anyJurisdiction, CancellationToken cancellationToken)
    {
        var filings = (await db.CaseFilings.AsNoTracking().WhereArrestNotSealed(db)
                .IgnoreQueryFilters(Lifted(anyJurisdiction))
                .Where(filingsOf)
                .Select(f => new FilingRow(f.Id, f.CaseId, f.Number, f.Status, f.DefendantNameId, f.ArrestId, f.CustodyStatus, f.RefilesFilingId))
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.CaseId);

        var incidentIds = cases.Select(c => c.IncidentId).ToHashSet();
        var links = db.IncidentArrestLinks.AsNoTracking();
        if (anyJurisdiction)
            links = links.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]);
        var arrests = (await ArrestsAsync(db, links.Where(linksOf), anyJurisdiction, cancellationToken))
            .Where(a => incidentIds.Contains(a.IncidentId))
            .ToLookup(a => a.IncidentId);

        // Arrest times are UTC instants (#134 step 4). Agency zones are read only for rows not yet backfilled.
        var zones = arrests.SelectMany(g => g).Any(a => a.ArrestedAtUtc is null)
            ? await ZonesAsync(db, cases.Select(c => c.AgencyId).ToHashSet(), anyJurisdiction, cancellationToken)
            : null;

        return cases.ToDictionary(
            c => c.Id,
            c => Compute(filings[c.Id].ToList(), arrests[c.IncidentId].ToList(), zones is null ? TimeZoneInfo.Utc : zones[c.AgencyId]));
    }

    private static string[] Lifted(bool anyJurisdiction) =>
        anyJurisdiction ? [QueryFilterNames.Agency, QueryFilterNames.Jurisdiction] : [QueryFilterNames.Agency];

    private static async Task<IReadOnlyDictionary<Guid, TimeZoneInfo>> ZonesAsync(
        IApplicationDbContext db, IReadOnlySet<Guid> agencyIds, bool anyJurisdiction, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAgenciesAsync(db, agencyIds, [ConfigurationKeys.TimeZoneId], anyJurisdiction, cancellationToken);
        return agencyIds.ToDictionary(a => a, a => AgencyTimeZone.FromConfigValue(settings.For(a).Effective(ConfigurationKeys.TimeZoneId)));
    }

    /// <summary>
    /// The live arrests behind <paramref name="links"/> that whoever reads may open, of any agency in the jurisdiction (an arrest by another
    /// agency still needs filing), but no sealed one.
    /// </summary>
    private static async Task<List<ArrestRow>> ArrestsAsync(
        IApplicationDbContext db, IQueryable<IncidentArrestLink> links, bool anyJurisdiction, CancellationToken cancellationToken)
    {
        var pairs = await links.Select(l => new { l.IncidentId, l.ArrestId }).ToListAsync(cancellationToken);
        if (pairs.Count == 0)
            return [];

        var ids = pairs.Select(p => p.ArrestId).Distinct().ToList();
        var sealedRecords = SealedRecords.Ids(db);
        var arrests = await db.Arrests.AsNoTracking()
            .IgnoreQueryFilters(Lifted(anyJurisdiction))
            .Where(a => ids.Contains(a.Id) && !sealedRecords.Contains(a.Id))
            .Select(a => new { a.Id, a.NameId, a.ArrestedAtUtc, a.ArrestedAt })
            .ToDictionaryAsync(a => a.Id, cancellationToken);

        return pairs
            .Where(p => arrests.ContainsKey(p.ArrestId))
            .Select(p => new ArrestRow(p.IncidentId, p.ArrestId, arrests[p.ArrestId].NameId, arrests[p.ArrestId].ArrestedAtUtc, arrests[p.ArrestId].ArrestedAt))
            .ToList();
    }

    private static CaseFilingState Compute(IReadOnlyList<FilingRow> filings, IReadOnlyList<ArrestRow> arrests, TimeZoneInfo zone)
    {
        DateTime Utc(ArrestRow a) => RecordTimes.Instant(a.ArrestedAtUtc, a.ArrestedAt, zone);

        var live = filings.Where(f => f.Status != CaseFilings.Discarded).ToList();
        if (live.Count == 0 && arrests.Count == 0)
            return CaseFilingState.None;

        var unfiled = arrests
            .Where(a => !live.Any(f => f.ArrestId == a.ArrestId || (a.NameId is { } n && f.DefendantNameId == n)))
            .Select(a => (DateTime?)Utc(a))
            .Min();

        var inCustody = live
            .Where(f => f.Status == CaseFilings.Draft && f.CustodyStatus == CaseFilings.InCustody && f.ArrestId is not null)
            .Select(f => arrests.FirstOrDefault(a => a.ArrestId == f.ArrestId))
            .Where(a => a is not null)
            .Select(a => (DateTime?)Utc(a!))
            .Min();

        return new CaseFilingState(
            live.Count(f => f.Status == CaseFilings.Draft),
            live.Count(f => f.Status == CaseFilings.Filed),
            live.Any(f => f.Status == CaseFilings.Returned && !live.Any(x => x.RefilesFilingId == f.Id)),
            unfiled,
            inCustody,
            live.MaxBy(f => f.Number)?.Status);
    }
}
