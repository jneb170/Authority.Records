using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;

namespace Modules.Records.Application.Printing;

/// <summary>
/// Reserves the next number of a per-agency, per-year sequence (output numbers, 1.7; records request numbers, 1.19), in
/// its own save, as record numbers are: a number skipped by a later failure is harmless, a number used twice is not.
/// The year is the agency's, not UTC's. Call it before making any other change on the context: its save commits
/// whatever the context already tracks.
/// </summary>
public static class AgencyNumbers
{
    private const int MaxRetries = 5;

    public static async Task<(int Year, long Number)> ReserveAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones, string key, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new UnauthorizedAccessException("Numbering needs an agency.");

        var year = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), timeZones.GetTimeZone(agencyId)).Year;

        AgencySequenceCounter? counter = null;
        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var isNew = false;
            counter ??= await db.AgencySequenceCounters.FirstOrDefaultAsync(c =>
                c.JurisdictionId == jurisdictionId &&
                c.AgencyId == agencyId &&
                c.CounterKey == key &&
                c.Year == year, cancellationToken);

            if (counter is null)
            {
                counter = new AgencySequenceCounter(jurisdictionId, agencyId, key, year);
                db.AgencySequenceCounters.Add(counter);
                isNew = true;
            }

            var number = counter.Increment();
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return (year, number);
            }
            catch (DbUpdateConcurrencyException ex) when (!isNew)
            {
                await ex.Entries.Single().ReloadAsync(cancellationToken);
            }
            catch (DbUpdateException) when (isNew)
            {
                db.Detach(counter);
                counter = null;
            }
        }

        throw new InvalidOperationException("Could not number this after several attempts. Please try again.");
    }
}
