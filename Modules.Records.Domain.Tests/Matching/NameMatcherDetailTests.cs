using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

/// <summary>Matching on aliases, additional dates of birth, SIDs, nicknames and the unidentified flag.</summary>
public sealed class NameMatcherDetailTests
{
    private static readonly DateTime Dob = new(1985, 3, 7);
    private static readonly NicknameTable Nicknames = new([("william", "bill"), ("william", "billy")]);

    private static NameMatchProfile Person(
        string last = "Carter",
        string? first = "Marcus",
        DateTime? dob = null,
        NameMatchAlias[]? aliases = null,
        DateTime[]? otherDobs = null,
        NameMatchStateId[]? sids = null,
        bool unidentified = false,
        string? fbi = null) => new()
    {
        NameType = NameTypes.Person,
        LastOrBusinessName = last,
        FirstName = first,
        DateOfBirth = dob,
        Aliases = aliases ?? [],
        AdditionalDatesOfBirth = otherDobs ?? [],
        StateIds = sids ?? [],
        IsUnidentified = unidentified,
        FbiNumber = fbi
    };

    private static IReadOnlyList<string> Codes(NameMatchResult result) => result.Evidence.Select(e => e.Code).ToList();

    [Fact]
    public void Alias_MatchesWithTheSameWeightAsTheName_AndSaysSo()
    {
        var result = NameMatcher.Compare(
            Person(last: "Smith", first: "John", dob: Dob),
            Person(dob: Dob, aliases: [new NameMatchAlias("Smith", "John")]));

        Assert.Equal(["NAME_DOB", "ALIAS"], Codes(result));
        Assert.Equal(60, result.Score);
        Assert.Equal(MatchStrength.Strong, result.Strength);
    }

    [Fact]
    public void AliasOnTheProbe_MatchesTheCandidatesName()
    {
        var result = NameMatcher.Compare(
            Person(last: "Smith", first: "John", dob: Dob, aliases: [new NameMatchAlias("Carter", "Marcus")]),
            Person(dob: Dob));

        Assert.Equal(["NAME_DOB", "ALIAS"], Codes(result));
    }

    [Fact]
    public void PrimaryNameMatch_WinsATie_WithNoAliasNote()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob),
            Person(dob: Dob, aliases: [new NameMatchAlias("Carter", "Marcus")]));

        Assert.Equal(["NAME_DOB"], Codes(result));
    }

    [Fact]
    public void BestCombination_IsChosen_WhenTheNameMatchesOnlyWeakly()
    {
        // Primary: same last name, different first name (nothing). Alias: the full name.
        var result = NameMatcher.Compare(
            Person(first: "Marcus", dob: Dob),
            Person(first: "Dwayne", dob: Dob, aliases: [new NameMatchAlias("Carter", "Marcus")]));

        Assert.Equal(["NAME_DOB", "ALIAS"], Codes(result));
    }

    [Fact]
    public void AdditionalDateOfBirth_MatchesLikeThePrimaryOne_AndSaysSo()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob),
            Person(dob: new DateTime(1990, 11, 30), otherDobs: [Dob]));

        Assert.Equal(["NAME_DOB", "OTHER_DOB"], Codes(result));
        Assert.False(result.HasConflicts);
    }

    [Fact]
    public void AdditionalDateOfBirth_OneDigitOff_IsTheBestDate()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob),
            Person(dob: new DateTime(1990, 11, 30), otherDobs: [new DateTime(1985, 3, 8)]));

        Assert.Equal(["NAME_DOB_ONE_DIGIT", "OTHER_DOB"], Codes(result));
    }

    [Fact]
    public void PrimaryDates_ThatMatch_GetNoOtherDateNote()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob, otherDobs: [new DateTime(1990, 1, 1)]),
            Person(dob: Dob, otherDobs: [new DateTime(1990, 1, 1)]));

        Assert.Equal(["NAME_DOB"], Codes(result));
    }

    [Fact]
    public void AllDatesDifferent_IsStillAConflict()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob),
            Person(dob: new DateTime(1960, 12, 25), otherDobs: [new DateTime(1971, 6, 14)]));

        Assert.Equal(NameMatchResult.None, result); // only the conflict remains
    }

    [Fact]
    public void Nickname_WithTheSameDateOfBirth_IsModerate()
    {
        var result = NameMatcher.Compare(Person(first: "Bill", dob: Dob), Person(first: "William", dob: Dob), Nicknames);

        Assert.Equal(["NICKNAME_DOB"], Codes(result));
        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Equal(40, result.Score);
    }

    [Fact]
    public void Nickname_WithoutTheSameDateOfBirth_IsNoEvidence()
    {
        Assert.False(NameMatcher.Compare(Person(first: "Bill"), Person(first: "William"), Nicknames).IsCandidate);
        Assert.False(NameMatcher.Compare(Person(first: "Bill", dob: Dob), Person(first: "William", dob: new DateTime(1960, 1, 1)), Nicknames).IsCandidate);
    }

    [Fact]
    public void Nickname_NeedsTheTable()
    {
        Assert.False(NameMatcher.Compare(Person(first: "Bill", dob: Dob), Person(first: "William", dob: Dob)).IsCandidate);
    }

    [Fact]
    public void Nickname_OnAnAlias_AndAnotherDateOfBirth_NotesBoth()
    {
        var result = NameMatcher.Compare(
            Person(last: "Jones", first: "Billy", dob: Dob),
            Person(dob: new DateTime(1990, 1, 1), aliases: [new NameMatchAlias("Jones", "William")], otherDobs: [Dob]),
            Nicknames);

        Assert.Equal(["NICKNAME_DOB", "ALIAS", "OTHER_DOB"], Codes(result));
    }

    [Fact]
    public void BothUnidentified_NeverMatchOnName()
    {
        var result = NameMatcher.Compare(
            Person(last: "Doe", first: "John", dob: Dob, unidentified: true),
            Person(last: "Doe", first: "John", dob: Dob, unidentified: true));

        Assert.False(result.IsCandidate);
    }

    [Fact]
    public void Unidentified_DoesNotMatchARealPersonByTheSameName()
    {
        var result = NameMatcher.Compare(
            Person(last: "Doe", first: "John", dob: Dob, unidentified: true),
            Person(last: "Doe", first: "John", dob: Dob));

        Assert.False(result.IsCandidate);
    }

    [Fact]
    public void Unidentified_StillMatchesOnAFingerprintBackedNumber()
    {
        var result = NameMatcher.Compare(
            Person(last: "Doe", first: "John", unidentified: true, fbi: "123456AB9"),
            Person(last: "Okafor", first: "Daniel", fbi: "123456AB9"));

        Assert.Equal(["FBI_NUMBER"], Codes(result));
    }

    [Fact]
    public void SameStateId_FromTheSameState_IsDefinitive()
    {
        var result = NameMatcher.Compare(
            Person(sids: [new NameMatchStateId("TX-0123456", "TX")]),
            Person(last: "Smith", first: "John", sids: [new NameMatchStateId("tx 0123456", "tx")]));

        Assert.Equal(["SID"], Codes(result));
        Assert.Equal(MatchStrength.Definitive, result.Strength);
        Assert.Equal(100, result.Score);
    }

    [Fact]
    public void SameStateId_WithTheIssuerMissing_IsVeryStrong()
    {
        var result = NameMatcher.Compare(
            Person(sids: [new NameMatchStateId("0123456", null)]),
            Person(last: "Smith", first: "John", sids: [new NameMatchStateId("0123456", "TX")]));

        Assert.Equal(["SID_NUMBER"], Codes(result));
        Assert.Equal(MatchStrength.VeryStrong, result.Strength);
    }

    [Fact]
    public void SameNumber_FromDifferentStates_SaysNothing()
    {
        var result = NameMatcher.Compare(
            Person(last: "Smith", first: "John", sids: [new NameMatchStateId("0123456", "TX")]),
            Person(last: "Okafor", first: "Daniel", sids: [new NameMatchStateId("0123456", "OK")]));

        Assert.False(result.IsCandidate);
    }

    [Fact]
    public void DifferentStateIds_FromTheSameState_AreAConflict()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob, sids: [new NameMatchStateId("0123456", "TX")]),
            Person(dob: Dob, sids: [new NameMatchStateId("9999999", "TX")]));

        Assert.Equal(["NAME_DOB", "SID_CONFLICT"], Codes(result));
        Assert.Equal(0, result.Score);
        Assert.True(result.HasConflicts);
    }

    [Fact]
    public void BusinessTradeName_MatchesTheBusinessName()
    {
        NameMatchProfile Business(string name, params string[] aliases) => new()
        {
            NameType = NameTypes.Business,
            LastOrBusinessName = name,
            Aliases = aliases.Select(a => new NameMatchAlias(a, null)).ToList()
        };

        var result = NameMatcher.Compare(Business("Quick Stop"), Business("Patel Holdings LLC", "Quick-Stop"));

        Assert.Equal(["BUSINESS_NAME", "ALIAS"], Codes(result));
    }

    [Fact]
    public void StateId_ToString_LeavesTheNumberOut() =>
        Assert.DoesNotContain("0123456", new NameMatchStateId("0123456", "TX").ToString());
}
