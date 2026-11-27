using Modules.Records.Application.Vehicles.Queries;

namespace Modules.Records.Application.Tests.Vehicles;

/// <summary>The plate pattern and VIN search rules (roadmap 1.9, PR 2b).</summary>
public sealed class VehicleSearchRulesTests
{
    [Theory]
    [InlineData("ab?12*", "AB_12%")]
    [InlineData("ABC 1234", "ABC1234")]
    [InlineData("*12-34*", "%1234%")]
    [InlineData("**AB**CD", "%AB%CD")]
    [InlineData("A?B?C?D", "A_B_C_D")]
    public void APattern_BecomesALikePatternOverNormalisedPlates(string pattern, string like)
    {
        Assert.Equal(like, VehiclePlateSearch.ToLikePattern(pattern));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A?C*")]
    [InlineData("****")]
    [InlineData("AB-1")]
    [InlineData("%_%_")]
    public void APatternWithFewerThanFourKnownCharacters_IsRefused(string? pattern)
    {
        Assert.Null(VehiclePlateSearch.ToLikePattern(pattern));
    }

    [Fact]
    public void ALikeWildcardTyped_IsDropped_NotPassedThrough()
    {
        Assert.Equal("AB12CD", VehiclePlateSearch.ToLikePattern("AB%12_CD"));
    }

    [Theory]
    [InlineData(new[] { "ABCDEF" }, true)]
    [InlineData(new[] { "ABCDEFGH" }, true)]
    [InlineData(new[] { "ABCDEFGHJ" }, false)]
    [InlineData(new[] { "ABCDE" }, false)]
    public void SixToEightCharacters_AreSearchedAsTheEndOfAVin(string[] vin, bool suffix)
    {
        Assert.Equal(suffix, VehicleVinSearch.IsSuffix(vin[0]));
    }
}
