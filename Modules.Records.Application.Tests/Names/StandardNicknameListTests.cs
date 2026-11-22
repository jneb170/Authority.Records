using Modules.Records.Application.Names.Nicknames;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Tests.Names;

/// <summary>The embedded standard list (see THIRD-PARTY-NOTICES.md) is read in full and fits the table.</summary>
public sealed class StandardNicknameListTests
{
    [Fact]
    public void EveryPairInTheFile_IsRead() =>
        Assert.Equal(2827, StandardNicknameList.Pairs.Count);

    [Theory]
    [InlineData("william", "bill")]
    [InlineData("elizabeth", "liz")]
    [InlineData("robert", "bob")]
    [InlineData("casey", "k.c.")]
    public void KnownPairs_ArePresent(string given, string nickname) =>
        Assert.Contains((given, nickname), StandardNicknameList.Pairs);

    [Fact]
    public void EveryPair_FitsTheTable_AndHasLettersOnBothSides() =>
        Assert.All(StandardNicknameList.Pairs, p =>
        {
            Assert.InRange(p.GivenName.Length, 1, NameNickname.MaxNameLength);
            Assert.InRange(p.Nickname.Length, 1, NameNickname.MaxNameLength);
            Assert.NotEqual(MatchNormalizer.Name(p.GivenName), MatchNormalizer.Name(p.Nickname));
            Assert.NotEmpty(MatchNormalizer.Name(p.Nickname));
        });

    [Fact]
    public void LoadingTheList_IntoAnEmptyTable_AddsEveryDistinctPair()
    {
        var distinct = StandardNicknameList.Pairs
            .Select(p => (MatchNormalizer.Name(p.GivenName), MatchNormalizer.Name(p.Nickname)))
            .Distinct()
            .Count();

        var loaded = NameNickname.LoadStandardList(Guid.NewGuid(), StandardNicknameList.Pairs, []);

        Assert.Equal(distinct, loaded.Count);
    }

    [Fact]
    public void TheTable_BuiltFromTheList_KnowsCommonNicknames()
    {
        var table = new NicknameTable(StandardNicknameList.Pairs);

        Assert.True(table.AreEquivalent("William", "Bill"));
        Assert.True(table.AreEquivalent("Elizabeth", "Betty"));
        Assert.False(table.AreEquivalent("William", "Elizabeth"));
    }
}
