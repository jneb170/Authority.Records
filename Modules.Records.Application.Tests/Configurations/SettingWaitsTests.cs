using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Retention;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The wait on a loosening (roadmap 1.11, D27): what a save stores and what every reader takes before and after the change's day. The
/// tables of what loosens each setting are the domain's (<c>EvidenceRetentionTests</c>).
/// </summary>
public sealed class SettingWaitsTests
{
    private const string Rules = ConfigurationKeys.EvidenceRetentionRules;
    private const string RulesPending = ConfigurationKeys.EvidenceRetentionRulesPending;
    private const string Witness = ConfigurationKeys.EvidenceIntakeWitness;
    private const string WitnessPending = ConfigurationKeys.EvidenceIntakeWitnessPending;
    private const string Classes = ConfigurationKeys.EvidenceCategoryClasses;

    private static readonly DateTime Now = new(2026, 12, 22, 15, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2027, 1, 21, 15, 4, 5, DateTimeKind.Utc);

    private static AgencySettings Stored(DateTime at, params (string Key, string Value)[] rows) =>
        AgencySettings.From(rows.Select(r => new StoredSetting(r.Key, r.Value, null)), nowUtc: at);

    private static SettingWaits.Move Plan(string key, string? value, params (string Key, string Value)[] rows)
    {
        var (definition, settings) = (SettingsCatalog.Get(key), Stored(Now, rows));
        return SettingWaits.Plan(definition, settings, value is null ? null : definition.Canonical(value), settings.State);
    }

    // ---- The stored form ----

    [Theory]
    [InlineData("2027-01-21T15:04:05Z Drugs,Currency", "Drugs,Currency")]
    [InlineData("2027-01-21T15:04:05Z Bike parts=Weapon", "Bike parts=Weapon")] // a value with a space of its own
    [InlineData("2027-01-21T15:04:05Z", null)] // back to the default
    public void A_waiting_change_reads_back_as_written(string stored, string? value)
    {
        var change = Assert.IsType<WaitingChange>(WaitingChange.Find(stored));
        Assert.Equal(new WaitingChange(value, Later), change);
        Assert.Equal(DateTimeKind.Utc, change.TakesEffectAtUtc.Kind);
        Assert.Equal(stored, change.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("None")]
    [InlineData("2027-01-21 None")]
    [InlineData("21/01/2027T15:04:05Z None")]
    public void What_is_no_waiting_change_loosens_nothing(string? stored)
    {
        Assert.Null(WaitingChange.Find(stored));
        if (stored is not null)
            Assert.Equal("Firearm,Drugs", Stored(Later.AddYears(1), (Witness, "Firearm,Drugs"), (WitnessPending, stored)).Effective(Witness));
    }

    [Fact]
    public void Former_states_read_back_and_what_is_not_one_is_left_out()
    {
        FormerState[] states = [new("TX", Later), new("OK", Now)];
        Assert.Equal("TX 2027-01-21T15:04:05Z,OK 2026-12-22T15:04:05Z", FormerState.Write(states));
        Assert.Equal(states, FormerState.Read(FormerState.Write(states)));
        Assert.Null(FormerState.Write([]));
        Assert.Empty(FormerState.Read(null));
        Assert.Equal([new FormerState("TX", Later)], FormerState.Read("Texas 2027-01-21T15:04:05Z,TX 2027-01-21T15:04:05Z,OK soon,OK"));
    }

    // ---- What a reader takes ----

    [Fact]
    public void A_change_counts_from_its_time_on_and_not_a_second_before()
    {
        (string, string)[] rows = [(Witness, "Drugs,Currency"), (WitnessPending, "2027-01-21T15:04:05Z Drugs")];
        var before = Stored(Later.AddSeconds(-1), rows);
        Assert.Equal("Drugs,Currency", before.Effective(Witness));
        Assert.Equal(new WaitingChange("Drugs", Later), before.Waiting(Witness));

        var after = Stored(Later, rows);
        Assert.Equal(("Drugs", "Drugs"), (after.Effective(Witness), after.StoredValue(Witness)));
        Assert.Null(after.Waiting(Witness));
        Assert.DoesNotContain(after.StoredRows, r => r.Key == WitnessPending);
    }

    [Fact]
    public void A_reset_that_waited_leaves_the_default_and_a_change_of_a_default_becomes_a_value()
    {
        var reset = Stored(Later, (Rules, "General=ReportClosed:400"), (RulesPending, "2027-01-21T15:04:05Z"));
        Assert.Null(reset.StoredValue(Rules));
        Assert.Equal(SettingsCatalog.Get(Rules).Default(StateProfile.Texas), reset.Effective(Rules));

        var set = Stored(Later, (WitnessPending, "2027-01-21T15:04:05Z None"));
        Assert.Equal("None", set.Effective(Witness));
        Assert.Equal("None", Stored(Later.AddDays(1), (WitnessPending, "2027-01-21T15:04:05Z None")).StoredValue(Witness));
        Assert.NotEqual("None", Stored(Now, (WitnessPending, "2027-01-21T15:04:05Z None")).Effective(Witness));
    }

    [Fact]
    public void Each_setting_that_waits_has_a_companion_of_its_own_that_only_the_application_writes()
    {
        // The categories' classes last: they are judged by the other two (PlanTogether).
        Assert.Equal([Witness, Rules, ConfigurationKeys.EvidenceDispositionSignOffs, ConfigurationKeys.EvidenceDestructionWitness,
                ConfigurationKeys.RecordsRetentionRulesIncidents, ConfigurationKeys.RecordsRetentionRulesArrests, ConfigurationKeys.RecordsRetentionRulesCitations,
                ConfigurationKeys.RecordsRetentionRulesOther, ConfigurationKeys.RetentionOffenseBands, ConfigurationKeys.RetentionApproval,
                ConfigurationKeys.RetentionReviewDays, Classes],
            SettingWaits.Delayed.Select(d => d.Key));
        foreach (var definition in SettingWaits.Delayed)
        {
            var companion = SettingsCatalog.Get(definition.Loosening!.WaitingKey);
            Assert.Equal(SettingScope.System, companion.Scope);
            Assert.Same(definition, SettingWaits.WaitsFor(companion.Key));
            Assert.Null(SettingWaits.WaitsFor(definition.Key));
            // One person's choice for their region would reach every agency at once.
            Assert.False(definition.Layers.HasFlag(SettingLayers.Region));
        }
    }

    // ---- What a save stores ----

    [Fact]
    public void A_stricter_value_is_stored_at_once()
    {
        var move = Plan(Rules, "General=ReportClosed:365");
        Assert.Null(move.Waiting);
        Assert.Equal((true, false), (move.ChangesAnything, move.WithdrawsAWait));
        Assert.Equal(365, EvidenceRetentionRules.FromSetting(move.Own)["General"].Days);
    }

    [Fact]
    public void A_looser_value_waits_thirty_days_and_the_setting_keeps_its_own()
    {
        var move = Plan(Rules, "General=ReportClosed:30");
        Assert.Null(move.Own); // still at its default
        Assert.Equal(Later, move.Waiting!.TakesEffectAtUtc);
        Assert.Equal(30, EvidenceRetentionRules.FromSetting(move.Waiting.Value)["General"].Days);
        Assert.True(move.StartsAWait);

        var fewer = Plan(Witness, "Drugs", (Witness, "Drugs,Currency"));
        Assert.Equal(("Drugs,Currency", "Drugs"), (fewer.Own, fewer.Waiting!.Value));
    }

    [Fact]
    public void A_change_that_does_both_stores_the_stricter_part_now_and_the_whole_later()
    {
        var move = Plan(Rules, "General=ReportClosed:30,Weapon=ReportClosed:365");
        var (now, later) = (EvidenceRetentionRules.FromSetting(move.Own), EvidenceRetentionRules.FromSetting(move.Waiting!.Value));
        Assert.Equal((90, 365), (now["General"].Days, now["Weapon"].Days));
        Assert.Equal((30, 365), (later["General"].Days, later["Weapon"].Days));
    }

    /// <summary>Roadmap 1.11, D14 and D15: a sign-off or the destruction's witness dropped waits, one added asks at once.</summary>
    [Theory]
    [InlineData(ConfigurationKeys.EvidenceDispositionSignOffs, null, "CaseOfficer", null, "CaseOfficer")]
    [InlineData(ConfigurationKeys.EvidenceDispositionSignOffs, "CaseOfficer", "Prosecutor", "CaseOfficer,Prosecutor", "Prosecutor")]
    [InlineData(ConfigurationKeys.EvidenceDispositionSignOffs, "CaseOfficer,Prosecutor", "None", "CaseOfficer,Prosecutor", "None")]
    [InlineData(ConfigurationKeys.EvidenceDispositionSignOffs, "None", "Prosecutor", "Prosecutor", null)]
    [InlineData(ConfigurationKeys.EvidenceDestructionWitness, null, "NotRequired", null, "NotRequired")]
    [InlineData(ConfigurationKeys.EvidenceDestructionWitness, "NotRequired", "Required", "Required", null)]
    public void Who_must_sign_off_or_watch_is_asked_for_at_once_and_let_go_in_thirty_days(string key, string? stored, string wanted, string? own, string? waiting)
    {
        var move = Plan(key, wanted, stored is null ? [] : [(key, stored)]);
        Assert.Equal((own, waiting), (move.Own, move.Waiting?.Value));
        Assert.Equal(waiting is null ? null : Later, move.Waiting?.TakesEffectAtUtc);
    }

    [Fact]
    public void A_reset_that_loosens_waits_and_one_that_tightens_does_not()
    {
        var loosens = Plan(Rules, null, (Rules, "General=ReportClosed:400"));
        Assert.Equal(new WaitingChange(null, Later), loosens.Waiting);
        Assert.Equal(400, EvidenceRetentionRules.FromSetting(loosens.Own)["General"].Days);

        var tightens = Plan(Rules, null, (Rules, "General=ReportClosed:10"));
        Assert.Null(tightens.Own);
        Assert.Null(tightens.Waiting);
        Assert.True(tightens.ChangesAnything);
    }

    [Fact]
    public void Saving_what_waits_again_does_not_start_the_wait_again_and_another_looser_value_does()
    {
        var soon = Now.AddDays(3);
        (string, string)[] rows = [(Witness, "Drugs,Currency"), (WitnessPending, new WaitingChange("Drugs", soon).ToString())];
        var same = Plan(Witness, "Drugs", rows);
        Assert.Equal((new WaitingChange("Drugs", soon), false, false), (same.Waiting, same.ChangesAnything, same.StartsAWait));

        var other = Plan(Witness, "None", rows);
        Assert.Equal((new WaitingChange("None", Later), true, true), (other.Waiting, other.ChangesAnything, other.StartsAWait));
    }

    [Fact]
    public void Saving_the_value_in_use_or_a_stricter_one_withdraws_the_change_that_waits()
    {
        (string, string)[] rows = [(Witness, "Drugs,Currency"), (WitnessPending, "2026-12-25T00:00:00Z Drugs")];
        foreach (var value in new[] { "Drugs,Currency", "Drugs,Currency,Firearm" })
        {
            var move = Plan(Witness, value, rows);
            Assert.Null(move.Waiting);
            Assert.Equal((true, true), (move.ChangesAnything, move.WithdrawsAWait));
        }
        Assert.False(Plan(Witness, "Drugs,Currency", (Witness, "Drugs,Currency")).ChangesAnything);
    }

    /// <summary>Tightening twice and loosening once must not shorten the wait: the second change is judged against the value in use then.</summary>
    [Fact]
    public void A_change_whose_time_has_come_is_the_value_a_later_one_is_judged_against()
    {
        var move = Plan(Witness, "Drugs,Currency", (Witness, "Drugs,Currency"), (WitnessPending, "2026-12-22T15:04:05Z Drugs"));
        Assert.Equal("Drugs,Currency", move.Own);
        Assert.Null(move.Waiting);
        Assert.True(move.ChangesAnything);
        Assert.Equal("Drugs", Plan(Witness, "None", (Witness, "Drugs,Currency"), (WitnessPending, "2026-12-22T15:04:05Z Drugs")).Own);
    }

    [Fact]
    public void A_loosening_that_leaves_no_room_for_its_time_is_refused_with_why()
    {
        string Mapping(char letter, int length) => $"{new string(letter, length - 7)}=Weapon";
        var definition = SettingsCatalog.Get(Classes);
        var stored = Stored(Now, (Classes, string.Join(",", Enumerable.Range(0, 5).Select(i => Mapping((char)('a' + i), 90)))));
        var fits = SettingWaits.Plan(definition, stored, string.Join(",", Enumerable.Range(0, 4).Select(i => Mapping((char)('a' + i), 90))), stored.State);
        Assert.NotNull(fits.Waiting);
        Assert.Null(SettingWaits.Refusal(definition, fits));

        var tooLong = SettingWaits.Plan(definition, stored, string.Join(",", Enumerable.Range(5, 5).Select(i => Mapping((char)('a' + i), 98))), stored.State);
        Assert.Contains("can be at most 479 characters", SettingWaits.Refusal(definition, tooLong));
    }

    [Fact]
    public void A_change_whose_stricter_mix_is_longer_than_a_value_holds_is_refused()
    {
        // The new rules and the ones in use each fit; each is stricter than the other somewhere, so what applies while the change
        // waits takes the words of both.
        var item = new string('p', 40);
        string Rules(Func<RetentionBand, string> rule) => ReportRules(string.Join(",", RetentionBands.All.Select(b => $"{b}={rule(b)}")));
        var inUse = Rules(b => "100y|x|NotOnStateSchedule|WithoutConclusion" + (b <= RetentionBand.B ? "|UnclearedToo" : ""));
        var saved = Rules(b => $"100y|{item}|WithoutConclusion" + (b <= RetentionBand.B ? "" : "|KeepUncleared"));

        var definition = SettingsCatalog.Get(Reports);
        var stored = Stored(Now, Oklahoma, (Reports, inUse));
        Assert.Null(definition.Validate(saved, new SettingContext(stored.State, Guid.NewGuid(), new NoRoles())));
        var move = SettingWaits.Plan(definition, stored, saved, stored.State);

        Assert.True(move.Waiting!.ToString().Length <= ConfigurationKeys.MaxValueLength);
        Assert.True(move.Own!.Length > ConfigurationKeys.MaxValueLength);
        Assert.Contains("stricter", SettingWaits.Refusal(definition, move));
    }

    // ---- The states that bind the agency ----

    [Fact]
    public void A_state_the_agency_left_keeps_its_evidence_floors_until_its_time()
    {
        (string, string)[] rows = [(ConfigurationKeys.AgencyState, "OK"), (ConfigurationKeys.EvidenceFormerStates, "TX 2027-01-21T15:04:05Z")];
        var before = Stored(Later.AddSeconds(-1), rows);
        Assert.Equal(["OK", "TX"], before.EvidenceStates.Select(s => s.Code));
        Assert.Equal(StateProfile.Texas.EvidenceRetentionFloors, before.EvidenceFloors);
        var after = Stored(Later, rows);
        Assert.Equal(["OK"], after.EvidenceStates.Select(s => s.Code));
        Assert.Empty(after.EvidenceFloors);
        // Back in the state it left: its floors once.
        Assert.Equal(2, Stored(Now, (ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.EvidenceFormerStates, "TX 2027-01-21T15:04:05Z")).EvidenceFloors.Count);
    }

    [Fact]
    public void A_rule_under_the_states_floor_is_refused_with_its_law_and_one_stored_elsewhere_reads_as_the_floor()
    {
        var definition = SettingsCatalog.Get(Rules);
        var texas = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new NoRoles());
        var error = Assert.IsType<string>(definition.Validate("Biological=Intake:9000,SexualAssaultKit=Intake:365", texas));
        Assert.Contains("art. 38.43(c)", error);
        Assert.Contains("art. 38.43(c-1)", error);
        Assert.Null(definition.Validate("Biological=Intake:9000,SexualAssaultKit=Intake:365", texas with { State = new StateProfile("OK") }));

        var resolved = EvidenceRetentionRules.FromSetting(definition.Resolve("Biological=Intake:9000", StateProfile.Texas));
        Assert.Equal(EvidenceRetentionRule.OnSignOff, resolved["Biological"]);
        Assert.Contains("38.43", definition.LegalBasisFor!(StateProfile.Texas));
        Assert.Null(definition.LegalBasisFor(new StateProfile("OK")));
        Assert.DoesNotContain("Texas", definition.Description);
    }

    // ---- The records schedule (roadmap 1.20R, D5 to D8) ----

    private const string Reports = ConfigurationKeys.RecordsRetentionRulesIncidents;
    private const string ReportsPending = ConfigurationKeys.RecordsRetentionRulesIncidentsPending;
    private static readonly (string, string) Oklahoma = (ConfigurationKeys.AgencyState, "OK");

    private static string ReportRules(string value) => SettingsCatalog.Get(Reports).Canonical(value)!;

    [Fact]
    public void Records_are_kept_until_the_agency_says_otherwise_and_the_first_period_waits_thirty_days()
    {
        foreach (var set in RetentionRuleSet.All)
            Assert.True(RetentionRuleSet.KeepsEverything(set.FromSetting(Stored(Now, Oklahoma).Effective(set.Key))), set.Key);

        var first = Plan(Reports, "E=5y|PS-1", Oklahoma);
        Assert.Equal((ReportRules("E=5y|PS-1"), Now.AddDays(30)), (first.Waiting!.Value, first.Waiting.TakesEffectAtUtc));
        Assert.True(RetentionRuleSet.KeepsEverything(RetentionRuleSet.Incidents.FromSetting(first.Own)));
        var waits = Stored(Later.AddSeconds(-1), Oklahoma, (ReportsPending, first.Waiting.ToString()));
        Assert.Equal(RetentionRuleSet.Incidents.DefaultValue, waits.Effective(Reports));
        Assert.Equal(ReportRules("E=5y|PS-1"), Stored(Later, Oklahoma, (ReportsPending, first.Waiting.ToString())).Effective(Reports));
    }

    [Fact]
    public void A_longer_period_applies_at_once_and_a_change_both_ways_keeps_the_stricter_of_each_band_until_its_time()
    {
        var longer = Plan(Reports, "E=9y|PS-1", Oklahoma, (Reports, ReportRules("E=5y|PS-1")));
        Assert.Equal((ReportRules("E=9y|PS-1"), null), (longer.Own, longer.Waiting));

        // No longer waiting for the prosecution's end is looser, though the years are more.
        var looser = Plan(Reports, "E=9y|PS-1|WithoutConclusion", Oklahoma, (Reports, ReportRules("E=5y|PS-1")));
        Assert.Equal(ReportRules("E=9y|PS-1"), looser.Own);
        Assert.Equal(ReportRules("E=9y|PS-1|WithoutConclusion"), looser.Waiting!.Value);

        var both = Plan(Reports, "D=8y|PS-1,E=3y|PS-1,N=Keep", Oklahoma, (Reports, ReportRules("D=6y|PS-1,E=5y|PS-1,N=1y|PS-1")));
        Assert.Equal(ReportRules("D=8y|PS-1,E=5y|PS-1"), both.Own);
        Assert.Equal(ReportRules("D=8y|PS-1,E=3y|PS-1"), both.Waiting!.Value);
    }

    [Fact]
    public void An_offense_band_an_approver_and_the_days_to_look_wait_only_when_they_let_records_go_sooner()
    {
        var lesser = Plan(ConfigurationKeys.RetentionOffenseBands, "E=23C", Oklahoma);
        Assert.Null(lesser.Own); // nothing stored: the default stands until then
        Assert.Equal("E=23C", lesser.Waiting!.Value);
        var graver = Plan(ConfigurationKeys.RetentionOffenseBands, "C=23C", Oklahoma, (ConfigurationKeys.RetentionOffenseBands, "E=23C"));
        Assert.Equal(("C=23C", null), (graver.Own, graver.Waiting));

        Assert.Equal("SameUserMayApprove", Plan(ConfigurationKeys.RetentionApproval, "SameUserMayApprove", Oklahoma).Waiting!.Value);
        Assert.Null(Plan(ConfigurationKeys.RetentionApproval, "AnotherUser", Oklahoma, (ConfigurationKeys.RetentionApproval, "SameUserMayApprove")).Waiting);

        Assert.Equal("7", Plan(ConfigurationKeys.RetentionReviewDays, "7", Oklahoma).Waiting!.Value);
        Assert.Null(Plan(ConfigurationKeys.RetentionReviewDays, "60", Oklahoma).Waiting);
        // A hold's review date releases nothing, so its longest time is no loosening either way.
        Assert.Null(SettingsCatalog.Get(ConfigurationKeys.RetentionHoldReviewMonths).Loosening);
    }

    [Fact]
    public void In_Texas_a_rule_under_the_states_schedule_is_refused_and_one_stored_elsewhere_is_raised_to_it()
    {
        var definition = SettingsCatalog.Get(Reports);
        var texas = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new NoRoles());
        var oklahoma = texas with { State = new StateProfile("OK") };
        Assert.Contains("PS4125-05b(1)", definition.Validate("E=0y|PS-1|KeepUncleared", texas));
        Assert.Null(definition.Validate("E=1y|PS-1|KeepUncleared", texas));
        Assert.Contains("can only be Keep: no period of the state's records schedule can be applied to ", definition.Validate("N=100y|PS-1", texas));
        Assert.Null(definition.Validate(RetentionRuleSet.Incidents.DefaultValue, texas));
        Assert.Null(definition.Validate("E=0y|PS-1,N=1y|PS-1", oklahoma));

        Assert.Equal(ReportRules("E=1y|PS-1|KeepUncleared"), definition.Resolve(ReportRules("E=0y|PS-1,N=1y|PS-1"), StateProfile.Texas));
        Assert.Equal(ReportRules("E=0y|PS-1,N=1y|PS-1"), definition.Resolve(ReportRules("E=0y|PS-1,N=1y|PS-1"), oklahoma.State));
        foreach (var setting in SettingsCatalog.All.Where(d => d.Area == SettingAreas.RecordsRetention))
        {
            Assert.DoesNotContain("Texas", setting.Description);
            Assert.Equal(Permissions.RetentionApprove, setting.Permission);
            Assert.Null(setting.LegalBasis(oklahoma.State));
        }
    }

    /// <summary>What the page offers beside each rule setting in Texas is a value that setting takes, and the setting stays at Keep until somebody saves it.</summary>
    [Fact]
    public void In_Texas_the_settings_say_the_least_the_schedule_allows_and_nothing_applies_it()
    {
        var texas = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new NoRoles());
        foreach (var set in RetentionRuleSet.All)
        {
            var definition = SettingsCatalog.Get(set.Key);
            var basis = definition.LegalBasis(StateProfile.Texas)!;
            Assert.Contains("Texas", basis);
            Assert.True(RetentionRuleSet.KeepsEverything(set.FromSetting(definition.Resolve(null, StateProfile.Texas))));
            if (set == RetentionRuleSet.Others)
            {
                Assert.DoesNotContain("The least it allows", basis);
                continue;
            }
            const string says = "The least it allows is ";
            var start = basis.IndexOf(says, StringComparison.Ordinal) + says.Length;
            var offered = basis[start..basis.IndexOf("N=Keep", start, StringComparison.Ordinal)] + "N=Keep";
            Assert.Null(definition.Validate(offered, texas));
            Assert.Equal(set == RetentionRuleSet.Incidents, basis.Contains("a report with an arrest in bands A to D is kept at least 75 years (PS4125-02(2), ", StringComparison.Ordinal));
            // It says plainly what is never destroyed, a report whose only offense is on its arrest or citation included.
            Assert.Equal(set == RetentionRuleSet.Incidents, basis.Contains("no arrest or citation has cleared is kept for good (PS4125-05a, ", StringComparison.Ordinal));
            Assert.Equal(set == RetentionRuleSet.Incidents, basis.Contains("no offense or charge of its own", StringComparison.Ordinal));
            Assert.Equal(set == RetentionRuleSet.Incidents, basis.Contains("driving while intoxicated", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void In_Texas_an_offense_has_the_states_band_until_the_agency_raises_it()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.RetentionOffenseBands);
        var texas = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new NoRoles());
        Assert.Equal("None", definition.Resolve(null, new StateProfile("OK")));
        Assert.Contains(",B=35B 36A 90F 90J,C=39D 90D,D=39A 39B 39C 90B", definition.Resolve(null, StateProfile.Texas));
        Assert.Contains("gravest offense the state's own code table", definition.LegalBasis(StateProfile.Texas));

        Assert.Contains("39A, 90D, 90G can't be in a lesser band", definition.Validate("E=39A 90D 90G", texas));
        Assert.Null(definition.Validate("A=90D,C=90G", texas)); // one raised, and one the state's table does not settle
        var bands = RetentionOffenseBands.FromSetting(definition.Resolve("A=90D,C=90G", StateProfile.Texas));
        Assert.Equal((RetentionBand.A, RetentionBand.C, RetentionBand.D), (bands["90D"], bands["90G"], bands["39A"]));
    }

    /// <summary>The setting's own words: the example it gives is one each state takes, and an offense left out is where the state's table has it.</summary>
    [Fact]
    public void The_offense_bands_describe_what_an_agency_gets()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.RetentionOffenseBands);
        var example = System.Text.RegularExpressions.Regex.Match(definition.Description, "for example ([^ ]+ ?[^ ]*), or None").Groups[1].Value;
        Assert.NotEmpty(example);
        foreach (var state in new[] { StateProfile.Texas, new StateProfile("OK") })
            Assert.Null(definition.Validate(example, new SettingContext(state, Guid.NewGuid(), new NoRoles())));

        Assert.Contains("An offense left out is in the band the state's table has it in, or in A where there is none.", definition.Description);
        Assert.Equal(RetentionBand.D, AgencyRetention.Of(Settings("TX")).BandOfOffense("39A"));
        Assert.Equal(RetentionBand.A, AgencyRetention.Of(Settings("OK")).BandOfOffense("39A"));

        static AgencySettings Settings(string state) => AgencySettings.From(
            [new StoredSetting(ConfigurationKeys.AgencyState, state, null), new StoredSetting(ConfigurationKeys.RetentionOffenseBands, "None", null)]);
    }

    /// <summary>A rule written where no schedule lists the records is shown in Texas as the page can save it, with no change that waits.</summary>
    [Fact]
    public void A_rule_from_another_state_that_says_no_schedule_lists_it_can_be_saved_in_Texas_as_shown()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.RecordsRetentionRulesIncidents);
        const string stored = "D=5y|PS-1|NotOnStateSchedule,E=5y|PS-1|NotOnStateSchedule";
        Assert.Null(definition.Validate(stored, new SettingContext(new StateProfile("OK"), Guid.NewGuid(), new NoRoles())));

        var shown = definition.Resolve(stored, StateProfile.Texas)!;
        Assert.Equal("A=Keep,B=Keep,C=Keep,D=5y|PS-1|KeepUncleared,E=5y|PS-1|KeepUncleared,N=Keep", shown);
        Assert.Null(definition.Validate(shown, new SettingContext(StateProfile.Texas, Guid.NewGuid(), new NoRoles())));

        var settings = AgencySettings.From([new StoredSetting(ConfigurationKeys.AgencyState, "TX", null), new StoredSetting(definition.Key, definition.Canonical(stored), null)]);
        var move = SettingWaits.Plan(definition, settings, shown, StateProfile.Texas);
        Assert.Equal((shown, false), (move.Own, move.StartsAWait));
    }

    /// <summary>
    /// 720 and 90G have offenses DPS gives no degree, so the table puts neither in a band. The ones it does give are a second degree felony and a
    /// state jail felony, and an agency places neither code under them.
    /// </summary>
    [Fact]
    public void In_Texas_a_code_the_table_does_not_settle_is_placed_no_lower_than_its_gravest_known_offense()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.RetentionOffenseBands);
        var texas = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new NoRoles());
        Assert.Contains("720, 90G can't be in a lesser band", definition.Validate("D=90G,E=720", texas));
        Assert.Contains("720 can't be in a lesser band", definition.Validate("C=720 90G", texas));
        Assert.Null(definition.Validate("B=720,C=90G", texas));
        // Texas reports 11A to 11D in the place of 36B, and has each of them in A.
        Assert.Contains("36B can't be in a lesser band", definition.Validate("B=36B", texas));
        Assert.Null(definition.Validate("A=36B", texas));

        // One placed lower elsewhere is raised, and one the agency has not placed stays in no band, so in A.
        var raised = RetentionOffenseBands.FromSetting(definition.Resolve("E=720 90G", StateProfile.Texas));
        Assert.Equal((RetentionBand.B, RetentionBand.C), (raised["720"], raised["90G"]));
        var unplaced = RetentionOffenseBands.FromSetting(definition.Resolve(null, StateProfile.Texas));
        Assert.Equal((RetentionBand.A, RetentionBand.A), (RetentionOffenseBands.Of(unplaced, "720"), RetentionOffenseBands.Of(unplaced, "90G")));
    }

    /// <summary>
    /// Within the 30 days after a move the state left has no band for a code but the agency's own, so what is stored meanwhile leaves such a
    /// code in A. An offense the agency raises then is no lower than it asked once the state left is gone, though its change still waits.
    /// </summary>
    [Fact]
    public void An_offense_raised_soon_after_a_move_stays_raised_when_the_state_left_is_gone()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.RetentionOffenseBands);
        (string, string)[] moved = [(ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.RetentionFormerStates, "OK 2027-01-21T15:04:05Z")];
        var raised = definition.Canonical("B=39A");

        var move = SettingWaits.Plan(definition, Stored(Later.AddDays(-1), moved), raised, StateProfile.Texas);

        Assert.Equal(raised, move.Waiting?.Value);
        Assert.NotNull(move.Own);
        var after = Stored(Later, [.. moved, (definition.Key, move.Own!)]);
        Assert.InRange(RetentionOffenseBands.Of(RetentionOffenseBands.FromSetting(after.EffectiveIn(StateProfile.Texas, definition.Key)), "39A"),
            RetentionBand.A, RetentionBand.B);
    }

    [Fact]
    public void A_state_the_agency_left_keeps_its_records_schedule_until_its_time()
    {
        (string, string)[] rows = [Oklahoma, (ConfigurationKeys.RetentionFormerStates, "TX 2027-01-21T15:04:05Z"), (Reports, ReportRules("D=1y|PS-1,E=1y|PS-1,N=5y|PS-1"))];
        var before = Stored(Later.AddSeconds(-1), rows);
        Assert.Equal([StateProfile.Texas.RecordsSchedule, new StateProfile("OK").RecordsSchedule], before.RecordsSchedules.OrderByDescending(s => s.IsIssued));
        var left = AgencyRetention.Of(before);
        Assert.True(left.Rule(RetentionSeries.IncidentFamily, RetentionBand.N).IsKeep);
        Assert.Equal((2, true), (left.Rule(RetentionSeries.IncidentFamily, RetentionBand.D).Years, left.Rule(RetentionSeries.IncidentFamily, RetentionBand.D).UnclearedKeeps));
        Assert.True(left.CountsEveryUnclearedReport);
        // An arrest still keeps its report 75 years, and Texas's item is not cited for it.
        RetentionRuleSlot[] arrest = [new(RetentionSeries.ArrestAlone, RetentionBand.D)];
        var withArrest = left.Rule(RetentionSeries.IncidentFamily, RetentionBand.D, arrest);
        Assert.Equal((75, "PS-1"), (withArrest.Years, withArrest.ScheduleItem));

        var after = AgencyRetention.Of(Stored(Later, rows));
        Assert.Equal(5, after.Rule(RetentionSeries.IncidentFamily, RetentionBand.N).Years);
        Assert.Equal((1, false), (after.Rule(RetentionSeries.IncidentFamily, RetentionBand.D, arrest).Years, after.Rule(RetentionSeries.IncidentFamily, RetentionBand.D).UnclearedKeeps));
        Assert.False(after.CountsEveryUnclearedReport);
    }

    /// <summary>
    /// D6: Oklahoma's charges are a felony or a misdemeanor, and no offense there has a band but the agency's. Coming to Texas, where a third
    /// degree felony and a driving while intoxicated are in lesser bands, would otherwise let their reports go the same day.
    /// </summary>
    [Fact]
    public void A_move_to_a_state_that_tells_offenses_apart_more_finely_puts_none_in_a_lesser_band_for_thirty_days()
    {
        (string, string)[] rows =
        [
            (ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.RetentionFormerStates, "OK 2027-01-21T15:04:05Z"),
            (ConfigurationKeys.RetentionOffenseBands, "C=90B 90G,D=13B"),
        ];
        var moved = AgencyRetention.Of(Stored(Later.AddSeconds(-1), rows));
        Assert.Equal((RetentionBand.A, RetentionBand.D), (moved.BandOfCharge(OffenseLevel.ThirdDegreeFelony), moved.BandOfCharge(OffenseLevel.MisdemeanorUnspecified)));
        Assert.Equal(RetentionBand.A, moved.BandOfCharge(OffenseLevel.ClassCMisdemeanor)); // a level Oklahoma does not have
        // Its own table's in the one, Texas's in the other, and the graver of the two.
        Assert.Equal([RetentionBand.A, RetentionBand.C, RetentionBand.C, RetentionBand.A], new[] { "90D", "90B", "90G", "13B" }.Select(moved.BandOfOffense));

        var settled = AgencyRetention.Of(Stored(Later, rows));
        Assert.Equal((RetentionBand.C, RetentionBand.E), (settled.BandOfCharge(OffenseLevel.ThirdDegreeFelony), settled.BandOfCharge(OffenseLevel.ClassCMisdemeanor)));
        Assert.Equal([RetentionBand.C, RetentionBand.C, RetentionBand.C, RetentionBand.A], new[] { "90D", "90B", "90G", "13B" }.Select(settled.BandOfOffense));
    }

    /// <summary>The settings page shows the new state's table, so saving it as shown must not store for the old state what only the new one says.</summary>
    [Theory]
    [InlineData(null, "TX", "OK 2027-01-21T15:04:05Z")] // in Texas, within the 30 days
    [InlineData("D=39A", "TX", "OK 2027-01-21T15:04:05Z")]
    [InlineData(null, "OK", null)] // one import that moves the agency and brings the table
    public void An_offense_table_saved_after_a_move_waits_for_what_the_state_left_has_in_a_graver_band(string? own, string state, string? former)
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.RetentionOffenseBands);
        var shown = definition.Resolve(null, StateProfile.Texas)!;
        var rows = new List<(string, string)> { (ConfigurationKeys.AgencyState, state) };
        if (former is not null)
            rows.Add((ConfigurationKeys.RetentionFormerStates, former));
        if (own is not null)
            rows.Add((ConfigurationKeys.RetentionOffenseBands, own));
        var settings = Stored(Later.AddDays(-20), [.. rows]);

        var move = SettingWaits.Plan(definition, settings, shown, StateProfile.Texas);

        Assert.Equal(shown, move.Waiting?.Value);
        var saved = settings.With(definition, move);
        foreach (var code in new[] { "36A", "39D", "39B", "39A" })
            Assert.Equal(own == "D=39A" && code == "39A" ? RetentionBand.D : RetentionBand.A,
                RetentionOffenseBands.Of(RetentionOffenseBands.FromSetting(saved.EffectiveIn(new StateProfile("OK"), definition.Key)), code));
        Assert.Equal(RetentionBand.D, RetentionOffenseBands.Of(RetentionOffenseBands.FromSetting(saved.EffectiveIn(StateProfile.Texas, definition.Key)), "39B"));
    }

    [Fact]
    public void A_state_left_is_recorded_until_no_more_fit_and_the_next_change_is_refused()
    {
        var left = UsStates.All.Select(s => s.Code).Where(c => c is not "TX" and not "OK").Take(21)
            .Select(c => new FormerState(c, Later.AddDays(1))).ToList();
        var settings = Stored(Later, (ConfigurationKeys.AgencyState, "OK"));
        Assert.Equal(20, FormerState.Read(FormerState.After(left.Take(19), settings, leftHasRules: true, StateProfile.Texas)).Count);
        Assert.Throws<ValidationException>(() => FormerState.After(left, settings, leftHasRules: true, StateProfile.Texas));
    }

    private sealed class NoRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => new HashSet<string>();
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => false;
        public void Invalidate(Guid agencyId) { }
    }
}
