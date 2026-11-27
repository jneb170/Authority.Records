using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.PropertyItems;

/// <summary>
/// The property item field rules (roadmap 1.10) give each field its own message before the aggregate
/// sees the entry, and agree with the aggregate; the duplicate setting takes its three modes only.
/// </summary>
public sealed class PropertyItemValidationTests
{
    private static readonly PropertyItemDetailsValidator Validator = new();

    private static PropertyItemDetailsInput Valid() => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = "C02-XK-1234"
    };

    private static void AssertRefused(PropertyItemDetailsInput details, string property)
    {
        var result = Validator.Validate(details);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == property);
        // Whatever the validator refuses, the aggregate refuses too.
        Assert.ThrowsAny<Exception>(() => new PropertyItem(Guid.NewGuid(), Guid.NewGuid(), details.ToDetails()));
    }

    [Fact]
    public void AValidItem_Passes() => Assert.True(Validator.Validate(Valid()).IsValid);

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("99")]
    public void TheDescription_MustBeANibrsCode(string? code) =>
        AssertRefused(Valid() with { PropertyDescriptionCode = code! }, nameof(PropertyItemDetailsInput.PropertyDescriptionCode));

    [Fact]
    public void WhetherTheItemCanBeToldApart_MustBeSaid() =>
        Assert.Contains(new PropertyItemDetailsValidator().Validate(Valid() with { IsIdentifiable = null }).Errors,
            e => e.PropertyName == nameof(PropertyItemDetailsInput.IsIdentifiable));

    [Fact]
    public void AKnownSerial_MustHaveLettersOrDigits() =>
        AssertRefused(Valid() with { SerialNumber = "---" }, nameof(PropertyItemDetailsInput.SerialNumber));

    [Fact]
    public void ASerial_WithAStateOtherThanKnown_IsRefused() =>
        AssertRefused(Valid() with { SerialNumberState = PropertySerialStates.None }, nameof(PropertyItemDetailsInput.SerialNumber));

    [Fact]
    public void ASerialOverThirtyLettersAndDigits_IsRefused() =>
        AssertRefused(Valid() with { SerialNumber = new string('A', 31) }, nameof(PropertyItemDetailsInput.SerialNumber));

    [Theory]
    [InlineData("---")]
    [InlineData("1234567890123456789012345678901")]
    public void AnOwnerAppliedNumber_MustBeLettersAndDigitsThatFit(string number) =>
        AssertRefused(Valid() with { OwnerAppliedNumber = number }, nameof(PropertyItemDetailsInput.OwnerAppliedNumber));

    [Fact]
    public void FirearmDetails_OnAnItemThatIsNotAFirearm_AreRefused() =>
        AssertRefused(Valid() with { Caliber = "9" }, "GunTypeCode");

    [Fact]
    public void ABarrelThatRoundsToZero_IsRefused() =>
        AssertRefused(Valid() with { PropertyDescriptionCode = "13", BarrelLength = 0.04m }, nameof(PropertyItemDetailsInput.BarrelLength));

    [Fact]
    public void AnItemWithANumber_MustBeIdentifiable() =>
        AssertRefused(Valid() with { IsIdentifiable = false }, nameof(PropertyItemDetailsInput.IsIdentifiable));

    [Theory]
    [InlineData("Advise")]
    [InlineData("Confirm")]
    [InlineData("RequireReason")]
    public void TheDuplicateSetting_TakesItsModes(string value) =>
        Assert.True(new SetAgencyConfigurationCommandValidator()
            .Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.PropertyDuplicateMatch, value)).IsValid);

    [Theory]
    [InlineData("Block")]
    [InlineData("")]
    public void TheDuplicateSetting_RefusesAnythingElse(string value) =>
        Assert.False(new SetAgencyConfigurationCommandValidator()
            .Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.PropertyDuplicateMatch, value)).IsValid);

    [Fact]
    public void AnUnsetDuplicateSetting_MeansConfirm() =>
        Assert.Equal(PropertyDuplicateMatchModes.Confirm, PropertyDuplicateMatchModes.Resolve(null));
}
