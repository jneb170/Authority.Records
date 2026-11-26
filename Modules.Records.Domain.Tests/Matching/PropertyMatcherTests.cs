using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

public sealed class PropertyMatcherTests
{
    private static PropertyMatchProfile Item(
        string? serial = "C02XK1234",
        string? make = "APPLE",
        string? gunMake = null,
        string? oan = null,
        string description = "07",
        bool identifiable = true) => new()
    {
        PropertyDescriptionCode = description,
        IsIdentifiable = identifiable,
        Make = make,
        GunMakeCode = gunMake,
        SerialNumber = serial,
        OwnerAppliedNumber = oan
    };

    [Fact]
    public void SameSerialAndMake_IsVeryStrong()
    {
        var result = PropertyMatcher.Compare(Item(), Item());

        Assert.Equal(MatchStrength.VeryStrong, result.Strength);
        Assert.Contains(PropertyMatchEvidence.SameSerialAndMake, result.Evidence);
    }

    [Fact]
    public void SameSerial_MakeMissing_IsStrong()
    {
        var result = PropertyMatcher.Compare(Item(make: null), Item());

        Assert.Equal(MatchStrength.Strong, result.Strength);
        Assert.Contains(PropertyMatchEvidence.SameSerial, result.Evidence);
    }

    [Fact]
    public void SameSerial_TextMakesDiffer_StaysStrong()
    {
        // "APPLE" and "APPLE INC" must not demote a real match.
        var result = PropertyMatcher.Compare(Item(make: "APPLE"), Item(make: "APPLEINC"));

        Assert.Equal(MatchStrength.Strong, result.Strength);
    }

    [Fact]
    public void SameSerial_DifferentGunMakeCodes_IsSupportingOnly()
    {
        var result = PropertyMatcher.Compare(
            Item(gunMake: "GLC", description: "13"), Item(gunMake: "SW", description: "13"));

        Assert.Equal(MatchStrength.Supporting, result.Strength);
        Assert.Contains(PropertyMatchEvidence.SameSerialDifferentMake, result.Evidence);
    }

    [Fact]
    public void SameSerial_SameGunMakeCode_IsVeryStrong()
    {
        var result = PropertyMatcher.Compare(
            Item(gunMake: "GLC", make: null, description: "13"), Item(gunMake: "GLC", make: "GLOCK", description: "13"));

        Assert.Equal(MatchStrength.VeryStrong, result.Strength);
    }

    [Theory]
    [InlineData("ABC1O34", "ABC1034")] // O for zero
    [InlineData("S1B2Z", "51822")]      // S for 5, B for 8, Z for 2
    [InlineData("1HGCM8263QA004352", "1HGCM82630A004352")] // a VIN read with a Q
    public void LookAlikeSerials_AreModerate(string a, string b)
    {
        var result = PropertyMatcher.Compare(Item(serial: a), Item(serial: b));

        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Contains(PropertyMatchEvidence.SerialLookAlike, result.Evidence);
    }

    [Fact]
    public void SameOwnerAppliedNumber_IsStrong()
    {
        var result = PropertyMatcher.Compare(Item(serial: null, oan: "TX12345678"), Item(serial: null, oan: "TX12345678"));

        Assert.Equal(MatchStrength.Strong, result.Strength);
        Assert.Contains(PropertyMatchEvidence.SameOwnerAppliedNumber, result.Evidence);
    }

    [Fact]
    public void DifferentCategory_IsAConflictThatLowersTheScore()
    {
        var same = PropertyMatcher.Compare(Item(), Item());
        var differ = PropertyMatcher.Compare(Item(), Item(description: "26"));

        Assert.Contains(PropertyMatchEvidence.DifferentCategory, differ.Evidence);
        Assert.True(differ.Score < same.Score);
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("12")]
    public void ShortNumbers_NeverMatch(string number)
    {
        Assert.False(PropertyMatcher.Compare(Item(serial: number), Item(serial: number)).IsCandidate);
        Assert.False(PropertyMatcher.Compare(Item(serial: null, oan: number), Item(serial: null, oan: number)).IsCandidate);
    }

    [Fact]
    public void NoSerial_DescriptionAlone_NeverMatches()
    {
        Assert.False(PropertyMatcher.Compare(Item(serial: null), Item(serial: null)).IsCandidate);
    }

    [Fact]
    public void ItemsThatCannotBeToldApart_AreNeverCompared()
    {
        Assert.False(PropertyMatcher.Compare(Item(identifiable: false), Item()).IsCandidate);
        Assert.False(PropertyMatcher.Compare(Item(), Item(identifiable: false)).IsCandidate);
    }

    [Fact]
    public void EvidenceDescriptions_HoldNoDigits()
    {
        Assert.All(PropertyMatchEvidence.All, e => Assert.DoesNotContain(e.Description, char.IsDigit));
        Assert.Equal(PropertyMatchEvidence.All.Count, PropertyMatchEvidence.All.Select(e => e.Code).Distinct().Count());
    }

    [Theory]
    [InlineData(" c02-xk/1234 ", "C02XK1234")]
    [InlineData("éa1", "A1")]
    [InlineData(" - ", null)]
    [InlineData(null, null)]
    public void Normalize_KeepsUpperCaseLettersAndDigits(string? input, string? expected)
    {
        Assert.Equal(expected, PropertyNumbers.Normalize(input));
    }
}
