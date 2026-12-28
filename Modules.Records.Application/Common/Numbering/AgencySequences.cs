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
    /// <summary>A try is lost only to another's save, so this many takers at once each get a number.</summary>
    private const int MaxAttempts = 20;

    /// <summary>The longest wait before another try, in milliseconds. All the waits together stay under a second.</summary>
    private const int LongestWaitMs = 50;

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
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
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
                // The wait is before the read, never between the read and the save, where another's save would cost this try too.
                await WaitAsync(attempt, cancellationToken);
                await ex.Entries.Single().ReloadAsync(cancellationToken);
            }
            catch (DbUpdateException) when (isNew)
            {
                db.Detach(counter);
                counter = null;
                await WaitAsync(attempt, cancellationToken);
            }
        }

        throw new InvalidOperationException("Could not number this after several attempts. Please try again.");
    }

    /// <summary>A short random wait, longer after each lost try, so takers that collided don't all read and save together again.</summary>
    private static Task WaitAsync(int attempt, CancellationToken cancellationToken) =>
        attempt < MaxAttempts - 1
            ? Task.Delay(Random.Shared.Next(Math.Min(5 * (attempt + 1), LongestWaitMs) + 1), cancellationToken)
            : Task.CompletedTask;
}
