using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A connection's rules by kind of incoming data (roadmap 1G.0 PR 22, automatic acceptance, A2, A12, A13, A27;
/// <c>Documents/specs/1G.0-automatic-acceptance.md</c>): off until a person says otherwise, a change that accepts more confirmed by a second
/// person where the agency requires one, and the older column kept true only while both of the checkbox's kinds are on.
/// </summary>
public sealed class InterfaceConnectionAcceptanceTests
{
    private const string Drafts = InterfaceAcceptanceKinds.ReportDraft;
    private const string Corrections = InterfaceAcceptanceKinds.ReportCorrection;
    private const string Hours24 = "{\"largest-time-change-hours\":24}";
    private const string Hours48 = "{\"largest-time-change-hours\":48}";

    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid OtherAdmin = Guid.NewGuid();
    private static readonly Guid Mapping = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 27, 15, 0, 0, DateTimeKind.Utc);

    private static InterfaceConnection Live()
    {
        var connection = InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "northline-cad", "Dispatch", Admin, Now);
        connection.StartTesting([], Admin, Now);
        connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, Admin, new DateOnly(2026, 12, 27), Now));
        connection.ClearDomainEvents();
        return connection;
    }

    private static InterfaceAcceptanceSetting Setting(
        string kind, InterfaceAcceptancePosition position, int revision, bool secondPerson = false, string? options = null,
        bool optionsAcceptMore = false, Guid? mapping = null)
    {
        var none = kind == Drafts;
        return new InterfaceAcceptanceSetting(
            kind, none ? "Draft reports from calls" : "Dispatch's corrections to reports", position, options ?? (none ? "{}" : Hours24),
            none ? "{}" : Hours24, optionsAcceptMore, none ? string.Empty : "largest change of a time 24 hours", revision, secondPerson,
            mapping ?? Mapping);
    }

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static InterfaceConnectionAcceptance Rule(List<InterfaceConnectionAcceptance> rules, string kind) => rules.Single(r => r.Kind == kind);

    [Fact]
    public void A_kind_nobody_set_has_no_rule_and_leaving_it_off_records_nothing()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        var (changes, version) = (connection.Changes.Count, connection.Version);

        Assert.Equal(InterfaceAcceptanceChange.Set, connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Off, 0), Admin, Now));

        Assert.Empty(rules);
        Assert.Empty(connection.DomainEvents);
        Assert.Equal((changes, version), (connection.Changes.Count, connection.Version));
    }

    [Fact]
    public void Setting_a_kind_on_takes_effect_and_says_so_in_the_history_without_pausing_the_connection()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        var editor = connection.LastEditedByUserId;

        Assert.Equal(InterfaceAcceptanceChange.Set, connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), OtherAdmin, Now));

        var rule = Assert.Single(rules);
        Assert.Equal((Drafts, "On", true, 1, (Guid?)OtherAdmin, Now, connection.Id, connection.AgencyId, connection.JurisdictionId),
            (rule.Kind, rule.Position, rule.IsOn, rule.Revision, rule.ChangedByUserId, rule.ChangedAtUtc, rule.ConnectionId, rule.AgencyId, rule.JurisdictionId));
        var change = connection.Changes.Last();
        Assert.Equal((InterfaceConnectionChangeKinds.AutomaticAcceptance, OtherAdmin, "Draft reports from calls: set to accept clean ones automatically."),
            (change.Kind, change.ChangedByUserId, change.Summary));
        var raised = Assert.IsType<InterfaceConnectionChangedDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal("Draft reports from calls: set to accept clean ones automatically", raised.What);
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
        // A rule is no edit of the connection: who set it can still put the connection live.
        Assert.Equal(editor, connection.LastEditedByUserId);

        // The same again: nothing to record.
        connection.ClearDomainEvents();
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 1), Admin, Now);
        Assert.Empty(connection.DomainEvents);
        Assert.Equal(1, rule.Revision);
    }

    [Fact]
    public void The_older_column_is_true_only_while_both_of_the_checkboxs_kinds_are_on()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];

        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), Admin, Now);
        Assert.False(connection.AcceptsAutomatically);
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0), Admin, Now);
        Assert.True(connection.AcceptsAutomatically);
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Off, 1), Admin, Now);
        Assert.False(connection.AcceptsAutomatically);
        Assert.Equal("Draft reports from calls: set to a person decides.", connection.Changes.Last().Summary);
    }

    [Fact]
    public void A_rule_is_changed_at_the_revision_its_maker_read()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), Admin, Now);

        Assert.Throws<RecordVersionConflictException>(() => connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Off, 0), Admin, Now));
        Assert.Throws<RecordVersionConflictException>(() => connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 1), Admin, Now));

        // The other kind's rule does not move this one's revision.
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0), Admin, Now);
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Off, 1), Admin, Now);
        Assert.Equal((2, 1), (Rule(rules, Drafts).Revision, Rule(rules, Corrections).Revision));
    }

    [Fact]
    public void A_trial_is_set_at_once_from_either_side_and_is_not_on()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];

        // From "a person decides", with a second person required: a trial accepts nothing, so nobody confirms it (A12).
        Assert.Equal(InterfaceAcceptanceChange.Set,
            connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Trial, 0, secondPerson: true), Admin, Now));
        var rule = Rule(rules, Drafts);
        Assert.Equal((InterfaceAcceptancePosition.Trial, false, true, null), (rule.PositionNow, rule.IsOn, rule.IsAsked, rule.ProposedPosition));
        Assert.False(connection.AcceptsAutomatically);
        // From a trial to on is accepting more: it waits for somebody else.
        Assert.Equal(InterfaceAcceptanceChange.Proposed,
            connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 1, secondPerson: true), Admin, Now));
        Assert.Equal(InterfaceAcceptancePosition.Trial, rule.PositionNow);
        // And from on back to a trial is at once.
        connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", rule.Revision, Mapping, rule.ProposedOptionsJson!, OtherAdmin, Now);
        Assert.True(rule.IsOn);
        Assert.Equal(InterfaceAcceptanceChange.Set,
            connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Trial, rule.Revision, secondPerson: true), Admin, Now));
        Assert.Equal(InterfaceAcceptancePosition.Trial, rule.PositionNow);

        Assert.Equal(InterfaceAcceptancePosition.Trial, InterfaceConnectionAcceptance.PositionOf("Trial"));
        Assert.Equal(InterfaceAcceptancePosition.Off, InterfaceConnectionAcceptance.PositionOf("Shadow"));
        Assert.Equal(InterfaceAcceptancePosition.Off, InterfaceConnectionAcceptance.PositionOf("on"));
        Assert.Equal(InterfaceAcceptancePosition.Off, InterfaceConnectionAcceptance.PositionOf("2"));
        Assert.Equal(InterfaceAcceptancePosition.Off, InterfaceConnectionAcceptance.PositionOf(null));
    }

    [Fact]
    public void With_a_second_person_required_turning_a_kind_on_waits_for_somebody_else()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];

        Assert.Equal(InterfaceAcceptanceChange.Proposed,
            connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0, secondPerson: true), Admin, Now));

        var rule = Assert.Single(rules);
        Assert.Equal((false, 1, 1), (rule.IsOn, rule.Revision, rule.ProposedAtRevision));
        Assert.False(connection.AcceptsAutomatically);
        Assert.Equal("Draft reports from calls: accept clean ones automatically proposed; it waits for a second person.", connection.Changes.Last().Summary);
        var proposal = rule.ProposalAt(Now.AddDays(1))!;
        Assert.Equal((InterfaceAcceptancePosition.On, Admin, Now, Now.AddDays(7)),
            (proposal.Position, proposal.ProposedByUserId, proposal.ProposedAtUtc, proposal.LapsesUtc));

        // Not the proposer's to confirm, and not at a revision that is not the one read.
        Assert.Equal(InterfaceConnection.SecondPersonCode, Code(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, Mapping, "{}", Admin, Now)));
        Assert.Throws<RecordVersionConflictException>(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 0, Mapping, "{}", OtherAdmin, Now));
        Assert.False(rule.IsOn);

        connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, Mapping, "{}", OtherAdmin, Now.AddHours(1));

        Assert.Equal((true, 2, (Guid?)OtherAdmin, null), (rule.IsOn, rule.Revision, rule.ChangedByUserId, rule.ProposedPosition));
        Assert.Null(rule.ProposalAt(Now.AddHours(1)));
        Assert.Equal("Draft reports from calls: set to accept clean ones automatically, confirmed as it was proposed.", connection.Changes.Last().Summary);
        Assert.Equal(InterfaceConnection.NoProposalCode, Code(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 2, Mapping, "{}", Admin, Now.AddHours(2))));
    }

    [Fact]
    public void A_proposal_lapses_after_seven_days()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0, secondPerson: true), Admin, Now);
        var later = Now + InterfaceConnectionAcceptance.ProposalLasts;

        Assert.NotNull(Rule(rules, Drafts).ProposalAt(later.AddSeconds(-1)));
        Assert.Null(Rule(rules, Drafts).ProposalAt(later));
        Assert.Equal(InterfaceConnection.NoProposalCode, Code(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, Mapping, "{}", OtherAdmin, later)));
        Assert.False(Rule(rules, Drafts).IsOn);
    }

    [Fact]
    public void Off_and_a_stricter_option_take_effect_at_once_and_clear_a_proposal()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0), Admin, Now);
        var rule = Rule(rules, Corrections);

        // A looser option accepts more: proposed, and the rule stands as it was.
        Assert.Equal(InterfaceAcceptanceChange.Proposed, connection.SetAcceptance(
            rules, Setting(Corrections, InterfaceAcceptancePosition.On, 1, secondPerson: true, options: Hours48, optionsAcceptMore: true), Admin, Now));
        Assert.Equal((Hours24, Hours48, 2), (rule.OptionsJson, rule.ProposedOptionsJson, rule.Revision));

        // The same position with the options as they stand is no change, and still clears what waited.
        Assert.Equal(InterfaceAcceptanceChange.Set,
            connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 2, secondPerson: true), OtherAdmin, Now));
        Assert.Equal((true, null, 3), (rule.IsOn, rule.ProposedPosition, rule.Revision));

        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 3, secondPerson: true, options: Hours48, optionsAcceptMore: true), Admin, Now);
        Assert.Equal(InterfaceAcceptanceChange.Set,
            connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.Off, 4, secondPerson: true), Admin, Now));
        Assert.Equal((false, null, null, 5), (rule.IsOn, rule.ProposedPosition, rule.ProposedAtRevision, rule.Revision));
    }

    [Fact]
    public void Off_with_a_looser_option_is_off_at_once_and_only_the_option_waits()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), Admin, Now);
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0), Admin, Now);
        Assert.True(connection.AcceptsAutomatically);
        var rule = Rule(rules, Corrections);

        Assert.Equal(InterfaceAcceptanceChange.Proposed, connection.SetAcceptance(
            rules, Setting(Corrections, InterfaceAcceptancePosition.Off, 1, secondPerson: true, options: Hours48, optionsAcceptMore: true), Admin, Now));

        Assert.Equal((false, Hours24), (rule.IsOn, rule.OptionsJson));
        Assert.False(connection.AcceptsAutomatically);
        var proposal = rule.ProposalAt(Now)!;
        Assert.Equal((InterfaceAcceptancePosition.Off, Hours48, Admin), (proposal.Position, proposal.OptionsJson, proposal.ProposedByUserId));
        // The history says both, and the second person can confirm what waits.
        Assert.Equal(
            ["Dispatch's corrections to reports: set to a person decides.",
             "Dispatch's corrections to reports: a person decides (largest change of a time 24 hours) proposed; it waits for a second person."],
            connection.Changes.TakeLast(2).Select(c => c.Summary));
        connection.ConfirmAcceptance(rules, Corrections, "Dispatch's corrections to reports", rule.Revision, Mapping, Hours48, OtherAdmin, Now);
        Assert.Equal((false, Hours48), (rule.IsOn, rule.OptionsJson));
    }

    [Fact]
    public void A_proposal_is_confirmed_only_against_the_matching_it_was_made_with_and_whatever_else_changed()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0, secondPerson: true), Admin, Now);
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0, secondPerson: true), Admin, Now);

        // A rename and the other kind's rule move the connection's version, and neither touches this proposal.
        connection.Rename("Dispatch, north", Admin, Now);
        Assert.Equal(InterfaceConnection.ProposalStaleCode,
            Code(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, Guid.NewGuid(), "{}", OtherAdmin, Now)));
        Assert.Equal(InterfaceConnection.ProposalStaleCode,
            Code(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, null, "{}", OtherAdmin, Now)));
        Assert.False(Rule(rules, Drafts).IsOn);

        connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, Mapping, "{}", OtherAdmin, Now);
        Assert.False(connection.AcceptsAutomatically);
        connection.ConfirmAcceptance(rules, Corrections, "Dispatch's corrections to reports", 1, Mapping, Hours24, OtherAdmin, Now);

        Assert.True(Rule(rules, Drafts).IsOn && Rule(rules, Corrections).IsOn);
        Assert.True(connection.AcceptsAutomatically);
    }

    [Fact]
    public void A_proposal_can_be_taken_back_by_anyone_who_may_set_the_rules()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        Assert.Equal(InterfaceConnection.NoProposalCode, Code(() => connection.TakeBackAcceptanceProposal(rules, Drafts, "Draft reports from calls", 0, Admin, Now)));
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0, secondPerson: true), Admin, Now);

        Assert.Throws<RecordVersionConflictException>(() => connection.TakeBackAcceptanceProposal(rules, Drafts, "Draft reports from calls", 0, OtherAdmin, Now));
        connection.TakeBackAcceptanceProposal(rules, Drafts, "Draft reports from calls", 1, OtherAdmin, Now);

        var rule = Rule(rules, Drafts);
        Assert.Equal((false, null, 2), (rule.IsOn, rule.ProposedPosition, rule.Revision));
        Assert.Equal("Draft reports from calls: the proposal that waited for a second person was taken back.", connection.Changes.Last().Summary);
    }

    [Fact]
    public void A_retired_connection_takes_no_rule()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0, secondPerson: true), Admin, Now);
        connection.Retire(Admin, Now);

        Assert.Equal("interface.connection.retired", Code(() => connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.Off, 1), Admin, Now)));
        Assert.Equal("interface.connection.retired", Code(() => connection.ConfirmAcceptance(rules, Drafts, "Draft reports from calls", 1, Mapping, "{}", OtherAdmin, Now)));
        Assert.Equal("interface.connection.retired", Code(() => connection.TakeBackAcceptanceProposal(rules, Drafts, "Draft reports from calls", 1, Admin, Now)));
    }

    [Fact]
    public void The_checkbox_cleared_on_the_release_before_turns_both_rules_off_by_nobody()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), Admin, Now);
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0), Admin, Now);

        // The two agree: nothing to do, either way.
        var changes = connection.Changes.Count;
        Assert.False(connection.TakeOlderReleasesOff(rules, Now));
        Assert.False(connection.RefuseOlderReleasesTick(rules, Now));
        Assert.Equal(changes, connection.Changes.Count);

        AsTheReleaseBeforeWrites(connection, false);
        Assert.True(connection.TakeOlderReleasesOff(rules, Now.AddHours(1)));

        Assert.All(rules, r => Assert.Equal((false, null, 2), (r.IsOn, r.ChangedByUserId, r.Revision)));
        Assert.False(connection.AcceptsAutomatically);
        var change = connection.Changes.Last();
        Assert.Equal(InterfaceConnectionChange.TheSystem, change.ChangedByUserId);
        Assert.Contains("was cleared on the release before this one", change.Summary, StringComparison.Ordinal);
        // A second start finds the two agreeing.
        Assert.False(connection.TakeOlderReleasesOff(rules, Now.AddHours(2)));
        Assert.False(connection.RefuseOlderReleasesTick(rules, Now.AddHours(2)));
    }

    [Fact]
    public void The_checkbox_ticked_on_the_release_before_is_not_carried_over()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), Admin, Now);
        AsTheReleaseBeforeWrites(connection, true);

        Assert.False(connection.TakeOlderReleasesOff(rules, Now));
        Assert.True(connection.RefuseOlderReleasesTick(rules, Now));

        Assert.False(connection.AcceptsAutomatically);
        var rule = Assert.Single(rules);
        Assert.Equal((true, 1, (Guid?)Admin), (rule.IsOn, rule.Revision, rule.ChangedByUserId));
        Assert.Contains("was not carried over", connection.Changes.Last().Summary, StringComparison.Ordinal);
        Assert.False(connection.RefuseOlderReleasesTick(rules, Now));
    }

    /// <summary>The release before PR 22 writes the column by itself and knows no rules.</summary>
    private static void AsTheReleaseBeforeWrites(InterfaceConnection connection, bool ticked) =>
        typeof(InterfaceConnection).GetProperty(nameof(InterfaceConnection.AcceptsAutomatically))!.SetValue(connection, ticked);

    [Fact]
    public void A_stop_turns_the_older_column_off_and_only_a_person_with_a_reason_starts_acceptance_again()
    {
        var connection = Live();
        List<InterfaceConnectionAcceptance> rules = [];
        connection.SetAcceptance(rules, Setting(Drafts, InterfaceAcceptancePosition.On, 0), Admin, Now);
        connection.SetAcceptance(rules, Setting(Corrections, InterfaceAcceptancePosition.On, 0), Admin, Now);
        Assert.True(connection.AcceptsAutomatically);

        Assert.True(connection.StopAcceptance(rules, InterfaceAcceptanceStopReasons.TooMany, "more than 30 changes would have been accepted automatically within an hour", Now));
        Assert.Equal((true, false, InterfaceAcceptanceStopReasons.TooMany, InterfaceConnectionStatus.Live),
            (connection.AcceptanceIsStopped, connection.AcceptsAutomatically, connection.AcceptanceStopReason, connection.Status));
        // Stopped once: a second limit found in the same moment changes nothing.
        Assert.False(connection.StopAcceptance(rules, InterfaceAcceptanceStopReasons.OurErrors, "5 tries failed", Now));
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, connection.AcceptanceStopReason);
        Assert.Throws<ArgumentOutOfRangeException>(() => connection.StopAcceptance(rules, "Volume", "x", Now));

        var today = DateOnly.FromDateTime(Now);
        Assert.Equal("interface.acceptance.resume-reason", Code(() => connection.ResumeAcceptance(rules, "Because", today, Admin, Now)));
        var later = Now.AddHours(2);
        connection.ResumeAcceptance(rules, InterfaceAcceptanceResumeReasons.VolumeWasRight, today, Admin, later);
        Assert.Equal((false, true, later), (connection.AcceptanceIsStopped, connection.AcceptsAutomatically, connection.AcceptanceCountedFromUtc));
        Assert.Equal(InterfaceConnection.NotStoppedCode, Code(() => connection.ResumeAcceptance(rules, InterfaceAcceptanceResumeReasons.CauseFixed, today, Admin, later)));
    }

    [Fact]
    public void A_higher_limit_waits_for_a_second_person_where_one_is_required_and_a_lower_one_never_does()
    {
        var connection = Live();
        Assert.Equal((InterfaceConnection.HourlyLimitDefault, InterfaceConnection.OverruledLimitDefault, 0),
            (connection.AcceptanceHourlyLimit, connection.AcceptanceOverruledLimit, connection.AcceptanceLimitsRevision));

        // Not required: a higher limit holds at once.
        Assert.Equal(InterfaceAcceptanceChange.Set, connection.SetAcceptanceLimits(200, 3, 0, secondPersonRequired: false, Admin, Now));
        Assert.Equal((200, 1), (connection.AcceptanceHourlyLimit, connection.AcceptanceLimitsRevision));

        // Required: the higher one is proposed, and what is lower in the same request holds from now.
        Assert.Equal(InterfaceAcceptanceChange.Proposed, connection.SetAcceptanceLimits(100, 5, 1, secondPersonRequired: true, Admin, Now));
        Assert.Equal((100, 3), (connection.AcceptanceHourlyLimit, connection.AcceptanceOverruledLimit));
        Assert.Equal((100, 5), (connection.LimitsProposalAt(Now)!.HourlyLimit, connection.LimitsProposalAt(Now)!.OverruledLimit));
        Assert.Equal(InterfaceConnection.SecondPersonCode, Code(() => connection.ConfirmAcceptanceLimits(connection.AcceptanceLimitsRevision, Admin, Now)));
        Assert.Throws<RecordVersionConflictException>(() => connection.ConfirmAcceptanceLimits(1, OtherAdmin, Now));
        connection.ConfirmAcceptanceLimits(connection.AcceptanceLimitsRevision, OtherAdmin, Now);
        Assert.Equal((100, 5, null), (connection.AcceptanceHourlyLimit, connection.AcceptanceOverruledLimit, connection.LimitsProposalAt(Now)));

        // A proposal lapses after seven days, and a lower limit clears one that waited.
        connection.SetAcceptanceLimits(500, 5, connection.AcceptanceLimitsRevision, secondPersonRequired: true, Admin, Now);
        Assert.Null(connection.LimitsProposalAt(Now.AddDays(7)));
        Assert.Equal(InterfaceConnection.NoProposalCode, Code(() => connection.ConfirmAcceptanceLimits(connection.AcceptanceLimitsRevision, OtherAdmin, Now.AddDays(7))));
        Assert.Equal(InterfaceAcceptanceChange.Set, connection.SetAcceptanceLimits(50, 5, connection.AcceptanceLimitsRevision, secondPersonRequired: true, Admin, Now));
        Assert.Equal((50, null), (connection.AcceptanceHourlyLimit, connection.ProposedHourlyLimit));

        // Out of bounds, whoever asks.
        Assert.Equal(InterfaceConnection.LimitsCode, Code(() => connection.SetAcceptanceLimits(4, 5, connection.AcceptanceLimitsRevision, false, Admin, Now)));
        Assert.Equal(InterfaceConnection.LimitsCode, Code(() => connection.SetAcceptanceLimits(1001, 5, connection.AcceptanceLimitsRevision, false, Admin, Now)));
        Assert.Equal(InterfaceConnection.LimitsCode, Code(() => connection.SetAcceptanceLimits(50, 11, connection.AcceptanceLimitsRevision, false, Admin, Now)));
    }
}
