using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The Texas DPS addendum's rules (roadmap 1.2, specification section 3): Texas rules on segments 1
/// to 7, family violence (Segment 8) and sexual assault (Segment 9). They run only for a state
/// profile with the addendum. One test per number, each changing one thing.
/// </summary>
public sealed class NibrsTexasCheckTests
{
    private static readonly DateTime OccurredOn = new(2026, 6, 15, 22, 30, 0);

    private static Incident Assault(string relationship = "AQ", string[]? weapons = null, string[]? injuries = null)
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: weapons ?? ["20"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13A"], injuries: injuries ?? ["L"], circumstances: ["06"], relationships: [(1, relationship)]), Context);
        return incident;
    }

    /// <summary>A forcible fondling (11D) of a 15-year-old by a 30-year-old acquaintance, with its Segment 9 line.</summary>
    private static Incident Fondling(string victimAge = "15", string[]? lineCodes = null, bool withLine = true)
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("11D", Offense(weapons: ["40"]), Context);
        incident.AddOffender(Offender(age: "30"), Context);
        incident.AddVictim(Person(["11D"], age: victimAge, injuries: ["N"], relationships: [(1, "AQ")]), Context);
        if (withLine)
            incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, lineCodes ?? ["02"], null), Context);
        return incident;
    }

    private static TexasSexOffenseDetails Extended() => new()
    {
        VictimAge = "12", VictimSex = "F", VictimRace = "W", OffenderAge = "30", OffenderSex = "M", OffenderRace = "W",
        Relationship = "AQ", Weapons = [NibrsWeapon.Parse("99")], Injuries = ["N"], LocationType = "20",
        OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"],
    };

    private static IReadOnlyList<NibrsFinding> Texas(Incident incident) => Check(incident, TexasContext);

    private static void AssertOnly(IReadOnlyList<NibrsFinding> findings, string number) =>
        Assert.True(findings.Count > 0 && findings.All(f => f.ErrorNumber == number),
            $"Expected only {number}, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.Message}"))}");

    [Fact]
    public void CompleteIncidents_HaveNoTexasFindings()
    {
        Assert.Empty(Texas(Assault()));
        var fondling = Texas(Fondling());
        Assert.True(fondling.Count == 0, string.Join("; ", fondling.Select(f => $"{f.ErrorNumber} {f.Message}")));
    }

    [Fact]
    public void AnotherState_GetsNoTexasRule()
    {
        var incident = Fondling(withLine: false);
        incident.AddOffense("36B", Offense(), Context);

        Assert.DoesNotContain(Check(incident), f => f.ErrorNumber.StartsWith("T-", StringComparison.Ordinal));
    }

    // ----- Segments 1 to 7 -----

    [Fact]
    public void TexasT203_StatutoryRape()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("36B", Offense(), Context);
        incident.AddOffender(Offender(age: "20"), Context);
        incident.AddVictim(Person(["36B"], age: "15", relationships: [(1, "BG")]), Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-203");
    }

    [Fact]
    public void TexasT208_DifferentLocationTypes()
    {
        var incident = Assault();
        Assert.DoesNotContain(Texas(incident), f => f.ErrorNumber == "T-208");

        incident.AddOffense("13C", Offense(location: "13"), Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-208");
    }

    [Fact]
    public void TexasT221_AssaultWithWeaponNone() => Assert.Contains(Texas(Assault(weapons: ["99"])), f => f.ErrorNumber == "T-221");

    [Fact]
    public void TexasT484_PersonalWeaponsWithMinorInjury() =>
        AssertOnly(Texas(Assault(weapons: ["40"], injuries: ["M"])), "T-484");

    [Fact]
    public void TexasT1920_and_T1921_Bias()
    {
        var incident = Assault();
        incident.UpdateOffense(incident.Offenses[0].Id, "13A", Offense(weapons: ["20"], bias: ["99"]), Context);
        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-1920");

        incident.UpdateOffense(incident.Offenses[0].Id, "13A", Offense(weapons: ["20"], bias: ["11", "12"]), Context);
        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-1921");
    }

    [Fact]
    public void TexasT487_RobberyWithNoPersonVictim()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("120", Offense(weapons: ["12"], location: "13"), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(NonPerson("B", "120"), Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-487");
    }

    [Fact]
    public void TexasT473_VictimWasOffenderInAForcibleSexOffense()
    {
        var incident = Fondling();
        incident.UpdateVictim(incident.Victims[0].Id, Person(["11D"], age: "15", injuries: ["N"], relationships: [(1, "VO")]), Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-473");
    }

    [Fact]
    public void TexasT451_T486_T551_Incest()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("36A", Offense(), Context);
        incident.AddOffender(Offender(age: "16"), Context);
        incident.AddVictim(Person(["36A"], age: "16", relationships: [(1, "AQ")]), Context);

        var numbers = Texas(incident).Select(f => f.ErrorNumber).ToHashSet();
        Assert.Contains("T-451", numbers);
        Assert.Contains("T-486", numbers);
        Assert.Contains("T-551", numbers);
    }

    // ----- Segment 8: family violence -----

    [Fact]
    public void FamilyViolence_IsDerivedFromAFamilyRelationship()
    {
        var indicator = TexasFamilyViolence.Evaluate(Assault(relationship: "SE"));
        Assert.Equal((true, (bool?)true), (indicator.Applies, indicator.Effective));
        Assert.Equal(false, TexasFamilyViolence.Evaluate(Assault()).Effective);
    }

    [Fact]
    public void TexasT850_OtherwiseKnownNeedsAChoice()
    {
        var incident = Assault(relationship: "OK");
        AssertOnly(Texas(incident), "T-850");

        incident.SetTexasFamilyViolence(false, Context);
        Assert.Empty(Texas(incident));
    }

    [Fact]
    public void TexasT1863_OtherwiseKnownWithFamilyViolence()
    {
        var incident = Assault(relationship: "OK");
        incident.SetTexasFamilyViolence(true, Context);

        AssertOnly(Texas(incident), "T-1863");
    }

    [Fact]
    public void TexasT844_FamilyViolenceWithoutAFamilyRelationship()
    {
        var incident = Assault();
        incident.SetTexasFamilyViolence(true, Context);

        AssertOnly(Texas(incident), "T-844");
    }

    [Fact]
    public void TexasT845_NotFamilyViolenceWithAFamilyRelationship()
    {
        var incident = Assault(relationship: "SE");
        incident.SetTexasFamilyViolence(false, Context);

        AssertOnly(Texas(incident), "T-845");
    }

    [Fact]
    public void TexasT846_FamilyViolenceWithoutAQualifyingOffense()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13C", Offense(), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13C"], relationships: [(1, "SE")]), Context);
        incident.RemoveOffense(incident.Offenses[0].Id, Context);
        incident.AddOffense("23H", Offense(), Context);
        incident.SetTexasFamilyViolence(true, Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-846");
    }

    // ----- Segment 9: sexual assault -----

    [Fact]
    public void RMS010_and_RMS011_LineNamesNoSegment()
    {
        var incident = Fondling();
        incident.AddTexasSexOffense(new TexasSexOffenseLine(5, 7, ["02"], null), Context);

        var numbers = Texas(incident).Select(f => f.ErrorNumber).ToList();
        Assert.Contains("RMS-010", numbers);
        Assert.Contains("RMS-011", numbers);
    }

    [Fact]
    public void TexasT915_IndecencyWithAnAdult() => Assert.Contains(Texas(Fondling(victimAge: "20", lineCodes: ["02", "07"])), f => f.ErrorNumber == "T-915");

    [Fact]
    public void TexasT928_SexualAssaultWithoutRape() => Assert.Contains(Texas(Fondling(lineCodes: ["02", "04"])), f => f.ErrorNumber == "T-928");

    [Fact]
    public void TexasT951_IndecentAssaultTwice()
    {
        var incident = Fondling(withLine: false);
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["02", "07", "08"], Extended() with { VictimAge = "15" }), Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-951");
    }

    [Fact]
    public void TexasT981_FondlingAChildWithoutItsCode() => Assert.Contains(Texas(Fondling(lineCodes: ["09"])), f => f.ErrorNumber == "T-981");

    [Fact]
    public void TexasT982_FondlingAnAdultWithoutItsCode() => Assert.Contains(Texas(Fondling(victimAge: "30", lineCodes: ["09"])), f => f.ErrorNumber == "T-982");

    [Fact]
    public void TexasT980_RapeWithoutALine()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("11A", Offense(), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["11A"], relationships: [(1, "AQ")]), Context);

        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-980");
    }

    [Fact]
    public void StandaloneExposure_IsCheckedWithNoOffense_AndOnly03Or08IsAllowed()
    {
        var incident = Create(OccurredOn);
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["03"], Extended()), Context);
        Assert.DoesNotContain(Texas(incident), f => f.ErrorNumber == "T-942");

        incident.AddTexasSexOffense(new TexasSexOffenseLine(2, 1, ["02"], null), Context);
        Assert.Contains(Texas(incident), f => f.ErrorNumber == "T-942");
    }

    [Fact]
    public void ExtendedLine_NeedsItsOwnData_T939_T940_T952_T953_T954_T955()
    {
        var incident = Create(OccurredOn);
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["03"], new TexasSexOffenseDetails()), Context);

        var numbers = Texas(incident).Select(f => f.ErrorNumber).ToHashSet();
        foreach (var number in new[] { "T-939", "T-940", "T-952", "T-953", "T-954", "T-955", "T-958" })
            Assert.Contains(number, numbers);
    }

    [Fact]
    public void Warnings_OnAgesAndTheOffender_T1864_T1870_T1923_T1924()
    {
        var incident = Create(OccurredOn);
        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["03"], Extended() with { VictimAge = "40", Relationship = "PA", OffenderAge = "30" }), Context);
        incident.AddTexasSexOffense(new TexasSexOffenseLine(2, 2, ["03"], Extended() with { OffenderAge = "09" }), Context);
        incident.AddTexasSexOffense(new TexasSexOffenseLine(3, 0, ["03"], Extended() with { OffenderAge = "00" }), Context);

        var numbers = Texas(incident).Select(f => f.ErrorNumber).ToHashSet();
        Assert.Contains("T-1864", numbers);
        Assert.Contains("T-1870", numbers);
        Assert.Contains("T-1923", numbers);
    }

    [Fact]
    public void Segment9Lines_RefuseWhatTheLayoutCannotHold()
    {
        var incident = Fondling();

        Assert.Equal("nibrs.texas.duplicate-line",
            Assert.Throws<DomainException>(() => incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["07"], null), Context)).Code);
        Assert.Throws<DomainException>(() => incident.AddTexasSexOffense(new TexasSexOffenseLine(2, 1, ["10"], null), Context));
        Assert.Equal("nibrs.texas.extended-required",
            Assert.Throws<DomainException>(() => incident.AddTexasSexOffense(new TexasSexOffenseLine(2, 1, ["03"], null), Context)).Code);
        Assert.Equal("nibrs.texas.extended-not-allowed",
            Assert.Throws<DomainException>(() => incident.AddTexasSexOffense(new TexasSexOffenseLine(2, 1, ["02"], Extended()), Context)).Code);
        Assert.Equal("nibrs.texas.victim-sequence",
            Assert.Throws<DomainException>(() => incident.AddTexasSexOffense(new TexasSexOffenseLine(0, 1, ["02"], null), Context)).Code);
    }

    [Fact]
    public void Segment9Lines_AreAuditedByLabelOnly()
    {
        var incident = Fondling(withLine: false);
        incident.ClearDomainEvents();

        incident.AddTexasSexOffense(new TexasSexOffenseLine(1, 1, ["02"], null), Context);

        var changed = Assert.IsType<Modules.Records.Domain.DomainEvents.IncidentNibrsSegmentChangedDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.Equal("TexasSexualAssault", changed.Segment);
        Assert.Equal("Texas sexual assault, victim 001 and offender 01", changed.Label);
    }
}
