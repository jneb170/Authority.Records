using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.Queries.FindLocationMatches;

/// <summary>
/// "Search before create" for the location index (roadmap 1.12, D12): the locations of the jurisdiction that may be the one described, at
/// most <see cref="LocationMatchFinder.MaxMatchesReturned"/>, the most likely first, each with what matched. The parts are those of a location,
/// as far as they are typed. Writes nothing. Its audit row keeps the street as a create's does, only that one was given, and names the locations
/// it found; <see cref="ToString"/> hides the address from logs.
/// </summary>
/// <param name="Kind">One of <see cref="LocationKinds"/>; left out, a street address.</param>
/// <param name="PlaceNames">The names the place is known by. Only a named place is matched by one, and only where a search by that name finds it
/// for the caller.</param>
/// <param name="ExcludeLocationId">The location being edited, which is no duplicate of itself.</param>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.Search)]
public sealed record FindLocationMatchesQuery(
    [property: AuditKeep] string? Kind = null,
    [property: AuditRedact(AuditMask.Omit)] string? StreetNumber = null,
    Guid? PreDirectionId = null,
    [property: AuditRedact(AuditMask.Omit)] string? StreetAddress = null,
    Guid? StreetTypeId = null,
    Guid? PostDirectionId = null,
    Guid? CrossPreDirectionId = null,
    [property: AuditRedact(AuditMask.Omit)] string? CrossStreetName = null,
    Guid? CrossStreetTypeId = null,
    Guid? CrossPostDirectionId = null,
    [property: AuditKeep] string? UnitType = null,
    [property: AuditRedact(AuditMask.FreeText)] string? AptSuite = null,
    [property: AuditRedact(AuditMask.FreeText)] string? City = null,
    Guid? StateId = null,
    [property: AuditRedact(AuditMask.FreeText)] string? Zip = null,
    [property: AuditRedact(AuditMask.FreeText)] IReadOnlyList<string>? PlaceNames = null,
    double? Latitude = null,
    double? Longitude = null,
    Guid? ExcludeLocationId = null) : IRequest<IReadOnlyList<LocationMatchDto>>
{
    internal LocationContent ToContent() => new LocationContent
    {
        Kind = Kind ?? LocationKinds.Address,
        StreetNumber = StreetNumber,
        PreDirectionId = PreDirectionId,
        StreetAddress = StreetAddress ?? string.Empty,
        StreetTypeId = StreetTypeId,
        PostDirectionId = PostDirectionId,
        CrossPreDirectionId = CrossPreDirectionId,
        CrossStreetName = CrossStreetName,
        CrossStreetTypeId = CrossStreetTypeId,
        CrossPostDirectionId = CrossPostDirectionId,
        UnitType = UnitType,
        AptSuite = AptSuite,
        City = City ?? string.Empty,
        StateId = StateId,
        Zip = Zip,
        PlaceNames = PlaceNames ?? [],
        Latitude = Latitude,
        Longitude = Longitude,
    }.Normalized();

    public override string ToString() => $"{nameof(FindLocationMatchesQuery)} {{ Kind = {Kind}, Exclude = {ExcludeLocationId} }}";
}

public sealed class FindLocationMatchesQueryValidator : AbstractValidator<FindLocationMatchesQuery>
{
    public FindLocationMatchesQueryValidator()
    {
        RuleFor(x => x.Kind)
            .Must(kind => kind is null || LocationKinds.Find(kind) is not null)
            .WithMessage($"Choose a kind of location: {string.Join(", ", LocationKinds.All)}.");
        RuleFor(x => x.UnitType)
            .Must(type => type is null || LocationUnitTypes.Find(type) is not null)
            .WithMessage($"The unit type must be one of {string.Join(", ", LocationUnitTypes.All)}.");
        RuleFor(x => x.StreetNumber).MaximumLength(20);
        RuleFor(x => x.StreetAddress).MaximumLength(200);
        RuleFor(x => x.CrossStreetName).MaximumLength(LocationRules.CrossStreetNameMaxLength);
        RuleFor(x => x.AptSuite).MaximumLength(50);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Zip).MaximumLength(10);
        RuleFor(x => x.PlaceNames)
            .Must(names => names is null || names.Count <= LocationPlaceName.MaxPerLocation)
            .WithMessage($"A location has at most {LocationPlaceName.MaxPerLocation} names.");
        RuleForEach(x => x.PlaceNames).MaximumLength(LocationPlaceName.NameMaxLength);
        RuleFor(x => x.Latitude).InclusiveBetween(-90, 90);
        RuleFor(x => x.Longitude).InclusiveBetween(-180, 180);
        RuleFor(x => x.Latitude).NotNull().When(x => x.Longitude is not null).WithMessage("Give both the latitude and the longitude, or neither.");
        RuleFor(x => x.Longitude).NotNull().When(x => x.Latitude is not null).WithMessage("Give both the latitude and the longitude, or neither.");
        RuleFor(x => x.StreetAddress)
            .Must((x, street) => !string.IsNullOrWhiteSpace(street) || x.PlaceNames?.Any(n => !string.IsNullOrWhiteSpace(n)) == true || x.Latitude is not null)
            .WithMessage("Give a street, a place name or coordinates to look for.");
    }
}
