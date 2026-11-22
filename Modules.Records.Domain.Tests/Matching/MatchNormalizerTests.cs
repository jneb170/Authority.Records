using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

public sealed class MatchNormalizerTests
{
    [Theory]
    [InlineData("O'Brien", "OBRIEN")]
    [InlineData("  smith jr. ", "SMITH")]
    [InlineData("Smith III", "SMITH")]
    [InlineData("José", "JOSE")]
    [InlineData("Muñoz", "MUNOZ")]
    [InlineData("St. John", "STJOHN")]
    [InlineData("Garcia-Lopez", "GARCIALOPEZ")]
    public void Name_IsUpperCaseLettersOnly_WithoutSuffixes(string input, string expected) =>
        Assert.Equal(expected, MatchNormalizer.Name(input));

    [Fact]
    public void Name_KeepsASuffixThatIsTheOnlyPart() =>
        Assert.Equal("V", MatchNormalizer.Name("V"));

    [Fact]
    public void NameForms_GiveJoinedAndSplitFormsOfCompoundNames()
    {
        Assert.Equal(["GARCIALOPEZ", "GARCIA", "LOPEZ"], MatchNormalizer.NameForms("García-López"));
        Assert.Equal(["VANDYKE", "VAN", "DYKE"], MatchNormalizer.NameForms("van Dyke"));
        Assert.Equal(["SMITH"], MatchNormalizer.NameForms("Smith"));
        Assert.Empty(MatchNormalizer.NameForms("  "));
    }

    [Theory]
    [InlineData("tx-1234 567", "TX1234567")]
    [InlineData(" 123456AB9 ", "123456AB9")]
    [InlineData(null, "")]
    public void Identifier_IsUpperCaseLettersAndDigits(string? input, string expected) =>
        Assert.Equal(expected, MatchNormalizer.Identifier(input));

    [Theory]
    [InlineData("(512) 555-0142", "5125550142")]
    [InlineData("+1 512 555 0142", "5125550142")]
    [InlineData("555-0142", "5550142")]
    [InlineData("x123", "")]
    [InlineData(null, "")]
    public void Phone_IsTheLastTenDigits_OrEmptyWhenTooShort(string? input, string expected) =>
        Assert.Equal(expected, MatchNormalizer.Phone(input));
}
