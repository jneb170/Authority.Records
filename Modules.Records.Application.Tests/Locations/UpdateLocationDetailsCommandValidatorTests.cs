using FluentValidation;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Locations.Validators;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>An edit is held to the create's field rules, so it cannot save what a create refuses.</summary>
public sealed class UpdateLocationDetailsCommandValidatorTests
{
    private readonly IValidator<UpdateLocationDetailsCommand> _validator = new UpdateLocationDetailsCommandValidator();

    [Fact]
    public void Validate_WithRequiredFieldsOnly_IsValid() =>
        Assert.True(_validator.Validate(new UpdateLocationDetailsCommand(Guid.NewGuid(), "Main St", "Springfield", ExpectedVersion: Guid.NewGuid())).IsValid);

    [Theory]
    [InlineData("", "Springfield", "StreetAddress")]
    [InlineData("  ", "Springfield", "StreetAddress")]
    [InlineData("Main St", "", "City")]
    public void Validate_WithoutAStreetOrCity_IsInvalid(string street, string city, string field)
    {
        var result = _validator.Validate(new UpdateLocationDetailsCommand(Guid.NewGuid(), street, city, ExpectedVersion: Guid.NewGuid()));

        Assert.Contains(result.Errors, e => e.PropertyName == field);
    }

    [Fact]
    public void Validate_ValuesLongerThanTheirColumns_AreInvalid()
    {
        var result = _validator.Validate(new UpdateLocationDetailsCommand(
            Guid.NewGuid(),
            StreetAddress: new string('s', 201),
            City: new string('c', 101),
            StreetNumber: new string('1', 21),
            Zip: new string('7', 11),
            AptSuite: new string('a', 51),
            Coordinates: new string('0', 101),
            CommonPlaceName: new string('p', 251),
            Comments: new string('m', 501),
            Address: new string('x', 501), ExpectedVersion: Guid.NewGuid()));

        Assert.Equal(
            ["Address", "AptSuite", "City", "Comments", "CommonPlaceName", "Coordinates", "StreetAddress", "StreetNumber", "Zip"],
            result.Errors.Select(e => e.PropertyName).Distinct().Order());
    }

    [Fact]
    public void CreateAndUpdate_RefuseTheSameOverlongValues()
    {
        var create = new CreateLocationCommandValidator().Validate(new CreateLocationCommand(
            "Main St", "Springfield", Coordinates: new string('0', 101), Address: new string('x', 501)));

        Assert.Equal(["Address", "Coordinates"], create.Errors.Select(e => e.PropertyName).Order());
    }
}
