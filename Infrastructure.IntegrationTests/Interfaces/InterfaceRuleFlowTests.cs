using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The rules' requests through the real pipeline (roadmap 1G.0 PR 12b, D26, D35): a draft sends nothing, one version is live at a time, a second
/// person puts it live where the agency requires one, and a rule can hold back more than the law, never what the message cannot go without.
/// </summary>
public sealed class InterfaceRuleFlowTests : InterfaceDeliveryHarness
{
    public InterfaceRuleFlowTests()
    {
        UserNames[UserA] = "Avery Admin";
        UserNames[UserB] = "Blake Admin";
    }

    private static SaveInterfaceRuleDraftCommand Draft(
        InterfaceConnection connection, long? revision = null, string trigger = nameof(ArrestForBookingTrigger.Recorded), Guid? facility = null, params string[] heldBack) =>
        new(connection.Id, Booking.Key, Booking.Version, trigger, facility, heldBack, revision);

    private async Task<InterfaceRuleDto> OnlyAsync(InterfaceConnection connection, InterfaceRuleStatus status) =>
        Assert.Single((await Send(new GetInterfaceRulesQuery(connection.Id))).Rules, r => r.Status == status);

    private async Task<string> RefusedAsync<T>(IRequest<T> request) => (await Assert.ThrowsAsync<DomainException>(() => Send(request))).Code;

    [Fact]
    public async Task A_connection_says_what_a_rule_of_it_can_send_when_and_which_fields_may_be_held_back()
    {
        var connection = await ConnectionAsync(connectorKey: SendingJail);

        var rules = await Send(new GetInterfaceRulesQuery(connection.Id));

        Assert.Empty(rules.Rules);
        Assert.False(rules.SecondPersonRequired);
        var type = Assert.Single(rules.MessageTypes);
        Assert.Equal((Booking.Key, Booking.Version), (type.Key, type.Version));
        Assert.Equal(Enum.GetNames<ArrestForBookingTrigger>(), type.Triggers.Select(t => t.Key));
        Assert.Equal(Booking.Fields.Select(f => (f.Key, f.Required)), type.Fields.Select(f => (f.Key, f.Required)));
    }

    [Fact]
    public async Task A_rule_is_told_what_it_cannot_have_sent_as_the_decision_has_it()
    {
        // Texas, a jail: no answer of its table lets any of these go there, and an arrest goes before its approval.
        Assert.Equal(
            [InterfaceWithheldReason.HeldForCourtOrder, InterfaceWithheldReason.SealedByOrder, InterfaceWithheldReason.AboutAChild, InterfaceWithheldReason.AgeNotKnown,
                InterfaceWithheldReason.RestrictedByAgency, InterfaceWithheldReason.UnderNondisclosure],
            await NeverSentAsync(SendingJail));
        // A system of the agency's own that keeps children's records apart is sent them, and an arrest under nondisclosure.
        Assert.Equal([InterfaceWithheldReason.HeldForCourtOrder, InterfaceWithheldReason.SealedByOrder, InterfaceWithheldReason.AgeNotKnown, InterfaceWithheldReason.RestrictedByAgency],
            await NeverSentAsync(SendingApart));

        async Task<IEnumerable<InterfaceWithheldReason>> NeverSentAsync(string connectorKey)
        {
            var connection = await ConnectionAsync(connectorKey: connectorKey);
            var never = Assert.Single((await Send(new GetInterfaceRulesQuery(connection.Id))).MessageTypes).NeverSent;
            Assert.All(never, n => Assert.Equal(InterfaceKindLabels.Of(n.Reason), n.Label));
            return never.Select(n => n.Reason);
        }
    }

    [Fact]
    public async Task Where_no_arrest_report_is_approved_the_trigger_says_when_the_message_goes()
    {
        var connection = await ConnectionAsync(connectorKey: SendingJail);
        async Task<string?[]> NotesAsync() => Assert.Single((await Send(new GetInterfaceRulesQuery(connection.Id))).MessageTypes).Triggers.Select(t => t.Note).ToArray();

        Assert.Equal([null, "This agency does not review arrest reports, so the message goes when the arrest is opened."], await NotesAsync());
        await SetSettingAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Arrest);
        Assert.Equal([null, null], await NotesAsync());
    }

    [Fact]
    public async Task A_draft_sends_nothing_and_goes_live_and_the_version_before_it_ends()
    {
        var jail = await JailAsync();
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail);
        await Send(Draft(connection, facility: jail, heldBack: ArrestForBookingMessage.LicenseNumber));
        await ArrestAsync("AR-26-0401");
        Assert.Equal(0, await DeliverAsync());

        var draft = await OnlyAsync(connection, InterfaceRuleStatus.Draft);
        Assert.Equal((1, jail, CountyJail, "Avery Admin", null), (draft.Number, draft.FacilityId, draft.FacilityName, draft.LastEditedBy, draft.WentLiveBy));
        Assert.Equal([ArrestForBookingMessage.LicenseNumber], draft.HeldBackFields);
        await Send(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision));
        // Nothing that happened before the rule went live is sent.
        Assert.Equal(0, await DeliverAsync());
        await ArrestAsync("AR-26-0402", last: "Later");
        Assert.Equal(1, await DeliverAsync());
        Assert.DoesNotContain(License, Assert.Single(ArrivedAt(connection)));

        await Send(Draft(connection));
        var second = await OnlyAsync(connection, InterfaceRuleStatus.Draft);
        ActAs(UserB, AgencyA);
        await Send(new PutInterfaceRuleLiveCommand(connection.Id, second.Id, second.Revision));
        var live = await OnlyAsync(connection, InterfaceRuleStatus.Live);
        Assert.Equal((2, "Blake Admin"), (live.Number, live.WentLiveBy));
        var earlier = await OnlyAsync(connection, InterfaceRuleStatus.Earlier);
        Assert.Equal((1, "Blake Admin", Now), (earlier.Number, earlier.EndedBy, earlier.EndedUtc));

        await Send(new TurnOffInterfaceRuleCommand(connection.Id, live.Id, live.Revision));
        await ArrestAsync("AR-26-0403", last: "Afterwards");
        Assert.Equal(0, await DeliverAsync());
    }

    [Fact]
    public async Task Where_the_agency_requires_a_second_person_the_last_editor_cannot_put_the_rule_live()
    {
        await SetSettingAsync(ConfigurationKeys.InterfaceSecondPersonActivates, "On");
        var connection = await ConnectionAsync(connectorKey: SendingJail);
        await Send(Draft(connection));
        var draft = await OnlyAsync(connection, InterfaceRuleStatus.Draft);
        Assert.True((await Send(new GetInterfaceRulesQuery(connection.Id))).SecondPersonRequired);

        Assert.Equal("interface.second-person", await RefusedAsync(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision)));
        ActAs(UserB, AgencyA);
        await Send(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision));
        Assert.Equal(1, (await OnlyAsync(connection, InterfaceRuleStatus.Live)).Number);
    }

    [Fact]
    public async Task Two_editors_of_one_draft_do_not_overwrite_each_other()
    {
        var connection = await ConnectionAsync(connectorKey: SendingJail);
        Assert.Equal(0, await Send(Draft(connection)));
        Assert.Equal("interface.rule.draft-open", await RefusedAsync(Draft(connection)));
        Assert.Equal(1, await Send(Draft(connection, 0, nameof(ArrestForBookingTrigger.Approved))));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Draft(connection, 0)));

        var draft = await OnlyAsync(connection, InterfaceRuleStatus.Draft);
        Assert.Equal((nameof(ArrestForBookingTrigger.Approved), "the report of such an arrest is approved"), (draft.Trigger, draft.TriggerName));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, 0)));
        await Send(new DiscardInterfaceRuleDraftCommand(connection.Id, draft.Id, draft.Revision));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Draft(connection, 2)));
        // A discarded draft's number is not used again.
        await Send(Draft(connection));
        Assert.Equal(2, (await OnlyAsync(connection, InterfaceRuleStatus.Draft)).Number);
    }

    [Fact]
    public async Task A_rule_says_only_what_its_message_and_its_agency_have()
    {
        var connection = await ConnectionAsync(connectorKey: SendingJail);

        Assert.Equal("interface.rule.trigger", await RefusedAsync(Draft(connection, trigger: "Booked")));
        Assert.Equal("interface.rule.fields", await RefusedAsync(Draft(connection, heldBack: "narrative")));
        Assert.Equal("interface.rule.fields", await RefusedAsync(Draft(connection, heldBack: ArrestForBookingMessage.LastName)));
        Assert.Equal("interface.rule.facility", await RefusedAsync(Draft(connection, facility: Guid.NewGuid())));
        Assert.Equal("interface.rule.message-type", await RefusedAsync(Draft(connection) with { MessageTypeVersion = 2 }));
        Assert.Equal("interface.rule.message-type", await RefusedAsync(Draft(connection) with { MessageTypeKey = Modules.Records.Application.Interfaces.InterfaceMessageTypes.LoopbackTest.Key, MessageTypeVersion = 1 }));

        // A jail taken off the list after the draft was saved.
        var jail = await JailAsync();
        await Send(Draft(connection, facility: jail));
        await using (var db = CreateDb())
            await db.PicklistItems.Where(p => p.Id == jail).ExecuteUpdateAsync(set => set.SetProperty(p => p.IsActive, false));
        var draft = await OnlyAsync(connection, InterfaceRuleStatus.Draft);
        Assert.Equal("interface.rule.facility", await RefusedAsync(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision)));

        var retired = await ConnectionAsync(InterfaceConnectionStatus.Retired, connectorKey: SendingJail);
        Assert.Equal("interface.connection.retired", await RefusedAsync(Draft(retired)));
        var elsewhere = await ConnectionAsync(connectorKey: OtherStatesJail);
        Assert.Equal("interface.connector.unavailable", await RefusedAsync(Draft(elsewhere)));
        Assert.Empty((await Send(new GetInterfaceRulesQuery(elsewhere.Id))).MessageTypes);
    }

    [Fact]
    public async Task Reading_writing_and_putting_live_are_three_permissions_and_another_connections_rule_is_not_found()
    {
        var connection = await ConnectionAsync(connectorKey: SendingJail);
        await Send(Draft(connection));
        var draft = await OnlyAsync(connection, InterfaceRuleStatus.Draft);

        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure });
        await Send(Draft(connection, draft.Revision));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision + 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new TurnOffInterfaceRuleCommand(connection.Id, draft.Id, draft.Revision + 1)));
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceActivate });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(Draft(connection, draft.Revision + 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DiscardInterfaceRuleDraftCommand(connection.Id, draft.Id, draft.Revision + 1)));
        ActWith(new HashSet<string> { Permissions.InterfaceAudit });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceRulesQuery(connection.Id)));

        ActWith(null);
        // Another connection of the same agency, and another agency.
        var other = await ConnectionAsync(connectorKey: SendingJail);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PutInterfaceRuleLiveCommand(other.Id, draft.Id, draft.Revision + 1)));
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceRulesQuery(connection.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PutInterfaceRuleLiveCommand(connection.Id, draft.Id, draft.Revision + 1)));
    }

    /// <summary>The loopback is any agency's test bench: an agency can try its rule before it has a jail to send to.</summary>
    [Fact]
    public async Task The_loopback_can_be_sent_arrests_by_a_rule_and_a_connection_that_only_receives_cannot()
    {
        var bench = await ConnectionAsync(InterfaceConnectionStatus.Live);
        await Send(Draft(bench));
        var draft = await OnlyAsync(bench, InterfaceRuleStatus.Draft);
        await Send(new PutInterfaceRuleLiveCommand(bench.Id, draft.Id, draft.Revision));
        await ArrestAsync("AR-26-0404");
        await DeliverAsync();
        Assert.Contains(Last, Assert.Single(ArrivedAt(bench)));

        var receives = await ConnectionAsync(connectorKey: CadFileImportConnector.ConnectorKey);
        Assert.Empty((await Send(new GetInterfaceRulesQuery(receives.Id))).MessageTypes);
        Assert.Equal("interface.rule.message-type", await RefusedAsync(Draft(receives)));
    }
}
