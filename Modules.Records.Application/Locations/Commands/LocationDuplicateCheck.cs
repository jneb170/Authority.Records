using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.Commands;

/// <summary>
/// A command whose caller can answer the question a strong match asks (roadmap 1.12, D12). A caller that cannot leaves
/// <see cref="CheckMatches"/> false and is never refused for one: a path that cannot ask must not be stopped for good.
/// </summary>
public interface IChecksForDuplicateLocations
{
    /// <summary>Refuse the save, where the agency asks for it (<c>LocationDuplicateOnCreate</c>), while a strong match is not confirmed.</summary>
    bool CheckMatches { get; }

    /// <summary>The locations the user was shown and said are other places.</summary>
    IReadOnlyList<Guid>? ConfirmedDifferentFrom { get; }
}

/// <summary>The duplicate check of a location's create and of a save that changes where it is, written once.</summary>
internal static class LocationDuplicateCheck
{
    public static void AddRules<T>(AbstractValidator<T> validator) where T : IChecksForDuplicateLocations
    {
        validator.RuleFor(x => x.ConfirmedDifferentFrom)
            .Must(ids => ids is null || ids.Count <= LocationMatchFinder.MaxMatchesReturned)
            .WithMessage($"Confirm at most {LocationMatchFinder.MaxMatchesReturned} locations, the ones shown.");
        validator.RuleFor(x => x.ConfirmedDifferentFrom)
            .Must(ids => ids is null || ids.Count == 0)
            .When(x => !x.CheckMatches)
            .WithMessage("Send checkMatches with the locations confirmed as different places.");
    }

    /// <summary>
    /// Whether a save changes what its address is matched by: its kind, or its number, streets, unit, city, state or ZIP code as they are
    /// compared. Another county, or the same street written otherwise, has the matches it had. A place's names are the caller's to compare.
    /// </summary>
    public static async Task<bool> ChangesWhatMatchesAsync(
        IApplicationDbContext db, Guid jurisdictionId, LocationContent now, LocationContent next, CancellationToken cancellationToken)
    {
        return await ComparedAsync(now) != await ComparedAsync(next);

        async Task<(string, string?, string?, string?, string?, string?, string?, Guid?, string?)> ComparedAsync(LocationContent content)
        {
            var keys = await LocationMatchKeyBuilder.OfAsync(db, jurisdictionId, LocationKeyParts.Of(content), cancellationToken);
            return (content.Kind, LocationMatchKeyBuilder.Number(content.StreetNumber), keys.StreetKey, keys.CrossStreetKey,
                keys.UnitKey, LocationMatchKeyBuilder.UnitType(content.UnitType, content.AptSuite),
                keys.CityKey, content.StateId, LocationMatchProfile.Zip5Of(content.Zip));
        }
    }

    /// <summary>
    /// Refuses the save while a strong match has not been confirmed as another place, and answers those that were, for the change row. The
    /// matches are the ones the caller may see (<see cref="LocationMatchFinder"/>), so one who reads no locations is refused nothing.
    /// </summary>
    /// <param name="content">The location as it is to be, with the names its caller typed.</param>
    /// <param name="locationId">The location being saved; null for a new one.</param>
    public static async Task<IReadOnlyList<Guid>> EnsureConfirmedAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, Guid agencyId,
        IChecksForDuplicateLocations command, LocationContent content, Guid? locationId, CancellationToken cancellationToken)
    {
        if (!command.CheckMatches)
            return [];
        var finder = new LocationMatchFinder(db, user, jurisdictionId);
        var strong = (await finder.FindStrongAsync(content, locationId, cancellationToken)).Take(LocationMatchFinder.MaxMatchesReturned).ToList();
        if (strong.Count == 0)
            return [];

        var confirmed = strong.Select(m => m.Location.Id).Intersect(command.ConfirmedDifferentFrom ?? []).ToList();
        if (confirmed.Count < strong.Count
            && (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.LocationDuplicateOnCreate) == LocationDuplicateOnCreateModes.Confirm)
            throw new PossibleDuplicateLocationException(await finder.ToDtosAsync(strong, cancellationToken));
        return confirmed;
    }
}
