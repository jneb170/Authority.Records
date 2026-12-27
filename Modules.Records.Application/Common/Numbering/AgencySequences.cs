using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Implementations;

namespace Modules.Records.Application.Common.Numbering;

/// <summary>
/// The one way to take a number from an agency's yearly sequence (<see cref="AgencySequenceCounter"/>): record numbers (<see cref="RecordNumbers"/>) and the
/// output, request, court order and evidence tag numbers (<c>AgencyNumbers</c>).
/// </summary>
internal static class AgencySequences
{
    private const int MaxRetries = 5;

    /// <summary>
    /// Takes the next number, in a save of its own: something that is then not saved leaves a gap, never a number used twice. Call it before making
    /// any other change on the context, because its save commits whatever the context already tracks.
    /// </summary>
    /// <param name="after">
    /// Given the last number taken, the next one to take, for a sequence that has to skip some; null for the one after it. Asked again when
    /// another save took a number meanwhile.
    /// </param>
    public static async Task<long> TakeAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string key, int year, Func<long, Task<long>>? after,
        CancellationToken cancellationToken)
    {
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

            if (after is null)
                counter.Increment();
            else
                counter.EnsureAtLeast(await after(counter.NextValue));
            var number = counter.NextValue;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return number;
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
