using System.Text.Json;
using System.Text.Json.Nodes;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Charges;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The order of a picker's answer (post-MVP item 11, <c>Documents/specs/charge-search.md</c>), tested on the pure class
/// over the catalog a Texas agency has: every row of the real DPS offense code list, version 20, and the seed's rows
/// together. So a code the Texas list has wrong fails here, not in front of an officer.
/// </summary>
public sealed class ChargeRankingTests
{
    private static readonly Lazy<IReadOnlyList<ChargeRankRow>> Catalog = new(ReadCatalog);

    private static readonly ChargeRankContext Texas = TexasWith();

    private static ChargeRankContext TexasWith(
        IEnumerable<ChargeSearchEntry>? shorthands = null,
        IReadOnlyDictionary<string, int>? movedUp = null,
        IReadOnlyDictionary<string, int>? useSteps = null) => new(
        TexasChargeSearch.Profile,
        ChargeRankContext.InForce(TexasChargeSearch.Profile, shorthands ?? []),
        movedUp ?? new Dictionary<string, int>(),
        useSteps ?? new Dictionary<string, int>());

    // ---- The Texas list: what each shorthand must find first ----

    [Theory]
    [InlineData("BMV", "22990011")]
    [InlineData("bmv", "22990011")]
    [InlineData("B.M.V.", "22990011")]
    [InlineData("BOH", "22990002")]
    [InlineData("BOB", "22990001")]
    [InlineData("UUMV", "24110003")]
    [InlineData("UUV", "24110003")]
    [InlineData("CT", "57070020")]
    [InlineData("criminal trespass", "57070020")]
    [InlineData("DWI", "54040009")]
    [InlineData("DWI 2nd", "54040010")]
    [InlineData("DWI 2", "54040010")]
    [InlineData("DWI 3rd", "54040011")]
    [InlineData("DWI 3", "54040011")]
    [InlineData("resisting", "48010006")]
    [InlineData("resisting arrest", "48010006")]
    [InlineData("evading", "48010017")]
    [InlineData("UCW", "52030027")]
    [InlineData("UPF", "52120009")]
    [InlineData("VPO", "38990027")]
    [InlineData("protective order", "38990027")]
    [InlineData("911", "53990010")]
    [InlineData("interference 911", "53990010")]
    public void AShorthand_FindsItsCodeFirst(string typed, string dpsCode)
    {
        Assert.Equal(dpsCode, Rows(typed)[0].StateCode);
    }

    [Theory]
    [InlineData("FV")]
    [InlineData("AFV")]
    [InlineData("family violence")]
    public void FamilyViolence_FindsItsThreeRows_InOrder(string typed)
    {
        Assert.Equal(["13990031", "13990075", "13990076"], Rows(typed).Take(3).Select(r => r.StateCode));
    }

    [Theory]
    [InlineData("POM", "HSC", "481.121")]
    [InlineData("POP", "HSC", "481.125")]
    [InlineData("paraphernalia", "HSC", "481.125")]
    [InlineData("graffiti", "PC", "28.08")]
    [InlineData("FTI", "PC", "38.02")]
    [InlineData("speeding", "TRC", "545.351")]
    [InlineData("FSRA", "TRC", "550.021")]
    [InlineData("MIP", "ABC", "106.05")]
    public void AShorthand_FindsItsSectionFirst(string typed, string statuteCode, string section)
    {
        var first = Rows(typed)[0];

        Assert.Equal(statuteCode, first.StatuteCode);
        Assert.NotNull(ChargeTarget.SectionFit(section, first.StatuteCitation));
    }

    [Fact]
    public void Pcs_FindsThePossessionSections_BeforeAnythingElse()
    {
        string[] sections = ["481.115", "481.1151", "481.116", "481.1161", "481.117", "481.118"];
        var found = Rows("PCS");
        var ofTheSections = found.TakeWhile(r => r.StatuteCode == "HSC" && sections.Any(s => ChargeTarget.SectionFit(s, r.StatuteCitation) is not null)).ToList();

        // Every row of the six sections in the list, and the first of them Penalty Group 1.
        Assert.Equal(28, ofTheSections.Count);
        Assert.NotNull(ChargeTarget.SectionFit("481.115", found[0].StatuteCitation));
    }

    [Fact]
    public void Pi_FindsPublicIntoxication_NotKidnapping()
    {
        var found = Rows("PI");

        Assert.Equal("Public Intoxication", found[0].Name);
        Assert.Equal("49.02", found[0].StatuteCitation);
    }

    [Fact]
    public void Dwli_FindsTheClassCRow_ThenTheEnhancedOne()
    {
        var found = Rows("DWLI");

        Assert.Equal("Driving While License Invalid", found[0].Name);
        Assert.Equal("54990067", found[1].StateCode);
    }

    [Theory]
    [InlineData("FSGI")]
    [InlineData("hit and run")]
    public void Fsgi_FindsBothDuties(string typed)
    {
        Assert.Equal(["550.022(c)(2)", "550.024(b)(2)"], Rows(typed).Take(2).Select(r => r.StatuteCitation));
    }

    /// <summary>Said of a crash with somebody hurt too: the duty after an injury or a death follows, and "injury" narrows to it.</summary>
    [Fact]
    public void HitAndRun_FindsTheDutyAfterAnInjuryToo()
    {
        Assert.Contains(Rows("hit and run"), r => ChargeTarget.SectionFit("550.021", r.StatuteCitation) is not null);
        var injury = Rows("hit and run injury");
        Assert.NotEmpty(injury);
        Assert.All(injury, r => Assert.NotNull(ChargeTarget.SectionFit("550.021", r.StatuteCitation)));
    }

    [Fact]
    public void Dwi_ListsTheSecondAndThirdOffense_AfterTheFirst()
    {
        var found = Rows("DWI").Select(r => r.StateCode).ToList();

        Assert.Equal("54040009", found[0]);
        Assert.Contains("54040010", found);
        Assert.Contains("54040011", found);
    }

    [Theory]
    [InlineData("theft")]
    [InlineData("shoplift")]
    [InlineData("shoplifting")]
    public void Theft_ListsItsLadder_LowestFirst(string typed)
    {
        var found = Rows(typed).Take(7).ToList();

        Assert.Equal("Theft Under $100", found[0].Name);
        Assert.Equal(["23990191", "23990193", "23990194", "23990198", "23990201", "23990203"], found.Skip(1).Select(r => r.StateCode));
    }

    [Theory]
    [InlineData("criminal mischief")]
    [InlineData("crim mischief")]
    public void CriminalMischief_ListsItsLadder_LowestFirst(string typed)
    {
        var found = Rows(typed).Take(7).ToList();

        Assert.Equal("Criminal Mischief Under $100", found[0].Name);
        Assert.Equal(["29990042", "29990043", "29990044", "29990065", "29990070", "29990048"], found.Skip(1).Select(r => r.StateCode));
    }

    /// <summary>Every code and section the Texas list names is in the DPS list or the seed: a typing mistake there finds nothing.</summary>
    [Fact]
    public void EveryTargetOfTheTexasList_FindsACharge()
    {
        var profile = TexasChargeSearch.Profile;
        var targets = profile.Shorthands.SelectMany(s => s.Finds)
            .Concat(profile.Ladders.SelectMany(l => l.Steps.Select(s => s.Row)))
            .Concat(profile.Ladders.SelectMany(l => l.Steps).Select(s => s.Else).OfType<ChargeTarget>())
            .Concat(profile.ReadableNames.Keys.Select(ChargeTarget.Code))
            .Distinct();

        var findNothing = targets
            .Where(t => !Catalog.Value.Any(r => t.Matches(r.StateCode, r.StatuteCode, r.StatuteCitation)))
            .Select(t => t.ToString())
            .ToList();

        Assert.Empty(findNothing);
    }

    [Fact]
    public void ShorthandAddsRows_AndNeverHidesTheOrdinaryMatches()
    {
        var found = Rows("theft");

        // Past the ladder, the other rows named for theft are still there.
        Assert.Contains(found, r => r.Name == "THEFT CLASS C");
        Assert.Contains(found, r => r.Name == "Larceny-Theft");
    }

    [Fact]
    public void ALaterWord_NarrowsWhatAShorthandFinds()
    {
        var found = Rows("BMV rail");

        Assert.Equal("BURGLARY OF VEHICLES RAIL CAR", found[0].Name);
        Assert.DoesNotContain(found, r => r.StateCode == "22990011");
    }

    // ---- A statute is matched on its section ----

    [Theory]
    [InlineData("PC 31.03")]
    [InlineData("pc 31.03")]
    [InlineData("31.03")]
    [InlineData("Sec. 31.03")]
    [InlineData("Section 31.03")]
    [InlineData("PC Sec. 31.03")]
    public void ASection_FindsItsRows_AndNeverALongerNumber(string typed)
    {
        var found = Rows(typed);

        Assert.NotEmpty(found);
        Assert.All(found, r => Assert.NotNull(ChargeTarget.SectionFit("31.03", r.StatuteCitation)));
        // The list has a 31.035 (Election Code): its letters start the same, and it is another section.
        Assert.Contains(Catalog.Value, r => r.StatuteCitation == "31.035");
        Assert.DoesNotContain(found, r => r.StatuteCitation == "31.035");
    }

    /// <summary>The DPS list writes some parts after a space ("42.06 (b)"): typed either way, and as a part or the section, they are found.</summary>
    [Theory]
    [InlineData("PC 42.06", "53990014")]
    [InlineData("42.06", "53990014")]
    [InlineData("PC 42.06(b)", "53990014")]
    [InlineData("PC 42.06 (b)", "53990014")]
    [InlineData("PC 25.01", "38040003")]
    [InlineData("PC 42.091", "62990041")]
    [InlineData("PC 42.091(c)(2)", "62990041")]
    [InlineData("PC 16.02", "57990026")]
    [InlineData("GC 302.021", "51990023")] // written "302.021 9d)"
    public void APartWrittenAfterASpace_IsFound(string typed, string dpsCode)
    {
        Assert.Contains(Rows(typed), r => r.StateCode == dpsCode);
    }

    /// <summary>Every charge of the list and the seed that cites a numbered section is found by that section, whatever else cites it.</summary>
    [Fact]
    public void EveryChargeWithASection_IsFoundByIt()
    {
        var missed = new List<string>();
        foreach (var group in Catalog.Value
                     .Where(r => r.CitesStatute)
                     .Select(r => (Row: r, Section: System.Text.RegularExpressions.Regex.Match(r.StatuteCitation!, @"^\d+[A-Za-z]?\.\d+[A-Za-z]?").Value))
                     .Where(r => r.Section.Length > 0)
                     .GroupBy(r => (r.Row.StatuteCode, r.Section)))
        {
            var found = ChargeRanking.Rank($"{group.Key.StatuteCode} {group.Key.Section}", Catalog.Value, Texas, int.MaxValue, 0).Select(r => r.Id).ToHashSet();
            missed.AddRange(group.Where(r => !found.Contains(r.Row.Id)).Select(r => $"{r.Row.StatuteCode} {r.Row.StatuteCitation} {r.Row.Name}"));
        }

        Assert.Empty(missed);
    }

    [Fact]
    public void APartOfASection_FindsOnlyThatPart()
    {
        var found = Rows("31.03(e)(4)");

        Assert.NotEmpty(found);
        Assert.All(found, r => Assert.StartsWith("31.03(e)(4)", r.StatuteCitation));
    }

    [Fact]
    public void ASectionNoRowCites_FallsBackToTheStartOfTheSection()
    {
        var found = Rows("PC 31.0");

        Assert.Contains(found, r => r.StatuteCitation == "31.07");
        Assert.All(found, r => Assert.Equal("PC", r.StatuteCode));
        Assert.All(found, r => Assert.StartsWith("31.0", r.StatuteCitation));
    }

    [Theory]
    [InlineData("TC 545.351")]
    [InlineData("TRC 545.351")]
    [InlineData("545.351")]
    [InlineData("545.352")]
    [InlineData("TC 545.352")]
    [InlineData("TRC 545.352")]
    public void TheSpeedingSections_LeadToTheSpeedingRows(string typed)
    {
        var found = Rows(typed);

        Assert.Contains(found, r => r.Name == "Speeding");
        Assert.All(found, r => Assert.Equal("TRC", r.StatuteCode));
        Assert.All(found, r => Assert.NotNull(ChargeTarget.SectionFit("545.351", r.StatuteCitation)));
    }

    [Fact]
    public void TheTaxCode_StaysTheTaxCode_WhereItHasTheSection()
    {
        var taxRow = Catalog.Value.First(r => r.StatuteCode == "TC");

        var found = Rows($"TC {taxRow.StatuteCitation}");

        Assert.All(found, r => Assert.Equal("TC", r.StatuteCode));
    }

    [Fact]
    public void ADpsCodeTypedInFull_IsFirst()
    {
        Assert.Equal("22990011", Rows("22990011")[0].StateCode);
    }

    // ---- A value ----

    [Theory]
    [InlineData("0", "Theft Under $100")]
    [InlineData("99.99", "Theft Under $100")]
    [InlineData("100", "23990191")]
    [InlineData("749.99", "23990191")]
    [InlineData("750", "23990193")]
    [InlineData("2,499.99", "23990193")]
    [InlineData("2500", "23990194")]
    [InlineData("29999", "23990194")]
    [InlineData("30,000", "23990198")]
    [InlineData("150000", "23990201")]
    [InlineData("300,000", "23990203")]
    [InlineData("$5,000,000", "23990203")]
    public void TheftWithAValue_PutsItsGradeFirst(string value, string expected)
    {
        var ranked = Ranked($"theft {value}");
        var first = Row(ranked[0]);

        Assert.Equal(expected, first.StateCode ?? first.Name);
        Assert.NotNull(ranked[0].SuggestedForValue);
        Assert.Single(ranked, r => r.SuggestedForValue is not null);
    }

    [Theory]
    [InlineData("theft 450", 450)]
    [InlineData("theft $450", 450)]
    [InlineData("theft 450.00", 450)]
    [InlineData("shoplift $450", 450)]
    [InlineData("$450 theft", 450)]
    [InlineData("crim mischief 1,200", 1200)]
    [InlineData("criminal mischief $1,200.50", 1200.50)]
    public void AValue_IsReadWithItsSigns(string typed, double value)
    {
        var first = Ranked(typed)[0];

        Assert.Equal((decimal)value, first.SuggestedForValue);
        Assert.True(first.GradedByValue);
        Assert.Contains(Row(first).StateCode, new[] { "23990191", "29990043" });
    }

    /// <summary>"Under $100" is the end of a grade, not a value in the next one: the charge's own name finds the charge.</summary>
    [Theory]
    [InlineData("Theft Under $100", "Theft Under $100")]
    [InlineData("theft under 100", "Theft Under $100")]
    [InlineData("theft less than $100", "Theft Under $100")]
    [InlineData("theft <$100", "Theft Under $100")]
    [InlineData("theft < 100", "Theft Under $100")]
    [InlineData("Criminal Mischief Under $100", "Criminal Mischief Under $100")]
    [InlineData("theft under 750", "23990191")]
    [InlineData("theft below 500", "23990191")]
    [InlineData("Theft, $750 to under $2,500", "23990193")]
    [InlineData("theft under 1,000,000", "23990203")]
    public void LessThanAValue_PutsTheGradeUnderItFirst_AndNamesNoValue(string typed, string expected)
    {
        var ranked = Ranked(typed);
        var first = Row(ranked[0]);

        Assert.Equal(expected, first.StateCode ?? first.Name);
        Assert.DoesNotContain(ranked, r => r.SuggestedForValue is not null);
    }

    /// <summary>A section or a state code after a word is one, where a charge found has it; with a dollar sign it is a value.</summary>
    [Fact]
    public void ANumberThatIsTheSectionOrTheCodeOfACharge_IsNoValue()
    {
        var bySection = Ranked("theft 31.03");
        Assert.NotEmpty(bySection);
        Assert.All(bySection, r => Assert.NotNull(ChargeTarget.SectionFit("31.03", Row(r).StatuteCitation)));
        Assert.DoesNotContain(bySection, r => r.SuggestedForValue is not null);

        var byCode = Ranked("theft 23990191");
        Assert.Equal("23990191", Row(byCode[0]).StateCode);
        Assert.DoesNotContain(byCode, r => r.SuggestedForValue is not null);

        Assert.Equal((31.03m, "Theft Under $100"), (Ranked("theft $31.03")[0].SuggestedForValue, Row(Ranked("theft $31.03")[0]).Name));
    }

    /// <summary>
    /// The DPS list alone, which is all a new agency has: no row of its own for the Class C grade, so the list's general one
    /// stands for it. The next grade is never first for a value under it.
    /// </summary>
    [Theory]
    [InlineData("theft 50", "23999999")]
    [InlineData("shoplift 50", "23999999")]
    [InlineData("theft under $100", "23999999")]
    [InlineData("criminal mischief 50", "29999999")]
    [InlineData("theft 450", "23990191")]
    public void WithTheStateListAlone_TheClassCGrade_IsTheListsGeneralRow(string typed, string dpsCode)
    {
        var stateList = Catalog.Value.Where(r => r.StateCode is not null).ToList();

        var first = ChargeRanking.Rank(typed, stateList, Texas, 100, 20)[0];

        Assert.Equal(dpsCode, Row(first).StateCode);
    }

    /// <summary>
    /// A picker that offers Class C alone (a citation's): a higher value has no charge there. The one for less than $100 stays
    /// listed, since every charge can be found, and says that it is not for the value.
    /// </summary>
    [Theory]
    [InlineData("theft 450", null, 450)]
    [InlineData("theft $5,000", null, 5000)]
    [InlineData("criminal mischief 450", null, 450)]
    [InlineData("theft 50", 50, null)]
    [InlineData("theft under 100", null, null)]
    [InlineData("theft under 750", null, null)] // less than $100 is under $750: nothing untrue to warn of
    public void WhereNoChargeOfferedIsForTheValue_TheOthersStayListed_AndSaySo(string typed, int? suggested, int? notFor)
    {
        foreach (var offered in new[]
                 {
                     Catalog.Value.Where(r => r.StateCode is "23999999" or "29999999").ToList(),
                     Catalog.Value.Where(r => r.StateCode is null && r.Name.EndsWith("Under $100", StringComparison.Ordinal)).ToList(),
                 })
        {
            Assert.Equal(2, offered.Count);
            var only = Assert.Single(ChargeRanking.Rank(typed, offered, Texas, 100, 20));
            Assert.Equal((suggested, notFor), ((int?)only.SuggestedForValue, (int?)only.NotForValue));
        }
    }

    /// <summary>With the state's list alone a citation has one charge for criminal mischief, whose name holds neither word.</summary>
    [Fact]
    public void WithTheGeneralClassCRowsAlone_CriminalMischief_FindsItsRow()
    {
        var offered = Catalog.Value.Where(r => r.StateCode is "23999999" or "29999999").ToList();

        Assert.Equal("29999999", Row(Assert.Single(ChargeRanking.Rank("criminal mischief", offered, Texas, 100, 20))).StateCode);
    }

    /// <summary>The value's own row switched off, or closed by a later list: the other grades stay, none taken for the value's.</summary>
    [Fact]
    public void WithTheValuesOwnRowOutOfTheCatalog_EveryOtherGradeSaysItIsNotForTheValue()
    {
        var offered = Catalog.Value.Where(r => r.StateCode != "23990191").ToList();

        var ranked = ChargeRanking.Rank("theft 450", offered, Texas, 100, 20);

        Assert.DoesNotContain(ranked, r => r.SuggestedForValue is not null);
        Assert.Equal(["Theft Under $100", "23990193", "23990194", "23990198", "23990201", "23990203"],
            ranked.Take(6).Select(r => Row(r).StateCode ?? Row(r).Name));
        // A theft that is no step by value ("from person") says nothing of it.
        Assert.All(ranked, r => Assert.Equal(r.GradedByValue ? 450m : null, r.NotForValue));
        Assert.Contains(ranked, r => !r.GradedByValue);
    }

    /// <summary>An agency's own rows, without the state's codes, are graded by the paragraph they cite.</summary>
    [Theory]
    [InlineData("theft 50", "31.03(e)(1)")]
    [InlineData("theft 450", "31.03(e)(2)(A)")]
    [InlineData("theft 900", "31.03(e)(3)")]
    [InlineData("theft under 750", "31.03(e)(2)(A)")]
    [InlineData("theft 40000", "31.03(e)(5)")]
    public void AnAgencysOwnRows_AreGradedByTheParagraphTheyCite(string typed, string citation)
    {
        ChargeRankRow Own(string name, string cites) => new(Guid.NewGuid(), name, "PC", cites, null, "");
        var offered = new[]
        {
            Own("Theft A", "31.03(e)(1)"), Own("Theft B", "31.03(e)(2)(A)"), Own("Theft C", "31.03(e)(3)"), Own("Theft D", "31.03(e)(5)"),
            // Grades without regard to value, or cites too little to say: found, and never marked.
            Own("Theft E, previous conviction", "31.03(e)(2)(B)"), Own("Theft F, cattle", "31.03(e)(5)(A)"), Own("Theft G", "31.03"),
        };

        var ranked = ChargeRanking.Rank(typed, offered, Texas, 100, 20);

        Assert.Equal(offered.Length, ranked.Count);
        Assert.Equal(citation, offered.Single(o => o.Id == ranked[0].Id).StatuteCitation);
        Assert.DoesNotContain(ranked.Skip(1), r => r.SuggestedForValue is not null);
        Assert.DoesNotContain(ranked, r => r.NotForValue is not null);
        Assert.Equal(4, ranked.Count(r => r.GradedByValue));
    }

    /// <summary>The paragraph each step names is the one the DPS list cites for the step's own code.</summary>
    [Fact]
    public void EachStepsParagraph_IsTheOneItsCodeCites()
    {
        var steps = TexasChargeSearch.Profile.Ladders.SelectMany(l => l.Steps).Where(s => s.Row.IsStateCode).ToList();

        Assert.Equal(12, steps.Count);
        Assert.All(steps, s =>
        {
            var row = Catalog.Value.Single(r => r.StateCode == s.Row.StateCode);
            Assert.Equal(s.Cited!.Value.ToString(), $"{row.StatuteCode} {ChargeTarget.Compact(row.StatuteCitation)}");
        });
    }

    /// <summary>With no value typed the general row stays where its name puts it, after the rows that cite a statute.</summary>
    [Fact]
    public void WithTheStateListAlone_AndNoValue_TheGeneralRowIsNotFirst()
    {
        var stateList = Catalog.Value.Where(r => r.StateCode is not null).ToList();

        var found = ChargeRanking.Rank("theft", stateList, Texas, 100, 20).Select(Row).ToList();

        Assert.Equal("23990191", found[0].StateCode);
        Assert.True(found.FindIndex(r => r.StateCode == "23999999") > found.FindLastIndex(r => r.StatuteCitation?.StartsWith("31.03(e)", StringComparison.Ordinal) == true));
    }

    [Fact]
    public void WithoutAValue_TheLadderRowsSayTheyAreGraded_AndNoneIsSuggested()
    {
        var ranked = Ranked("theft");

        Assert.All(ranked.Take(7), r => Assert.True(r.GradedByValue));
        Assert.DoesNotContain(ranked, r => r.SuggestedForValue is not null);
    }

    [Fact]
    public void ANumberAlone_IsNoValue()
    {
        var ranked = Ranked("450");

        Assert.DoesNotContain(ranked, r => r.SuggestedForValue is not null);
        // Found as text, as before: codes and sections that hold the digits.
        Assert.All(ranked, r => Assert.Contains("450", $"{Row(r).StateCode} {Row(r).StatuteCitation} {Row(r).Name}"));
    }

    [Theory]
    [InlineData("under 450")]
    [InlineData("less than $450")]
    [InlineData("$450")]
    public void AValueWithNothingToGrade_IsSearchedAsText(string typed)
    {
        Assert.DoesNotContain(Ranked(typed), r => r.SuggestedForValue is not null);
        Assert.True(Ranked(typed).Count < 100, "a value alone must not list the whole catalog");
    }

    [Fact]
    public void ANumberThatGradesNothing_IsAWordAfterAll()
    {
        // No ladder among the DWI rows, so "0.15" is searched as text and narrows what DWI finds.
        var ranked = Ranked("DWI 0.15");

        Assert.Equal("DRIVING WHILE INTOXICATED BAC >= 0.15", Row(ranked[0]).Name);
        Assert.DoesNotContain(ranked, r => r.SuggestedForValue is not null);
    }

    // ---- Order ----

    [Fact]
    public void NamesThatStartWithTheWord_ComeBeforeNamesThatOnlyHoldIt()
    {
        var found = Rows("arson");
        var starts = found.TakeWhile(r => r.Name.StartsWith("ARSON", StringComparison.OrdinalIgnoreCase)).Count();

        Assert.True(starts > 0);
        Assert.DoesNotContain(found.Skip(starts), r => r.Name.StartsWith("ARSON", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Burglary_StartsWithTheCommonRows_NotTheAlphabet()
    {
        var found = Rows("burglary");

        // The first row of BMV, BOH and BOB, in the starting order, before the other rows named for burglary.
        Assert.Equal(["22990011", "22990002", "22990001"], found.Take(3).Select(r => r.StateCode));
    }

    [Fact]
    public void AnIatForm_ComesAfterTheOthersOfTheSameUse()
    {
        var found = Rows("burglary of vehicle").Where(r => r.StatuteCitation!.StartsWith("30.04", StringComparison.Ordinal)).ToList();
        var firstIat = found.FindIndex(r => r.Name.EndsWith(" IAT", StringComparison.Ordinal));

        Assert.True(firstIat > 0);
        Assert.All(found.Skip(firstIat), r => Assert.EndsWith(" IAT", r.Name));
    }

    /// <summary>HSC 481.121(b): two ounces or less is Class B; more than two, up to four, is Class A.</summary>
    [Fact]
    public void TheMarijuanaNames_SayWhereTwoOuncesBelongs()
    {
        Assert.Equal("Possession of marijuana, 2 oz or less", TexasChargeSearch.Profile.ReadableNames["35620008"]);
        Assert.Equal("Possession of marijuana, over 2 oz to 4 oz", TexasChargeSearch.Profile.ReadableNames["35620009"]);
        // Health and Safety Code 481.121(b)(1): "two ounces or less"; (b)(2): "four ounces or less but more than two ounces".
        Assert.Equal("481.121(b)(1)", Catalog.Value.Single(r => r.StateCode == "35620008").StatuteCitation);
        Assert.Equal("481.121(b)(2)", Catalog.Value.Single(r => r.StateCode == "35620009").StatuteCitation);
    }

    [Fact]
    public void AReadableName_IsGivenAndFound()
    {
        var ranked = Ranked("burglary of a vehicle");

        Assert.Equal("22990011", Row(ranked[0]).StateCode);
        Assert.Equal("Burglary of a vehicle", ranked[0].ReadableName);
    }

    [Fact]
    public void TheAgencysUse_ComesBeforeTheStartingOrder()
    {
        var rail = Catalog.Value.Single(r => r.StateCode == "22990012");
        var context = TexasWith(useSteps: new Dictionary<string, int> { [rail.Key] = 1 });

        Assert.Equal("22990012", Rows("burglary", context)[0].StateCode);
        Assert.Equal("22990012", Rows("BMV", context)[0].StateCode);
    }

    [Fact]
    public void AHigherStepOfUse_ComesFirst_AndTheSameStepKeepsTheStartingOrder()
    {
        var bmv = Catalog.Value.Single(r => r.StateCode == "22990011");
        var boh = Catalog.Value.Single(r => r.StateCode == "22990002");
        var bob = Catalog.Value.Single(r => r.StateCode == "22990001");

        var higher = TexasWith(useSteps: new Dictionary<string, int> { [bmv.Key] = 1, [boh.Key] = 1, [bob.Key] = 2 });
        Assert.Equal(["22990001", "22990011", "22990002"], Rows("burglary", higher).Take(3).Select(r => r.StateCode));
    }

    [Fact]
    public void AChargeMovedUp_ComesAfterUse_AndBeforeTheStartingOrder()
    {
        var bmv = Catalog.Value.Single(r => r.StateCode == "22990011");
        var rail = Catalog.Value.Single(r => r.StateCode == "22990012");
        var sex = Catalog.Value.Single(r => r.StateCode == "22990007");

        var context = TexasWith(
            movedUp: new Dictionary<string, int> { [sex.Key] = 2, [rail.Key] = 1 },
            useSteps: new Dictionary<string, int> { [bmv.Key] = 1 });

        Assert.Equal(["22990011", "22990012", "22990007", "22990002"], Rows("burglary", context).Take(4).Select(r => r.StateCode));
    }

    [Fact]
    public void TheAgencysShorthand_ReplacesTheSuppliedOne_AndASwitchedOffOneFindsNothingByIt()
    {
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var context = TexasWith(shorthands:
        [
            ChargeSearchEntry.Shorthand(jurisdiction, agency, "bmv", [ChargeTarget.Code("22990012")], isEnabled: true, now),
            ChargeSearchEntry.Shorthand(jurisdiction, agency, "UUMV", [], isEnabled: false, now),
            ChargeSearchEntry.Shorthand(jurisdiction, agency, "Signal 20", [ChargeTarget.Statute("pc", "49.02")], isEnabled: true, now),
        ]);

        Assert.Equal("22990012", Rows("BMV", context)[0].StateCode);
        Assert.DoesNotContain(Rows("BMV", context), r => r.StateCode == "22990011");
        Assert.Empty(Rows("UUMV", context));
        Assert.Equal("Public Intoxication", Rows("signal 20", context)[0].Name);
    }

    [Fact]
    public void OutsideTexas_NoTexasWordFindsAnything_AndTheAgencysOwnShorthandWorks()
    {
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        IReadOnlyList<ChargeRankRow> rows =
        [
            new(Guid.NewGuid(), "Burglary of a Motor Vehicle", "RS", "14:62.1", null, ""),
            new(Guid.NewGuid(), "Theft", "RS", "14:67", null, ""),
        ];
        var none = new ChargeRankContext(
            ChargeSearchProfile.None,
            ChargeRankContext.InForce(ChargeSearchProfile.None,
                [ChargeSearchEntry.Shorthand(Guid.NewGuid(), Guid.NewGuid(), "BMV2", [ChargeTarget.Statute("RS", "14:62.1")], true, now)]),
            new Dictionary<string, int>(), new Dictionary<string, int>());

        Assert.Empty(ChargeRanking.Rank("BMV", rows, none, 100, 20));
        Assert.Empty(ChargeRanking.Rank("UUMV", rows, none, 100, 20));
        var theft = ChargeRanking.Rank("theft 450", rows, none, 100, 20);
        Assert.Empty(theft); // no ladder outside Texas: the number is a word, and no row holds it
        var plain = Assert.Single(ChargeRanking.Rank("theft", rows, none, 100, 20));
        Assert.False(plain.GradedByValue);
        Assert.Null(plain.ReadableName);
        Assert.Equal(rows[0].Id, Assert.Single(ChargeRanking.Rank("bmv2", rows, none, 100, 20)).Id);
    }

    // ---- Use, in steps ----

    [Theory]
    [InlineData(0, 0)]
    [InlineData(9, 0)]
    [InlineData(10, 1)]
    [InlineData(19, 1)]
    [InlineData(20, 2)]
    [InlineData(39, 2)]
    [InlineData(40, 3)]
    [InlineData(41, 3)]
    [InlineData(45, 3)]
    [InlineData(79, 3)]
    [InlineData(80, 4)]
    [InlineData(160, 5)]
    public void Use_CountsInDoublingSteps_FromTen(int records, int step)
    {
        Assert.Equal(step, ChargeUse.Step(records));
    }

    [Fact]
    public void TheTwelveMonths_AreWholeDays_EndingYesterday()
    {
        Assert.Equal((new DateOnly(2025, 12, 27), new DateOnly(2026, 12, 26)), ChargeUse.Window(new DateOnly(2026, 12, 27)));
        Assert.Equal((new DateOnly(2027, 3, 1), new DateOnly(2028, 2, 29)), ChargeUse.Window(new DateOnly(2028, 3, 1)));
    }

    // ---- The catalog ----

    private static IReadOnlyList<RankedCharge> Ranked(string typed, ChargeRankContext? context = null) =>
        ChargeRanking.Rank(typed, Catalog.Value, context ?? Texas, maxResults: 100, noStatuteReserve: 20);

    /// <summary>What a shorthand finds is typed as a state code of eight digits or as a statute code and a section.</summary>
    [Theory]
    [InlineData("22990011", "22990011")]
    [InlineData(" dps 22990011 ", "22990011")]
    [InlineData("pc 30.04", "PC 30.04")]
    [InlineData("HSC  481.115(b)", "HSC 481.115(b)")]
    [InlineData("RCW 46.61.502", "RCW 46.61.502")]
    [InlineData("LG Ord. 12-3", "LG Ord. 12-3")]
    [InlineData("burglary of a vehicle", null)] // a name is not a statute: its "section" has no digit
    [InlineData("2299001", null)]
    [InlineData("30.04", null)] // no statute code
    [InlineData("", null)]
    public void ATarget_IsAStateCode_OrAStatuteCodeAndSection(string typed, string? read)
    {
        Assert.Equal(read is not null, ChargeTarget.TryParse(typed, out var target));
        if (read is not null)
            Assert.Equal(read, target.ToString());
    }

    /// <summary>The agency's lines are kept as text: every target of the supplied list reads back as itself.</summary>
    [Fact]
    public void EverySuppliedTarget_ReadsBackAsItself()
    {
        foreach (var target in TexasChargeSearch.Profile.Shorthands.SelectMany(s => s.Finds))
        {
            Assert.True(ChargeTarget.TryParse(target.ToString(), out var read), target.ToString());
            Assert.Equal(target, read);
        }
    }

    private static List<ChargeRankRow> Rows(string typed, ChargeRankContext? context = null) =>
        Ranked(typed, context).Select(Row).ToList();

    private static ChargeRankRow Row(RankedCharge ranked) => Catalog.Value.Single(r => r.Id == ranked.Id);

    private static IReadOnlyList<ChargeRankRow> ReadCatalog()
    {
        var rows = new List<ChargeRankRow>();
        using (var stream = File.OpenRead(FindAbove(Path.Combine("Documents", "dps", "v20offensecodes.xls"))))
        {
            foreach (var row in new DpsOffenseCodeWorkbookReader().Read(stream).Rows)
                rows.Add(new ChargeRankRow(Guid.NewGuid(), row.Literal, row.Statute, row.Citation, row.Code, row.LevelDegree));
        }

        var seed = JsonNode.Parse(File.ReadAllText(ChargeSeedFile.Path), documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        })!;
        foreach (var offense in seed["offenses"]!.AsArray())
        {
            rows.Add(new ChargeRankRow(
                Guid.NewGuid(), (string)offense!["offenseName"]!, (string?)offense["statuteCode"], (string?)offense["statuteCitation"], null,
                $"{(string?)offense["ucrCode"]}\n{(string?)offense["chargeLevel"]}\n{(string?)offense["crimeAgainst"]}"));
        }
        return rows;
    }

    private static string FindAbove(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException($"{relative} not found above the test output directory.");
    }
}
