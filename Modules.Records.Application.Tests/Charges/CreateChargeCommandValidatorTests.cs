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
}
