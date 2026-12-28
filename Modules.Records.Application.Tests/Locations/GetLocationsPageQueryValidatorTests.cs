using Modules.Records.Application.Locations.Queries.GetLocationsPage;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>Roadmap 1.12, D13: a filter that makes no sense is refused with its field, not left out.</summary>
public sealed class GetLocationsPageQueryValidatorTests
{
    private static readonly Guid Layer = Guid.Parse("7f3a1c52-0000-4000-8000-000000000011");

    private static string[] FieldsRefused(GetLocationsPageQuery query) =>
        [.. new GetLocationsPageQueryValidator().Validate(query).Errors.Select(e => e.PropertyName).Distinct().Order(StringComparer.Ordinal)];

    public static TheoryData<GetLocationsPageQuery, string[]> Refused => new()
    {
        { new(Kind: "Corner"), ["Kind"] },
        { new(Kind: "intersection"), ["Kind"] },
        { new(StreetNumberFrom: -1), ["StreetNumberFrom"] },
        { new(StreetNumberFrom: 1300, StreetNumberTo: 1200), ["StreetNumberTo"] },
        { new(StreetNumberTo: 1_000_000_000), ["StreetNumberTo"] },
        { new(PlaceName: new string('x', 201)), ["PlaceName"] },
        { new(CrossStreetContains: new string('x', 201)), ["CrossStreetContains"] },
        { new(NearLatitude: 33.02), ["NearLongitude", "RadiusMeters"] },
        { new(NearLatitude: 33.02, NearLongitude: -96.7), ["RadiusMeters"] },
        { new(RadiusMeters: 100), ["NearLatitude", "NearLongitude"] },
        { new(NearLatitude: 33.02, NearLongitude: -96.7, RadiusMeters: 9), ["RadiusMeters"] },
        { new(NearLatitude: 33.02, NearLongitude: -96.7, RadiusMeters: 5_001), ["RadiusMeters"] },
        { new(NearLatitude: -96.7, NearLongitude: 233, RadiusMeters: 100), ["NearLatitude", "NearLongitude"] },
        { new(NearLatitude: double.NaN, NearLongitude: -96.7, RadiusMeters: 100), ["NearLatitude"] },
        { new(SortField: LocationListSortFields.Distance), ["SortField"] },
        { new(AreaLayerId: Layer), ["AreaCode"] },
        { new(AreaLayerId: Layer, AreaCode: " "), ["AreaCode"] },
        { new(AreaCode: "11"), ["AreaLayerId"] },
        { new(AreaLayerId: Layer, AreaCode: new string('1', 21)), ["AreaCode"] },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Is_refused_with_the_field(GetLocationsPageQuery query, string[] fields) => Assert.Equal(fields, FieldsRefused(query));

    public static TheoryData<GetLocationsPageQuery> Accepted => new()
    {
        new(),
        new(Kind: "Intersection", CrossStreetContains: "K Ave"),
        new(AddressContains: "Main", StreetNumberFrom: 1200, StreetNumberTo: 1200),
        new(StreetNumberFrom: 0),
        new(StreetNumberTo: 999_999_999),
        new(NearLatitude: 0, NearLongitude: 0, RadiusMeters: 10, SortField: LocationListSortFields.Distance),
        new(NearLatitude: 90, NearLongitude: -180, RadiusMeters: 5_000),
        new(AreaLayerId: Layer, AreaCode: new string('1', 20)),
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void Is_accepted(GetLocationsPageQuery query) => Assert.Empty(FieldsRefused(query));
}
