using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Gives each incident, arrest, citation and field contact its areas in the save that creates it or changes where or when it happened
/// (roadmap 1.12, D19), so no way of saving one can miss it. <see cref="CollectAsync"/> notes them before the save, while the entries say what
/// changed; <see cref="ApplyAsync"/> stamps them after it, in its transaction.
/// </summary>
/// <remarks>
/// After, and not with the rest: the save then holds the report's row, and takes the lock that the background job writes the areas under
/// (<see cref="LockAsync"/>), before it reads what the report is stamped with. Of two that place one report at the same moment, the second so
/// sees what the first wrote, and neither can leave the areas of a place the report has left. A save in no jurisdiction is left to the job.
/// </remarks>
internal static class ReportAreaStamping
{
    /// <summary>What says where or when a report happened, by its type.</summary>
    private static readonly IReadOnlyDictionary<Type, (string OwnerType, IReadOnlySet<string> Properties)> Watched =
        new Dictionary<Type, (string, IReadOnlySet<string>)>
        {
            [typeof(Incident)] = (RestrictableRecordTypes.Incident, new HashSet<string>
            {
                nameof(Incident.LocationId), nameof(Incident.OccurredOn), nameof(Incident.OccurredOnOffsetMinutes), nameof(Incident.ReportedOnUtc),
                nameof(Incident.ReportedOnOffsetMinutes), nameof(Incident.TimeZoneId),
            }),
            [typeof(Arrest)] = (RestrictableRecordTypes.Arrest, new HashSet<string>
            {
                nameof(Arrest.LocationId), nameof(Arrest.ArrestedAt), nameof(Arrest.ArrestedAtUtc), nameof(Arrest.ArrestedAtOffsetMinutes),
                nameof(Arrest.TimeZoneId),
            }),
            [typeof(Citation)] = (RestrictableRecordTypes.Citation, new HashSet<string>
            {
                nameof(Citation.LocationId), nameof(Citation.IssueDate), nameof(Citation.IssuedAtUtc), nameof(Citation.IssuedAtOffsetMinutes),
                nameof(Citation.TimeZoneId),
            }),
            [typeof(FieldContact)] = (RestrictableRecordTypes.FieldContact, new HashSet<string>
            {
                nameof(FieldContact.LocationId), nameof(FieldContact.ContactedAtUtc), nameof(FieldContact.ContactedAtOffsetMinutes),
                nameof(FieldContact.TimeZoneId),
            }),
        };

    /// <summary>The reports of this save to stamp, with their agencies; none where no agency of theirs has boundaries in force.</summary>
    /// <param name="jurisdictionId">The one the save works in, which the reads are kept to; null when there is none.</param>
    public static async Task<IReadOnlyList<(string OwnerType, Guid OwnerId, Guid AgencyId)>> CollectAsync(
        AppDbContext db, Guid? jurisdictionId, CancellationToken cancellationToken)
    {
        if (jurisdictionId is not { } jurisdiction)
            return [];
        var touched = new List<(string OwnerType, Guid OwnerId, Guid AgencyId)>();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) || !Watched.TryGetValue(entry.Metadata.ClrType, out var watched))
                continue;
            if (entry.State == EntityState.Modified && !entry.Properties.Any(p => p.IsModified && watched.Properties.Contains(p.Metadata.Name)))
                continue;
            if (((IMultiTenant)entry.Entity).JurisdictionId == jurisdiction)
                touched.Add((watched.OwnerType, ((AggregateRoot)entry.Entity).Id, ((IAgencyOwned)entry.Entity).AgencyId));
        }
        return touched.Count > 0 && await SavedReportAreas.AnyLayerAsync(db, touched.Select(r => r.AgencyId).Distinct().ToList(), cancellationToken)
            ? touched
            : [];
    }

    /// <summary>Stamps them, inside the save's transaction and after its write.</summary>
    public static async Task ApplyAsync(
        AppDbContext db, IReadOnlyList<(string OwnerType, Guid OwnerId, Guid AgencyId)> touched, Func<CancellationToken, Task<int>> save,
        CancellationToken cancellationToken)
    {
        await LockAsync(db, touched.Select(r => r.OwnerId), cancellationToken);
        var staged = 0;
        foreach (var agency in touched.GroupBy(r => r.AgencyId, r => (r.OwnerType, r.OwnerId)))
            staged += await SavedReportAreas.StageAsync(db, agency.Key, agency.ToList(), DateTime.UtcNow, cancellationToken);
        if (staged > 0)
            await save(cancellationToken);
    }

    /// <summary>The key space of these advisory locks, beside those of <see cref="RecordRestrictionStamper"/> and <see cref="JuvenileOnlyNames"/>.</summary>
    private const int AreaLockSpace = RecordRestrictionStamper.StampLockSpace + 2;

    /// <summary>
    /// Holds the areas of the reports for the rest of the transaction (PostgreSQL only: SQLite, the tests' database, writes one transaction at a
    /// time). In the order of their keys, and the last locks either writer takes, so two never wait for each other.
    /// </summary>
    public static async Task LockAsync(AppDbContext db, IEnumerable<Guid> reportIds, CancellationToken cancellationToken)
    {
        if (!db.Database.IsNpgsql())
            return;
        var keys = reportIds.Select(id => id.GetHashCode()).Distinct().Order().ToArray();
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, k) FROM (SELECT k FROM unnest({1}) AS k ORDER BY k) AS ordered", [AreaLockSpace, keys], cancellationToken);
    }
}
