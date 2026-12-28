using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>How long evidence is kept (roadmap 1.11, D12, D18 and D27): the rules, the law's floors, the date, and what a looser setting keeps meanwhile.</summary>
public sealed class EvidenceRetentionTests
{
    private static readonly IReadOnlyList<EvidenceRetentionFloor> Texas = StateProfile.Texas.EvidenceRetentionFloors;
    private static readonly IReadOnlyList<EvidenceRetentionFloor> NoFloors = [];
    private static readonly DateOnly TakenIn = new(2026, 3, 10);
    private static readonly DateOnly Ended = new(2026, 6, 1);

    private static IReadOnlyDictionary<string, EvidenceRetentionRule> Rules(string value)
    {
        Assert.True(EvidenceRetentionRules.TryParse(value, out var rules, out var error), error);
        return rules;
    }

    private static EvidenceRetentionRule Rule(string value) => EvidenceRetentionRule.Find(value) ?? throw new ArgumentException(value);

    // ---- The rules as written ----

    [Fact]
    public void The_default_is_the_owners_table_and_fits_the_column()
    {
        Assert.Equal(
            "General=ReportClosed:90,Firearm=ReportClosed:90,Weapon=ReportClosed:90,Contraband=ReportClosed:90,Drugs=ReportClosed:90,"
            + "Currency=ReportClosed:90,Biological=OnSignOff,SexualAssaultKit=Intake:14610,DigitalMedia=ReportClosed:90,"
            + "FoundProperty=Intake:30,Safekeeping=Intake:30,ForDestruction=Intake:0",
            EvidenceRetentionRules.DefaultValue);
        // The longest table there is, with the time a waiting change is stored with, fits as well.
        var longest = EvidenceRetentionRules.Write(EvidenceRetentionRules.Names.ToDictionary(n => n, _ => EvidenceRetentionRule.AfterReportClosed(EvidenceRetentionRule.MaxDays)));
        Assert.True(longest.Length + "2027-01-21T15:04:05Z ".Length <= ConfigurationKeys.MaxValueLength, $"{longest.Length} characters");
    }

    [Fact]
    public void A_value_may_name_a_few_rules_in_any_case_and_is_stored_with_all_of_them()
    {
        var rules = Rules(" general = reportclosed:120 , FOUNDPROPERTY=intake:60 ");
        Assert.Equal(Rule("ReportClosed:120"), rules[EvidenceRetentionClasses.General]);
        Assert.Equal(Rule("Intake:60"), rules["FoundProperty"]);
        Assert.Equal(Rule("OnSignOff"), rules[EvidenceRetentionClasses.Biological]);
        Assert.Equal(EvidenceRetentionRules.Names.Count, EvidenceRetentionRules.Write(rules).Split(',').Length);
        Assert.Equal(EvidenceRetentionRules.Write(rules), EvidenceRetentionRules.Write(Rules(EvidenceRetentionRules.Write(rules))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("General")]
    [InlineData("Guns=Intake:30")]
    [InlineData("Evidence=Intake:30")] // the reason whose items go by their class
    [InlineData("General=Intake")]
    [InlineData("General=Intake:-1")]
    [InlineData("General=Intake:36501")]
    [InlineData("General=Intake:1.5")]
    [InlineData("General=OnSignOff:3")]
    [InlineData("General=Never")]
    [InlineData("General=Intake:3,general=Intake:4")]
    public void What_is_not_a_table_of_rules_is_refused_and_read_as_the_default(string value)
    {
        Assert.False(EvidenceRetentionRules.TryParse(value, out _, out var error));
        Assert.NotNull(error);
        Assert.Same(EvidenceRetentionRules.Default, EvidenceRetentionRules.FromSetting(value));
    }

    // ---- The law's floors ----

    [Fact]
    public void Texas_keeps_kits_forty_years_and_never_releases_biological_evidence_by_time_and_no_other_state_has_a_floor()
    {
        Assert.Equal(
            [
                new EvidenceRetentionFloor(EvidenceRetentionClasses.Biological, null,
                    "Code of Criminal Procedure art. 38.43(c), and art. 38.50(c) for the blood or urine of an intoxication case"),
                new EvidenceRetentionFloor(EvidenceRetentionClasses.SexualAssaultKit, 40, "Code of Criminal Procedure art. 38.43(c-1)"),
            ],
            Texas);
        Assert.True(StateProfile.Texas.HasEvidenceRules);
        Assert.All(UsStates.All.Where(s => s.Code != UsStates.Texas).Select(s => new StateProfile(s.Code)).Append(StateProfile.Unknown), state =>
        {
            Assert.Empty(state.EvidenceRetentionFloors);
            Assert.False(state.HasEvidenceRules);
        });
    }

    [Theory]
    [InlineData("Biological", "OnSignOff", true)]
    [InlineData("Biological", "Intake:36500", false)]
    [InlineData("Biological", "ReportClosed:36500", false)]
    [InlineData("SexualAssaultKit", "Intake:14610", true)]
    [InlineData("SexualAssaultKit", "Intake:14609", false)]
    [InlineData("SexualAssaultKit", "OnSignOff", true)]
    // Another count: allowed, since the 40 years are applied beside it.
    [InlineData("SexualAssaultKit", "ReportClosed:90", true)]
    public void A_floor_refuses_a_rule_that_is_looser_on_its_own_count(string retentionClass, string rule, bool allowed)
        => Assert.Equal(allowed, Texas.Single(f => f.RetentionClass == retentionClass).Allows(Rule(rule)));

    [Theory]
    [InlineData("SexualAssaultKit=SexualAssaultKit,BiologicalSample=Biological,BloodOrUrineKit=Biological,Firearm=General", null)]
    // A kit may be kept as what time never frees; the other way round, forty years are less.
    [InlineData("sexualassaultkit=Biological,BiologicalSample=Biological,BloodOrUrineKit=Biological", null)]
    [InlineData("SexualAssaultKit=SexualAssaultKit,BiologicalSample=SexualAssaultKit,BloodOrUrineKit=Drugs", "BiologicalSample,BloodOrUrineKit")]
    [InlineData("None", "BiologicalSample,BloodOrUrineKit,SexualAssaultKit")]
    public void A_mapping_leaves_the_starter_categories_the_law_keeps_in_a_class_it_keeps(string value, string? under)
    {
        var mapping = EvidenceCategoryClasses.FromSetting(value);
        Assert.Equal(under?.Split(',') ?? [], EvidenceCategoryClasses.UnderAFloor(mapping, Texas).Select(u => u.Category));
        Assert.Same(mapping, EvidenceCategoryClasses.AtLeast(mapping, NoFloors));
        var raised = EvidenceCategoryClasses.AtLeast(mapping, Texas);
        Assert.Empty(EvidenceCategoryClasses.UnderAFloor(raised, Texas));
        // Only those categories move.
        foreach (var (category, _) in EvidenceCategoryClasses.Default.Where(d => under is null || !under.Split(',').Contains(d.Category)))
            Assert.Equal(EvidenceCategoryClasses.ClassOf(mapping, category), EvidenceCategoryClasses.ClassOf(raised, category));
    }

    [Fact]
    public void A_stored_rule_under_a_floor_is_raised_to_it_and_the_rest_is_left()
    {
        var stored = Rules("Biological=ReportClosed:90,SexualAssaultKit=Intake:365,General=ReportClosed:10");
        Assert.Same(stored, EvidenceRetentionRules.AtLeast(stored, NoFloors));
        var raised = EvidenceRetentionRules.AtLeast(stored, Texas);
        Assert.Equal(EvidenceRetentionRule.OnSignOff, raised[EvidenceRetentionClasses.Biological]);
        Assert.Equal(Rule("Intake:14610"), raised[EvidenceRetentionClasses.SexualAssaultKit]);
        Assert.Equal(Rule("ReportClosed:10"), raised[EvidenceRetentionClasses.General]);
    }

    [Theory]
    [InlineData(2026, 3, 10, 2066, 3, 11)]
    [InlineData(2060, 2, 29, 2100, 3, 1)] // 2100 has no 29 February
    [InlineData(2024, 2, 29, 2064, 3, 1)]
    public void Forty_years_have_run_the_day_after_the_anniversary(int y, int m, int d, int ey, int em, int ed)
    {
        var floor = Texas.Single(f => f.YearsFromIntake is not null);
        var (takenIn, ran) = (new DateOnly(y, m, d), new DateOnly(ey, em, ed));
        Assert.Equal(ran, floor.HasRunOn(takenIn));
        Assert.True(floor.LastIntakeRunBy(ran) >= takenIn);
        Assert.True(floor.LastIntakeRunBy(ran.AddDays(-1)) < takenIn);
    }

    // ---- The date ----

    [Theory]
    [InlineData(EvidenceCustodyReason.Evidence, "General", "2026-08-30")] // closed + 90
    [InlineData(EvidenceCustodyReason.FoundProperty, "General", "2026-04-09")] // intake + 30, whatever became of the report
    [InlineData(EvidenceCustodyReason.Safekeeping, "Firearm", "2026-04-09")]
    [InlineData(EvidenceCustodyReason.ForDestruction, "Drugs", "2026-03-10")] // at once
    [InlineData(EvidenceCustodyReason.Evidence, "Biological", null)]
    [InlineData(EvidenceCustodyReason.Evidence, "SexualAssaultKit", "2066-03-11")]
    // A class the law keeps, held for another reason: the class's rule and its floor as well.
    [InlineData(EvidenceCustodyReason.FoundProperty, "Biological", null)]
    [InlineData(EvidenceCustodyReason.ForDestruction, "SexualAssaultKit", "2066-03-11")]
    public void An_item_is_eligible_on_the_latest_day_its_rules_and_the_law_give(EvidenceCustodyReason reason, string retentionClass, string? expected)
        => Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            EvidenceRetention.EligibleOn(reason, retentionClass, TakenIn, Ended, EvidenceRetentionRules.Default, Texas));

    [Fact]
    public void A_rule_that_counts_from_the_close_gives_no_date_until_there_is_one()
    {
        Assert.Null(EvidenceRetention.EligibleOn(EvidenceCustodyReason.Evidence, "General", TakenIn, null, EvidenceRetentionRules.Default, Texas));
        // A kit whose rule counts from the close still waits for both.
        var rules = Rules("SexualAssaultKit=ReportClosed:90");
        Assert.Null(EvidenceRetention.EligibleOn(EvidenceCustodyReason.Evidence, "SexualAssaultKit", TakenIn, null, rules, Texas));
        Assert.Equal(new DateOnly(2066, 3, 11), EvidenceRetention.EligibleOn(EvidenceCustodyReason.Evidence, "SexualAssaultKit", TakenIn, Ended, rules, Texas));
        Assert.Equal(new DateOnly(2070, 3, 31), EvidenceRetention.EligibleOn(
            EvidenceCustodyReason.Evidence, "SexualAssaultKit", TakenIn, new DateOnly(2069, 12, 31), rules, Texas));
    }

    /// <summary>The query's cutoffs and the date an item shows are the same rule: every kind of item, on the days around its date.</summary>
    [Fact]
    public void The_cutoffs_of_a_day_pick_the_items_whose_date_has_come()
    {
        var tables = new[]
        {
            EvidenceRetentionRules.Default,
            Rules("General=Intake:45,Firearm=OnSignOff,SexualAssaultKit=ReportClosed:14700,FoundProperty=ReportClosed:10,ForDestruction=ReportClosed:0"),
        };
        var checkedDates = 0;
        foreach (var rules in tables)
        foreach (var floors in new[] { Texas, NoFloors })
        foreach (var reason in Enum.GetValues<EvidenceCustodyReason>())
        foreach (var retentionClass in EvidenceRetentionClasses.All)
        {
            var eligibleOn = EvidenceRetention.EligibleOn(reason, retentionClass, TakenIn, Ended, rules, floors);
            foreach (var today in new[] { Ended, eligibleOn?.AddDays(-1), eligibleOn, eligibleOn?.AddDays(1), new DateOnly(2099, 1, 1) }.OfType<DateOnly>().Where(d => d >= Ended))
            {
                var cutoffs = EvidenceRetention.CutoffsOn(today, reason, retentionClass, rules, floors);
                var picked = cutoffs is not null && TakenIn <= cutoffs.TakenInBy && (cutoffs.EndedBy is not { } by || Ended <= by);
                Assert.True(picked == (eligibleOn <= today), $"{reason} {retentionClass} on {today}: picked {picked}, eligible on {eligibleOn}");
                checkedDates++;
            }
        }
        Assert.True(checkedDates > 300, $"{checkedDates} days were checked.");
    }

    // ---- What a looser setting keeps while it waits (D27) ----

    [Theory]
    [InlineData("ReportClosed:90", "ReportClosed:91", true)]
    [InlineData("ReportClosed:90", "ReportClosed:90", true)]
    [InlineData("ReportClosed:90", "ReportClosed:89", false)]
    [InlineData("Intake:30", "Intake:31", true)]
    [InlineData("Intake:30", "Intake:0", false)]
    [InlineData("Intake:0", "ReportClosed:5", true)] // at once is the loosest there is
    [InlineData("Intake:0", "OnSignOff", true)]
    // Neither count is always the later, and a sign-off may come any day: the change waits.
    [InlineData("ReportClosed:90", "Intake:36500", false)]
    [InlineData("Intake:30", "ReportClosed:30", false)]
    [InlineData("OnSignOff", "Intake:36500", false)]
    [InlineData("Intake:30", "OnSignOff", false)]
    public void A_rule_applies_at_once_only_when_it_is_never_the_sooner(string from, string to, bool atOnce)
    {
        Assert.Equal(atOnce, Rule(to).IsAtLeastAsStrictAs(Rule(from)));
        var kept = EvidenceRetentionRules.WhileLooseningWaits(Rules($"General={from}"), Rules($"General={to}"));
        Assert.Equal(Rule(atOnce ? to : from), kept[EvidenceRetentionClasses.General]);
    }

    [Fact]
    public void A_change_that_does_both_tightens_at_once_and_loosens_later()
    {
        var kept = EvidenceRetentionRules.WhileLooseningWaits(EvidenceRetentionRules.Default, Rules("General=ReportClosed:30,Firearm=ReportClosed:365"));
        Assert.Equal(EvidenceRetentionRules.Write(Rules("General=ReportClosed:90,Firearm=ReportClosed:365")), EvidenceRetentionRules.Write(kept));
    }

    [Theory]
    [InlineData("Drugs,Currency", "Drugs,Currency,Firearm", "Drugs,Currency,Firearm")]
    [InlineData("Drugs,Currency", "Currency,Drugs", "Currency,Drugs")]
    [InlineData("Drugs,Currency", "None", "Drugs,Currency")]
    [InlineData("Drugs,Currency", "Firearm,Drugs", "Firearm,Drugs,Currency")]
    [InlineData("None", "Drugs", "Drugs")]
    public void A_class_added_to_the_witnessed_ones_counts_at_once_and_one_taken_out_later(string from, string to, string kept)
        => Assert.Equal(EvidenceIntakeWitness.FromSetting(kept), EvidenceIntakeWitness.WhileLooseningWaits(
            EvidenceIntakeWitness.FromSetting(from), EvidenceIntakeWitness.FromSetting(to)));

    [Theory]
    // From General, which has no rules of its own, to a class kept as long: at once.
    [InlineData("None", "Bike=Weapon", "Bike=Weapon")]
    [InlineData("None", "Swab=Biological", "Swab=Biological")]
    // Out of a class: later, whichever class it goes to, and leaving the mapping out is General.
    [InlineData("Swab=Biological", "Swab=General", "Swab=Biological")]
    [InlineData("Swab=Biological", "None", "Swab=Biological")]
    [InlineData("Swab=Biological", "Swab=SexualAssaultKit", "Swab=Biological")]
    [InlineData("Knife=Weapon", "KNIFE=Firearm,Bike=Weapon", "KNIFE=Weapon,Bike=Weapon")]
    // The same mapping written otherwise changes nothing.
    [InlineData("Bike=General,Knife=Weapon", "Knife=Weapon", "Knife=Weapon")]
    public void A_category_leaves_a_class_only_when_the_change_takes_effect(string from, string to, string kept)
        => Assert.Equal(EvidenceCategoryClasses.FromSetting(kept), Mapping(from, to, EvidenceRetentionRules.Default, []));

    [Fact]
    public void A_category_joins_a_class_that_could_free_its_items_sooner_or_without_a_witness_later()
    {
        var shorter = Rules("DigitalMedia=ReportClosed:30");
        Assert.Equal(EvidenceCategoryClasses.FromSetting("None"), Mapping("None", "Photo=DigitalMedia", shorter, []));
        Assert.Equal(EvidenceCategoryClasses.FromSetting("Photo=DigitalMedia"), Mapping("None", "Photo=DigitalMedia", EvidenceRetentionRules.Default, []));
        // From the intake, however many days: they can run out while the report is still open. Forty years cannot.
        foreach (var days in new[] { 90, 91, 3_650, EvidenceRetentionRule.FortyYears - 1 })
            Assert.Equal(EvidenceCategoryClasses.FromSetting("None"), Mapping("None", "Photo=DigitalMedia", Rules($"DigitalMedia=Intake:{days}"), []));
        Assert.Equal(EvidenceCategoryClasses.FromSetting("Photo=DigitalMedia"),
            Mapping("None", "Photo=DigitalMedia", Rules($"DigitalMedia=Intake:{EvidenceRetentionRule.FortyYears}"), []));
        Assert.Equal(EvidenceCategoryClasses.FromSetting("Photo=DigitalMedia"), Mapping("None", "Photo=DigitalMedia", Rules("DigitalMedia=OnSignOff"), []));
        string[] witnessed = [EvidenceRetentionClasses.General];
        Assert.Equal(EvidenceCategoryClasses.FromSetting("None"), Mapping("None", "Bike=Weapon", EvidenceRetentionRules.Default, witnessed));
        Assert.Equal(EvidenceCategoryClasses.FromSetting("Bike=Weapon"),
            Mapping("None", "Bike=Weapon", EvidenceRetentionRules.Default, [.. witnessed, EvidenceRetentionClasses.Weapon]));
    }

    [Theory]
    // While the category is General its firearms and drugs have the class of those, by their own facts: with the default rules, drugs
    // called contraband or a firearm lose the second person.
    [InlineData("Contraband", "", false)]
    [InlineData("Firearm", "", false)]
    [InlineData("Weapon", "", true)] // gives way to the facts, as General does
    [InlineData("Drugs", "", true)]
    // A swab of a new category is not left General for the sake of one with drug facts.
    [InlineData("Biological", "", true)]
    [InlineData("SexualAssaultKit", "", true)]
    // The rules of the two classes are asked too, and not General's alone.
    [InlineData("Drugs", "Firearm=OnSignOff", false)]
    [InlineData("Drugs", "Firearm=ReportClosed:91", false)]
    [InlineData("Weapon", "Firearm=OnSignOff,Drugs=OnSignOff", true)]
    public void A_category_joins_a_class_at_once_only_where_its_firearms_and_drugs_lose_nothing_by_it(string becomes, string rules, bool atOnce)
    {
        var to = $"Bag={becomes}";
        Assert.Equal(EvidenceCategoryClasses.FromSetting(atOnce ? to : "None"),
            Mapping("None", to, rules.Length == 0 ? EvidenceRetentionRules.Default : Rules(rules), EvidenceIntakeWitness.Default));
    }

    [Fact]
    public void A_category_waits_for_a_class_that_a_waiting_change_is_to_loosen()
    {
        var to = EvidenceCategoryClasses.FromSetting("Photo=DigitalMedia");
        IReadOnlyList<(string Category, string Class)> Kept(string rulesLater, params string[] witnessedLater) => EvidenceCategoryClasses.WhileLooseningWaits(
            [], to, [EvidenceRetentionRules.Default, Rules(rulesLater)], [[], witnessedLater]);

        Assert.Equal(to, Kept("DigitalMedia=ReportClosed:120"));
        Assert.Empty(Kept("DigitalMedia=ReportClosed:30"));
        Assert.Empty(Kept("DigitalMedia=ReportClosed:120", EvidenceRetentionClasses.General));
    }

    [Fact]
    public void A_mapping_too_long_to_hold_both_waits_whole()
    {
        static IReadOnlyList<(string Category, string Class)> Long(char letter)
        {
            Assert.True(EvidenceCategoryClasses.TryParse(string.Join(",", Enumerable.Range(10, 4).Select(i => $"{new string(letter, 98)}{i}=Weapon")), out var mapping, out _));
            return mapping;
        }
        var (from, to) = (Long('a'), Long('b'));
        Assert.Same(from, EvidenceCategoryClasses.WhileLooseningWaits(from, to, [EvidenceRetentionRules.Default], [[]]));
    }

    private static IReadOnlyList<(string Category, string Class)> Mapping(
        string from, string to, IReadOnlyDictionary<string, EvidenceRetentionRule> rules, IReadOnlyList<string> witnessed) =>
        EvidenceCategoryClasses.WhileLooseningWaits(EvidenceCategoryClasses.FromSetting(from), EvidenceCategoryClasses.FromSetting(to), [rules], [witnessed]);
}
