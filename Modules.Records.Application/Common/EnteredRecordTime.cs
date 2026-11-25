using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// Reads an arrest or citation time typed in a save into the <see cref="AgencyLocalTime"/> the record stores
/// (#134 step 4), with the same rule the validators apply (<see cref="EntryTimeValidation"/>).
/// </summary>
internal static class EnteredRecordTime
{
    /// <summary>
    /// The entered time read in <paramref name="zone"/> (the zone the screen showed) under the agency's policy.
    /// Null when there is no zone to read it in (a handler built without the zone provider, as in unit tests): the
    /// record then reads the wall-clock time itself, as before.
    /// </summary>
    /// <exception cref="ValidationException">The time needs the user's choice or does not exist; the validator refuses
    /// it first, so this guards a caller that skipped validation.</exception>
    public static AgencyLocalTime? Read(
        DateTime local,
        TimeZoneInfo? zone,
        AmbiguousTimeChoice? choice,
        ILocalTimeEntryPolicyProvider? policies,
        Guid agencyId,
        string propertyName)
    {
        if (zone is null)
            return null;

        var policy = policies?.GetPolicy(agencyId) ?? LocalTimeEntryPolicy.Default;
        var read = LocalTimeEntry.Resolve(local, zone, choice, policy);
        if (read.IsResolved)
            return read.Time;

        throw new ValidationException([
            new ValidationFailure(propertyName, read.Message)
            {
                ErrorCode = read.Problem == LocalTimeEntryProblem.NeedsChoice
                    ? LocalTimeEntry.AmbiguousErrorCode
                    : LocalTimeEntry.NonexistentErrorCode,
                CustomState = read,
            },
        ]);
    }
}
