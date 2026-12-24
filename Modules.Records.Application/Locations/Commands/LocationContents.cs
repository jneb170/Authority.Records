using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.Commands;

/// <summary>What a create and a full save of a location share: the command as the domain's <see cref="LocationContent"/>, and the agency's own requirements.</summary>
internal static class LocationContents
{
    /// <summary>
    /// The command's fields as content, as they were sent; for one that takes the point as text too
    /// (<see cref="ICreatesLocationFromText"/>), with that text read.
    /// </summary>
    public static LocationContent Of(ILocationContentFields command)
    {
        var content = Sent(command);
        return command is ICreatesLocationFromText ? content.WithPointRead() : content;
    }

    private static LocationContent Sent(ILocationContentFields command) => new()
    {
        Kind = command.Kind ?? LocationKinds.Address,
        StreetNumber = command.StreetNumber,
        PreDirectionId = command.PreDirectionId,
        StreetAddress = command.StreetAddress,
        StreetTypeId = command.StreetTypeId,
        PostDirectionId = command.PostDirectionId,
        CrossPreDirectionId = command.CrossPreDirectionId,
        CrossStreetName = command.CrossStreetName,
        CrossStreetTypeId = command.CrossStreetTypeId,
        CrossPostDirectionId = command.CrossPostDirectionId,
        UnitType = command.UnitType,
        AptSuite = command.AptSuite,
        City = command.City,
        County = command.County,
        StateId = command.StateId,
        CountryId = command.CountryId,
        Zip = command.Zip,
        Latitude = command.Latitude,
        Longitude = command.Longitude,
        CoordinateSource = command.CoordinateSource,
        CoordinateAccuracyMeters = command.CoordinateAccuracyMeters,
        GeocodeQuality = command.GeocodeQuality,
        Coordinates = command.Coordinates,
        PlaceDescription = command.PlaceDescription,
        PlaceNames = command.PlaceNames ?? (command.CommonPlaceName is { } name ? [name] : []),
        PremiseTypeCode = command.PremiseTypeCode,
        Floors = command.Floors,
        Comments = command.Comments,
        Address = command.Address,
    };

    /// <summary>
    /// The command's fields as they are to be stored. An intersection's one-line address is written here, from its two streets,
    /// whatever the caller sent: every reader that shows the line then shows both, and no client writes it differently.
    /// </summary>
    public static async Task<LocationContent> OfAsync(
        IApplicationDbContext db, Guid jurisdictionId, ILocationContentFields command, CancellationToken cancellationToken)
    {
        var content = Of(command).Normalized();
        return content.Kind == LocationKinds.Intersection
            ? content with { Address = await IntersectionLineAsync(db, jurisdictionId, content, cancellationToken) }
            : content;
    }

    /// <summary>The problem is that a named place comes with no name.</summary>
    public static bool LacksName(LocationContent content, LocationProblem problem) =>
        problem.Field == nameof(LocationContent.PlaceNames) && content.Kind == LocationKinds.NamedPlace && content.Normalized().PlaceNames.Count == 0;

    /// <summary>"15th St &amp; K Ave, Plano, TX 75074".</summary>
    private static async Task<string> IntersectionLineAsync(
        IApplicationDbContext db, Guid jurisdictionId, LocationContent content, CancellationToken cancellationToken)
    {
        var labelOf = await LocationAddressFormatter.LabelsAsync(db, jurisdictionId,
        [
            content.PreDirectionId, content.StreetTypeId, content.PostDirectionId,
            content.CrossPreDirectionId, content.CrossStreetTypeId, content.CrossPostDirectionId,
        ], cancellationToken);
        var state = content.StateId is { } stateId
            ? await db.PicklistItems.AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId && p.Id == stateId)
                .Select(p => p.Value)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        var streets = LocationAddressFormatter.Intersection(
            LocationAddressFormatter.StreetLine(null, labelOf(content.PreDirectionId), content.StreetAddress,
                labelOf(content.StreetTypeId), labelOf(content.PostDirectionId)),
            LocationAddressFormatter.StreetLine(null, labelOf(content.CrossPreDirectionId), content.CrossStreetName,
                labelOf(content.CrossStreetTypeId), labelOf(content.CrossPostDirectionId)));
        var line = string.Join(", ", new[] { streets, content.City, string.Join(' ', new[] { state, content.Zip }.OfType<string>()) }
            .Where(p => !string.IsNullOrWhiteSpace(p)));
        return line.Length <= LocationFieldRules.AddressMaxLength ? line : line[..LocationFieldRules.AddressMaxLength];
    }

    /// <summary>
    /// Refuses content that lacks what the agency asks of a location (<see cref="LocationRequiredFields"/>), as validation errors on
    /// the fields.
    /// </summary>
    /// <param name="coordinatesOnly">The save changes the coordinates and nothing else about where the location is, so only
    /// they are asked for.</param>
    public static async Task EnsureRequiredFieldsAsync(
        IApplicationDbContext db, Guid agencyId, LocationContent content, bool coordinatesOnly, CancellationToken cancellationToken)
    {
        if (!LocationRequiredFields.AppliesTo(content.Kind))
            return;

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var required = LocationRequiredFields.FromSetting(settings.Effective(ConfigurationKeys.LocationRequiredFields));
        var failures = LocationRequiredFields.MissingFrom(content, required)
            .Where(code => !coordinatesOnly || code == LocationRequiredFields.Coordinates)
            .Select(code => code switch
            {
                LocationRequiredFields.Zip => new ValidationFailure(nameof(ILocationFields.Zip), "This agency requires a location's ZIP code."),
                LocationRequiredFields.County => new ValidationFailure(nameof(ILocationContentFields.County), "This agency requires a location's county."),
                _ => new ValidationFailure(LocationRules.PointField(content), "This agency requires a location's latitude and longitude."),
            })
            .ToList();
        if (failures.Count > 0)
            throw new ValidationException(failures);
    }
}
