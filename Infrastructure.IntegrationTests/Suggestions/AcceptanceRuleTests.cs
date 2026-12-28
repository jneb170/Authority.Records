using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The rules of a connection, one per kind of incoming data (roadmap 1G.0 PR 22, automatic acceptance A2, A5, A11 to A14): what a new
/// connection says, who may set one and where, what the history and the audit log keep of it, and the second person's confirmation.
/// </summary>
public sealed class AcceptanceRuleTests : SuggestionHarness
{
    private const string Draft = InterfaceAcceptanceKinds.ReportDraft, Correction = InterfaceAcceptanceKinds.ReportCorrection;

    private Task<InterfaceAcceptanceDto> ShownAsync(InterfaceConnection connection) => Send(new GetInterfaceAcceptanceQuery(connection.Id));

    private async Task<InterfaceAcceptanceRuleDto> ShownAsync(InterfaceConnection connection, string kind) =>
        (await ShownAsync(connection)).Kinds.Single(k => k.Kind == kind);

    private Task<InterfaceAcceptanceChange> SetAsync(
        InterfaceConnection connection, string kind, InterfaceAcceptancePosition position, int revision, IReadOnlyDictionary<string, int>? options = null) =>
        Send(new SetInterfaceAcceptanceCommand(connection.Id, kind, position, options, revision));

    private async Task<List<string>> HistoryAsync(InterfaceConnection connection) =>
        [.. (await Send(new GetInterfaceConnectionHistoryQuery(connection.Id))).Select(h => h.Summary)];

    private async Task<bool> ColumnAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id).Select(c => c.AcceptsAutomatically).SingleAsync();
    }

    private void AsSecondAdmin()
    {
        ActAs(UserB, AgencyA);
        ActWith(null);
    }

    private async Task<InterfaceConnection> WithSecondPersonAsync()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, "On"));
        return connection;
    }

    [Fact]
    public async Task A_new_connection_accepts_nothing_and_lists_each_kind_it_brings_with_its_sentence()
    {
        var connection = await DispatchAsync();
        AsAdmin();

        var shown = await ShownAsync(connection);

        Assert.Equal([Draft, Correction], shown.Kinds.Select(k => k.Kind));
        Assert.All(shown.Kinds, k =>
        {
            Assert.Equal((InterfaceAcceptancePosition.Off, 0, null, null, null), (k.Position, k.Revision, k.ChangedBy, k.CarriedOverFrom, k.Proposal));
            Assert.False(string.IsNullOrWhiteSpace(k.Sentence));
        });
        var option = Assert.Single(shown.Kinds[1].Options);
        Assert.Equal((InterfaceAcceptanceRegistry.LargestTimeChangeHours, 24, 24, 1, 72), (option.Key, option.Value, option.Default, option.Minimum, option.Maximum));
        Assert.Empty(shown.Kinds[0].Options);
        Assert.Equal((false, false, false), (shown.SecondPersonRequired, shown.Stopped, shown.Retired));
        // No row is kept for a rule nobody set, and nothing is accepted.
        Assert.Empty(await StoredRulesAsync(connection.Id));
        Assert.False(await ColumnAsync(connection));
    }

    [Fact]
    public async Task Setting_a_rule_is_kept_in_the_history_and_the_audit_log_and_the_column_follows_both_kinds()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        int AuditRows()
        {
            using var db = CreateDb();
            return db.AuditLogReadModels.IgnoreQueryFilters().Count(a => a.AggregateId == connection.Id && a.UserId == UserA);
        }
        var before = AuditRows();

        Assert.Equal(InterfaceAcceptanceChange.Set, await SetAsync(connection, Draft, InterfaceAcceptancePosition.On, 0));
        Assert.Equal(before + 1, AuditRows());
        // One kind alone: the release before this one reads the column as both, so it stays false (A24).
        Assert.False(await ColumnAsync(connection));
        Assert.Equal(InterfaceAcceptanceChange.Set, await SetAsync(
            connection, Correction, InterfaceAcceptancePosition.On, 0, new Dictionary<string, int> { [InterfaceAcceptanceRegistry.LargestTimeChangeHours] = 48 }));
        Assert.True(await ColumnAsync(connection));

        var correction = await ShownAsync(connection, Correction);
        Assert.Equal((InterfaceAcceptancePosition.On, 1, 48), (correction.Position, correction.Revision, Assert.Single(correction.Options).Value));
        Assert.NotNull(correction.ChangedBy);
        Assert.Equal(
            [
                "Dispatch's corrections to reports: set to accept clean ones automatically (largest change of a time 48 hours).",
                "Draft reports from calls: set to accept clean ones automatically.",
            ], (await HistoryAsync(connection)).Take(2));

        // Back to a person decides: the column goes with it at once.
        await SetAsync(connection, Draft, InterfaceAcceptancePosition.Off, 1);
        Assert.False(await ColumnAsync(connection));
        Assert.Equal("Draft reports from calls: set to a person decides.", (await HistoryAsync(connection))[0]);
        Assert.Equal(before + 3, AuditRows());
    }

    [Fact]
    public async Task A_rule_is_set_against_its_own_revision_by_who_may_activate_and_never_on_trial_yet()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await SetAsync(connection, Draft, InterfaceAcceptancePosition.On, 0);

        // Somebody who read it before that change.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => SetAsync(connection, Draft, InterfaceAcceptancePosition.Off, 0));
        // The other kind's rule did not move with it.
        Assert.Equal(0, (await ShownAsync(connection, Correction)).Revision);
        // Renaming the connection moves its version, not a rule's revision.
        connection = (await StoredConnectionAsync(connection.Id))!;
        await Send(new RenameInterfaceConnectionCommand(connection.Id, "County dispatch", connection.Version));
        Assert.Equal(1, (await ShownAsync(connection, Draft)).Revision);

        Assert.Equal(InterfaceConnection.TrialNotYetCode, (await Assert.ThrowsAsync<DomainException>(
            () => SetAsync(connection, Correction, InterfaceAcceptancePosition.Trial, 0))).Code);
        Assert.Equal(InterfaceAcceptanceRules.UnknownKindCode, (await Assert.ThrowsAsync<DomainException>(
            () => SetAsync(connection, "report-place", InterfaceAcceptancePosition.On, 0))).Code);
        Assert.Equal(InterfaceAcceptanceRules.OptionsCode, (await Assert.ThrowsAsync<DomainException>(() => SetAsync(
            connection, Correction, InterfaceAcceptancePosition.On, 0, new Dictionary<string, int> { [InterfaceAcceptanceRegistry.LargestTimeChangeHours] = 73 }))).Code);
        Assert.Equal(InterfaceAcceptanceRules.OptionsCode, (await Assert.ThrowsAsync<DomainException>(() => SetAsync(
            connection, Draft, InterfaceAcceptancePosition.On, 1, new Dictionary<string, int> { ["no-such-option"] = 1 }))).Code);

        // Reading needs interface.read; setting needs interface.activate, as turning the connection on does.
        As(Supervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0));
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure });
        Assert.Equal(InterfaceAcceptancePosition.On, (await ShownAsync(connection, Draft)).Position);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Correction, 0)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new TakeBackInterfaceAcceptanceProposalCommand(connection.Id, Correction, 0)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PutAwayInterfaceAcceptanceNoteCommand(connection.Id)));
        Assert.Equal(0, (await ShownAsync(connection, Correction)).Revision);

        // Another agency's administrator finds no such connection.
        AsAdmin(AgencyB);
        await Assert.ThrowsAnyAsync<Exception>(() => ShownAsync(connection));
        await Assert.ThrowsAnyAsync<Exception>(() => SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0));
        AsAdmin();
        Assert.Equal(0, (await ShownAsync(connection, Correction)).Revision);
    }

    [Fact]
    public async Task A_connection_that_brings_nothing_to_accept_or_is_retired_takes_no_rule()
    {
        // The test bench's connector receives no calls.
        var bench = await ConnectionAsync(InterfaceConnectionStatus.Live);
        AsAdmin();
        Assert.Empty((await ShownAsync(bench)).Kinds);
        Assert.Equal(InterfaceAcceptanceRules.NothingToAcceptCode, (await Assert.ThrowsAsync<DomainException>(
            () => SetAsync(bench, Draft, InterfaceAcceptancePosition.On, 0))).Code);
        Assert.Empty(await StoredRulesAsync(bench.Id));

        var retired = await DispatchAsync();
        AsAdmin();
        await SetAsync(retired, Draft, InterfaceAcceptancePosition.On, 0);
        await SetAsync(retired, Correction, InterfaceAcceptancePosition.On, 0);
        var stored = (await StoredConnectionAsync(retired.Id))!;
        await Send(new RetireInterfaceConnectionCommand(retired.Id, stored.Version));

        // Retired, it receives nothing; the rules stay as its record and take no change.
        Assert.True((await ShownAsync(retired)).Retired);
        await Assert.ThrowsAsync<DomainException>(() => SetAsync(retired, Draft, InterfaceAcceptancePosition.Off, 1));
        await Assert.ThrowsAsync<DomainException>(() => SetAsync(retired, Correction, InterfaceAcceptancePosition.On, 1));
    }

    [Fact]
    public async Task A_kind_that_is_on_is_shown_and_can_be_turned_off_where_the_connector_is_no_longer_offered()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await SetAsync(connection, Draft, InterfaceAcceptancePosition.On, 0);
        // A connector this release does not have: it offers nothing.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(
                $"""UPDATE "InterfaceConnections" SET "ConnectorKey" = 'a-later-connector' WHERE "Id" = {connection.Id}"""));

        AsAdmin();
        var shown = Assert.Single((await ShownAsync(connection)).Kinds);
        Assert.Equal((Draft, InterfaceAcceptancePosition.On), (shown.Kind, shown.Position));
        // It cannot be made to accept more, and a person can always have the queue back.
        await Assert.ThrowsAsync<DomainException>(() => SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0));
        await SetAsync(connection, Draft, InterfaceAcceptancePosition.Off, 1);
        Assert.Empty((await ShownAsync(connection)).Kinds);
    }

    [Fact]
    public async Task With_a_second_person_required_what_accepts_more_waits_and_what_accepts_less_does_not()
    {
        var connection = await WithSecondPersonAsync();

        Assert.Equal(InterfaceAcceptanceChange.Proposed, await SetAsync(connection, Draft, InterfaceAcceptancePosition.On, 0));
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0));
        // Nothing is accepted on a proposal.
        Assert.False(await ColumnAsync(connection));
        var draft = await ShownAsync(connection, Draft);
        Assert.Equal((InterfaceAcceptancePosition.Off, 1, InterfaceAcceptancePosition.On, true, false),
            (draft.Position, draft.Revision, draft.Proposal!.Position, draft.Proposal.ProposedByMe, draft.Proposal.MatchingChanged));
        Assert.Equal(Now + InterfaceConnectionAcceptance.ProposalLasts, draft.Proposal.LapsesUtc);
        Assert.Equal(InterfaceConnection.SecondPersonCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Draft, 1)))).Code);

        // Each kind is confirmed by itself, against its own revision: the first confirmation does not make the second stale.
        AsSecondAdmin();
        await Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Draft, 1));
        Assert.False(await ColumnAsync(connection));
        await Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Correction, 1));
        Assert.True(await ColumnAsync(connection));
        Assert.All((await ShownAsync(connection)).Kinds, k => Assert.Equal((InterfaceAcceptancePosition.On, 2, null), (k.Position, k.Revision, k.Proposal)));

        // A looser option waits too, and the rule in force stays as it was meanwhile; a stricter one and Off take effect at once.
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await SetAsync(
            connection, Correction, InterfaceAcceptancePosition.On, 2, new Dictionary<string, int> { [InterfaceAcceptanceRegistry.LargestTimeChangeHours] = 72 }));
        var correction = await ShownAsync(connection, Correction);
        Assert.Equal((24, 72), (Assert.Single(correction.Options).Value, Assert.Single(correction.Proposal!.Options).Value));
        Assert.True(await ColumnAsync(connection));
        Assert.Equal(InterfaceAcceptanceChange.Set, await SetAsync(
            connection, Correction, InterfaceAcceptancePosition.On, 3, new Dictionary<string, int> { [InterfaceAcceptanceRegistry.LargestTimeChangeHours] = 2 }));
        correction = await ShownAsync(connection, Correction);
        Assert.Equal((2, null), (Assert.Single(correction.Options).Value, correction.Proposal));
        Assert.Equal(InterfaceAcceptanceChange.Set, await SetAsync(connection, Draft, InterfaceAcceptancePosition.Off, 2));
        Assert.False(await ColumnAsync(connection));
    }

    [Fact]
    public async Task A_proposal_lapses_after_seven_days_and_is_stale_once_the_matching_changed_but_not_when_the_connection_is_renamed()
    {
        var connection = await WithSecondPersonAsync();
        await SetAsync(connection, Draft, InterfaceAcceptancePosition.On, 0);
        await SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0);

        // A rename moves the connection's version and nothing a rule is confirmed against.
        var stored = (await StoredConnectionAsync(connection.Id))!;
        await Send(new RenameInterfaceConnectionCommand(connection.Id, "County dispatch", stored.Version));
        AsSecondAdmin();
        await Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Draft, 1));

        // New matching went live since the other was proposed: what was proposed was proposed for other data.
        AsAdmin();
        var type = InterfaceMessageTypes.CallForService;
        var mapping = await Send(new CreateInterfaceMappingDraftCommand(connection.Id, type.Key, type.Version, null));
        var draft = await Send(new GetInterfaceMappingQuery(connection.Id, mapping));
        await Send(new SaveInterfaceMappingDraftCommand(connection.Id, mapping, [.. Lines, Copy(CallForServiceMessage.CallId, "Case")], draft.Version.Revision));
        draft = await Send(new GetInterfaceMappingQuery(connection.Id, mapping));
        AsSecondAdmin();
        await Send(new PutInterfaceMappingLiveCommand(connection.Id, mapping, draft.Version.Revision));
        Assert.True((await ShownAsync(connection, Correction)).Proposal!.MatchingChanged);
        Assert.Equal(InterfaceConnection.ProposalStaleCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Correction, 1)))).Code);
        Assert.Equal(InterfaceAcceptancePosition.Off, (await ShownAsync(connection, Correction)).Position);

        // Proposed again against the matching as it is, and left for more than a week.
        AsAdmin();
        await Send(new TakeBackInterfaceAcceptanceProposalCommand(connection.Id, Correction, 1));
        await SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 2);
        Time.Advance(InterfaceConnectionAcceptance.ProposalLasts - TimeSpan.FromMinutes(1));
        Assert.NotNull((await ShownAsync(connection, Correction)).Proposal);
        Time.Advance(TimeSpan.FromMinutes(2));
        AsSecondAdmin();
        Assert.Null((await ShownAsync(connection, Correction)).Proposal);
        Assert.Equal(InterfaceConnection.NoProposalCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Correction, 3)))).Code);
        Assert.Equal(InterfaceAcceptancePosition.Off, (await ShownAsync(connection, Correction)).Position);
        Assert.False(await ColumnAsync(connection));
    }

    [Fact]
    public async Task Two_first_rules_of_one_kind_at_once_are_a_conflict_to_read_again_and_retry()
    {
        var connection = await DispatchAsync();
        // As two administrators' requests: a kind nobody set has no row, so both read revision 0 and both add its first.
        await using var first = CreateDb();
        await using var second = CreateDb();
        async Task<InterfaceConnection> SetAsync(AppDbContext db)
        {
            var read = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connection.Id);
            List<InterfaceConnectionAcceptance> rules = [];
            read.SetAcceptance(
                rules,
                new InterfaceAcceptanceSetting(
                    Draft, "Draft reports from calls", InterfaceAcceptancePosition.On, "{}", "{}", OptionsAcceptMore: false, string.Empty,
                    ExpectedRevision: 0, SecondPersonRequired: false, LiveMappingId: null),
                UserA, Now);
            db.InterfaceConnectionAcceptances.AddRange(rules);
            return read;
        }
        await SetAsync(first);
        await SetAsync(second);
        await first.SaveChangesAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        Assert.Equal((Draft, true, 1), Assert.Single(await StoredRulesAsync(connection.Id)) is var kept ? (kept.Kind, kept.IsOn, kept.Revision) : default);
    }

    [Fact]
    public async Task What_the_second_person_confirms_is_stored_as_it_was_shown_to_them()
    {
        var connection = await WithSecondPersonAsync();
        await SetAsync(connection, Correction, InterfaceAcceptancePosition.On, 0);
        // A later release allows more hours, one of its administrators proposed them, and then the software was rolled back.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceConnectionAcceptances.IgnoreQueryFilters().Where(r => r.Kind == Correction)
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.ProposedOptionsJson, "{\"largest-time-change-hours\":500}")));
        AsSecondAdmin();
        Assert.Equal(24, Assert.Single((await ShownAsync(connection, Correction)).Proposal!.Options).Value);

        await Send(new ConfirmInterfaceAcceptanceCommand(connection.Id, Correction, 1));

        Assert.Equal((true, "{\"largest-time-change-hours\":24}"),
            Assert.Single(await StoredRulesAsync(connection.Id)) is var kept ? (kept.IsOn, kept.OptionsJson) : default);
    }

    [Fact]
    public async Task What_a_rule_does_not_say_the_engine_does_not_do()
    {
        // Drafts on, corrections a person's: the call's report is started, and its corrected time waits.
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        AsAdmin();
        await ImportAsync(connection, Needed("26-0001") with { Badge = "412", Seq = "1" });
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync());

        AsAdmin();
        await ImportAsync(connection, Needed("26-0001") with { Badge = "412", Seq = "2", Received = "12/20/2026 13:45" });
        await MakeDraftsAsync();

        var change = Assert.Single(await StoredSuggestionsAsync(), s => s.Kind == InterfaceSuggestionKind.ReportChange);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (change.Status, change.Reason, change.DraftDueUtc));
        Assert.Equal(report.ReportedOnUtc, (await ReportAsync(report.Id)).ReportedOnUtc);
    }

    private async Task<InterfaceConnection?> StoredConnectionAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id);
    }
}
