using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Evidence taken in on a report, a hold placed on one and a release of one name the report with no foreign key. A court order
/// that removes the report for good (roadmap 1.20, D31) refuses while any of them does, and looks before it commits, so one saved
/// after that look and before the commit would be left naming nothing. The save that adds one therefore holds the report's row as
/// a foreign key would: it waits for the order and then finds no report, or the order waits for it and then finds the evidence.
/// </summary>
internal static class EvidenceReportLock
{
    /// <summary>The reports that what this save adds names, by table; none on SQLite, which has one writer at a time.</summary>
    public static IReadOnlyList<(string Table, Guid Id)> Collect(AppDbContext db) => !db.Database.IsNpgsql()
        ? []
        : db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).Select(e => ReportOf(e.Entity))
            .Where(r => r is { Type: not null, Id: not null }).Select(r => (TableOf(r.Type!), r.Id!.Value)).Distinct().Order().ToList();

    private static (string? Type, Guid? Id) ReportOf(object entity) => entity switch
    {
        EvidenceItem item => (item.OwnerType, item.OwnerId),
        EvidenceHold hold => (hold.OwnerType, hold.OwnerId),
        EvidenceHoldRelease release => (release.OwnerType, release.OwnerId),
        _ => default,
    };

    /// <summary>Holds the rows until the save's transaction ends.</summary>
    /// <exception cref="DbUpdateConcurrencyException">A report is no longer there.</exception>
    public static async Task HoldAsync(AppDbContext db, IReadOnlyList<(string Table, Guid Id)> reports, CancellationToken cancellationToken)
    {
        foreach (var (table, id) in reports)
        {
            // The table is one of the three below, never text from outside.
#pragma warning disable EF1002
            var there = await db.Database.SqlQueryRaw<Guid>($"SELECT \"Id\" AS \"Value\" FROM \"{table}\" WHERE \"Id\" = {{0}} FOR KEY SHARE", id)
                .ToListAsync(cancellationToken);
#pragma warning restore EF1002
            if (there.Count == 0)
                throw new DbUpdateConcurrencyException("The report was removed at the same moment. Read it again.");
        }
    }

    private static string TableOf(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => "Incidents",
        InvolvementOwnerTypes.Arrest => "Arrests",
        InvolvementOwnerTypes.Citation => "Citations",
        _ => throw new InvalidOperationException($"Evidence is not kept on a {ownerType}."),
    };
}
