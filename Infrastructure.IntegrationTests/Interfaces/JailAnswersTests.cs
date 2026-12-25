using System.Text;
using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Simulators;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// What comes back from the jail (roadmap 1G.0 PR 13b), with the simulated jail on the other side: its booking number and custody status beside the arrest and never in it (D24), and an
/// arrest voided before booking cancelled there (D23, D26), but never one that anything else would hold back.
/// </summary>
public sealed class JailAnswersTests : InterfaceDeliveryHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddInterfaceSimulators();
    }

    private Shared.Infrastructure.Interfaces.Simulators.CountyJail Jail => Provider.GetRequiredService<CountyJailConnector>().Jail;

    private async Task<InterfaceConnection> CountyAsync()
    {
        var connection = await SendingAsync(CountyJailConnector.ConnectorKey);
        await StoreSecretAsync(connection);
        return connection;
    }

    /// <summary>An arrest that the jail was sent, with the connection it went on.</summary>
    private async Task<(InterfaceConnection Connection, Guid Arrest)> SentAsync(string number)
    {
        var connection = await CountyAsync();
        var arrest = await ArrestAsync(number);
        await DeliverAsync();
        Assert.Single(Jail.Arrests(connection.Id));
        return (connection, arrest);
    }

    private static string RecordOf(Guid arrest) => CustodyStatusMessage.RecordKeyOf(RestrictableRecordTypes.Arrest, arrest);

    private string Says(Guid arrest, string? status = "in-custody", string? number = null, TimeSpan ago = default) => JsonSerializer.Serialize(
        new Dictionary<string, string?> { ["record"] = RecordOf(arrest), ["as-of"] = (Now - ago).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), ["status"] = status, ["booking-number"] = number }
            .Where(f => f.Value is not null).ToDictionary());

    /// <summary>The jail calls in with <paramref name="content"/>, and the worker reads it.</summary>
    private async Task<InterfaceMessage> CallsInAsync(InterfaceConnection connection, string content, string? id = null)
    {
        var receipt = await ReceiveAsync(connection, content, id, InterfaceMessageTypes.CustodyStatus);
        await RunWorkerAsync();
        return await MessageAsync(receipt.MessageId);
    }

    private async Task<List<InterfaceOutsideReference>> StoredAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().OrderBy(r => r.Kind).ToListAsync();
    }

    private async Task<IReadOnlyList<ArrestOutsideReferenceDto>> ShownAsync(Guid arrest) => (await Send(new GetArrestTrackingQuery(arrest)))!.SaidByOthers;

    // ---- The booking number ----

    [Fact]
    public async Task The_booking_number_in_the_jails_answer_is_shown_beside_the_arrest_and_changes_nothing_of_it()
    {
        var connection = await CountyAsync();
        var arrest = await ArrestAsync("AR-26-0401");
        await using (var db = CreateDb())
            Assert.Null(await db.ArrestTrackings.SingleOrDefaultAsync(t => t.ArrestId == arrest));
        var before = await VersionOfAsync(arrest);
        await DeliverAsync();

        var number = Assert.Single(Jail.Arrests(connection.Id)).BookingNumber;
        Assert.Equal([new ArrestOutsideReferenceDto("Test bench", InterfaceReferenceKind.BookingNumber, number, Now)], await ShownAsync(arrest));
        // Never a field of the arrest (D24): neither the number an officer types nor the arrest's version moves.
        Assert.Null((await Send(new GetArrestTrackingQuery(arrest)))!.BookingNumber);
        Assert.Equal(before, await VersionOfAsync(arrest));
        // It is kept with the message whose answer it came in, which the audit trail has; neither a log line nor an audit row says it.
        Assert.Equal(Jail.Taken(connection.Id).Single(), (await StoredAsync()).Single().MessageId);
        await using (var db = CreateDb())
            Assert.All(Logs.Lines.Concat((await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Select(a => a.Message + a.Payload)),
                text => Assert.DoesNotContain(number, text));

        // A correction brings the same number, which is no news: it is so since it was first said.
        var since = Now;
        Time.Advance(TimeSpan.FromDays(3));
        await CorrectAsync(arrest, 5);
        await DeliverAsync();
        Assert.Equal(2, Jail.Taken(connection.Id).Count);
        Assert.Equal([new ArrestOutsideReferenceDto("Test bench", InterfaceReferenceKind.BookingNumber, number, since)], await ShownAsync(arrest));
        // So it keeps out nothing that they say of a day in between.
        await CallsInAsync(connection, Says(arrest, status: null, number: "26-008812", ago: TimeSpan.FromDays(1)));
        Assert.Equal("26-008812", Assert.Single(await StoredAsync()).Value);
    }

    private async Task<long> VersionOfAsync(Guid arrest)
    {
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrest).Select(a => a.Version).SingleAsync();
    }

    // ---- The custody status ----

    [Fact]
    public async Task A_custody_status_is_shown_with_its_source_and_the_newest_by_the_jails_own_time_holds()
    {
        var (connection, arrest) = await SentAsync("AR-26-0402");

        var booked = await CallsInAsync(connection, Says(arrest, number: "26-008812"), "a");
        Time.Advance(TimeSpan.FromHours(5));
        await CallsInAsync(connection, Says(arrest, "released", ago: TimeSpan.FromHours(1)), "b");
        var late = await CallsInAsync(connection, Says(arrest, "not-accepted", ago: TimeSpan.FromHours(4)), "c");

        Assert.Equal((InterfaceMessageOutcome.Stored, InterfaceMessageOutcome.Stored), (booked.Outcome, late.Outcome));
        var shown = await ShownAsync(arrest);
        Assert.Equal([(InterfaceReferenceKind.BookingNumber, "26-008812"), (InterfaceReferenceKind.CustodyStatus, "Released")], shown.Select(r => (r.Kind, r.Value)));
        Assert.Equal(Now.AddHours(-1), shown[1].AsOfUtc);
        // What the messages carried is gone, and nothing of theirs says which record they were about.
        await using var db = CreateDb();
        Assert.Empty(await db.InterfaceMessageContents.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await db.InterfaceMessageRecords.IgnoreQueryFilters().ToListAsync());
        Assert.NotNull(booked.ContentClearedUtc);
        Assert.All(Logs.Lines.Append(booked.Summary ?? "").Append(booked.OutcomeReason ?? ""), text => Assert.DoesNotContain("26-008812", text));
    }

    /// <summary>The oracle: what the jail is told, and what the agency's own monitor shows, is the same whether the arrest is there, sealed, gone, somebody else's or was never sent.</summary>
    [Theory]
    [InlineData("there")]
    [InlineData("older")]
    [InlineData("sealed")]
    [InlineData("back from an old backup")]
    [InlineData("deleted by an order")]
    [InlineData("never sent")]
    [InlineData("another connection's")]
    [InlineData("nobody's")]
    public async Task A_status_ends_alike_whatever_became_of_the_arrest(string which)
    {
        var (connection, arrest) = await SentAsync("AR-26-0403");
        var about = which == "nobody's" ? Guid.NewGuid() : arrest;
        switch (which)
        {
            case "older":
                await CallsInAsync(connection, Says(arrest, "released"), "z");
                break;
            case "sealed":
                await MarkAsync(arrest, RecordRestrictions.Sealed);
                break;
            case "back from an old backup":
                await MarkAsync(arrest, RecordRestrictions.HeldForCourtOrder);
                break;
            case "deleted by an order":
                await using (var db = CreateDb())
                {
                    await db.InterfaceOutsideReferences.IgnoreQueryFilters().ExecuteDeleteAsync();
                    await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteDeleteAsync();
                }
                break;
            case "never sent":
                await ChangeAsync(connection, c => c.Pause(UserA, Now));
                about = await ArrestAsync("AR-26-0404", last: "Neversent");
                await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, UserA, DateOnly.FromDateTime(Now), Now)));
                break;
            case "another connection's":
                connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: CountyJailConnector.ConnectorKey);
                break;
        }
        var before = (await StoredAsync()).Where(r => r.Kind == InterfaceReferenceKind.CustodyStatus).Select(r => r.Value).ToList();
        var audited = await AuditedAsync();

        var message = await CallsInAsync(connection, Says(about, "temporarily-out", ago: which == "older" ? TimeSpan.FromMinutes(5) : default), "a");

        Assert.Equal((InterfaceMessageOutcome.Stored, InterfaceHeldCause.None, null, "1 item, 3 fields read."), (message.Outcome, message.HeldCause, message.OutcomeReason, message.Summary));
        Assert.True(message.ContentClearedUtc is not null && await StoredContentAsync(message.Id) is null);
        Assert.Equal(which == "there" ? ["temporarily-out"] : before, (await StoredAsync()).Where(r => r.Kind == InterfaceReferenceKind.CustodyStatus).Select(r => r.Value));
        Assert.All(Logs.Lines, line => Assert.DoesNotContain(about.ToString("N"), line));
        // Nor does the audit trail: a row for the ones that were used would tell which were not.
        Assert.Equal(audited, await AuditedAsync());
    }

    private async Task<int> AuditedAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync() + await db.OutboxMessages.IgnoreQueryFilters().CountAsync();
    }

    /// <summary>
    /// The audit log's row of a jail's call, which <c>SystemsMessageTests</c> has the real host write, to the platform's own reader: no agency's court
    /// orders are theirs to be told of. Nor to an agency's, whoever's rows they are looking at.
    /// </summary>
    [Fact]
    public async Task What_the_jail_calls_in_is_in_nobodys_audit_log_who_is_not_told_of_court_orders()
    {
        var (connection, arrest) = await SentAsync("26-J77");
        var used = await CallsInAsync(connection, Says(arrest), "J-1");
        var held = await CallsInAsync(connection, "SECRET", "J-2");
        await using (var db = CreateDb())
        {
            void Row(string category, string request, string message, params Guid[] about) => db.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(new AuditAccessEntry
            {
                Category = category, ActionType = category, EventType = request, Outcome = AuditOutcomes.Succeeded,
                Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = JurisdictionId, AgencyId = AgencyA, Source = AuditSources.Interface,
                SessionId = "a-key", Message = message, Payload = "{}", Subjects = [.. about.Select(id => AuditSubject.ById(AuditSubjects.InterfaceMessage, id))],
            }, null));
            Row(AuditCategories.Command, nameof(ReceiveInterfaceMessageCommand), "Received a message.", used.Id);
            Row(AuditCategories.Command, nameof(ReceiveInterfaceMessageCommand), "Received a message.", held.Id);
            // A list says how many it showed, whichever stands first in it.
            Row(AuditCategories.List, nameof(GetInterfaceMessagesPageQuery), "Listed 1.", used.Id);
            Row(AuditCategories.List, nameof(GetInterfaceMessagesPageQuery), "Listed 2.", held.Id, used.Id);
            Row(AuditCategories.List, nameof(GetInterfaceMessagesPageQuery), "Listed what waits.", held.Id);
            await db.SaveChangesAsync();
        }
        var asked = new AuditLogSearchRequest(RecordType: AuditSubjects.InterfaceMessage, FromUtc: DateTime.UtcNow.AddDays(-1), ToUtc: DateTime.UtcNow.AddDays(1), PageSize: 200);
        static List<string> Of(IEnumerable<AuditLogEntryDto> rows) =>
            [.. rows.Where(r => r.EventType is nameof(ReceiveInterfaceMessageCommand) or nameof(GetInterfaceMessagesPageQuery)).Select(r => $"{r.AggregateId} {r.Message}").Order(StringComparer.Ordinal)];
        async Task<List<string>> AgencysAsync(IEnumerable<string> permissions)
        {
            ActAs(UserB, AgencyA);
            ActWith(permissions.ToHashSet(StringComparer.Ordinal));
            return Of((await Send(new GetJurisdictionAuditLogsQuery(asked))).Items);
        }
        string[] waits = [$"{held.Id} Listed what waits.", $"{held.Id} Received a message."];

        var auditor = RolePermissions.For(RoleNames.Auditor);
        Assert.Equal(waits, await AgencysAsync(auditor));
        // Either right alone does not tell of every order.
        Assert.Equal(waits, await AgencysAsync(auditor.Append(Permissions.CourtOrderRead)));
        Assert.Equal(waits, await AgencysAsync(auditor.Append(Permissions.CourtOrderCarryOut)));
        Assert.Equal(
            waits.Concat([$"{held.Id} Listed 2.", $"{used.Id} Listed 1.", $"{used.Id} Received a message."]).Order(StringComparer.Ordinal),
            await AgencysAsync([.. auditor, Permissions.CourtOrderRead, Permissions.CourtOrderCarryOut]));

        ActAs(Guid.NewGuid(), Guid.Empty);
        ActWith(RolePermissions.For(RoleNames.Super));
        Assert.Equal(waits, Of((await Send(new GetSuperAuditLogsQuery(asked))).Items));
    }

    [Theory]
    [InlineData("""{"record":"Arrest:SECRET","as-of":"2026-12-21T12:00:00Z","status":"in-custody"}""", InterfaceHeldCause.ValueNotRead)]
    [InlineData("""{"as-of":"2026-12-21T12:00:00Z","booking-number":"SECRET1"}""", InterfaceHeldCause.RequiredFieldMissing)]
    [InlineData("SECRET", InterfaceHeldCause.Unreadable)]
    public async Task What_cannot_be_used_is_held_with_why_and_is_not_kept_or_processed_again(string content, InterfaceHeldCause cause)
    {
        var connection = await CountyAsync();

        var held = await CallsInAsync(connection, content);

        Assert.Equal((InterfaceMessageOutcome.Held, cause, false), (held.Outcome, held.HeldCause, held.CanProcessAgain));
        Assert.False(Assert.Single(await Send(new GetInterfaceMessageGroupsQuery())).IsKept);
        Assert.DoesNotContain("SECRET", held.OutcomeReason);
        Assert.Null(await StoredContentAsync(held.Id));
        Assert.Empty(await StoredAsync());
    }

    [Fact]
    public async Task What_it_carried_is_opened_to_nobody_also_while_it_waits()
    {
        var (connection, arrest) = await SentAsync("AR-26-0405");
        var receipt = await ReceiveAsync(connection, Says(arrest), "a", InterfaceMessageTypes.CustodyStatus);
        ActWith(new HashSet<string>(Permissions.Agency));

        Assert.Contains("shown to nobody", (await Send(new GetInterfaceMessageQuery(receipt.MessageId)))!.ContentRefusal);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceMessageContentQuery(receipt.MessageId)));
    }

    [Fact]
    public async Task In_test_it_is_read_and_checked_and_nothing_is_looked_for_or_kept()
    {
        var (_, arrest) = await SentAsync("AR-26-0406");
        var testing = await ConnectionAsync(InterfaceConnectionStatus.Test, connectorKey: CountyJailConnector.ConnectorKey);

        Assert.Equal(InterfaceMessageOutcome.Tested, (await CallsInAsync(testing, Says(arrest))).Outcome);
        Assert.Equal(InterfaceMessageOutcome.Held, (await CallsInAsync(testing, "{}")).Outcome);
        Assert.Single(await StoredAsync()); // the number that came with the answer
        await using var db = CreateDb();
        Assert.Empty(await db.InterfaceMessageContents.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task The_same_words_twice_with_no_identifier_are_taken_once()
    {
        var (connection, arrest) = await SentAsync("AR-26-0407");
        var says = Says(arrest);

        Assert.Equal(InterfaceMessageOutcome.Stored, (await CallsInAsync(connection, says)).Outcome);
        Time.Advance(TimeSpan.FromSeconds(1)); // Of two received at the same moment, which is the repeat goes by their ids.
        var again = await CallsInAsync(connection, says);

        Assert.Equal((InterfaceMessageOutcome.Duplicate, true), (again.Outcome, again.ContentClearedUtc is not null));
        Assert.Null(await StoredContentAsync(again.Id));
    }

    /// <summary>
    /// The words of a message that was dropped, once more: the arrest takes now what it did not then. The message ends as a repeat either way, since another outcome would say that the arrest
    /// was closed to it.
    /// </summary>
    [Fact]
    public async Task What_was_dropped_of_an_arrest_that_was_held_is_taken_when_the_jail_says_it_again()
    {
        var (connection, arrest) = await SentAsync("AR-26-0419");
        Time.Advance(TimeSpan.FromSeconds(1)); // Later than the number in the jail's answer.
        await SetMarksAsync(arrest, RecordRestrictions.HeldForCourtOrder);
        var says = Says(arrest, number: "26-008812");
        Assert.Equal(InterfaceMessageOutcome.Stored, (await CallsInAsync(connection, says)).Outcome);
        Assert.StartsWith("BK-", Assert.Single(await StoredAsync()).Value);

        await SetMarksAsync(arrest, RecordRestrictions.None);
        Time.Advance(TimeSpan.FromSeconds(1));
        var again = await CallsInAsync(connection, says);

        Assert.Equal((InterfaceMessageOutcome.Duplicate, true), (again.Outcome, again.ContentClearedUtc is not null));
        Assert.Equal(["26-008812", "in-custody"], (await StoredAsync()).Select(r => r.Value));
    }

    /// <summary>Of two of the same moment the one received later holds, and a repeat of the first is not received later: it was said before.</summary>
    [Fact]
    public async Task A_repeat_does_not_take_the_place_of_what_was_said_after_it_of_the_same_moment()
    {
        var (connection, arrest) = await SentAsync("AR-26-0420");
        var first = Says(arrest);
        var second = Says(arrest, "released");
        await CallsInAsync(connection, first);
        Time.Advance(TimeSpan.FromSeconds(1));
        await CallsInAsync(connection, second);
        Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(InterfaceMessageOutcome.Duplicate, (await CallsInAsync(connection, first)).Outcome);
        Assert.Equal("released", Assert.Single(await StoredAsync(), r => r.Kind == InterfaceReferenceKind.CustodyStatus).Value);
    }

    /// <summary>The jail's answers give the number it made as the arrest first came; the one it called in with since is the person's, and a correction of the arrest does not bring the first back.</summary>
    [Fact]
    public async Task The_number_in_an_answer_does_not_take_the_place_of_one_the_jail_called_in_with()
    {
        var (connection, arrest) = await SentAsync("AR-26-0421");
        Assert.StartsWith("BK-", Assert.Single(await StoredAsync()).Value);
        // By the jail's own clock from before we had its answer: the one it calls in with holds all the same.
        await CallsInAsync(connection, Says(arrest, null, "26-008812", TimeSpan.FromMinutes(10)));
        Assert.Equal(("26-008812", Now - TimeSpan.FromMinutes(10)), Assert.Single((await StoredAsync()).Select(r => (r.Value, r.AsOfUtc))));

        await CorrectAsync(arrest, 5);
        await DeliverAsync();

        Assert.Equal(2, Jail.Taken(connection.Id).Count);
        Assert.Equal("26-008812", Assert.Single(await StoredAsync()).Value);
    }

    /// <summary>
    /// A restored backup forgot what the jail was sent since, so the jail keeps a later message than is known here: an order can have taken the person in it off the arrest, and what the
    /// jail says is of them until it takes a message about the arrest as it is (PR 15b).
    /// </summary>
    [Fact]
    public async Task What_the_jail_says_is_not_heard_while_it_keeps_a_message_a_restored_backup_forgot()
    {
        var (connection, arrest) = await SentAsync("AR-26-0453");
        await CorrectAsync(arrest, 5);
        await SayItChangedAsync(arrest);
        await DeliverAsync();
        Assert.Equal(2L, Assert.Single(Jail.Arrests(connection.Id)).Sequence);
        await using (var db = CreateDb())
        {
            await db.InterfaceOutsideReferences.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.InterfaceSentContents.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteDeleteAsync();
        }

        await SayItChangedAsync(arrest);
        await DeliverAsync();
        Assert.Equal(OutboundDeliveryWorker.KeptALaterOneReason, (await StateAsync(connection, arrest))!.LastReason);
        await CallsInAsync(connection, Says(arrest, number: "26-004417"));
        Assert.Empty(await StoredAsync());

        ActWith(new HashSet<string>(Permissions.Agency));
        await Send(new SendInterfaceRecordAgainCommand(connection.Id, RestrictableRecordTypes.Arrest, arrest));
        await DeliverAsync();
        Assert.Equal(InterfaceSendState.NumbersPastUnknown + 2, Assert.Single(Jail.Arrests(connection.Id)).Sequence);
        await CallsInAsync(connection, Says(arrest, "released"));
        Assert.Equal("released", Assert.Single(await StoredAsync(), r => r.Kind == InterfaceReferenceKind.CustodyStatus).Value);
    }

    // ---- Who is told that the jail called (PR 15b) ----

    /// <summary>
    /// The jail calls about each arrest it was sent, so a reader who counts its calls beside the lines of what was sent could tell that a line is kept from them for an order.
    /// </summary>
    [Theory]
    [InlineData(Permissions.CourtOrderCarryOut)]
    [InlineData(Permissions.CourtOrderRead)]
    public async Task The_jails_calls_are_listed_and_counted_only_for_who_may_know_of_court_orders_unless_one_needs_a_person(string without)
    {
        var (connection, arrest) = await SentAsync("AR-26-0451");
        var read = await CallsInAsync(connection, Says(arrest));
        var held = await CallsInAsync(connection, Says(arrest, status: "gone-fishing"));
        await ReceiveAsync(connection, Says(arrest, ago: TimeSpan.FromMinutes(1)), null, InterfaceMessageTypes.CustodyStatus);
        Assert.Equal((InterfaceMessageOutcome.Stored, InterfaceMessageOutcome.Held), (read.Outcome, held.Outcome));

        ActWith(new HashSet<string>(Permissions.Agency));
        Assert.Equal((3, 3, false), await ToldAsync());
        Assert.NotNull(await Send(new GetInterfaceMessageQuery(read.Id)));
        Assert.Equal((3, 1, 1, false), await CountedAsync());
        Assert.Equal([InterfaceMessageOutcome.Held, InterfaceMessageOutcome.Waiting], await GroupsAsync());
        // Nor does the audit row of what this reader was shown tell its readers of the others.
        Assert.Equal([held.Id], (await PageAsync()).GetAuditSubjects().Select(s => s.RecordId!.Value));

        ActWith(Permissions.Agency.Except([without]).ToHashSet());
        Assert.Equal((1, 1, true), await ToldAsync());
        Assert.Equal(held.Id, Assert.Single((await PageAsync()).Items).Id);
        Assert.Null(await Send(new GetInterfaceMessageQuery(read.Id)));
        Assert.Equal("Message not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMessageContentQuery(read.Id)))).Message);
        Assert.Equal("Message not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ProcessInterfaceMessageAgainCommand(read.Id)))).Message);
        Assert.NotNull(await Send(new GetInterfaceMessageQuery(held.Id)));
        Assert.Equal((1, 0, 1, true), await CountedAsync());
        Assert.Equal([InterfaceMessageOutcome.Held], await GroupsAsync());

        // They are told so before the jail ever called too, and never of a connection that takes no such call.
        var quiet = await CountyAsync();
        Assert.True((await Send(new GetInterfaceActivityQuery())).Single(a => a.ConnectionId == quiet.Id).RecordCallsLeftOut);
        var other = await SendingAsync();
        Assert.False((await Send(new GetInterfaceActivityQuery())).Single(a => a.ConnectionId == other.Id).RecordCallsLeftOut);
        Assert.False((await Send(new GetInterfaceMessagesPageQuery(other.Id, InterfaceMessageView.All))).RecordCallsLeftOut);

        Task<InterfaceMessagePageDto> PageAsync() => Send(new GetInterfaceMessagesPageQuery(connection.Id, InterfaceMessageView.All));

        async Task<(int, int, bool)> ToldAsync()
        {
            var page = await PageAsync();
            return (page.TotalCount, page.Items.Count, page.RecordCallsLeftOut);
        }

        async Task<(int, int, int, bool)> CountedAsync()
        {
            var today = DateOnly.FromDateTime(Now);
            var activity = (await Send(new GetInterfaceActivityQuery())).Single(a => a.ConnectionId == connection.Id);
            var traffic = await Send(new GetInterfaceTrafficQuery(connection.Id, today, today));
            Assert.Equal((activity.Today, activity.RecordCallsLeftOut), (traffic.Rows.Sum(r => r.Received), traffic.RecordCallsLeftOut));
            return (activity.Today, activity.Waiting, activity.Held, activity.RecordCallsLeftOut);
        }

        async Task<IReadOnlyList<InterfaceMessageOutcome>> GroupsAsync() =>
            (await Send(new GetInterfaceMessageGroupsQuery(connection.Id))).Select(g => g.Outcome).ToList();
    }

    [Fact]
    public async Task The_alert_still_tells_everybody_that_the_jails_calls_are_not_processed()
    {
        var (connection, arrest) = await SentAsync("AR-26-0452");
        await ReceiveAsync(connection, Says(arrest), null, InterfaceMessageTypes.CustodyStatus);
        Time.Advance(TimeSpan.FromHours(5));
        ActWith(new HashSet<string> { Permissions.InterfaceRead });
        Assert.Equal(1, Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems, p => p.ConnectionId == connection.Id).NotProcessed);
    }

    // ---- The cancel message ----

    [Fact]
    public async Task An_arrest_voided_before_booking_is_cancelled_at_the_jail_once_and_names_nobody()
    {
        var (connection, arrest) = await SentAsync("AR-26-0408");
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        await SayItChangedAsync(arrest);
        await DeliverAsync();

        var held = Assert.Single(Jail.Arrests(connection.Id));
        Assert.True(held.IsCancelled);
        Assert.Equal((RecordOf(arrest), 2L), (held.Record, held.Sequence));
        using var content = JsonDocument.Parse(held.Content);
        Assert.Equal(["message-type", "message-version", "agency", "arrest-number"], content.RootElement.EnumerateObject().Select(p => p.Name).Where(n => n != "agency-ori"));
        Assert.Equal(("arrest-cancelled", "AR-26-0408"), (content.RootElement.GetProperty("message-type").GetString(), content.RootElement.GetProperty("arrest-number").GetString()));
        AssertHoldsNothingOfTheContent(Encoding.UTF8.GetString(held.Content));

        var lines = await LedgerAsync();
        Assert.Equal([("arrest-for-booking", InterfaceLedgerOutcome.Sent, 1), ("arrest-cancelled", InterfaceLedgerOutcome.Sent, 0)],
            lines.Select(l => (l.MessageTypeKey, l.Outcome, l.People.Count)));
        Assert.Equal(2, (await AuditRowsAsync(InterfaceLedger.SentAction)).Count);
        Assert.Equal(2, Jail.Taken(connection.Id).Count);
    }

    [Fact]
    public async Task An_arrest_that_is_put_back_is_sent_again()
    {
        var (connection, arrest) = await SentAsync("AR-26-0409");
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        await Send(new RestoreArrestCommand(arrest));
        await DeliverAsync();

        var held = Assert.Single(Jail.Arrests(connection.Id));
        Assert.Equal((false, 3L), (held.IsCancelled, held.Sequence));
        Assert.Contains(Last, Encoding.UTF8.GetString(held.Content));
    }

    /// <summary>
    /// After an order took a person off the arrest (the send state's mark, <c>CourtOrderExecutorRefusalTests</c>), a cancel message that the jail takes says nothing of who is on it now:
    /// what the jail says is still of the person who went, until it takes the arrest itself.
    /// </summary>
    [Fact]
    public async Task A_cancel_message_the_jail_took_does_not_have_it_heard_again_after_an_order()
    {
        var (connection, arrest) = await SentAsync("AR-26-0420");
        await using (var db = CreateDb())
        {
            await db.InterfaceOutsideReferences.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.UnheardUntilDelivered, true));
        }

        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        Assert.True(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        await CallsInAsync(connection, Says(arrest));
        Assert.Empty(await StoredAsync());

        await Send(new RestoreArrestCommand(arrest));
        await DeliverAsync();
        Assert.False(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        await CallsInAsync(connection, Says(arrest, "released"));
        Assert.Equal("released", Assert.Single(await StoredAsync(), r => r.Kind == InterfaceReferenceKind.CustodyStatus).Value);
    }

    /// <summary>The jail says that it has the person: nobody tells it that nobody is coming. The agency's ledger says that the jail still has the arrest, as for one with no such message.</summary>
    [Fact]
    public async Task An_arrest_the_jail_booked_is_not_cancelled_and_the_ledger_says_that_the_jail_has_it()
    {
        var (connection, arrest) = await SentAsync("AR-26-0410");
        await CallsInAsync(connection, Says(arrest));
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();

        Assert.False(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        var line = Assert.Single(await LedgerAsync(), l => l.Outcome == InterfaceLedgerOutcome.Withheld);
        Assert.Equal((true, "arrest-for-booking"), (line.SentBefore, line.MessageTypeKey));
        Assert.Equal([InterfaceWithheldReason.Deleted], line.Reasons);
    }

    [Fact]
    public async Task An_arrest_the_jail_turned_away_is_cancelled_there()
    {
        var (connection, arrest) = await SentAsync("AR-26-0411");
        await CallsInAsync(connection, Says(arrest, "not-accepted"));
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();

        Assert.True(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
    }

    [Fact]
    public async Task A_jail_that_booked_the_person_and_never_said_so_refuses_and_a_person_is_told_to_call()
    {
        var (connection, arrest) = await SentAsync("AR-26-0412");
        Jail.Book(connection.Id, RecordOf(arrest));
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();

        var line = (await LedgerAsync())[^1];
        Assert.Equal((InterfaceLedgerOutcome.Refused, "arrest-cancelled"), (line.Outcome, line.MessageTypeKey));
        Assert.Contains("booked the person already", (await StateAsync(connection, arrest))!.LastReason);

        // Which arrest to call about is told to who may see a voided one, and to nobody else.
        foreach (var (without, shown) in new (string[], string?)[] { ([], "AR-26-0412"), ([Permissions.ArrestDelete], null) })
        {
            ActWith(Permissions.Agency.Except(without).ToHashSet());
            var told = (await Send(new GetInterfaceLedgerPageQuery())).Items.Single(l => l.Id == line.Id);
            // With no page to open: only who is told which arrest it is learns that it was voided.
            Assert.Equal((shown, shown is null, shown is not null), (told.RecordNumber, told.RecordNotShown, told.RecordVoided));
            var failed = await Send(new GetInterfaceDeliveryRecordsPageQuery(connection.Id));
            Assert.All(failed.Items, r => Assert.True(r.RecordVoided));
            Assert.Equal(shown is null ? [] : [shown], failed.Items.Select(r => r.RecordNumber));
            Assert.Equal(shown is null, await Send(new GetInterfaceSentContentQuery((await LedgerAsync())[0].Id, RestrictableRecordTypes.Arrest, arrest)) is null);
        }

        // Nor may anybody else send it again by its id; who may, has the jail asked once more.
        var again = new SendInterfaceRecordAgainCommand(connection.Id, RestrictableRecordTypes.Arrest, arrest);
        Assert.Equal("Arrest not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(again))).Message);
        ActWith(new HashSet<string>(Permissions.Agency));
        await Send(again);
        await DeliverAsync();
        Assert.Equal(2, (await LedgerAsync()).Count(l => l is { Outcome: InterfaceLedgerOutcome.Refused, MessageTypeKey: "arrest-cancelled" }));
    }

    /// <summary>
    /// Cancelled once, put back, and the answer to that lost; then the jail refused a correction. It may have the arrest, so a second void is told to it, though the words are those of the
    /// first.
    /// </summary>
    [Fact]
    public async Task An_arrest_that_is_voided_again_is_cancelled_again_when_the_jail_may_have_it()
    {
        var (connection, arrest) = await SentAsync("AR-26-0422");
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        await Send(new RestoreArrestCommand(arrest));
        Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(System.Net.HttpStatusCode.RequestTimeout), takes: true);
        await DeliverAsync();
        Assert.False(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        await CorrectAsync(arrest, 5);
        Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(System.Net.HttpStatusCode.UnprocessableEntity));
        await DeliverAsync(TimeSpan.FromMinutes(30));

        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();

        Assert.True(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        Assert.Equal(InterfaceSendOutcome.Sent, (await StateAsync(connection, arrest))!.Outcome);
    }

    /// <summary>To tell a system that the order does not name that the arrest existed is itself a release (D23). And no other reason to hold an arrest back is told by a cancel message.</summary>
    [Theory]
    [InlineData("sealed", false)]
    [InlineData("held after a restore", false)]
    [InlineData("under an order", false)]
    [InlineData("under a nondisclosure order", false)]
    [InlineData("marked as under nondisclosure", false)]
    [InlineData("sensitive", false)]
    [InlineData("a child's", false)]
    [InlineData("of an age nobody knows", false)]
    [InlineData("nothing", true)]
    public async Task An_arrest_that_anything_else_holds_back_is_never_cancelled(string mark, bool cancelled)
    {
        var (connection, arrest) = await SentAsync("AR-26-0413");
        switch (mark)
        {
            case "sealed":
                await MarkAsync(arrest, RecordRestrictions.Sealed);
                break;
            case "held after a restore":
                await MarkAsync(arrest, RecordRestrictions.HeldForCourtOrder);
                break;
            case "sensitive":
                ActWith(new HashSet<string>(Permissions.Agency));
                await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrest, RestrictionCategories.Sensitive, "An officer's relative."));
                ActWith(null);
                break;
            case "under an order":
                await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, arrest);
                ActWith(null);
                break;
            case "under a nondisclosure order":
                await LogOrderAsync(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict, arrest);
                ActWith(null);
                break;
            case "marked as under nondisclosure":
                await MarkAsync(arrest, RecordRestrictions.Nondisclosed);
                break;
            // Sent as an adult's; what the arrest says of the person's age was put right since.
            case "a child's":
                await BornAsync(arrest, new DateTime(2011, 6, 1));
                break;
            case "of an age nobody knows":
                await BornAsync(arrest, null);
                break;
        }
        await using (var db = CreateDb())
        {
            var stored = await db.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == arrest);
            stored.SoftDelete(UserA);
            await db.SaveChangesAsync();
        }
        await SayItChangedAsync(arrest);
        await DeliverAsync();

        Assert.Equal(cancelled, Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        Assert.Equal(cancelled ? 2 : 1, Jail.Taken(connection.Id).Count);
        Assert.Equal(cancelled ? 0 : 1, (await LedgerAsync()).Count(l => l is { Outcome: InterfaceLedgerOutcome.Withheld, SentBefore: true }));
    }

    private async Task BornAsync(Guid arrest, DateTime? on)
    {
        await using var db = CreateDb();
        Assert.Equal(1, await db.ArrestNameSnapshots.IgnoreQueryFilters().Where(s => s.ArrestId == arrest).ExecuteUpdateAsync(s => s.SetProperty(x => x.DateOfBirth, on)));
    }

    /// <summary>The jail books the person while the cancel message is being made: the void is looked at again, and nobody tells the jail that nobody is coming.</summary>
    [Fact]
    public async Task A_custody_status_that_comes_just_before_the_cancel_goes_stops_it()
    {
        var (connection, arrest) = await SentAsync("AR-26-0418");
        await Send(new SoftDeleteArrestCommand(arrest));
        AfterDeciding = () => CallsInAsync(connection, Says(arrest));
        await DeliverAsync();
        await DeliverAsync();

        Assert.Null(AfterDeciding);
        Assert.Equal("in-custody", Assert.Single(await StoredAsync(), r => r.Kind == InterfaceReferenceKind.CustodyStatus).Value);
        Assert.False(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        Assert.Single(Jail.Taken(connection.Id));
        Assert.DoesNotContain(await LedgerAsync(), l => l.MessageTypeKey == "arrest-cancelled");
    }

    [Fact]
    public async Task An_arrest_the_jail_never_got_or_a_connector_with_no_such_message_is_not_cancelled()
    {
        // Voided before it was sent: nobody has it, so there is nobody to tell.
        var connection = await CountyAsync();
        var arrest = await ArrestAsync("AR-26-0414");
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        Assert.Empty(Jail.Taken(connection.Id));

        // The jail refused the only one it was sent.
        Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(System.Net.HttpStatusCode.UnprocessableEntity));
        var refused = await ArrestAsync("AR-26-0415", last: "Refused");
        await DeliverAsync();
        await Send(new SoftDeleteArrestCommand(refused));
        await DeliverAsync();
        Assert.Empty(Jail.Taken(connection.Id));
    }

    /// <summary>The answer was lost, so the jail may have the arrest: it is told, under a number of its own, and the arrest is not sent again.</summary>
    [Fact]
    public async Task An_arrest_the_jail_may_have_is_cancelled_too()
    {
        var connection = await CountyAsync();
        Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(System.Net.HttpStatusCode.RequestTimeout), takes: true);
        var arrest = await ArrestAsync("AR-26-0416");
        await DeliverAsync();
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync(TimeSpan.FromMinutes(30));

        Assert.True(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
        Assert.Equal(2, Jail.Taken(connection.Id).Count);
    }

    /// <summary>The jail took the arrest and its answer was lost; it then refused a correction. It has the arrest all the same: what it says of it is heard, and a void is told to it.</summary>
    [Fact]
    public async Task An_arrest_the_jail_may_have_from_before_a_correction_it_refused_is_heard_of_and_cancelled()
    {
        var connection = await CountyAsync();
        Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(System.Net.HttpStatusCode.RequestTimeout), takes: true);
        var arrest = await ArrestAsync("AR-26-0417");
        await DeliverAsync();
        await CorrectAsync(arrest, 5);
        Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(System.Net.HttpStatusCode.UnprocessableEntity));
        await DeliverAsync(TimeSpan.FromMinutes(30));
        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((InterfaceSendOutcome.Failed, null, null), (state.Outcome, state.SentMessageId, state.PendingMessageId));

        await CallsInAsync(connection, Says(arrest, "not-accepted"));
        Assert.Equal("not-accepted", Assert.Single(await StoredAsync()).Value);
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        Assert.True(Assert.Single(Jail.Arrests(connection.Id)).IsCancelled);
    }
}
