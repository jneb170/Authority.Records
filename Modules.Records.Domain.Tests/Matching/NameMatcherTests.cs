using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

public sealed class NameMatcherTests
{
    private static readonly DateTime Dob = new(1985, 3, 7);
    private static readonly Guid Texas = Guid.NewGuid();
    private static readonly Guid Male = Guid.NewGuid();
    private static readonly Guid Female = Guid.NewGuid();

    private static NameMatchProfile Person(
        string last = "Carter",
        string? first = "Marcus",
        DateTime? dob = null,
        Guid? sex = null,
        string? dl = null,
        Guid? dlState = null,
        string? fbi = null,
        string? ssn = null,
        string?[]? phones = null,
        Guid[]? locations = null) => new()
    {
        NameType = NameTypes.Person,
        LastOrBusinessName = last,
        FirstName = first,
        DateOfBirth = dob,
        SexId = sex,
        DriversLicenseNumber = dl,
        DriversLicenseStateId = dlState,
        FbiNumber = fbi,
        SocialSecurityNumber = ssn,
        Phones = phones ?? [],
        LocationIds = locations ?? []
    };

    private static NameMatchProfile Business(string name, string? phone = null) => new()
    {
        NameType = NameTypes.Business,
        LastOrBusinessName = name,
        Phones = [phone]
    };

    private static IReadOnlyList<string> Codes(NameMatchResult result) => result.Evidence.Select(e => e.Code).ToList();

    [Fact]
    public void SameFbiNumber_IsDefinitive()
    {
        var result = NameMatcher.Compare(Person(fbi: "123456AB9"), Person(last: "Smith", first: "John", fbi: "123-456-ab9"));

        Assert.Equal(MatchStrength.Definitive, result.Strength);
        Assert.Contains("FBI_NUMBER", Codes(result));
        Assert.Equal(100, result.Score);
        Assert.True(result.IsCandidate);
    }

    [Fact]
    public void DifferentFbiNumbers_AreAConflict()
    {
        var result = NameMatcher.Compare(Person(dob: Dob, fbi: "111"), Person(dob: Dob, fbi: "222"));

        Assert.True(result.HasConflicts);
        Assert.Contains("FBI_NUMBER_CONFLICT", Codes(result));
        Assert.Equal(MatchStrength.Strong, result.Strength); // name + DOB still shown
        Assert.Equal(0, result.Score);
        Assert.False(result.IsCandidate);
    }

    [Fact]
    public void SameLicenceAndState_IsVeryStrong()
    {
        var result = NameMatcher.Compare(
            Person(last: "Carter", dl: "12345678", dlState: Texas),
            Person(last: "Kartar", first: "M", dl: "12 345 678", dlState: Texas));

        Assert.Equal(MatchStrength.VeryStrong, result.Strength);
        Assert.Equal(["DL_NUMBER_STATE"], Codes(result));
    }

    [Fact]
    public void SameLicenceInAnotherState_IsNotEvidence() =>
        Assert.False(NameMatcher.Compare(
            Person(last: "A", first: "B", dl: "12345678", dlState: Texas),
            Person(last: "C", first: "D", dl: "12345678", dlState: Guid.NewGuid())).IsCandidate);

    [Fact]
    public void SameLicenceWithTheStateMissingOnEitherRecord_IsModerateEvidence()
    {
        foreach (var (probeState, candidateState) in new (Guid?, Guid?)[] { (Texas, null), (null, Texas), (null, null) })
        {
            var result = NameMatcher.Compare(
                Person(last: "A", first: "B", dl: "12345678", dlState: probeState),
                Person(last: "C", first: "D", dl: "1234-5678", dlState: candidateState));

            Assert.True(result.IsCandidate);
            Assert.Equal(MatchStrength.Moderate, result.Strength);
            Assert.Equal(["DL_NUMBER"], Codes(result));
        }
    }

    [Fact]
    public void LastNameOnly_MatchesTheSameLastName_StrongerWithTheSameDateOfBirth()
    {
        var withDob = NameMatcher.Compare(Person(first: null, dob: Dob), Person(first: "Marcus", dob: Dob));
        Assert.True(withDob.IsCandidate);
        Assert.Equal(MatchStrength.Moderate, withDob.Strength);
        Assert.Equal(["LAST_NAME_DOB"], Codes(withDob));

        var noDob = NameMatcher.Compare(Person(first: " "), Person(first: "Marcus", dob: Dob));
        Assert.True(noDob.IsCandidate);
        Assert.Equal(MatchStrength.Supporting, noDob.Strength);
        Assert.Equal(["LAST_NAME_ONLY"], Codes(noDob));
        Assert.True(withDob.Score > noDob.Score);
    }

    [Fact]
    public void LastNameOnly_DoesNotMatchAnotherLastName_OrADifferentDateOfBirth()
    {
        Assert.False(NameMatcher.Compare(Person(first: null, dob: Dob), Person(last: "Cartor", dob: Dob)).IsCandidate);

        var differentDob = NameMatcher.Compare(Person(first: null, dob: Dob), Person(dob: new DateTime(1962, 11, 30)));
        Assert.False(differentDob.IsCandidate);
        Assert.True(differentDob.HasConflicts);
    }

    [Fact]
    public void SameSsn_IsStrongButNeverMore_AndItsEvidenceNeverHoldsTheNumber()
    {
        const string ssn = "212-55-1234";
        var result = NameMatcher.Compare(Person(last: "A", first: "B", ssn: ssn), Person(last: "C", first: "D", ssn: "212551234"));

        Assert.Equal(MatchStrength.Strong, result.Strength);
        var evidence = Assert.Single(result.Evidence);
        Assert.Equal("SSN", evidence.Code);
        Assert.DoesNotContain("1234", evidence.Description);
        Assert.DoesNotContain("212", evidence.Description);
        Assert.DoesNotContain("1234", result.ToString());
    }

    [Fact]
    public void Catalogue_DescriptionsContainNoDigits_SoNoValueCanLeakThroughThem()
    {
        Assert.All(NameMatchEvidence.All, e => Assert.DoesNotContain(e.Description, char.IsDigit));
        Assert.Equal(NameMatchEvidence.All.Count, NameMatchEvidence.All.Select(e => e.Code).Distinct().Count());
    }

    [Fact]
    public void Profile_ToString_DoesNotPrintTheSsn() =>
        Assert.DoesNotContain("1234", Person(ssn: "212-55-1234").ToString());

    [Fact]
    public void SameNameAndDateOfBirth_IsStrong_IgnoringCasePunctuationAndSuffix()
    {
        var result = NameMatcher.Compare(Person(last: "O'Brien Jr.", first: "Sean", dob: Dob), Person(last: "OBRIEN", first: "sean", dob: Dob));

        Assert.Equal(MatchStrength.Strong, result.Strength);
        Assert.Equal(["NAME_DOB"], Codes(result));
    }

    [Fact]
    public void CompoundSurname_MatchesEitherPart()
    {
        var result = NameMatcher.Compare(Person(last: "Garcia", first: "Ana", dob: Dob), Person(last: "García-López", first: "Ana", dob: Dob));

        Assert.Equal(["NAME_DOB"], Codes(result));
    }

    [Fact]
    public void SoundAlikeNameAndSameDateOfBirth_IsModerate()
    {
        var result = NameMatcher.Compare(Person(last: "Smith", first: "Robert", dob: Dob), Person(last: "Smyth", first: "Rupert", dob: Dob));

        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Equal(["PHONETIC_NAME_DOB"], Codes(result));
    }

    [Fact]
    public void SoundAlikeName_WithoutTheSameDateOfBirth_IsNotACandidate() =>
        Assert.False(NameMatcher.Compare(Person(last: "Smith", first: "Robert"), Person(last: "Smyth", first: "Rupert")).IsCandidate);

    [Theory]
    [InlineData("1985-07-03", "NAME_DOB_DAY_MONTH_SWAPPED")]
    [InlineData("1958-03-07", "NAME_DOB_TRANSPOSED")]
    [InlineData("1986-03-07", "NAME_DOB_ONE_DIGIT")]
    public void SameName_WithKeyingErrorInDateOfBirth_IsModerate(string candidateDob, string expectedCode)
    {
        var result = NameMatcher.Compare(Person(dob: Dob), Person(dob: DateTime.Parse(candidateDob)));

        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Equal([expectedCode], Codes(result));
        Assert.False(result.HasConflicts);
    }

    [Fact]
    public void SameName_WithAClearlyDifferentDateOfBirth_IsNotACandidate()
    {
        var result = NameMatcher.Compare(Person(dob: Dob), Person(dob: new DateTime(1962, 11, 30)));

        Assert.False(result.IsCandidate);
    }

    [Fact]
    public void SameName_WithNoDateOfBirthToCompare_IsSupporting()
    {
        var result = NameMatcher.Compare(Person(dob: Dob), Person());

        Assert.Equal(MatchStrength.Supporting, result.Strength);
        Assert.Equal(["NAME_ONLY"], Codes(result));
    }

    [Fact]
    public void SwappedFirstAndLastNames_AreSupporting()
    {
        var result = NameMatcher.Compare(Person(last: "Nguyen", first: "Van"), Person(last: "Van", first: "Nguyen"));

        Assert.Contains("NAME_SWAPPED", Codes(result));
        Assert.Equal(MatchStrength.Supporting, result.Strength);
    }

    [Fact]
    public void SamePhoneOrAddress_OnlyCountsAlongsideANameMatch()
    {
        var home = Guid.NewGuid();
        var withName = NameMatcher.Compare(
            Person(dob: Dob, phones: ["(512) 555-0142"], locations: [home]),
            Person(dob: Dob, phones: ["512.555.0142"], locations: [home]));

        Assert.Equal(["NAME_DOB", "NAME_ADDRESS", "NAME_PHONE"], Codes(withName).OrderBy(c => c == "NAME_DOB" ? 0 : 1).ThenBy(c => c));
        Assert.Equal(90, withName.Score);

        var withoutName = NameMatcher.Compare(
            Person(last: "Alpha", first: "Beta", phones: ["5125550142"], locations: [home]),
            Person(last: "Gamma", first: "Delta", phones: ["5125550142"], locations: [home]));
        Assert.False(withoutName.IsCandidate);
    }

    [Fact]
    public void DifferentSex_IsAConflict_ThatLowersTheScore()
    {
        var result = NameMatcher.Compare(Person(dob: Dob, sex: Male), Person(dob: Dob, sex: Female));

        Assert.True(result.HasConflicts);
        Assert.Contains("SEX_CONFLICT", Codes(result));
        Assert.Equal(40, result.Score);
        Assert.True(result.IsCandidate);
    }

    [Fact]
    public void PersonsAreNeverMatchedToBusinesses() =>
        Assert.Same(NameMatchResult.None, NameMatcher.Compare(Person(last: "Acme"), Business("Acme")));

    [Fact]
    public void Businesses_MatchOnNormalisedOrSoundAlikeName_PlusPhone()
    {
        var same = NameMatcher.Compare(Business("Joe's Bar & Grill", "512-555-0100"), Business("JOES BAR GRILL", "(512) 555-0100"));
        Assert.Equal(MatchStrength.Moderate, same.Strength);
        Assert.Contains("BUSINESS_NAME", Codes(same));
        Assert.Contains("NAME_PHONE", Codes(same));

        var soundAlike = NameMatcher.Compare(Business("Smith Plumbing"), Business("Smyth Plumbing"));
        Assert.Equal(["PHONETIC_BUSINESS_NAME"], Codes(soundAlike));

        Assert.False(NameMatcher.Compare(Business("Acme"), Business("Zenith")).IsCandidate);
    }

    [Fact]
    public void Evidence_IsOrderedStrongestFirst_AndTheScoreIsCapped()
    {
        var result = NameMatcher.Compare(
            Person(dob: Dob, fbi: "1", dl: "D1", dlState: Texas, ssn: "212-55-1234"),
            Person(dob: Dob, fbi: "1", dl: "D1", dlState: Texas, ssn: "212-55-1234"));

        Assert.Equal(["FBI_NUMBER", "DL_NUMBER_STATE", "SSN", "NAME_DOB"], Codes(result));
        Assert.Equal(100, result.Score);
    }
}
