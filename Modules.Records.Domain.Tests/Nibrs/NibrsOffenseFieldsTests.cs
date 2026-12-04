using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>The entry screen shows a field only when the offense uses it; these must agree with the check.</summary>
public sealed class NibrsOffenseFieldsTests
{
    [Fact]
    public void IncidentOffenses_AreGroupAAndNotFederalOnly()
    {
        Assert.All(NibrsOffenseFields.IncidentOffenses, o =>
        {
            Assert.Equal(Modules.Records.Domain.Common.NibrsOffenseGroup.GroupA, o.Group);
            Assert.False(o.FederalOnly);
        });
        Assert.DoesNotContain(NibrsOffenseFields.IncidentOffenses, o => o.Code is "90D" or "26H");
        Assert.Contains(NibrsOffenseFields.IncidentOffenses, o => o.Code == "13A");
    }

    [Theory]
    [InlineData("220", "14", true)]
    [InlineData("220", "19", true)]
    [InlineData("220", "20", false)]
    [InlineData("23H", "14", false)]
    public void PremisesEntered_OnlyForHotelOrStorageBurglary(string code, string location, bool expected)
    {
        Assert.Equal(expected, NibrsOffenseFields.UsesPremisesEntered(code, location));
    }

    [Fact]
    public void Weapons_ForAssaultNotBurglary()
    {
        Assert.True(NibrsOffenseFields.UsesWeapons("13A"));
        Assert.False(NibrsOffenseFields.UsesWeapons("220"));
        Assert.True(NibrsOffenseFields.UsesMethodOfEntry("220"));
    }

    [Fact]
    public void CriminalActivities_DrugOffenseAllowsPossessingAndGangCodes()
    {
        var codes = NibrsOffenseFields.CriminalActivities("35A").Select(c => c.Code).ToList();

        Assert.Contains("P", codes);
        Assert.Contains("J", codes);
        Assert.DoesNotContain("R", codes);
        Assert.True(NibrsOffenseFields.RequiresCriminalActivity("35A"));
        Assert.Equal(["O", "W", "J", "G", "N"], NibrsOffenseFields.CriminalActivities("220").Select(c => c.Code)); // gang codes only
        Assert.Empty(NibrsOffenseFields.CriminalActivities("36A"));
    }

    [Fact]
    public void Circumstances_DependOnTheConnectedOffenses()
    {
        Assert.Empty(NibrsOffenseFields.Circumstances(["13B"]));
        Assert.DoesNotContain(NibrsOffenseFields.Circumstances(["13A"]), c => c.Code == "07");
        Assert.Contains(NibrsOffenseFields.Circumstances(["09A"]), c => c.Code == "07");
        Assert.Equal(["20", "21"], NibrsOffenseFields.Circumstances(["09C"]).Select(c => c.Code));
    }

    [Fact]
    public void Injury_RelationshipsAndOfficerVictims_FollowTheOffense()
    {
        Assert.True(NibrsOffenseFields.UsesInjury(["120"]));
        Assert.False(NibrsOffenseFields.UsesInjury(["220"]));
        Assert.True(NibrsOffenseFields.RequiresRelationships(["120"]));
        Assert.False(NibrsOffenseFields.RequiresRelationships(["220"]));
        Assert.True(NibrsOffenseFields.AllowsOfficerVictim(["13B"]));
        Assert.False(NibrsOffenseFields.AllowsOfficerVictim(["120"]));
    }

    [Fact]
    public void PremisesEnteredLocationTypes_AreTheLocationsUsesPremisesEnteredTakes()
    {
        Assert.Equal(["14", "19"], NibrsOffenseFields.PremisesEnteredLocationTypes("220").Order());
        foreach (var offense in NibrsOffenseFields.IncidentOffenses)
        {
            foreach (var location in NibrsCodes.LocationType.Codes.Select(c => c.Code))
            {
                Assert.Equal(NibrsOffenseFields.UsesPremisesEntered(offense.Code, location),
                    NibrsOffenseFields.PremisesEnteredLocationTypes(offense.Code).Contains(location));
            }
            Assert.False(NibrsOffenseFields.UsesPremisesEntered(offense.Code, null));
        }
    }

    /// <summary>
    /// A screen learns each offense's victim rules one offense at a time (GET /nibrs/code-lists) and combines them for a
    /// victim connected to several: injuries, the officer type and relationships when any offense takes them, the
    /// circumstances any offense allows. That must be what the rules say of the set.
    /// </summary>
    [Fact]
    public void TheVictimRulesOfSeveralOffenses_AreAnyOrTheUnionOfEachOffensesRules()
    {
        var codes = NibrsOffenseFields.IncidentOffenses.Select(o => o.Code).ToList();
        foreach (var a in codes)
        {
            foreach (var b in codes)
            {
                string[] both = [a, b];
                Assert.Equal(NibrsOffenseFields.UsesInjury([a]) || NibrsOffenseFields.UsesInjury([b]), NibrsOffenseFields.UsesInjury(both));
                Assert.Equal(NibrsOffenseFields.AllowsOfficerVictim([a]) || NibrsOffenseFields.AllowsOfficerVictim([b]),
                    NibrsOffenseFields.AllowsOfficerVictim(both));
                Assert.Equal(NibrsOffenseFields.RequiresRelationships([a]) || NibrsOffenseFields.RequiresRelationships([b]),
                    NibrsOffenseFields.RequiresRelationships(both));
                Assert.Equal(
                    NibrsOffenseFields.Circumstances([a]).Concat(NibrsOffenseFields.Circumstances([b])).Select(c => c.Code).ToHashSet(),
                    NibrsOffenseFields.Circumstances(both).Select(c => c.Code).ToHashSet());
            }
        }
    }

    [Fact]
    public void JustifiableHomicideCircumstance_AppliesWithCircumstance20Or21Only()
    {
        Assert.True(NibrsOffenseFields.UsesJustifiableHomicideCircumstance(["20"]));
        Assert.True(NibrsOffenseFields.UsesJustifiableHomicideCircumstance(["21"]));
        Assert.False(NibrsOffenseFields.UsesJustifiableHomicideCircumstance(["01", "02"]));
        Assert.False(NibrsOffenseFields.UsesJustifiableHomicideCircumstance([]));
        Assert.Equal(NibrsOffenseFields.Circumstances(["09C"]).Select(c => c.Code), NibrsCodes.JustifiableHomicideCircumstances.Order());
    }
}
