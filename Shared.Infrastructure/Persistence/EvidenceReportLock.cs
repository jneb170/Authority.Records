using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Evidence taken in on a report, a hold placed on one and a release of one name the report with no foreign key. A court order
/// that removes the report for good (roadmap 1.20, D31) takes them with it, or refuses while the item is in custody or the hold in force, and looks
/// before it commits, so one saved after that look and before the commit would be left naming nothing. The save that adds one therefore holds the report's row as
/// a foreign key would (<see cref="ReportRowLock"/>): it waits for the order and then finds no report, or the order waits for it and
/// then finds the evidence. A release that lifts a hold names the hold alone, and its foreign key stands in: a hold lifted while the order is
/// carried out cannot be deleted without that release, and the order is to be tried again (<c>CourtOrderRemoval.CaughtUp</c>).
/// </summary>
internal static class EvidenceReportLock
{
    /// <summary>The reports that what this save adds names, by table; none on SQLite, which has one writer at a time.</summary>
    public static IReadOnlyList<(string Table, Guid Id)> Collect(AppDbContext db) => !db.Database.IsNpgsql()
        ? []
        : db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).Select(e => ReportOf(e.Entity))
            .Where(r => r is { Type: not null, Id: not null }).Select(r => (ReportRowLock.TableOf(r.Type!), r.Id!.Value)).Distinct().Order().ToList();

    private static (string? Type, Guid? Id) ReportOf(object entity) => entity switch
    {
        EvidenceItem item => (item.OwnerType, item.OwnerId),
        EvidenceHold hold => (hold.OwnerType, hold.OwnerId),
        EvidenceHoldRelease release => (release.OwnerType, release.OwnerId),
        _ => default,
    };
}
