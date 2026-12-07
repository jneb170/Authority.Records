using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// The value rules a screen reads (GET /nibrs/code-lists: how many values an element takes, which stand alone, which
/// exclude others) are the ones the saves enforce: each is tested against the save it describes.
/// </summary>
public sealed class NibrsCodeRulesTests
{
    public static TheoryData<string> MultiValuedLists => new() { "DE 8", "DE 8A", "DE 12", "DE 13", "DE 31", "DE 33" };

    private static (NibrsCodeList List, int Max, Func<IReadOnlyList<string>, object> Save) Element(string dataElement) => dataElement switch
    {
        "DE 8" => (NibrsCodes.OffenderSuspectedOfUsing, NibrsCodeRules.MaxSuspectedOfUsing,
            codes => Offense(new IncidentOffenseDetails { OffenderSuspectedOfUsing = [.. codes] })),
        "DE 8A" => (NibrsCodes.BiasMotivation, NibrsCodeRules.MaxBiasMotivations,
            codes => Offense(new IncidentOffenseDetails { BiasMotivations = [.. codes] })),
        "DE 12" => (NibrsCodes.CriminalActivity, NibrsCodeRules.MaxCriminalActivities, codes => NibrsCodeRules.CriminalActivities(codes)),
        "DE 13" => (NibrsCodes.WeaponForce, NibrsCodeRules.MaxWeapons,
            codes => Offense(new IncidentOffenseDetails { Weapons = [.. codes.Select(c => new NibrsWeapon(c))] })),
        "DE 31" => (NibrsCodes.Circumstances, NibrsCodeRules.MaxCircumstances, codes => NibrsCodeRules.Circumstances(codes)),
        "DE 33" => (NibrsCodes.Injury, NibrsCodeRules.MaxInjuries, codes => Victim(new IncidentVictimDetails { VictimType = "I", Injuries = [.. codes] })),
        _ => throw new ArgumentOutOfRangeException(nameof(dataElement)),
    };

    private static object Offense(IncidentOffenseDetails details)
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("13A", details, NibrsTestIncident.Context);
        return incident;
    }

    private static object Victim(IncidentVictimDetails details)
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("13A", new IncidentOffenseDetails(), NibrsTestIncident.Context);
        incident.AddVictim(details with { OffenseCodes = ["13A"] }, NibrsTestIncident.Context);
        return incident;
    }

    [Theory]
    [MemberData(nameof(MultiValuedLists))]
    public void TheMaximum_IsTheNumberTheSaveTakes(string dataElement)
    {
        var (list, max, save) = Element(dataElement);
        var values = list.Codes.Select(c => c.Code).Where(c => !NibrsCodeRules.StandsAlone(list, c)).ToList();
        if (ReferenceEquals(list, NibrsCodes.CriminalActivity))
            values = values.Where(c => !NibrsCodeRules.CriminalActivityExclusions.Values.Any(set => set.Contains(c))).ToList();

        save(values.Take(max).ToList());
        var tooMany = Assert.Throws<DomainException>(() => save(values.Take(max + 1).ToList()));
        Assert.Equal("nibrs.value.too-many", tooMany.Code);
    }

    [Theory]
    [MemberData(nameof(MultiValuedLists))]
    public void AValueStandsAlone_ExactlyWhenTheSaveRefusesItWithAnother(string dataElement)
    {
        var (list, _, save) = Element(dataElement);
        var codes = list.Codes.Select(c => c.Code).ToList();
        foreach (var a in codes)
        {
            foreach (var b in codes.Where(b => b != a))
            {
                var excluded = NibrsCodeRules.CriminalActivityExclusions.TryGetValue(a, out var notWithA) && ReferenceEquals(list, NibrsCodes.CriminalActivity) && notWithA.Contains(b)
                    || NibrsCodeRules.CriminalActivityExclusions.TryGetValue(b, out var notWithB) && ReferenceEquals(list, NibrsCodes.CriminalActivity) && notWithB.Contains(a);
                var refused = NibrsCodeRules.StandsAlone(list, a) || NibrsCodeRules.StandsAlone(list, b) || excluded;
                var error = Record.Exception(() => save([a, b]));
                if (refused)
                    Assert.Equal("nibrs.value.mutually-exclusive", Assert.IsType<DomainException>(error).Code);
                else
                    Assert.Null(error);
            }
        }
    }

    [Fact]
    public void TheAgeCodes_AreAcceptedForAVictim_AndTheVictimOnlyOnesRefusedForAnOffender()
    {
        Assert.Equal(["NN", "NB", "BB"], NibrsAge.Codes.Codes.Select(c => c.Code).Where(NibrsAge.VictimOnlyCodes.Contains));
        foreach (var code in NibrsAge.Codes.Codes.Select(c => c.Code))
        {
            Assert.True(NibrsAge.TryParse(code, allowInfantCodes: true, out _, out _), code);
            Assert.Equal(!NibrsAge.VictimOnlyCodes.Contains(code), NibrsAge.TryParse(code, allowInfantCodes: false, out _, out _));
        }
    }

    [Fact]
    public void TheValuesThatStandAlone_AreTheListsMutuallyExclusiveOnes_AndDE31sJustifiableAndNegligentCircumstances()
    {
        Assert.Equal(["88", "99"], NibrsCodes.BiasMotivation.Codes.Select(c => c.Code).Where(c => NibrsCodeRules.StandsAlone(NibrsCodes.BiasMotivation, c)));
        Assert.Equal(["99"], NibrsCodes.WeaponForce.Codes.Select(c => c.Code).Where(c => NibrsCodeRules.StandsAlone(NibrsCodes.WeaponForce, c)));
        Assert.Equal(["10", "20", "21", "30", "31", "32", "33", "34"],
            NibrsCodes.Circumstances.Codes.Select(c => c.Code).Where(c => NibrsCodeRules.StandsAlone(NibrsCodes.Circumstances, c)));
        Assert.False(NibrsCodeRules.StandsAlone(NibrsCodes.CriminalActivity, "N"));
        // The circumstances that stand alone are those of the homicides that take one: negligent manslaughter (09B) and
        // justifiable homicide (09C), whatever table names them.
        Assert.All(NibrsOffenseFields.Circumstances(["09B"]).Concat(NibrsOffenseFields.Circumstances(["09C"])),
            c => Assert.True(NibrsCodeRules.CircumstanceStandsAlone(c.Code), c.Code));
        Assert.All(NibrsOffenseFields.Circumstances(["09A", "13A"]),
            c => Assert.False(NibrsCodeRules.CircumstanceStandsAlone(c.Code), c.Code));
        Assert.Equal(["G", "J"], NibrsCodeRules.CriminalActivityExclusions["N"].Order());
    }

    [Fact]
    public void ANewOffenseStartsAsCompleted_OnTheFormOnly_AndNoOtherListStartsWithAValue()
    {
        // The owner's ruling of 6 December 2026 on #497: DE 7 starts as C = Completed.
        Assert.Equal("C", NibrsCodes.AttemptedCompleted.Default);
        Assert.Equal("Completed", NibrsCodes.AttemptedCompleted.MeaningOf(NibrsCodes.AttemptedCompleted.Default));
        var others = typeof(NibrsCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(NibrsCodeList))
            .Select(f => (NibrsCodeList)f.GetValue(null)!)
            .Where(l => !ReferenceEquals(l, NibrsCodes.AttemptedCompleted))
            .ToList();
        Assert.True(others.Count > 20, $"Only {others.Count} lists found.");
        Assert.All(others, l => Assert.Null(l.Default));

        // A starting value for a form, never a save's: an offense saved without DE 7 keeps it blank, so the check still
        // reports error 201 and nothing is filled in for the officer.
        var incident = (Incident)Offense(new IncidentOffenseDetails());
        Assert.Null(Assert.Single(incident.Offenses).AttemptedCompleted);
    }

    [Fact]
    public void ADefault_MustBeOneOfTheListsCodes()
    {
        var error = Assert.Throws<ArgumentException>(() => new NibrsCodeList("DE 7", "Offense Attempted/Completed/Unfounded",
            [new("A", "Attempted"), new("C", "Completed")]) { Default = "X" });
        Assert.Contains("\"X\"", error.Message);
        Assert.Null(new NibrsCodeList("DE 9", "Location Type", [new("01", "Air/Bus/Train Terminal")]).Default);
    }
}
