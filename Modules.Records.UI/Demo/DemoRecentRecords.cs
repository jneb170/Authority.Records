using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The records a new demo visitor finds under Recent (roadmap 5.1), so the panel shows what it is for at the first press: the
/// burglary the demo is told around (<c>26-004512</c>), its arrest, suspect, place and case, and the stolen pickup. They are
/// rows as the visitor's own opening of a record makes them, in their own list only, and are read under the visitor's own
/// permissions like any other: a visitor whose role may not see one does not get it.
/// </summary>
public sealed class DemoRecentRecords(
    IApplicationDbContextFactory contexts, TimeProvider timeProvider, ILogger<DemoRecentRecords> logger)
{
    internal const string Burglary = "26-004512";
    internal const string PickupPlate = "BXR4518";

    /// <summary>Adds what it finds of them. A demo without the seeded records, or a failure, leaves the visitor an empty list.</summary>
    public async Task AddAsync(ApplicationUser visitor, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var lease = contexts.Create();
            var db = lease.Context;
            // The visitor is not signed in yet: there is no session to take the agency from, so the filters are left out and it is
            // named here.
            var burglary = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.AgencyId == visitor.AgencyId && i.IncidentNum == Burglary && !i.IsDeleted)
                .Select(i => new { i.Id, i.LocationId }).FirstOrDefaultAsync(cancellationToken);
            if (burglary is null)
                return;
            var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.PrimaryIncidentId == burglary.Id && !a.IsDeleted).OrderBy(a => a.RecordNumber)
                .Select(a => new { a.Id, a.NameId }).FirstOrDefaultAsync(cancellationToken);
            var filed = await db.Cases.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.IncidentId == burglary.Id).OrderBy(c => c.Id)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken);
            var pickup = await db.VehiclePlates.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.JurisdictionId == visitor.JurisdictionId && p.Number == PickupPlate).OrderBy(p => p.VehicleId)
                .Select(p => (Guid?)p.VehicleId).FirstOrDefaultAsync(cancellationToken);

            var userId = Guid.Parse(visitor.Id);
            var now = timeProvider.GetUtcNow().UtcDateTime;
            // Over three days, so the panel's days show too.
            Add(PinnedRecordTypes.Incident, burglary.Id, TimeSpan.FromMinutes(12));
            Add(PinnedRecordTypes.Name, arrest?.NameId, TimeSpan.FromMinutes(18));
            Add(PinnedRecordTypes.Arrest, arrest?.Id, TimeSpan.FromMinutes(25));
            Add(PinnedRecordTypes.Case, filed, TimeSpan.FromHours(24));
            Add(PinnedRecordTypes.Location, burglary.LocationId, TimeSpan.FromHours(25));
            Add(PinnedRecordTypes.Vehicle, pickup, TimeSpan.FromHours(74));
            await db.SaveChangesAsync(cancellationToken);

            void Add(string type, Guid? id, TimeSpan ago)
            {
                if (id is { } record)
                    db.RecentRecords.Add(new RecentRecord(
                        visitor.JurisdictionId, visitor.AgencyId, userId, type, record, RecentRecordAct.Opened, now - ago));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never in the way of the account.
            logger.LogWarning(ex, "Could not give a new demo visitor their first recent records.");
        }
    }
}
