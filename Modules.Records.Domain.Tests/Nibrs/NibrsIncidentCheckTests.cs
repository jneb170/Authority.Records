using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The NIBRS check, one test per FBI error number. Each starts from an incident the FBI would
/// accept and changes one thing.
/// </summary>
public sealed class NibrsIncidentCheckTests
{
    private static readonly DateTime OccurredOn = new(2026, 6, 15, 22, 30, 0);

    /// <summary>An aggravated assault with a knife by a boyfriend on one victim, complete.</summary>
    private static (Incident Incident, IncidentOffense Offense, IncidentVictim Victim, IncidentOffender Offender) Assault()
    {
        var incident = Create(OccurredOn);
        var offense = incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        var offender = incident.AddOffender(Offender(), Context);
        var victim = incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["06"], relationships: [(1, "BG")]), Context);
        return (incident, offense, victim, offender);
    }

    private static List<string> Numbers(Incident incident) =>
        Check(incident).Select(f => f.ErrorNumber).ToList();

    private static void AssertOnly(Incident incident, string number)
    {
        var findings = Check(incident);
        Assert.True(findings.Count > 0 && findings.All(f => f.ErrorNumber == number),
            $"Expected only {number}, got: {string.Join("; ", findings.Select(f => $"{f.ErrorNumber} {f.Message}"))}");
    }

    [Fact]
    public void CompleteIncident_HasNoFindings()
    {
        Assert.Empty(Check(Assault().Incident));
    }

    [Fact]
    public void NoOffenses_IsNotAGroupAReportYet_NoFindings()
    {
        var incident = Create();
        incident.AddOffender(Offender(), Context);

        Assert.Empty(Check(incident));
    }

    [Fact]
    public void EveryRuleNumber_IsInTheRuleTable()
    {
        Assert.Equal(NibrsRules.All.Count, NibrsRules.All.Select(r => r.Number).Distinct().Count());
        Assert.All(NibrsRules.All, r => Assert.Matches(r.Source switch
        {
            NibrsRuleSource.Fbi => "^[0-9]{3,4}$",
            NibrsRuleSource.TexasDps => "^T-[0-9]{3,4}$",
            _ => "^RMS-[0-9]{3}$",
        }, r.Number));
    }

    // ---------------------------------------------------------------------
    // Incident and structure
    // ---------------------------------------------------------------------

    [Fact]
    public void Error075_MissingVictimAndOffender()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);

        var findings = Check(incident);

        Assert.Equal(2, findings.Count(f => f.ErrorNumber == "075"));
    }

    [Fact]
    public void Error065_OffenseWithoutVictim()
    {
        var (incident, _, _, _) = Assault();
        incident.AddOffense("290", Offense(), Context);

        AssertOnly(incident, "065");
    }

    [Fact]
    public void Error266_JustifiableHomicideWithAnotherOffense()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09C", Offense(weapons: ["12"]), Context);
        incident.AddOffense("290", Offense(), Context);

        Assert.Contains("266", Numbers(incident));
    }

    [Fact]
    public void Error080_SocietyOnlyIncidentWithTwoVictims()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("35A", Offense(activities: ["P"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(NonPerson("S", "35A"), Context);
        incident.AddVictim(NonPerson("S", "35A"), Context);

        AssertOnly(incident, "080");
    }

    [Fact]
    public void Error559_JustifiableHomicideWithNoKnownOffender()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09C", Offense(weapons: ["12"]), Context);
        incident.AddOffender(Offender(age: "00", sex: "U", race: "U"), Context);
        incident.AddVictim(Person(["09C"], sex: "M", injuries: ["G"], circumstances: ["21"], relationships: [(1, "RU")]) with
        {
            JustifiableHomicideCircumstance = "A",
        }, Context);

        AssertOnly(incident, "559");
    }

    [Fact]
    public void Error490_OfficerAssaultedWithoutIncidentDate()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(weapons: ["40"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13B"], type: "L", injuries: ["M"], relationships: [(1, "ST")]) with
        {
            OfficerActivity = "04",
            OfficerAssignment = "G",
        }, Context);

        AssertOnly(incident, "490");
    }

    // ---------------------------------------------------------------------
    // Offense segment
    // ---------------------------------------------------------------------

    [Fact]
    public void Error201_BlankMandatoryOffenseFields()
    {
        var (incident, offense, _, _) = Assault();
        incident.UpdateOffense(offense.Id, "13A", new IncidentOffenseDetails { Weapons = [new NibrsWeapon("20")] }, Context);

        var findings = Check(incident);

        Assert.Equal(4, findings.Count(f => f.ErrorNumber == "201")); // DE 7, 8, 8A, 9
        Assert.All(findings, f => Assert.Equal(offense.Id, f.ItemId));
    }

    [Fact]
    public void Error256_AttemptedAssault()
    {
        var (incident, offense, _, _) = Assault();
        incident.UpdateOffense(offense.Id, "13A", Offense(attemptedCompleted: "A", weapons: ["20"]), Context);

        AssertOnly(incident, "256");
    }

    [Fact]
    public void Error205_CyberspaceForAnAssault()
    {
        var (incident, offense, _, _) = Assault();
        incident.UpdateOffense(offense.Id, "13A", Offense(location: "58", weapons: ["20"]), Context);

        AssertOnly(incident, "205");
    }

    [Fact]
    public void Error257_HotelBurglaryWithoutPremisesEntered()
    {
        var incident = BurglaryOf(location: "14", premises: null);

        AssertOnly(incident, "257");
    }

    [Fact]
    public void Error252_PremisesEnteredForAResidence()
    {
        var incident = BurglaryOf(location: "20", premises: 2);

        AssertOnly(incident, "252");
    }

    [Fact]
    public void Error253_BurglaryWithoutMethodOfEntry()
    {
        var incident = BurglaryOf(location: "20", premises: null, methodOfEntry: null);

        AssertOnly(incident, "253");
    }

    [Fact]
    public void Error254_MethodOfEntryOnAnAssault()
    {
        var (incident, offense, _, _) = Assault();
        incident.UpdateOffense(offense.Id, "13A", Offense(weapons: ["20"], methodOfEntry: "F"), Context);

        AssertOnly(incident, "254");
    }

    [Fact]
    public void Error220_DrugOffenseWithoutCriminalActivity()
    {
        AssertOnly(DrugIncident([]), "220");
    }

    [Fact]
    public void Error219_DrugOffenseWithOnlyAGangCode()
    {
        AssertOnly(DrugIncident(["G"]), "219");
    }

    [Fact]
    public void Error219_PossessingOnABurglary_WhichTakesGangCodesOnly()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        var burglary = incident.Offenses.Single();
        incident.UpdateOffense(burglary.Id, "220", Offense(methodOfEntry: "F", activities: ["P"]), Context);

        AssertOnly(incident, "219");
    }

    [Fact]
    public void DrugOffenseWithPossessing_HasNoFindings()
    {
        Assert.Empty(Check(DrugIncident(["P", "J"])));
    }

    [Fact]
    public void Error221_AssaultWithoutWeapon()
    {
        var (incident, offense, _, _) = Assault();
        incident.UpdateOffense(offense.Id, "13A", Offense(), Context);

        AssertOnly(incident, "221");
    }

    [Fact]
    public void Error222_WeaponOnABurglary()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        var burglary = incident.Offenses.Single();
        incident.UpdateOffense(burglary.Id, "220", Offense(methodOfEntry: "F", weapons: ["30"]), Context);

        AssertOnly(incident, "222");
    }

    [Fact]
    public void Error267_HomicideWithNoWeapon()
    {
        var incident = Murder(weapons: ["99"]);

        AssertOnly(incident, "267");
    }

    [Fact]
    public void Error269_SimpleAssaultWithAHandgun()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13B", Offense(weapons: ["12"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13B"], injuries: ["M"], relationships: [(1, "ST")]), Context);

        AssertOnly(incident, "269");
    }

    [Fact]
    public void Error270_JustifiableHomicideWithBias()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09C", Offense(weapons: ["12"], bias: ["99"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["09C"], sex: "M", injuries: ["G"], circumstances: ["20"], relationships: [(1, "ST")]) with
        {
            JustifiableHomicideCircumstance = "C",
        }, Context);

        AssertOnly(incident, "270");
    }

    // ---------------------------------------------------------------------
    // Victim segment
    // ---------------------------------------------------------------------

    [Fact]
    public void Error401_VictimNotConnectedToAnyOffense()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, Person([]), Context);

        var numbers = Numbers(incident);
        Assert.Contains("401", numbers);
        Assert.Contains("065", numbers); // and the offense now has no victim
    }

    [Fact]
    public void Error401_AggravatedAssaultWithoutCircumstances()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Circumstances = [] }, Context);

        AssertOnly(incident, "401");
    }

    [Fact]
    public void Error401_AssaultWithoutInjury()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Injuries = [] }, Context);

        AssertOnly(incident, "401");
    }

    [Fact]
    public void Error401_PersonCrimeWithoutRelationshipToAKnownOffender()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Relationships = [] }, Context);

        var finding = Assert.Single(Check(incident));
        Assert.Equal("401", finding.ErrorNumber);
        Assert.Contains("01", finding.Message);
    }

    [Fact]
    public void UnknownOffender_NeedsNoRelationship()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13A", Offense(weapons: ["20"]), Context);
        incident.AddUnknownOffender(Context);
        incident.AddVictim(Person(["13A"], injuries: ["L"], circumstances: ["10"]), Context);

        Assert.Empty(Check(incident));
    }

    [Fact]
    public void PropertyCrime_RelationshipIsOptional()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        Assert.Empty(Check(incident));
    }

    [Fact]
    public void Error419_InjuryOnABurglaryVictim()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, victim.Details with { Injuries = ["M"] }, Context);

        AssertOnly(incident, "419");
    }

    [Fact]
    public void Error419_CircumstancesOnASimpleAssault()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13B", Offense(weapons: ["40"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13B"], injuries: ["M"], circumstances: ["01"], relationships: [(1, "ST")]), Context);

        AssertOnly(incident, "419");
    }

    [Fact]
    public void Error462_MercyKillingOnAnAggravatedAssault()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Circumstances = ["07"] }, Context);

        AssertOnly(incident, "462");
    }

    [Fact]
    public void Error463_JustifiableHomicideWithAnArgumentCircumstance()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09C", Offense(weapons: ["12"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["09C"], sex: "M", injuries: ["G"], circumstances: ["01"], relationships: [(1, "ST")]), Context);

        AssertOnly(incident, "463");
    }

    [Fact]
    public void Error477_NegligentManslaughterCodeOnAMurder()
    {
        var incident = Murder(weapons: ["12"], circumstances: ["31"]);

        AssertOnly(incident, "477");
    }

    [Fact]
    public void Error455_JustifiableHomicideWithoutAdditionalCircumstance()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09C", Offense(weapons: ["12"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["09C"], sex: "M", injuries: ["G"], circumstances: ["21"], relationships: [(1, "ST")]), Context);

        AssertOnly(incident, "455");
    }

    [Fact]
    public void Error457_AdditionalCircumstanceWithoutJustifiableHomicide()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { JustifiableHomicideCircumstance = "C" }, Context);

        AssertOnly(incident, "457");
    }

    [Fact]
    public void Error453_IndividualVictimWithoutAgeSexRace()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Age = null, Race = null }, Context);

        var finding = Assert.Single(Check(incident));
        Assert.Equal("453", finding.ErrorNumber);
        Assert.Contains("age and race", finding.Message);
    }

    [Fact]
    public void Error454_OfficerVictimWithoutActivityAndAssignment()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { VictimType = "L" }, Context);

        AssertOnly(incident, "454");
    }

    [Fact]
    public void Error458_BusinessVictimWithPersonDetails()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, victim.Details with { VictimType = "B" }, Context);

        AssertOnly(incident, "458");
    }

    [Fact]
    public void Error483_OfficerDetailsOnAnIndividual()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { OfficerActivity = "01" }, Context);

        AssertOnly(incident, "483");
    }

    [Fact]
    public void Error452_OfficerVictimAged16()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with
        {
            VictimType = "L",
            Age = "16",
            OfficerActivity = "01",
            OfficerAssignment = "F",
        }, Context);

        AssertOnly(incident, "452");
    }

    [Fact]
    public void Error464_BusinessAsVictimOfAnAssault()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, NonPerson("B", "13A") with { Circumstances = ["06"] }, Context);

        AssertOnly(incident, "464");
    }

    [Fact]
    public void Error465_IndividualAsVictimOfADrugOffense()
    {
        var incident = DrugIncident(["P"]);
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, Person(["35A"]), Context);

        var numbers = Numbers(incident);
        Assert.Contains("465", numbers);
        Assert.Contains("080", numbers);
    }

    [Fact]
    public void Error467_SocietyAsVictimOfABurglary()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, NonPerson("S", "220"), Context);

        AssertOnly(incident, "467");
    }

    [Fact]
    public void Error469_RapeVictimOfUnknownSex()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("11A", Offense(weapons: ["40"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["11A"], sex: "U", injuries: ["N"], relationships: [(1, "AQ")]), Context);

        AssertOnly(incident, "469");
    }

    [Fact]
    public void Warning481_StatutoryRapeVictimAged19()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("36B", Offense(), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["36B"], age: "19", relationships: [(1, "BG")]), Context);

        var finding = Assert.Single(Check(incident));
        Assert.Equal(("481", NibrsFindingSeverity.Warning), (finding.ErrorNumber, finding.Severity));
    }

    [Fact]
    public void Error482_OfficerAsVictimOfABurglary()
    {
        var incident = BurglaryOf(location: "20", premises: null);
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, victim.Details with { VictimType = "L", OfficerActivity = "02", OfficerAssignment = "F" }, Context);

        AssertOnly(incident, "482");
    }

    [Fact]
    public void Error478_MurderAndAggravatedAssaultOnTheSameVictim()
    {
        var incident = Murder(weapons: ["12"]);
        incident.AddOffense("13A", Offense(weapons: ["12"]), Context);
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, victim.Details with { OffenseCodes = ["09A", "13A"] }, Context);

        AssertOnly(incident, "478");
    }

    [Fact]
    public void Error479_SimpleAssaultWithABrokenBone()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13B", Offense(weapons: ["40"]), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13B"], injuries: ["B"], relationships: [(1, "ST")]), Context);

        AssertOnly(incident, "479");
    }

    // ---------------------------------------------------------------------
    // Relationships
    // ---------------------------------------------------------------------

    [Fact]
    public void Error470_VictimWasOffenderWithOneVictim()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Relationships = [new NibrsRelationship(1, "VO")] }, Context);

        AssertOnly(incident, "470");
    }

    [Fact]
    public void Error471_VictimWasOffenderForTwoOffenders()
    {
        var incident = Brawl();
        var first = incident.Victims[0];
        incident.UpdateVictim(first.Id, first.Details with
        {
            Relationships = [new NibrsRelationship(1, "VO"), new NibrsRelationship(2, "VO")],
        }, Context);

        Assert.Contains("471", Numbers(incident));
    }

    [Fact]
    public void Error474_TwoVictimsBothVictimWasOffenderForTheSameOffender()
    {
        var incident = Brawl();
        var second = incident.Victims[1];
        incident.UpdateVictim(second.Id, second.Details with
        {
            Relationships = [new NibrsRelationship(1, "VO"), new NibrsRelationship(2, "AQ")],
        }, Context);

        AssertOnly(incident, "474");
    }

    [Fact]
    public void Brawl_EachVictimWasTheOtherOffender_HasNoFindings()
    {
        Assert.Empty(Check(Brawl()));
    }

    [Fact]
    public void Error472_UnknownLookingOffenderWithAKnownRelationship()
    {
        var (incident, _, _, offender) = Assault();
        incident.UpdateOffender(offender.Id, Offender(age: "00", sex: "U", race: "U"), Context);

        AssertOnly(incident, "472");
    }

    [Fact]
    public void Error476_TwoSpousesOfOneOffender()
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Relationships = [new NibrsRelationship(1, "SE")] }, Context);
        incident.AddVictim(Person(["13A"], age: "28", injuries: ["M"], circumstances: ["06"], relationships: [(1, "SE")]), Context);

        AssertOnly(incident, "476");
    }

    [Theory]
    [InlineData("12")]
    [InlineData("1015")] // stored as the average, 12
    public void Error450_SpouseVictimUnder13(string age)
    {
        var (incident, _, victim, _) = Assault();
        incident.UpdateVictim(victim.Id, victim.Details with { Age = age, Relationships = [new NibrsRelationship(1, "SE")] }, Context);

        AssertOnly(incident, "450");
    }

    [Theory]
    [InlineData("12")]
    [InlineData("1015")]
    public void Error550_SpouseOffenderUnder13(string age)
    {
        var (incident, _, victim, offender) = Assault();
        incident.UpdateOffender(offender.Id, Offender(age: age), Context);
        incident.UpdateVictim(victim.Id, victim.Details with { Relationships = [new NibrsRelationship(1, "SE")] }, Context);

        AssertOnly(incident, "550");
    }

    [Fact]
    public void Error450And550_ReadTheAverageOfARange()
    {
        // "1216" reaches down to 12 but is stored as 14, so neither edit applies.
        var (incident, _, victim, offender) = Assault();
        incident.UpdateOffender(offender.Id, Offender(age: "1216"), Context);
        incident.UpdateVictim(victim.Id, victim.Details with { Age = "1216", Relationships = [new NibrsRelationship(1, "SE")] }, Context);

        Assert.DoesNotContain(Check(incident), f => f.ErrorNumber is "450" or "550");
    }

    // ---------------------------------------------------------------------
    // Builders
    // ---------------------------------------------------------------------

    private static Incident BurglaryOf(string location, int? premises, string? methodOfEntry = "F")
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("220", Offense(location: location, premises: premises, methodOfEntry: methodOfEntry), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["220"]), Context);
        return incident;
    }

    private static Incident DrugIncident(string[] activities)
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("35A", Offense(location: "13", activities: activities), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(NonPerson("S", "35A"), Context);
        return incident;
    }

    /// <summary>A murder; the victim's injury is a gunshot wound when a firearm is among the weapons, otherwise other major injury.</summary>
    private static Incident Murder(string[] weapons, string[]? circumstances = null)
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("09A", Offense(weapons: weapons), Context);
        incident.AddOffender(Offender(), Context);
        var injury = weapons.Any(w => NibrsCodes.FirearmWeapons.Contains(w[..2])) ? "G" : "O";
        incident.AddVictim(Person(["09A"], sex: "M", injuries: [injury], circumstances: circumstances ?? ["01"], relationships: [(1, "AQ")]), Context);
        return incident;
    }

    /// <summary>Two people fought: each is a victim, and each was the other's offender.</summary>
    private static Incident Brawl()
    {
        var incident = Create(OccurredOn);
        incident.AddOffense("13B", Offense(weapons: ["40"]), Context);
        incident.AddOffender(Offender(age: "30", sex: "F", race: "W"), Context);
        incident.AddOffender(Offender(), Context);
        incident.AddVictim(Person(["13B"], injuries: ["M"], relationships: [(1, "VO"), (2, "AQ")]), Context);
        incident.AddVictim(Person(["13B"], age: "25", sex: "M", race: "B", injuries: ["M"], relationships: [(1, "AQ"), (2, "VO")]), Context);
        return incident;
    }
}
