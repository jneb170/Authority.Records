using System.Text;
using System.Text.Json;
using Authority.Records.Testing;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Simulators;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// What was sent against what the live rule sends now (roadmap 1G.0 PR 15b, D21): it finds what no change of a record tells of, writes and sends nothing, says which
/// fields differ and never what they say, and is for who both carries court orders out and reads the register, less the records a court's mark closes to them.
/// </summary>
public sealed class InterfaceSentAgainstDueTests : InterfaceDeliveryHarness
{
    private CountyJail Jail => Provider.GetRequiredService<CountyJailConnector>().Jail;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddInterfaceSimulators();
    }

    private void ActWithout(params string[] permissions) => ActWith(Permissions.Agency.Except(permissions).ToHashSet());

    private async Task<InterfaceSentAgainstDueDto> CompareAsync(InterfaceConnection connection, DateOnly? from = null, DateOnly? to = null) =>
        await Send(new GetInterfaceSentAgainstDueQuery(connection.Id, from ?? Day, to ?? Day));

    private static (string, InterfaceSentDifference, InterfaceSendStanding)[] Lines(InterfaceSentAgainstDueDto report) =>
        report.Records.Select(r => (r.RecordNumber, r.Difference, r.Standing)).ToArray();

    /// <summary>Corrects a name's record and tells nobody: the arrest keeps its own copy of the person.</summary>
    private async Task RenameAsync(string last, string to)
    {
        await using var db = CreateDb();
        Assert.Equal(1, await db.Names.IgnoreQueryFilters().Where(n => n.LastOrBusinessName == last)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.LastOrBusinessName, to)));
    }

    [Fact]
    public async Task Every_difference_is_found_counted_and_listed_the_most_pressing_first_and_nothing_is_sent_or_written()
    {
        // Made before the rule went live, so no change ever made it due.
        await ArrestAsync("AR-26-0801", last: "Before");
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0802", last: "Same");
        var corrected = await ArrestAsync("AR-26-0803", last: "Corrected");
        var released = await ArrestAsync("AR-26-0804", last: "Released");
        var closed = await ArrestAsync("AR-26-0805", last: "Closed");
        await ArrestAsync("AR-26-0806", last: "Renamed");
        // Held back from the first, and one the rule is not for: neither is a difference.
        await ArrestAsync("AR-26-0807", last: "Ageless", bornKnown: false);
        await ArrestAsync("AR-26-0808", last: "Hospitalized", answer: ArrestCustodyAnswers.Hospital);
        await DeliverAsync();
        Assert.Equal(5, ArrivedAt(connection).Count);

        // Each behind the engine's back but the first two: what no notice of a change tells of.
        await CorrectAsync(corrected, 5);
        await using (var db = CreateDb())
            await db.ArrestCustodies.Where(c => c.ArrestId == released).ExecuteUpdateAsync(s => s.SetProperty(c => c.Answer, ArrestCustodyAnswers.CitedAndReleased));
        await SetMarksAsync(closed, RecordRestrictions.Sealed);
        await RenameAsync("Renamed", "Someone");
        var states = await StatesAsync();
        var lines = (await LedgerAsync()).Count;

        ActWithout();
        var report = await CompareAsync(connection);

        Assert.Equal((1, 8, 1, 1, 1, 0, false), (report.RuleNumber, report.Compared, report.AsSent, report.HeldBack, report.NotForIt, report.ChangedMeanwhile, report.ClosedLeftOut));
        Assert.Equal(Enum.GetValues<InterfaceSentDifference>().Select(d => new InterfaceSentDifferenceCountDto(d, 1)), report.Differences);
        Assert.Equal(
            [
                ("AR-26-0805", InterfaceSentDifference.HeldBackNow), ("AR-26-0803", InterfaceSentDifference.OutOfDate), ("AR-26-0801", InterfaceSentDifference.NeverSent),
                ("AR-26-0804", InterfaceSentDifference.NoLongerSent), ("AR-26-0806", InterfaceSentDifference.NameRecordDiffers),
            ],
            report.Records.Select(r => (r.RecordNumber, r.Difference)));
        Assert.Equal(["Sealed by a court"], report.Records[0].Reasons.Select(r => r.Label).Take(1));
        Assert.Equal(["Counts"], report.Records[1].Fields!);
        Assert.Equal((null, InterfaceSendStanding.NothingDue), (report.Records[2].SentUtc, report.Records[2].Standing));
        Assert.Equal(["Last name"], report.Records[4].Fields!);
        Assert.Equal(0, report.NotListed);
        // By name, never by what the record says or said.
        var said = JsonSerializer.Serialize(report);
        Assert.All(new[] { "Before", "Same", "Corrected", "Renamed", "Someone", "Marlowe", "1990" }, name => Assert.DoesNotContain(name, said, StringComparison.Ordinal));

        Assert.Equal(states, await StatesAsync());
        Assert.Equal(lines, (await LedgerAsync()).Count);
        Assert.Equal(5, ArrivedAt(connection).Count);
        AssertNoLogLineHoldsTheContent();
    }

    private async Task<string> StatesAsync()
    {
        await using var db = CreateDb();
        return JsonSerializer.Serialize(await db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.Version, s.DueSinceUtc, s.SentDigest, s.Outcome }).ToListAsync());
    }

    [Fact]
    public async Task What_was_sent_on_the_days_counts_too_whenever_the_arrest_was_made_and_what_neither_was_does_not()
    {
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0811", on: Day.AddDays(-9));
        await DeliverAsync();
        var sentOn = DateOnly.FromDateTime(Now); // The agency's clock shows the same day at the harness's hour.

        ActWithout();
        Assert.Equal((1, 1), Of(await CompareAsync(connection, sentOn, sentOn)));
        Assert.Equal((1, 1), Of(await CompareAsync(connection, Day.AddDays(-9), Day.AddDays(-9))));
        Assert.Equal((0, 0), Of(await CompareAsync(connection, Day.AddDays(-20), Day.AddDays(-15))));

        static (int, int) Of(InterfaceSentAgainstDueDto report) => (report.Compared, report.AsSent);
    }

    [Fact]
    public async Task One_sent_on_the_days_and_again_after_them_was_sent_on_them()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0812", on: Day.AddDays(-9));
        await DeliverAsync();
        var sentOn = DateOnly.FromDateTime(Now);
        await CorrectAsync(arrest, 5);
        await SayItChangedAsync(arrest);
        await DeliverAsync(TimeSpan.FromDays(3));
        Assert.Equal(2, ArrivedAt(connection).Count);

        ActWithout();
        Assert.Equal(1, (await CompareAsync(connection, sentOn, sentOn)).AsSent);
        Assert.Equal(0, (await CompareAsync(connection, sentOn.AddDays(1), sentOn.AddDays(2))).Compared);
        Assert.Equal(1, (await CompareAsync(connection, sentOn.AddDays(3), sentOn.AddDays(3))).AsSent);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task A_name_record_that_differs_only_in_what_the_rule_holds_back_is_no_difference(bool heldBack, int differences)
    {
        var connection = await SendingAsync(heldBack: heldBack ? [ArrestForBookingMessage.DateOfBirth] : []);
        await ArrestAsync("AR-26-0813", last: "Reborn");
        await DeliverAsync();
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Names.IgnoreQueryFilters().Where(n => n.LastOrBusinessName == "Reborn")
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.DateOfBirth, new DateTime(1980, 2, 3))));

        // They were never told a date of birth, and correcting the arrest's would send nothing.
        ActWithout();
        var report = await CompareAsync(connection);
        Assert.Equal((1, 1 - differences), (report.Compared, report.AsSent));
        Assert.Equal(Enumerable.Repeat((InterfaceSentDifference.NameRecordDiffers, "Date of birth"), differences), report.Records.Select(r => (r.Difference, Assert.Single(r.Fields!))));
    }

    [Theory]
    [InlineData(Permissions.CourtOrderCarryOut)]
    [InlineData(Permissions.CourtOrderRead)]
    [InlineData(Permissions.InterfaceAudit)]
    public async Task Nobody_who_may_not_know_of_an_order_is_told_any_of_it(string without)
    {
        await ArrestAsync("AR-26-0821");
        var connection = await SendingAsync();

        ActWithout(without);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => CompareAsync(connection));
    }

    [Fact]
    public async Task A_record_a_court_closed_to_the_reader_is_in_no_number_and_they_are_told_that_such_are_left_out_whether_or_not_there_are_any()
    {
        var connection = await SendingAsync();
        var closed = await ArrestAsync("AR-26-0831", last: "Closed");
        var nondisclosed = await ArrestAsync("AR-26-0832", last: "Withheld");
        await DeliverAsync();
        ActWithout(Permissions.RestrictedSealed);
        var before = await CompareAsync(connection);
        Assert.Equal((2, 2, true), (before.Compared, before.AsSent, before.ClosedLeftOut));

        await SetMarksAsync(closed, RecordRestrictions.Sealed);
        await SetMarksAsync(nondisclosed, RecordRestrictions.Nondisclosed);
        var report = await CompareAsync(connection);
        Assert.Equal((1, 0, 0, true), (report.Compared, report.AsSent, report.NotListed, report.ClosedLeftOut));
        Assert.Equal("AR-26-0832", Assert.Single(report.Records).RecordNumber);

        // An agency that keeps those under nondisclosure to a permission of its own: they are closed the same way.
        await SetSettingAsync(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly);
        ActWithout(Permissions.RestrictedNondisclosure);
        report = await CompareAsync(connection);
        Assert.Equal((1, true), (report.Compared, report.ClosedLeftOut));
        Assert.Equal(["AR-26-0831"], report.Records.Select(r => r.RecordNumber));

        ActWithout();
        report = await CompareAsync(connection);
        Assert.Equal((2, false, 2), (report.Compared, report.ClosedLeftOut, report.Records.Count));
    }

    /// <summary>
    /// An order to destroy a record that was kept closed is found by custodians of records alone (1.20 PR 7b-4). Where it names an arrest the jail has, or is due, the
    /// report reads as without it to whoever else carries orders out.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_that_only_a_custodian_finds_changes_nothing_in_what_anybody_else_is_told(bool sent)
    {
        var connection = await SendingAsync();
        var named = await ArrestAsync("AR-26-0836", last: "Named");
        if (sent)
            await DeliverAsync();
        async Task<string> WithoutSealedAsync()
        {
            ActWithout(Permissions.RestrictedSealed);
            return JsonSerializer.Serialize(await CompareAsync(connection));
        }
        var before = await WithoutSealedAsync();

        var order = await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, named);
        Assert.NotEqual(before, await WithoutSealedAsync());
        await using (var db = CreateDb())
            await db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == order).ExecuteUpdateAsync(s => s.SetProperty(o => o.OfRetainedLineId, Guid.NewGuid()));

        Assert.Equal(before, await WithoutSealedAsync());
        ActWithout();
        var told = await CompareAsync(connection);
        Assert.Equal(sent ? (0, InterfaceSentDifference.HeldBackNow) : (1, null), (told.HeldBack, told.Records.Select(r => (InterfaceSentDifference?)r.Difference).SingleOrDefault()));
    }

    [Fact]
    public async Task A_record_hidden_from_the_reader_for_another_reason_is_counted_and_not_named()
    {
        var connection = await SendingAsync();
        var hidden = await ArrestAsync("AR-26-0841");
        await DeliverAsync();
        await SetMarksAsync(hidden, RecordRestrictions.Internal);

        // One who took no part in it.
        ActAs(UserB, AgencyA);
        ActWithout(Permissions.RestrictedInternal);
        var report = await CompareAsync(connection);
        Assert.Equal((1, 1), (report.Compared, report.NotListed));
        Assert.Empty(report.Records);
        Assert.Equal([new InterfaceSentDifferenceCountDto(InterfaceSentDifference.HeldBackNow, 1)], report.Differences);
    }

    [Fact]
    public async Task The_audit_log_says_who_compared_which_days_and_neither_how_many_nor_which()
    {
        var arrest = await ArrestAsync("AR-26-0851");
        var connection = await SendingAsync();
        ActWithout();
        Assert.Single((await CompareAsync(connection)).Records);

        var row = Assert.Single(await AuditRowsAsync(nameof(GetInterfaceSentAgainstDueQuery)));
        Assert.All([row.Message, row.Payload], text =>
        {
            Assert.DoesNotContain("AR-26-0851", text, StringComparison.Ordinal);
            Assert.DoesNotContain(arrest.ToString(), text, StringComparison.OrdinalIgnoreCase);
        });
        Assert.DoesNotContain("1 record", row.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_digest_made_with_an_older_key_is_no_difference_while_what_was_sent_is_kept_and_which_fields_differ_is_unknown_once_it_is_not()
    {
        var connection = await SendingAsync();
        await ArrestAsync("AR-26-0861");
        await DeliverAsync();
        await using (var db = CreateDb())
            await db.InterfaceSendStates.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.SentDigest, new string('0', 64)));
        ActWithout();
        Assert.Equal(1, (await CompareAsync(connection)).AsSent);

        await using (var db = CreateDb())
            await db.InterfaceSentContents.IgnoreQueryFilters().ExecuteDeleteAsync();
        var difference = Assert.Single((await CompareAsync(connection)).Records);
        Assert.Equal(InterfaceSentDifference.OutOfDate, difference.Difference);
        Assert.Null(difference.Fields);
    }

    [Fact]
    public async Task A_voided_arrest_is_told_until_the_other_system_was_told_that_it_is_off()
    {
        // This connector has no message that cancels one, so they have it still.
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0871");
        await DeliverAsync();
        ActWithout();
        await Send(new SoftDeleteArrestCommand(arrest));
        await DeliverAsync();
        var told = Assert.Single((await CompareAsync(connection)).Records);
        Assert.Equal((InterfaceSentDifference.HeldBackNow, true), (told.Difference, told.RecordVoided));

        var county = await SendingAsync(CountyJailConnector.ConnectorKey);
        await StoreSecretAsync(county);
        var other = await ArrestAsync("AR-26-0872", last: "Second");
        await DeliverAsync();
        await Send(new SoftDeleteArrestCommand(other));
        var waits = await CompareAsync(county);
        Assert.Equal([("AR-26-0872", InterfaceSentDifference.OutOfDate, InterfaceSendStanding.Waiting)], Lines(waits));
        // What was sent is kept, but it is that it was voided they are to be told, and no field of it.
        Assert.Equal((true, null), (waits.Records[0].RecordVoided, waits.Records[0].Fields));
        await DeliverAsync();
        // The first was never sent there, and was voided before this connection had a rule: it is not for it.
        Assert.Empty((await CompareAsync(county)).Records);

        // Put back, it is told apart from one whose fields changed: they have it as cancelled until it goes again.
        await Send(new RestoreArrestCommand(other));
        var back = Assert.Single((await CompareAsync(county)).Records);
        Assert.Equal((InterfaceSentDifference.OutOfDate, false, true, null), (back.Difference, back.RecordVoided, back.ToldItIsOff, back.Fields));
        await DeliverAsync();
        Assert.Empty((await CompareAsync(county)).Records);

        // They were told again that it is off, and the message after that, as it was put back once more, was never answered: they may have it.
        await Send(new SoftDeleteArrestCommand(other));
        await DeliverAsync();
        await Send(new RestoreArrestCommand(other));
        Jail.Answers(county.Id, false);
        await DeliverAsync();
        await SetMarksAsync(other, RecordRestrictions.Sensitive);
        ActWithout();
        var mayHave = Assert.Single((await CompareAsync(county)).Records);
        Assert.Equal((InterfaceSentDifference.HeldBackNow, true), (mayHave.Difference, mayHave.MayHaveIt));
    }

    [Fact]
    public async Task One_that_is_changed_whenever_it_is_read_is_in_no_other_number_and_one_changed_once_is_read_again()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0873");
        await DeliverAsync();
        ActWithout();

        AfterReading = () => MoveVersionAsync(arrest);
        var report = await CompareAsync(connection);
        Assert.Null(AfterReading);
        Assert.Equal((1, 1, 0), (report.Compared, report.AsSent, report.ChangedMeanwhile));

        AfterReading = AgainAsync;
        report = await CompareAsync(connection);
        AfterReading = null;
        Assert.Equal((0, 0, 1), (report.Compared, report.AsSent, report.ChangedMeanwhile));
        Assert.Empty(report.Records);

        Task AgainAsync()
        {
            AfterReading = AgainAsync;
            return MoveVersionAsync(arrest);
        }
    }

    [Fact]
    public async Task With_no_live_rule_nothing_is_compared()
    {
        await ArrestAsync("AR-26-0881");
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: SendingJail);
        ActWithout();
        var report = await CompareAsync(connection);
        Assert.Equal(((int?)null, 0), (report.RuleNumber, report.Compared));
        Assert.Empty(report.Records);
    }

    [Fact]
    public async Task The_days_are_checked_and_another_agencys_connection_is_not_found()
    {
        var connection = await SendingAsync();
        ActWithout();
        await Assert.ThrowsAsync<ValidationException>(() => CompareAsync(connection, Day, Day.AddDays(31)));
        await Assert.ThrowsAsync<ValidationException>(() => CompareAsync(connection, Day, Day.AddDays(-1)));
        ActAs(UserA, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CompareAsync(connection));
    }

    // ---- A restored backup ----

    [Fact]
    public async Task A_new_message_they_say_they_had_means_a_later_one_we_forgot_so_it_waits_for_a_person_and_then_goes_as_the_latest()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0891");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("THEIRS", alreadyHad: true) with { BookingNumber = "26-000123" });
        await DeliverAsync();

        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((InterfaceSendOutcome.Failed, null, null, InterfaceFailureCause.RecordRefused), (state.Outcome, state.SentUtc, state.DueSinceUtc, state.LastCause));
        Assert.Equal(OutboundDeliveryWorker.KeptALaterOneReason, state.LastReason);
        Assert.Equal(InterfaceLedgerOutcome.Refused, Assert.Single(await LedgerAsync()).Outcome);
        // The number in that answer goes with a message we do not know of.
        await using (var db = CreateDb())
            Assert.Empty(await db.InterfaceOutsideReferences.IgnoreQueryFilters().ToListAsync());

        ActWithout();
        var told = Assert.Single((await CompareAsync(connection)).Records);
        Assert.Equal((InterfaceSentDifference.NeverSent, InterfaceSendStanding.Failed, true, OutboundDeliveryWorker.KeptALaterOneReason),
            (told.Difference, told.Standing, told.MayHaveIt, told.FailedBecause));

        // Not by itself: what they have can be newer than what the backup brought back.
        await SayItChangedAsync(arrest);
        await DeliverAsync();
        Assert.Single(Teller.Handed);

        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD"));
        await Send(new SendInterfaceRecordAgainCommand(connection.Id, RestrictableRecordTypes.Arrest, arrest));
        await DeliverAsync();
        Assert.Equal(Teller.Handed[0].Sequence + InterfaceSendState.NumbersPastUnknown + 1, Teller.Handed[1].Sequence);
        Assert.Equal(1, (await CompareAsync(connection)).AsSent);
    }

    [Fact]
    public async Task One_whose_later_message_was_never_answered_is_no_match_though_the_last_that_arrived_says_what_would_go_now()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0893");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD"));
        await DeliverAsync();
        ActWithout();
        Assert.Equal(1, (await CompareAsync(connection)).AsSent);

        await CorrectAsync(arrest, 5);
        await SayItChangedAsync(arrest);
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, "Too late."));
        await DeliverAsync();
        await CorrectAsync(arrest, 2);

        ActWithout();
        var report = await CompareAsync(connection);
        var told = Assert.Single(report.Records);
        Assert.Equal((0, InterfaceSentDifference.OutOfDate, true), (report.AsSent, told.Difference, told.MayHaveIt));
        Assert.Empty(told.Fields!);
    }

    [Fact]
    public async Task What_they_say_with_a_repeat_they_had_is_not_heard_of_a_record_an_order_took_a_person_off()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0894");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, "Too late."));
        await DeliverAsync();
        await using (var db = CreateDb())
            await db.InterfaceSendStates.IgnoreQueryFilters().Where(s => s.RecordId == arrest).ExecuteUpdateAsync(s => s.SetProperty(x => x.UnheardUntilDelivered, true));

        // After a restored backup what they had can be a later message, about that person.
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("THEIRS", alreadyHad: true) with { BookingNumber = "26-000777" });
        await DeliverAsync(TimeSpan.FromMinutes(5));
        var state = (await StateAsync(connection, arrest))!;
        Assert.Equal((InterfaceSendOutcome.Sent, false), (state.Outcome, state.UnheardUntilDelivered));
        // Nor is what they call it kept, which can be what they call the person.
        Assert.Null(state.SentReference);
        await using (var db = CreateDb())
            Assert.Empty(await db.InterfaceOutsideReferences.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task The_same_message_tried_again_that_they_had_is_delivered()
    {
        var connection = await SendingAsync(Told);
        var arrest = await ArrestAsync("AR-26-0892");
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, "Too late."));
        await DeliverAsync();
        Teller.Does = (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD", alreadyHad: true));
        await DeliverAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(2, Teller.Handed.Count);
        Assert.Equal(InterfaceSendOutcome.Sent, (await StateAsync(connection, arrest))!.Outcome);
    }
}
