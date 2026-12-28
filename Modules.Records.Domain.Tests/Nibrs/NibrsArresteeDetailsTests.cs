using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestArrest;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// What an arrest or a citation refuses in its NIBRS arrestee fields, whatever else the report
/// says (roadmap 1.2): the FBI could never accept it.
/// </summary>
public sealed class NibrsArresteeDetailsTests
{
    private static DomainException Refused(NibrsArresteeDetails details, bool allowType = true) =>
        Assert.Throws<DomainException>(() => details.Normalized(allowType));

    [Fact]
    public void Normalized_PutsCodesInCapitals_AndBlanksToNull()
    {
        var normalized = new NibrsArresteeDetails
        {
            TypeOfArrest = " o ", ArrestOffenseCode = "13a", ArmedWith = [NibrsWeapon.Parse("12")], Age = "30", Sex = "m", Race = "w", Ethnicity = "  ",
        }.Normalized(allowTypeOfArrest: true);

        Assert.Equal(("O", "13A", "M", "W"), (normalized.TypeOfArrest, normalized.ArrestOffenseCode, normalized.Sex, normalized.Race));
        Assert.Null(normalized.Ethnicity);
    }

    [Fact]
    public void Error650_FederalOnlyArrestOffense_IsRefused() =>
        Assert.Equal("nibrs.arrestee.offense-federal", Refused(Details(offense: "101")).Code);

    [Fact]
    public void Error670_JustifiableHomicideAsArrestOffense_IsRefused() =>
        Assert.Equal("nibrs.arrestee.offense-justifiable", Refused(Details(offense: "09C")).Code);

    [Fact]
    public void UnknownArrestOffense_IsRefused() =>
        Assert.Equal("nibrs.arrestee.offense-unknown", Refused(Details(offense: "999")).Code);

    [Fact]
    public void Error606_DuplicateWeapon_IsRefused() => Refused(Details(armed: ["12", "12"]));

    [Fact]
    public void Error607_UnarmedWithAWeapon_IsRefused() => Refused(Details(armed: ["01", "12"]));

    [Fact]
    public void MoreThanTwoWeapons_AreRefused() => Refused(Details(armed: ["11", "12", "13"]));

    [Fact]
    public void Error655_AutomaticOnAWeaponThatIsNotAFirearm_IsRefused() =>
        Assert.Equal("nibrs.arrestee.automatic-not-firearm", Refused(Details(armed: ["16A"])).Code);

    [Fact]
    public void AnInfantAge_IsRefusedForAnArrestee() => Refused(Details(age: "NB"));

    [Fact]
    public void ACitationHasNoTypeOfArrest() =>
        Assert.Null(Details(type: "T").Normalized(allowTypeOfArrest: false).TypeOfArrest);

    [Fact]
    public void ChangedElements_NamesDataElementsOnly()
    {
        var changed = NibrsArresteeDetails.ChangedElements(Details(age: "30"), Details(age: "31", race: "B"));
        Assert.Equal([NibrsArresteeDetails.DescriptorElements], changed);
    }

    [Fact]
    public void ChangedElements_DoesNotSingleOutTheJuvenileDisposition()
    {
        // DE 52 is entered only for an arrestee under 18 (error 653), so naming it alone would say so.
        var changed = NibrsArresteeDetails.ChangedElements(Details(age: "15"), Details(age: "15", offense: "13B", disposition: "H"));
        Assert.Equal(["DE 45", NibrsArresteeDetails.DescriptorElements], changed);
        Assert.DoesNotContain(changed, element => element.Contains("52", StringComparison.Ordinal) && element != NibrsArresteeDetails.DescriptorElements);
    }

    [Theory]
    [InlineData("17", true, false, false)]
    [InlineData("1517", true, false, false)]
    [InlineData("1619", false, false, true)]
    [InlineData("1720", false, true, false)]
    [InlineData("18", false, true, false)]
    [InlineData("00", false, false, false)]
    public void JuvenileReading_FollowsTheFbi(string age, bool juvenile, bool adult, bool possibleJuvenile)
    {
        var details = Details(age: age);
        Assert.Equal((juvenile, adult, possibleJuvenile), (details.IsJuvenile, details.IsAdult, details.IsPossibleJuvenile));
    }

    [Fact]
    public void ArrestTypeMap_ParsesTheDefault()
    {
        var map = NibrsArrestTypeMap.DefaultMap;
        Assert.Equal(("O", "T", "S", "X"), (map.CodeFor("OnView"), map.CodeFor("Warrant"), map.CodeFor("Summons"), map.CodeFor("OtherAgency")));
        Assert.Null(map.CodeFor("Custodial"));
        Assert.Null(map.CodeFor("ProbableCause"));
        // Every type a new agency starts with has a code, so none of its arrests waits for one to be typed (post-MVP item 5).
        Assert.Equal(["O", "T", "T", "T", "S", "X"], PicklistDefaults.For(PicklistTypes.ArrestType).Select(t => map.CodeFor(t.Value)));
    }

    [Theory]
    [InlineData("OnView=Q")]
    [InlineData("OnView")]
    [InlineData("OnView=O; OnView=T")]
    public void ArrestTypeMap_RefusesABadValue(string value) =>
        Assert.False(NibrsArrestTypeMap.TryParse(value, out _, out _));

    [Fact]
    public void ArrestTypeMap_StoresACanonicalForm() =>
        Assert.Equal("OnView=O; Custodial=T", NibrsArrestTypeMap.Canonical(" OnView = o ,Custodial=t "));
}
