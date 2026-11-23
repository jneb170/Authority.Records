using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Tests.Nibrs;

public sealed class NibrsAgeTests
{
    [Theory]
    [InlineData("34", 34, 34, 34)]
    [InlineData("2530", 25, 30, 27)] // the FBI stores the truncated average
    [InlineData("99", 99, 99, 99)]
    [InlineData("NB", 0, 0, 0)]
    public void Parse_KnownAges(string text, int low, int high, int years)
    {
        var age = NibrsAge.Parse(text, allowInfantCodes: true);

        Assert.Equal((low, high, years), (age.Low!.Value, age.High!.Value, age.Years!.Value));
        Assert.False(age.IsUnknown);
    }

    [Fact]
    public void Parse_Unknown()
    {
        var age = NibrsAge.Parse("00", allowInfantCodes: false);

        Assert.True(age.IsUnknown);
        Assert.Null(age.Years);
        Assert.False(age.IsJuvenile);
    }

    [Theory]
    [InlineData("3")]      // error 408/409: two characters or four
    [InlineData("123")]
    [InlineData("3025")]   // error 410: younger age first
    [InlineData("2525")]
    [InlineData("0030")]   // error 422: a range can't start at unknown
    [InlineData("XX")]
    public void TryParse_RejectsInvalid(string text)
    {
        Assert.False(NibrsAge.TryParse(text, allowInfantCodes: true, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void TryParse_InfantCodes_OnlyForVictims()
    {
        Assert.True(NibrsAge.TryParse("BB", allowInfantCodes: true, out _, out _));
        Assert.False(NibrsAge.TryParse("BB", allowInfantCodes: false, out _, out _));
    }

    [Theory]
    [InlineData("2000-06-15", "2026-06-14", "25")]
    [InlineData("2000-06-15", "2026-06-15", "26")]
    [InlineData("2026-06-15", "2026-06-15", "NN")]
    [InlineData("2026-06-10", "2026-06-15", "NB")]
    [InlineData("2026-01-01", "2026-06-15", "BB")]
    [InlineData("1920-01-01", "2026-06-15", "99")]
    public void FromDateOfBirth_AgeOnTheIncidentDate(string dob, string on, string expected)
    {
        var age = NibrsAge.FromDateOfBirth(DateTime.Parse(dob), DateTime.Parse(on), allowInfantCodes: true);

        Assert.Equal(expected, age!.Value);
    }

    [Fact]
    public void FromDateOfBirth_InfantOffender_IsNotReported()
    {
        Assert.Null(NibrsAge.FromDateOfBirth(new DateTime(2026, 6, 1), new DateTime(2026, 6, 15), allowInfantCodes: false));
    }

    [Fact]
    public void FromDateOfBirth_BirthAfterIncident_IsNull()
    {
        Assert.Null(NibrsAge.FromDateOfBirth(new DateTime(2027, 1, 1), new DateTime(2026, 6, 15), allowInfantCodes: true));
    }
}
