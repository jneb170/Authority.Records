using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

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

    /// <summary>
    /// The fields a screen shows for an offense (GET /nibrs/code-lists) are the ones the check asks for: for every
    /// incident offense, each field the table says it uses is reported missing when blank, and each it says it does not
    /// use is reported when entered.
    /// </summary>
    [Fact]
    public void TheCheck_AsksForExactlyTheFieldsEachOffenseUses()
    {
        foreach (var code in NibrsOffenseFields.IncidentOffenses.Select(o => o.Code))
        {
            var entered = Findings(code, NibrsTestIncident.Offense(attemptedCompleted: "A", location: "14", weapons: ["95"], methodOfEntry: "F", premises: 2));
            var blank = Findings(code, NibrsTestIncident.Offense(location: NibrsCodes.CyberspaceLocationType));

            Assert.Equal(!NibrsOffenseFields.UsesMethodOfEntry(code), entered.Contains("254"));
            Assert.Equal(NibrsOffenseFields.UsesMethodOfEntry(code), blank.Contains("253"));
            Assert.Equal(!NibrsOffenseFields.UsesPremisesEntered(code, "14"), entered.Contains("252"));
            foreach (var location in new[] { "14", "19" })
                Assert.Equal(NibrsOffenseFields.UsesPremisesEntered(code, location), Findings(code, NibrsTestIncident.Offense(location: location)).Contains("257"));
            Assert.Equal(!NibrsOffenseFields.UsesWeapons(code), entered.Contains("222"));
            Assert.Equal(NibrsOffenseFields.UsesWeapons(code), blank.Contains("221"));
            Assert.Equal(NibrsOffenseFields.MustBeCompleted(code), entered.Contains("256"));
            Assert.Equal(!NibrsOffenseFields.AllowsCyberspace(code), blank.Contains("205"));
            Assert.Equal(NibrsOffenseFields.RequiresCriminalActivity(code), blank.Contains("220"));
            Assert.Equal(NibrsOffenseFields.RequiresRelationships([code]), MissesRelationship(code));

            foreach (var weapon in NibrsCodes.WeaponForce.Codes.Select(c => c.Code))
            {
                var refused = Findings(code, NibrsTestIncident.Offense(weapons: [weapon])).Overlaps(["267", "269"]);
                Assert.True(NibrsOffenseFields.WeaponsNotAllowed(code).Contains(weapon) == refused, $"{code} with weapon {weapon}");
            }

            var onlyBias = NibrsOffenseFields.OnlyBiasMotivations(code);
            foreach (var bias in NibrsCodes.BiasMotivation.Codes.Select(c => c.Code))
            {
                var refused = Findings(code, NibrsTestIncident.Offense(bias: [bias])).Contains("270");
                Assert.True((onlyBias.Count > 0 && !onlyBias.Contains(bias)) == refused, $"{code} with bias {bias}");
            }
        }
    }

    /// <summary>
    /// The victim rules a screen reads for each offense are the ones the check applies to a person victim connected to it:
    /// injuries (419), the officer type (482) and each circumstance (419, 462, 463, 477).
    /// </summary>
    [Fact]
    public void TheCheck_AppliesEachOffensesVictimRules()
    {
        string[] circumstanceRules = ["419", "462", "463", "477"];
        foreach (var code in NibrsOffenseFields.IncidentOffenses.Select(o => o.Code))
        {
            Assert.Equal(!NibrsOffenseFields.UsesInjury([code]),
                VictimFindings(code, NibrsTestIncident.Person([code], injuries: ["M"])).Any(f => f.ErrorNumber == "419" && f.Message.StartsWith("Injury", StringComparison.Ordinal)));
            Assert.Equal(!NibrsOffenseFields.AllowsOfficerVictim([code]),
                VictimFindings(code, NibrsTestIncident.Person([code], type: NibrsCodes.VictimLawEnforcement)).Any(f => f.ErrorNumber == "482"));

            var allowed = NibrsOffenseFields.Circumstances([code]).Select(c => c.Code).ToHashSet();
            foreach (var circumstance in NibrsCodes.Circumstances.Codes.Select(c => c.Code))
            {
                var refused = VictimFindings(code, NibrsTestIncident.Person([code], circumstances: [circumstance]))
                    .Any(f => circumstanceRules.Contains(f.ErrorNumber) && (f.ErrorNumber != "419" || f.Message.StartsWith("Circumstances", StringComparison.Ordinal)));
                Assert.True(allowed.Contains(circumstance) != refused, $"{code} with circumstance {circumstance}");
            }
        }
    }

    private static IReadOnlyList<NibrsFinding> VictimFindings(string code, IncidentVictimDetails victim)
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense(code, NibrsTestIncident.Offense(), NibrsTestIncident.Context);
        var added = incident.AddVictim(victim, NibrsTestIncident.Context);
        return NibrsTestIncident.Check(incident).Where(f => f.ItemId == added.Id).ToList();
    }

    /// <summary>The numbers of the findings about the one offense of an incident that reports it with these details.</summary>
    private static HashSet<string> Findings(string code, IncidentOffenseDetails details)
    {
        var incident = NibrsTestIncident.Create();
        var offense = incident.AddOffense(code, details, NibrsTestIncident.Context);
        return NibrsTestIncident.Check(incident).Where(f => f.ItemId == offense.Id).Select(f => f.ErrorNumber).ToHashSet();
    }

    /// <summary>Whether the check asks for a person victim's relationship to a known offender of the offense.</summary>
    private static bool MissesRelationship(string code)
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense(code, NibrsTestIncident.Offense(), NibrsTestIncident.Context);
        incident.AddOffender(NibrsTestIncident.Offender(), NibrsTestIncident.Context);
        var victim = incident.AddVictim(NibrsTestIncident.Person([code]), NibrsTestIncident.Context);
        return NibrsTestIncident.Check(incident).Any(f => f.ItemId == victim.Id && f.Message.Contains("relationship (DE 35)", StringComparison.Ordinal));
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

    // ---------------------------------------------------------------------
    // Property (roadmap 1.10N, D8)
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("220", true)]
    [InlineData("23H", true)]
    [InlineData("100", true)]
    [InlineData("35A", true)]
    [InlineData("35B", true)]
    [InlineData("39D", true)]
    [InlineData("510", true)]
    [InlineData("13A", false)]
    [InlineData("11A", false)]
    [InlineData("520", false)]
    [InlineData("26H", false)] // federal and tribal only
    public void UsesProperty_TheCrimesAgainstPropertyKidnappingDrugsAndGambling(string code, bool expected) =>
        Assert.Equal(expected, NibrsOffenseFields.UsesProperty(code));

    [Fact]
    public void UsesProperty_IsEveryLocalCrimeAgainstPropertyWith100DrugsAndGambling()
    {
        // Error 074's list read against the offense catalog, so the table and the catalog cannot drift apart.
        var expected = NibrsOffenseFields.IncidentOffenses
            .Where(o => o.CrimeAgainst == "Property" || o.Code is "100" or "35A" or "35B" || o.Code.StartsWith("39", StringComparison.Ordinal))
            .Select(o => o.Code)
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, NibrsOffenseFields.IncidentOffenses.Select(o => o.Code).Where(NibrsOffenseFields.UsesProperty).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("23H", "A", "1,8")]
    [InlineData("23H", "C", "")]
    [InlineData("23H", "U", "")]      // D21: unfounded counts as completed
    [InlineData("23H", null, "1,8")]  // DE 7 not answered yet: both, until it says otherwise
    [InlineData("220", "C", "1,8")]
    [InlineData("100", "A", "1,8")]
    [InlineData("100", "C", "1,8")]
    [InlineData("35A", "A", "1,8")]
    [InlineData("35B", "A", "1,8")]
    [InlineData("510", "C", "1,8")]
    [InlineData("35A", "C", "1")]
    [InlineData("35B", "C", "1")]
    [InlineData("280", "C", "1")]
    [InlineData("280", "A", "1,8")]
    [InlineData("200", "C", "")]
    [InlineData("39A", "C", "")]
    [InlineData("13A", "A", "")]
    public void PropertyLossAnswers_FollowError081(string code, string? attemptedCompleted, string expected) =>
        Assert.Equal(expected, string.Join(",", NibrsOffenseFields.PropertyLossAnswers(code, attemptedCompleted).Select(c => c.Code)));
}
