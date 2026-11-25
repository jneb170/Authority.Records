using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// The validation rule for a wall-clock record time the user typed (#134 step 4): it must be readable in the zone the
/// screen showed under the agency's <see cref="LocalTimeEntryPolicy"/> (an ambiguous time needs the user's choice
/// unless the agency assumes one; a nonexistent time is refused unless the agency shifts it), and the instant it
/// names must not be in the future. Comparisons are made between UTC instants only.
/// </summary>
public static class EntryTimeValidation
{
    /// <summary>
    /// Adds the failures for <paramref name="local"/>. An unreadable time is reported with
    /// <see cref="LocalTimeEntry.AmbiguousErrorCode"/> or <see cref="LocalTimeEntry.NonexistentErrorCode"/> and the
    /// <see cref="LocalTimeEntryResult"/> as its custom state, so a screen can turn it into a prompt.
    /// </summary>
    public static void AddFailures<T>(
        ValidationContext<T> context,
        IAgencyWallClock clock,
        DateTime local,
        string? entryTimeZoneId,
        AmbiguousTimeChoice? choice,
        string futureMessage)
    {
        var read = clock.ReadEntry(local, entryTimeZoneId, choice);
        if (!read.IsResolved)
        {
            context.AddFailure(new ValidationFailure(context.PropertyPath, read.Message)
            {
                ErrorCode = read.Problem == LocalTimeEntryProblem.NeedsChoice
                    ? LocalTimeEntry.AmbiguousErrorCode
                    : LocalTimeEntry.NonexistentErrorCode,
                CustomState = read,
            });
            return;
        }

        if (read.Time!.Value.Utc > clock.UtcNow)
            context.AddFailure(futureMessage);
    }

    /// <summary>
    /// Whether a save re-enters a record's time: the wall-clock time differs from the stored one, or the user answered
    /// a prompt about it (<see cref="RecordTimeZone.IsSameWallClock"/>). A time carried over unchanged from the stored record was not typed in this save, so it keeps
    /// the zone and offset it has and is not checked again (#196, question 2). With no context factory (a unit test)
    /// every time counts as entered.
    /// </summary>
    public static async Task<bool> IsEnteredAsync(
        IApplicationDbContextFactory? dbFactory,
        Func<IApplicationDbContext, IQueryable<StoredRecordTime>> storedTime,
        DateTime local,
        AmbiguousTimeChoice? choice,
        CancellationToken cancellationToken)
    {
        if (choice is not null || dbFactory is null)
            return true;

        await using var lease = dbFactory.Create();
        var stored = await storedTime(lease.Context).FirstOrDefaultAsync(cancellationToken);
        return stored is null || !RecordTimeZone.IsSameWallClock(local, stored.WallClock, stored.Utc, stored.OffsetMinutes);
    }
}

/// <summary>A record's stored time as <see cref="EntryTimeValidation.IsEnteredAsync"/> compares it: the old wall-clock column, the instant and its offset.</summary>
public sealed record StoredRecordTime(DateTime WallClock, DateTime? Utc, short? OffsetMinutes);
