using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class NameNicknameTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();

    [Fact]
    public void Add_KeepsTheNamesAsEntered_WithMatchingKeys_AndRaisesAnEvent()
    {
        var pair = NameNickname.Add(Jurisdiction, " Guillermo ", "Memo");

        Assert.Equal("Guillermo", pair.GivenName);
        Assert.Equal("GUILLERMO", pair.GivenNameKey);
        Assert.Equal("MEMO", pair.NicknameKey);
        Assert.True(pair.IsActive);
        Assert.False(pair.IsStandard);
        var added = Assert.IsType<NameNicknameAddedDomainEvent>(Assert.Single(pair.DomainEvents));
        Assert.Equal(("Guillermo", "Memo"), (added.GivenName, added.Nickname));
    }

    [Theory]
    [InlineData("", "Bill")]
    [InlineData("William", "  ")]
    [InlineData("...", "Bill")]
    [InlineData("William", "WILLIAM.")]
    public void Add_RefusesEmptyOrSameNames(string given, string nickname) =>
        Assert.Throws<DomainException>(() => NameNickname.Add(Jurisdiction, given, nickname));

    [Fact]
    public void Add_RefusesTooLongNames() =>
        Assert.Throws<DomainException>(() => NameNickname.Add(Jurisdiction, new string('A', NameNickname.MaxNameLength + 1), "Al"));

    [Fact]
    public void DeactivateAndActivate_RaiseAnEventOnlyWhenTheyChangeSomething()
    {
        var pair = NameNickname.FromStandardList(Jurisdiction, "william", "bill");
        Assert.Empty(pair.DomainEvents);

        pair.Activate();
        pair.Deactivate();
        pair.Deactivate();
        pair.Activate();

        Assert.Collection(pair.DomainEvents,
            e => Assert.IsType<NameNicknameDeactivatedDomainEvent>(e),
            e => Assert.IsType<NameNicknameActivatedDomainEvent>(e));
    }

    [Fact]
    public void LoadStandardList_SkipsHeldAndRepeatedPairs_AndRaisesOneEventForTheBatch()
    {
        var added = NameNickname.LoadStandardList(
            Jurisdiction,
            [("william", "bill"), ("william", "billy"), ("WILLIAM", "Bill"), ("robert", "bob"), ("k.c.", "kc")],
            [("ROBERT", "BOB")]);

        Assert.Equal([("WILLIAM", "BILL"), ("WILLIAM", "BILLY")], added.Select(p => (p.GivenNameKey, p.NicknameKey)));
        Assert.All(added, p => Assert.True(p.IsStandard));
        var loaded = Assert.IsType<NameNicknamesLoadedDomainEvent>(Assert.Single(added.SelectMany(p => p.DomainEvents)));
        Assert.Equal(2, loaded.Added);
    }

    [Fact]
    public void LoadStandardList_WithNothingNew_AddsNothing() =>
        Assert.Empty(NameNickname.LoadStandardList(Jurisdiction, [("william", "bill")], [("WILLIAM", "BILL")]));

    [Fact]
    public void Pairs_AreNeverDeleted() =>
        Assert.Throws<DomainException>(() => NameNickname.Add(Jurisdiction, "William", "Bill").SoftDelete(Guid.NewGuid()));
}
