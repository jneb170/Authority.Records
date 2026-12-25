using FluentValidation;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.Queries.GetLocationsPage;

public sealed class GetLocationsPageQueryValidator : AbstractValidator<GetLocationsPageQuery>
{
    public const int MinRadiusMeters = 10;
    public const int MaxRadiusMeters = 5_000;

    /// <summary>The most digits <c>LocationMatchKeys.StreetNumberValue</c> holds.</summary>
    private const int MaxStreetNumber = 999_999_999;

    public GetLocationsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField)
            .Must(LocationListSortFields.All.Contains)
            .WithMessage("Unknown sort column.");
        RuleFor(x => x.AddressContains).MaximumLength(200);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Zip).MaximumLength(10);
        RuleFor(x => x.CommonPlaceName).MaximumLength(200);

        RuleFor(x => x.Kind)
            .Must(kind => kind is null || LocationKinds.All.Contains(kind))
            .WithMessage($"Choose a kind of location: {string.Join(", ", LocationKinds.All)}.");
        RuleFor(x => x.StreetNumberFrom).InclusiveBetween(0, MaxStreetNumber);
        RuleFor(x => x.StreetNumberTo).InclusiveBetween(0, MaxStreetNumber);
        RuleFor(x => x.StreetNumberTo)
            .GreaterThanOrEqualTo(x => x.StreetNumberFrom)
            .When(x => x.StreetNumberFrom is not null && x.StreetNumberTo is not null)
            .WithMessage("The highest street number must not be below the lowest.");
        RuleFor(x => x.PlaceName).MaximumLength(200);
        RuleFor(x => x.CrossStreetContains).MaximumLength(200);

        // An area's code says nothing without its layer: beat 11 and district 11 are two places.
        RuleFor(x => x.AreaCode).MaximumLength(Area.CodeMaxLength);
        When(x => x.AreaLayerId is not null || x.AreaCode is not null, () =>
        {
            RuleFor(x => x.AreaLayerId).NotNull().WithMessage("Choose the area layer the code is of.");
            RuleFor(x => x.AreaCode).NotEmpty().WithMessage("Give the area's code.");
        });

        // A point without a distance, or a distance from nowhere, is a mistake to say so of, not a filter to leave out.
        RuleFor(x => x.NearLatitude).InclusiveBetween(-90, 90);
        RuleFor(x => x.NearLongitude).InclusiveBetween(-180, 180);
        RuleFor(x => x.RadiusMeters).InclusiveBetween(MinRadiusMeters, MaxRadiusMeters);
        When(x => x.NearLatitude is not null || x.NearLongitude is not null || x.RadiusMeters is not null, () =>
        {
            RuleFor(x => x.NearLatitude).NotNull().WithMessage("Give the point's latitude.");
            RuleFor(x => x.NearLongitude).NotNull().WithMessage("Give the point's longitude.");
            RuleFor(x => x.RadiusMeters).NotNull().WithMessage($"Say how far from the point to look, {MinRadiusMeters:N0} to {MaxRadiusMeters:N0} meters.");
        }).Otherwise(() => RuleFor(x => x.SortField)
            .NotEqual(LocationListSortFields.Distance)
            .WithMessage("Give the point to sort by the distance from."));
    }
}
