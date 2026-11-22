using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Names;

public sealed class FindNameMatchesQueryValidatorTests
{
    private readonly FindNameMatchesQueryValidator _validator = new();

    [Fact]
    public void Accepts_aNameAlone() =>
        Assert.True(_validator.Validate(new FindNameMatchesQuery(NameTypes.Person, "Carter")).IsValid);

    [Fact]
    public void Accepts_everythingKnown() =>
        Assert.True(_validator.Validate(new FindNameMatchesQuery(
            NameTypes.Person, "Carter", "Marcus", new DateTime(1985, 3, 7), Guid.NewGuid(),
            "12345678", Guid.NewGuid(), "123456AB9", "212-55-1234", "512-555-0142", Guid.NewGuid(),
            Guid.NewGuid(), MaxResults: 100)).IsValid);

    [Theory]
    [InlineData("", "Carter")]
    [InlineData("Vehicle", "Carter")]
    [InlineData(NameTypes.Person, "")]
    [InlineData(NameTypes.Business, "  ")]
    public void Rejects_aMissingTypeOrName(string nameType, string name) =>
        Assert.False(_validator.Validate(new FindNameMatchesQuery(nameType, name)).IsValid);

    [Fact]
    public void Rejects_anInvalidSsn_WithoutEchoingIt()
    {
        var result = _validator.Validate(new FindNameMatchesQuery(NameTypes.Person, "Carter", SocialSecurityNumber: "666-12-3456"));

        Assert.False(result.IsValid);
        Assert.All(result.Errors, e => Assert.DoesNotContain("666", e.ErrorMessage));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Rejects_MaxResultsOutOfRange(int max) =>
        Assert.False(_validator.Validate(new FindNameMatchesQuery(NameTypes.Person, "Carter", MaxResults: max)).IsValid);

    [Fact]
    public void ToString_NeverPrintsIdentifiers()
    {
        var text = new FindNameMatchesQuery(
            NameTypes.Person, "Carter", DriversLicenseNumber: "DL998877", FbiNumber: "FBI554433",
            SocialSecurityNumber: "212-55-1234").ToString();

        Assert.DoesNotContain("1234", text);
        Assert.DoesNotContain("998877", text);
        Assert.DoesNotContain("554433", text);
    }
}
