using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

public sealed class NicknameTableTests
{
    private static readonly NicknameTable Table = new(
    [
        ("william", "bill"),
        ("william", "billy"),
        ("william", "will"),
        ("robert", "bob"),
        ("robert", "bill"),
        ("José", "Pepe")
    ]);

    [Theory]
    [InlineData("William", "Bill")]
    [InlineData("BILL", "william")]
    [InlineData("Bill", "Billy")]   // both nicknames of William
    [InlineData("Bill", "Bob")]     // both nicknames of Robert
    [InlineData("Jose", "pepe")]    // accents are normalised away
    public void Equivalent_Names(string a, string b) => Assert.True(Table.AreEquivalent(a, b));

    [Theory]
    [InlineData("William", "Robert")] // Bill links both, but the relation is not chained
    [InlineData("Billy", "Bob")]
    [InlineData("William", "William")] // the same name is not a nickname match
    [InlineData("William", "")]
    [InlineData(null, "Bill")]
    [InlineData("Marcus", "Mark")]     // not in this table
    public void NotEquivalent_Names(string? a, string? b) => Assert.False(Table.AreEquivalent(a, b));

    [Fact]
    public void EquivalentsOf_ANickname_IncludesItsGivenNamesAndTheirOtherNicknames()
    {
        var equivalents = Table.EquivalentsOf("bill");

        Assert.Equal(["BILL", "BILLY", "BOB", "ROBERT", "WILL", "WILLIAM"], equivalents.Order());
    }

    [Fact]
    public void EquivalentsOf_AnUnknownName_IsJustTheName() =>
        Assert.Equal(["MARCUS"], Table.EquivalentsOf("Marcus"));

    [Fact]
    public void Pairs_ThatNormaliseToNothingOrToTheSameName_AreIgnored()
    {
        var table = new NicknameTable([("", "bill"), ("Ann", "ann."), ("william", "bill"), ("WILLIAM", "Bill")]);

        Assert.Equal(1, table.Count);
    }
}
