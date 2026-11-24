using Modules.Records.Domain.Common;
using FluentValidation;
using Modules.Records.Application.Charges.Commands.CreateCharge;

namespace Modules.Records.Application.Tests.Charges;

public sealed class CreateChargeCommandValidatorTests
{
    private readonly IValidator<CreateChargeCommand> _validator = new CreateChargeCommandValidator();

    [Fact]
    public void Validate_WithRequiredFields_IsValid()
    {
        var command = new CreateChargeCommand(
            "Public Intoxication",
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true);

        var result = _validator.Validate(command);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_WithoutOffenseName_IsInvalid()
    {
        var command = new CreateChargeCommand(
            string.Empty,
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true);

        var result = _validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(command.OffenseName));
    }

    [Theory]
    [InlineData("1234567", "PC")]
    [InlineData("1234567A", "PC")]
    [InlineData("12345678", "P.C.")]
    public void Validate_WithMalformedDpsCodeOrStatute_IsInvalid(string dpsCode, string statute)
    {
        var command = new CreateChargeCommand(
            "Local Ordinance",
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true,
            StatuteCode: statute,
            StatuteCitation: "1.01",
            DpsOffenseCode: dpsCode);

        var result = _validator.Validate(command);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Validate_WithStatuteAndDpsCode_IsValid()
    {
        var command = new CreateChargeCommand(
            "Burglary of Habitation",
            "Part I",
            "Group A",
            "Property",
            "220",
            OffenseLevel.SecondDegreeFelony,
            false,
            StatuteCode: "PC",
            StatuteCitation: "30.02(c)(2)",
            DpsOffenseCode: "22990002");

        Assert.True(_validator.Validate(command).IsValid);
    }

    [Fact]
    public void Validate_TrafficChargeWithoutNibrsClassification_IsValid()
    {
        // NIBRS does not collect traffic offenses other than DUI (#126).
        var command = new CreateChargeCommand(
            "Driving Without License", string.Empty, string.Empty, string.Empty, string.Empty,
            OffenseLevel.ClassCMisdemeanor, true);

        Assert.True(_validator.Validate(command).IsValid);
    }

    [Theory]
    [InlineData("90A", "Group B", "Property", "UcrCode")]   // retired 2021
    [InlineData("13X", "Group A", "Person", "UcrCode")]     // not a code
    [InlineData("26H", "Group A", "Society", "UcrCode")]    // federal and tribal agencies only
    [InlineData("13A", "Group B", "Person", "NibrsGroup")]
    [InlineData("13C", "Group A", "Society", "CrimeAgainst")]
    [InlineData("", "Group B", "", "NibrsGroup")]           // no code, so no group
    [InlineData("", "", "Society", "CrimeAgainst")]
    public void Validate_WithInconsistentNibrsClassification_IsInvalid(string code, string group, string crimeAgainst, string property)
    {
        var command = new CreateChargeCommand(
            "Local Charge", "Part II", group, crimeAgainst, code, OffenseLevel.ClassBMisdemeanor, false);

        var result = _validator.Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == property);
    }

    [Theory]
    [InlineData("90Z", "Group B", "Person")]
    [InlineData("90Z", "Group B", "Property")]
    [InlineData("13C", "Group A", "Person")]
    public void Validate_WithConsistentNibrsClassification_IsValid(string code, string group, string crimeAgainst)
    {
        var command = new CreateChargeCommand(
            "Local Charge", "Part II", group, crimeAgainst, code, OffenseLevel.ClassBMisdemeanor, false);

        Assert.True(_validator.Validate(command).IsValid);
    }
}
