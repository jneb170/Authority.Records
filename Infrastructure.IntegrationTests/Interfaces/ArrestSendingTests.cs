using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Roadmap 1G.0 PR 14: what an arrest's own page says of the rules that send it. It states the rule for the arrest as it stands, says nothing of what became
/// of it, and tells of a court order only who carries orders out and reads the register (D23).
/// </summary>
public sealed class ArrestSendingTests : InterfaceDeliveryHarness
{
    /// <summary>Reads and writes arrests, and holds nothing of a court's.</summary>
    private void AsOfficer(params string[] without) =>
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead, Permissions.RestrictedSealed, .. without]).ToHashSet());

    private void AsCustodian() => ActWith(new HashSet<string>(Permissions.Agency));

    private async Task<ArrestSendingDto> AskAsync(Guid arrestId) => (await Send(new GetArrestSendingQuery(arrestId)))!;

    private async Task<ArrestDestinationDto> OnlyAsync(Guid arrestId) => Assert.Single((await AskAsync(arrestId)).Destinations);

    [Fact]
    public async Task An_arrest_on_its_way_to_the_jail_goes_to_whom_the_agreement_names()
    {
        var connection = await SendingAsync(facility: await JailAsync());
        var arrestId = await ArrestAsync("AR-26-0701");

        var goes = await OnlyAsync(arrestId);

        Assert.Equal((connection.Id, "Test bench", CountyJail, ArrestSendingAnswer.Goes, false), (goes.ConnectionId, goes.Party, goes.Jail, goes.Answer, goes.Stopped));
        Assert.Empty(goes.Needs);
        Assert.Empty(goes.Reasons);
        // It says nothing of the arrest or the person, and nothing of whether it was sent.
        var before = JsonSerializer.Serialize(await AskAsync(arrestId));
        Assert.DoesNotContain(Last, before);
        Assert.Equal(1, await DeliverAsync());
        Assert.Equal(before, JsonSerializer.Serialize(await AskAsync(arrestId)));
    }

    [Fact]
    public async Task What_an_arrest_still_lacks_is_said_in_the_order_an_officer_comes_to_it()
    {
        await SendingAsync(facility: await JailAsync());
        var arrestId = await ArrestAsync("AR-26-0702", answer: null, charged: false);

        Assert.Equal((ArrestSendingAnswer.Waits, "Charge,Custody"), Said(await OnlyAsync(arrestId)));

        // Taken to a jail, and nobody said which: the rule is for one of them.
        await Send(new SaveArrestCustodyCommand(arrestId, null, ArrestCustodyAnswers.Jail, null));
        Assert.Equal((ArrestSendingAnswer.Waits, "Charge,Jail"), Said(await OnlyAsync(arrestId)));
    }

    [Fact]
    public async Task A_rule_that_is_not_for_the_arrest_is_not_named()
    {
        await SendingAsync(facility: await JailAsync());

        Assert.Empty((await AskAsync(await ArrestAsync("AR-26-0703", answer: ArrestCustodyAnswers.CitedAndReleased, last: "Cited"))).Destinations);
        Assert.Empty((await AskAsync(await ArrestAsync("AR-26-0704", facility: await JailAsync("Example City Jail"), last: "City"))).Destinations);
        Assert.Single((await AskAsync(await ArrestAsync("AR-26-0705"))).Destinations);
    }

    [Fact]
    public async Task Where_reports_are_approved_an_arrest_waits_for_its_approval_and_elsewhere_to_be_opened()
    {
        await SendingAsync(trigger: ArrestForBookingTrigger.Approved);
        var arrestId = await ArrestAsync("AR-26-0706");

        Assert.Equal((ArrestSendingAnswer.Waits, "Opening"), Said(await OnlyAsync(arrestId)));
        await SetSettingAsync(ConfigurationKeys.ReportApprovalRequired, $"{ReportApprovalTypes.Incident},{ReportApprovalTypes.Arrest}");
        Assert.Equal((ArrestSendingAnswer.Waits, "Approval"), Said(await OnlyAsync(arrestId)));

        await SetSettingAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Default);
        await Send(new OpenArrestCommand(arrestId));
        Assert.Equal((ArrestSendingAnswer.Goes, ""), Said(await OnlyAsync(arrestId)));

        // Closed with a report that was sent back: nobody can submit it any more, so the rule is not for it.
        await SetAsync(arrestId, RecordStatus.Closed, ReviewStatuses.Returned);
        Assert.Empty((await AskAsync(arrestId)).Destinations);
    }

    [Fact]
    public async Task An_archived_arrest_changes_no_more_and_nothing_is_said_of_it()
    {
        await SendingAsync();
        var arrestId = await ArrestAsync("AR-26-0707");

        await SetAsync(arrestId, RecordStatus.Closed, ReviewStatuses.NotRequired);
        Assert.Single((await AskAsync(arrestId)).Destinations);
        await SetAsync(arrestId, RecordStatus.Archived, ReviewStatuses.NotRequired);
        Assert.Empty((await AskAsync(arrestId)).Destinations);
    }

    [Fact]
    public async Task What_holds_an_arrest_back_is_said_before_what_it_lacks()
    {
        await SendingAsync();
        var child = await ArrestAsync("AR-26-0708", new DateTime(2011, 6, 1), last: "Child");
        var unknown = await ArrestAsync("AR-26-0709", bornKnown: false, last: "Unknown", charged: false);
        await MarkAsync(unknown, RecordRestrictions.Sensitive);

        Assert.Equal((ArrestSendingAnswer.HeldBack, "", "AboutAChild"), Why(await OnlyAsync(child)));
        Assert.Equal((ArrestSendingAnswer.HeldBack, "", "AgeNotKnown,RestrictedByAgency"), Why(await OnlyAsync(unknown)));

        static (ArrestSendingAnswer, string, string) Why(ArrestDestinationDto d) =>
            (d.Answer, string.Join(",", d.Needs), string.Join(",", d.Reasons.Select(r => r.Reason)));
    }

    [Fact]
    public async Task Without_a_person_there_is_no_date_of_birth_to_ask_for()
    {
        await SendingAsync();
        var arrestId = await ArrestAsync("AR-26-0710", bornKnown: false);
        Assert.Equal(ArrestSendingAnswer.HeldBack, (await OnlyAsync(arrestId)).Answer);
        await using (var db = CreateDb())
            await db.ArrestNameSnapshots.Where(s => s.ArrestId == arrestId).ExecuteDeleteAsync();

        Assert.Equal((ArrestSendingAnswer.Waits, "Person"), Said(await OnlyAsync(arrestId)));
    }

    /// <summary>
    /// 3.3, D21: an order in the register puts no mark on the arrest, so whoever opens the arrest and may not read the register must find the same words as
    /// before it. Who may be told is told.
    /// </summary>
    [Theory]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, null, InterfaceWithheldReason.HeldForCourtOrder)]
    [InlineData(CourtOrderKinds.TexasExpunction, CourtOrders.Retain, true, InterfaceWithheldReason.HeldForCourtOrder)]
    [InlineData(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict, null, InterfaceWithheldReason.UnderNondisclosure)]
    public async Task An_order_that_only_the_register_knows_of_changes_nothing_for_who_may_not_read_it(
        string kind, string disposition, bool? retainClosed, InterfaceWithheldReason reason)
    {
        await SendingAsync();
        var arrestId = await ArrestAsync("AR-26-0711");
        async Task<string> AsAsync(params string[] without)
        {
            ActWith(Permissions.Agency.Except(without).ToHashSet());
            ActAs(UserB, AgencyA);
            var said = await AskAsync(arrestId);
            Assert.True(said.CourtOrdersLeftOut);
            return JsonSerializer.Serialize(said);
        }

        var before = await AsAsync(Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead);
        Assert.Contains(nameof(ArrestSendingDto.CourtOrdersLeftOut), before);
        await LogOrderAsync(kind, disposition, arrestId, retainClosed);
        // The worker looks at it and holds it back, which must not show either.
        await SayItChangedAsync(arrestId);
        await DeliverAsync();

        Assert.Equal(before, await AsAsync(Permissions.CourtOrderCarryOut, Permissions.CourtOrderRead));
        // One who carries orders out and may not read the register is told no more.
        Assert.Equal(before, await AsAsync(Permissions.CourtOrderRead));
        // Who reads the register and carries nothing out is told of a nondisclosure, and of no order that takes the arrest away.
        if (disposition != CourtOrders.Restrict)
            Assert.Equal(before, await AsAsync(Permissions.CourtOrderCarryOut));

        AsCustodian();
        var all = await AskAsync(arrestId);
        Assert.False(all.CourtOrdersLeftOut);
        var told = Assert.Single(all.Destinations);
        Assert.Equal((ArrestSendingAnswer.HeldBack, reason), (told.Answer, Assert.Single(told.Reasons).Reason));
    }

    /// <summary>
    /// A court's mark is on the arrest itself, so a reader of it sees the mark. That the arrest is held back for the order is still told only to who reads the
    /// register (the owner's ruling), and it is never said to go.
    /// </summary>
    [Theory]
    [InlineData(RecordRestrictions.Nondisclosed, InterfaceWithheldReason.UnderNondisclosure, true)]
    [InlineData(RecordRestrictions.Sealed, InterfaceWithheldReason.SealedByOrder, true)]
    [InlineData(RecordRestrictions.HeldForCourtOrder, InterfaceWithheldReason.HeldForCourtOrder, false)]
    public async Task An_arrest_that_carries_a_courts_mark_is_said_to_be_held_back_only_to_who_reads_the_register(
        RecordRestrictions mark, InterfaceWithheldReason reason, bool readingIsEnough)
    {
        await SendingAsync();
        var arrestId = await ArrestAsync("AR-26-0716");
        await SetMarksAsync(arrestId, mark);

        // They open the arrest: only the register, or only carrying orders out, is not theirs.
        ActWith(Permissions.Agency.Except([Permissions.CourtOrderRead]).ToHashSet());
        ActAs(UserB, AgencyA);
        var unread = await AskAsync(arrestId);
        Assert.Empty(unread.Destinations);
        Assert.True(unread.CourtOrdersLeftOut);

        ActWith(Permissions.Agency.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        ActAs(UserB, AgencyA);
        var reads = await Send(new GetArrestSendingQuery(arrestId));
        if (readingIsEnough)
            Assert.Equal([reason], Assert.Single(reads!.Destinations).Reasons.Select(r => r.Reason));
        else
            Assert.Null(reads);

        AsCustodian();
        var all = await AskAsync(arrestId);
        Assert.False(all.CourtOrdersLeftOut);
        Assert.Equal([reason], Assert.Single(all.Destinations).Reasons.Select(r => r.Reason));
    }

    [Fact]
    public async Task An_arrest_the_reader_may_not_open_is_not_found()
    {
        await SendingAsync();
        var held = await ArrestAsync("AR-26-0712", last: "Held");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, held);
        var child = await ArrestAsync("AR-26-0713", new DateTime(2011, 6, 1), last: "Child");
        var gone = await ArrestAsync("AR-26-0714", last: "Gone");
        await Send(new SoftDeleteArrestCommand(gone));

        AsOfficer(without: Permissions.RestrictedJuvenile);
        ActAs(UserB, AgencyA);
        foreach (var id in new[] { held, child, gone, Guid.NewGuid() })
            Assert.Null(await Send(new GetArrestSendingQuery(id)));
        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetArrestSendingQuery(await InAgencyAAsync())));

        async Task<Guid> InAgencyAAsync()
        {
            ActAs(UserA, AgencyA);
            var id = await ArrestAsync("AR-26-0715", last: "Ours");
            ActAs(UserB, AgencyB);
            return id;
        }
    }

    [Fact]
    public async Task Only_a_live_rule_of_a_connection_in_use_sends_anything()
    {
        var arrestId = await ArrestAsync("AR-26-0716");
        await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail);
        await RuleAsync(await ConnectionAsync(InterfaceConnectionStatus.Test, connectorKey: SendingJail));
        await RuleAsync(await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: OtherStatesJail));
        Assert.Empty((await AskAsync(arrestId)).Destinations);

        await SendingAsync();
        Assert.Single((await AskAsync(arrestId)).Destinations);
        SwitchInterfaces(on: false);
        Assert.Empty((await AskAsync(arrestId)).Destinations);
        SwitchInterfaces(on: true);
        SetAgencyActive(false);
        Assert.Empty((await AskAsync(arrestId)).Destinations);
    }

    [Fact]
    public async Task A_connection_that_sends_nothing_now_is_said_to_be_stopped()
    {
        var paused = await ConnectionAsync(InterfaceConnectionStatus.Paused, connectorKey: SendingJail);
        await RuleAsync(paused);
        var lacking = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: RealJail);
        await RuleAsync(lacking);
        var silent = await SendingAsync(Told);
        var working = await SendingAsync();
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.NoAnswer, "No answer."));
        var arrestId = await ArrestAsync("AR-26-0717");
        for (var i = 0; i < 3; i++)
            await DeliverAsync(TimeSpan.FromHours(1));

        var said = (await AskAsync(arrestId)).Destinations.ToDictionary(d => d.ConnectionId, d => (d.Answer, d.Stopped));

        Assert.Equal((ArrestSendingAnswer.Goes, true), said[paused.Id]);
        Assert.Equal((ArrestSendingAnswer.Goes, true), said[lacking.Id]);
        Assert.Equal((ArrestSendingAnswer.Goes, true), said[silent.Id]);
        Assert.Equal((ArrestSendingAnswer.Goes, false), said[working.Id]);
    }

    /// <summary>The worker sends nothing to anybody until the check after a restore ended well, whatever a connection's own state is.</summary>
    [Fact]
    public async Task While_the_check_after_a_restore_holds_everything_up_each_connection_is_said_to_be_stopped()
    {
        await SendingAsync();
        await SendingAsync(Told);
        var arrestId = await ArrestAsync("AR-26-0718");
        async Task<IEnumerable<(ArrestSendingAnswer, bool)>> AllAsync() => (await AskAsync(arrestId)).Destinations.Select(d => (d.Answer, d.Stopped));

        Restored.SetFailed();
        Assert.Equal(0, await DeliverAsync());
        Assert.Equal([(ArrestSendingAnswer.Goes, true), (ArrestSendingAnswer.Goes, true)], await AllAsync());

        Restored.Set(NothingCameBack);
        Assert.Equal(2, await DeliverAsync());
        Assert.Equal([(ArrestSendingAnswer.Goes, false), (ArrestSendingAnswer.Goes, false)], await AllAsync());
    }

    /// <summary>
    /// A system of the agency's own is sent an arrest under nondisclosure all the same. Who may not read the register is told nothing of it, neither on its page
    /// nor in a count of the dry run, and what is sent does not change with who asks.
    /// </summary>
    [Fact]
    public async Task A_marked_arrest_that_goes_all_the_same_is_told_of_only_to_who_reads_the_register()
    {
        var own = await SendingAsync(SendingApart);
        var arrestId = await ArrestAsync("AR-26-0719");
        await SetMarksAsync(arrestId, RecordRestrictions.Nondisclosed);
        async Task<(int, int, int, int, bool)> TryAsync()
        {
            await using var db = CreateDb();
            var on = DateOnly.FromDateTime((await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrestId)).ArrestedAt);
            var tried = await Send(new GetWouldBeSentQuery(own.Id, ArrestForBookingMessage.Key, on.AddDays(-1), on.AddDays(1)));
            return (tried.Sent, tried.Withheld, tried.NotMatched, tried.NotListed, tried.CourtOrdersLeftOut);
        }

        ActWith(Permissions.Agency.Except([Permissions.CourtOrderRead]).ToHashSet());
        ActAs(UserB, AgencyA);
        Assert.Empty((await AskAsync(arrestId)).Destinations);
        Assert.Equal((0, 0, 0, 0, true), await TryAsync());

        AsCustodian();
        Assert.Equal((ArrestSendingAnswer.Goes, ""), Said(await OnlyAsync(arrestId)));
        Assert.Equal((1, 0, 0, 0, false), await TryAsync());
        Assert.Equal(1, await DeliverAsync());
    }

    private static (ArrestSendingAnswer Answer, string Needs) Said(ArrestDestinationDto destination) => (destination.Answer, string.Join(",", destination.Needs));

    private async Task SetAsync(Guid arrestId, RecordStatus status, string reviewStatus)
    {
        await using var db = CreateDb();
        await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, status).SetProperty(a => a.ReviewStatus, reviewStatus));
    }
}
