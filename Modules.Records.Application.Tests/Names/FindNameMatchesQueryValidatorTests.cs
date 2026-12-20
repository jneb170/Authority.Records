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

    [Fact]
    public void Identifiers_AreForAnOrganizationOnly_AtMostTen_EachWithATypeAndANumberThatIsNoSsn()
    {
        static Modules.Records.Application.Names.Organizations.OrganizationIdentifierInput Id(string? value, Guid? type = null) =>
            new(type ?? Guid.Parse("00000000-0000-4000-8000-000000000001"), value);
        bool Valid(string nameType, params Modules.Records.Application.Names.Organizations.OrganizationIdentifierInput[] ids) =>
            _validator.Validate(new FindNameMatchesQuery(nameType, "Acme", Identifiers: ids)).IsValid;

        Assert.True(Valid(NameTypes.Business, Id("36-1924025"), Id("361924025")));
        Assert.False(Valid(NameTypes.Person, Id("36-1924025")));
        Assert.False(Valid(NameTypes.Business, Enumerable.Range(0, 11).Select(i => Id($"TX{i:D4}")).ToArray()));
        Assert.False(Valid(NameTypes.Business, Id(" ")));
        Assert.False(Valid(NameTypes.Business, Id("36-1924025", Guid.Empty)));
        Assert.False(Valid(NameTypes.Business, Id(new string('7', 51))));
        Assert.False(Valid(NameTypes.Business, Id("36-1924025"), null!)); // a null entry in the list

        var ssn = _validator.Validate(new FindNameMatchesQuery(NameTypes.Business, "Acme", Identifiers: [Id("212-55-1234")]));
        Assert.False(ssn.IsValid);
        Assert.All(ssn.Errors, e => Assert.DoesNotContain("1234", e.ErrorMessage));
    }
}

