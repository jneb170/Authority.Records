using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// The agency's own report numbers: one sequence a year, written as its <see cref="ConfigurationKeys.IncidentFormat"/> says. Taken by
/// whoever starts a report (<c>CreateIncidentCommand</c>) and by the draft the interface engine starts for an officer (roadmap 1G.0, D17).
/// </summary>
internal static class IncidentNumbers
{
    private const int MaxRetries = 5;

    /// <summary>
    /// Atomically takes the next number, in a save of its own: a report that is then not saved leaves a gap, never a number used
    /// twice. The system's default format is used when the agency has set none. Always returns a value, never null.
    /// </summary>
    public static async Task<string> TakeNextAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var year = nowUtc.Year;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var formatTemplate = settings.Effective(ConfigurationKeys.IncidentFormat)!;

        AgencySequenceCounter? counter = null;
        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var isNew = false;
            counter ??= await db.AgencySequenceCounters
                .FirstOrDefaultAsync(c =>
                    c.JurisdictionId == jurisdictionId &&
                    c.AgencyId == agencyId &&
                    c.CounterKey == ConfigurationKeys.IncidentFormat &&
                    c.Year == year, cancellationToken);

            if (counter is null)
            {
                counter = new AgencySequenceCounter(jurisdictionId, agencyId, ConfigurationKeys.IncidentFormat, year);
                db.AgencySequenceCounters.Add(counter);
                isNew = true;
            }

            var seq = counter.Increment();

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return IncidentNumFormatter.Format(formatTemplate, year, nowUtc.Month, nowUtc.Day, seq);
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

        throw new InvalidOperationException("Could not generate a unique incident number after multiple attempts. Please try again.");
    }
}
