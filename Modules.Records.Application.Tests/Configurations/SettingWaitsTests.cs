using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;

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
        Assert.Equal([Witness, Rules, ConfigurationKeys.EvidenceDispositionSignOffs, ConfigurationKeys.EvidenceDestructionWitness, Classes],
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

    private sealed class NoRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => new HashSet<string>();
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => false;
        public void Invalidate(Guid agencyId) { }
    }
}
