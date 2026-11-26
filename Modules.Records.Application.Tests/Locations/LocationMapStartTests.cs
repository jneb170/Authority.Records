using Modules.Records.Application.Locations.Queries.GetLocationMapSettings;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>
/// Where the location map starts (<c>MapStartCoordinates</c>, "latitude,longitude"): the agency's point when it is one on
/// the globe, otherwise the center of the United States.
/// </summary>
public sealed class LocationMapStartTests
{
    [Theory]
    [InlineData("33.0200,-96.6990", 33.02, -96.699)]
    [InlineData(" 41.8781 , -87.6298 ", 41.8781, -87.6298)]
    [InlineData("-90,180", -90, 180)]
    public void APointOnTheGlobe_IsWhereTheMapStarts(string value, double latitude, double longitude)
    {
        Assert.Equal((latitude, longitude), GetLocationMapSettingsHandler.ParseStart(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("33.02")]
    [InlineData("33.02,-96.699,10")]
    [InlineData("33,02;-96,699")]
    [InlineData("-96.699,33.02")]  // latitude and longitude swapped: -96.7 is off the globe
    [InlineData("95,-200")]
    [InlineData("NaN,NaN")]
    public void AnythingElse_StartsAtTheCenterOfTheUnitedStates(string? value)
    {
        Assert.Equal((LocationMapSettingsDto.DefaultLatitude, LocationMapSettingsDto.DefaultLongitude),
            GetLocationMapSettingsHandler.ParseStart(value));
    }
}
