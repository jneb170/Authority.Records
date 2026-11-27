using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

public sealed class VehicleNumbersTests
{
    [Theory]
    [InlineData("1M8GDM9AXKP042788")] // check digit X
    [InlineData("11111111111111111")]
    [InlineData("1HGCM82633A004352")]
    [InlineData("5YJ3E1EA2KF317000")]
    public void ConformingVin_HasNoWarnings(string vin)
    {
        Assert.True(VehicleNumbers.HasValidCheckDigit(vin));
        Assert.Empty(VehicleNumbers.WarningsFor(vin));
        Assert.True(VehicleNumbers.IsConforming(vin));
    }

    [Fact]
    public void WrongCheckDigit_IsWarned()
    {
        var warnings = VehicleNumbers.WarningsFor("1HGCM82643A004352");

        Assert.Equal([VinWarningCodes.CheckDigit], warnings);
        Assert.False(VehicleNumbers.IsConforming("1HGCM82643A004352"));
    }

    [Fact]
    public void SeventeenCharactersWithIoq_IsWarnedForTheLettersOnly_SinceTheCheckDigitIsUndefined()
    {
        var warnings = VehicleNumbers.WarningsFor("1HGCM8263OA004352");

        Assert.Equal([VinWarningCodes.LettersIoq], warnings);
    }

    [Theory]
    [InlineData("F10GCN12345")]
    [InlineData("ABC1234567890123456")]
    public void OtherLength_IsWarnedForLengthOnly(string vin)
    {
        Assert.Equal([VinWarningCodes.Length], VehicleNumbers.WarningsFor(vin));
    }

    [Theory]
    [InlineData(" 1hgcm8-2633a 004352 ", "1HGCM82633A004352")]
    [InlineData("I1HGCM82633A004352", "1HGCM82633A004352")] // barcode prefix
    [InlineData("I1HGCM82643A004352", "I1HGCM82643A004352")] // the rest fails its check digit: kept as entered
    [InlineData("I1HGCM82633A00435", "I1HGCM82633A00435")] // 17 long: the I stays
    [InlineData("--", null)]
    [InlineData(null, null)]
    public void NormalizeVin_KeepsLettersAndDigitsAndDropsTheBarcodePrefix(string? input, string? expected)
    {
        Assert.Equal(expected, VehicleNumbers.NormalizeVin(input));
    }

    [Theory]
    [InlineData("abc-123", "ABC123")]
    [InlineData(" 7 XYZ 99 ", "7XYZ99")]
    [InlineData("·", null)]
    public void NormalizePlate_KeepsLettersAndDigits(string input, string? expected)
    {
        Assert.Equal(expected, VehicleNumbers.NormalizePlate(input));
    }
}
