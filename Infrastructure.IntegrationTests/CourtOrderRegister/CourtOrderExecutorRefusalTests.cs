using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The orders the executor refuses (roadmap 1.20 PR 4b, D31): whatever it cannot finish, or cannot be sure of, refuses the whole
/// order, says which line, and changes nothing at all.
/// </summary>
public sealed class CourtOrderExecutorRefusalTests : CourtOrderExecutorHarness
{
    /// <summary>Refused for its lines; what is said names a line by its place and nothing of the record or the person (D25).</summary>
    private async Task<string> LineRefusedAsync(Guid orderId)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.StartsWith("The order was not carried out, and nothing was deleted. Line ", refused.Message, StringComparison.Ordinal);
        Assert.All((string[])["Quillfeather", "Marlowe", "AR-26", "CT-26", "26-H"], s => Assert.DoesNotContain(s, refused.Message, StringComparison.OrdinalIgnoreCase));
        await using var accounts = CreateAccountsDb();
        Assert.False(await accounts.CourtOrderJournalEntries.AnyAsync(e => e.OrderId == orderId));
        return refused.Message;
    }

    private async Task<Record> WithoutTextArrestAsync(string number = "AR-26-CO1", string last = "Quillfeather", string first = "Marlowe")
    {
        var r = await ArrestAsync(number, last, first);
        await WithoutTextAsync(r.IncidentId);
        return r;
    }

    [Fact]
    public async Task Only_a_confirmed_final_order_off_hold_at_the_scope_shown_is_carried_out()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await LogAsync(finalOn: null);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        Assert.Equal("court-order.status", (await RefusedAsync(orderId)).Code);
        await ConfirmAsync(orderId);
        Assert.Equal("court-order.date", (await RefusedAsync(orderId)).Code);

        var final = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new CarryOutCourtOrderCommand(final, Guid.NewGuid(), Guid.NewGuid())));
        Assert.Equal("court-order.scope.stale", stale.Code);
        await Send(new HoldCourtOrderCommand(final, null, CourtOrders.AppealPending));
        Assert.Equal("court-order.hold", (await RefusedAsync(final)).Code);
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [Fact]
    public async Task Another_agencys_order_is_not_found()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var carryOut = await CarryOutCommandAsync(orderId);
        var before = await ContentAsync();

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Send(carryOut));
        ActAs(UserA, AgencyA);

        Assert.Equal(CourtOrderRules.NotFound, refused.Message);
        Assert.Equal(before, await ContentAsync());
    }

    [Fact]
    public async Task A_visitor_of_the_demo_deletes_nothing_from_it()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        ActAsDemoVisitor();
        Assert.Equal("court-order.demo", (await RefusedAsync(orderId)).Code);
    }

    [Fact]
    public async Task A_record_found_since_the_scope_was_confirmed_is_decided_first()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CitationAsync(r.NameId, "CT-26-LATE");

        Assert.Equal("court-order.candidates-undecided", (await RefusedAsync(orderId)).Code);
    }

    [Fact]
    public async Task Nothing_is_carried_out_while_the_read_models_are_being_rebuilt()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        using (RebuildReadModelsHandler.Begin(JurisdictionId))
            Assert.Equal("court-order.busy", (await RefusedAsync(orderId)).Code);

        await CarryOutAsync(orderId);
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    /// <summary>Roadmap 1G.0 PR 12b: the interface engine sends by itself, so a copy can leave between the list of copies and the plan.</summary>
    [Fact]
    public async Task A_message_that_left_after_the_copies_were_listed_refuses_the_order_and_is_listed_the_next_time()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        await using (var db = CreateDb())
        {
            db.InterfaceConnections.Add(connection);
            await db.SaveChangesAsync();
        }
        InterfaceLedgerEntry Left() => InterfaceLedgerEntry.HandedOver(connection, new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail),
            "arrest-for-booking", 1, Guid.NewGuid(), RestrictableRecordTypes.Arrest, r.ArrestId, 3, "TX-1", [], ["last-name"], [r.NameId], DateTime.UtcNow);
        Executor.BeforePlan = async db =>
        {
            db.InterfaceLedgerEntries.Add(Left());
            await db.SaveChangesAsync();
        };
        Assert.Equal("court-order.busy", (await RefusedAsync(orderId)).Code);

        Executor.BeforePlan = null;
        await using (var db = CreateDb())
        {
            db.InterfaceLedgerEntries.Add(Left());
            // What it said goes with the record too (PR 12b-2).
            db.InterfaceSentContents.Add(InterfaceSentContent.For(
                InterfaceSendState.Due(connection, "arrest-for-booking", RestrictableRecordTypes.Arrest, r.ArrestId, DateTime.UtcNow), Guid.NewGuid(), [1, 2, 3], DateTime.UtcNow));
            // And so does what the jail said back of it (PR 13b).
            db.InterfaceOutsideReferences.Add(OutsideReference(connection, r.ArrestId));
            await db.SaveChangesAsync();
        }
        await CarryOutAsync(orderId);
        await using var after = CreateDb();
        Assert.Single(await after.CourtOrderCopiesLeft.IgnoreQueryFilters().Where(c => c.Kind == CourtOrders.InterfaceMessageCopy).ToListAsync());
        Assert.Empty(await after.InterfaceLedgerEntries.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await after.InterfaceSentContents.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await after.InterfaceOutsideReferences.IgnoreQueryFilters().ToListAsync());
    }

    /// <summary>
    /// An arrest that was sent under the wrong person and put right stays when that person's name record is removed. What the message said names them, and goes with
    /// the line's own mention of them (roadmap 1G.0 PR 12b, D32); what was sent of it since stays. What that jail said back leads to them there, and goes; another's stays.
    /// </summary>
    [Fact]
    public async Task What_was_sent_of_a_record_that_stays_goes_with_the_person_it_named()
    {
        var r = await WithoutTextArrestAsync();
        var wrongly = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        InterfaceLedgerEntry Left(Guid person) => InterfaceLedgerEntry.HandedOver(connection, new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail),
            "arrest-for-booking", 1, Guid.NewGuid(), RestrictableRecordTypes.Arrest, r.ArrestId, 3, "TX-1", [], ["last-name"], [person], DateTime.UtcNow);
        InterfaceSentContent Said(InterfaceLedgerEntry entry) => InterfaceSentContent.For(
            InterfaceSendState.Due(connection, "arrest-for-booking", RestrictableRecordTypes.Arrest, r.ArrestId, DateTime.UtcNow), entry.MessageId!.Value, [1, 2, 3], DateTime.UtcNow);
        InterfaceLedgerEntry before = Left(wrongly), since = Left(r.NameId);
        await using (var db = CreateDb())
        {
            var another = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Another jail", UserA, DateTime.UtcNow);
            db.InterfaceConnections.AddRange(connection, another);
            db.InterfaceLedgerEntries.AddRange(before, since);
            db.InterfaceSentContents.AddRange(Said(before), Said(since));
            // One jail has the message that named the person, on its way still; the other was sent the arrest since it was put right.
            InterfaceSendState told = HandedOver(connection, r.ArrestId), toldSince = HandedOver(another, r.ArrestId, "TX-9");
            db.Entry(told).Property(s => s.PendingMessageId).CurrentValue = before.MessageId;
            db.InterfaceSendStates.AddRange(told, toldSince);
            db.InterfaceOutsideReferences.AddRange(OutsideReference(told), OutsideReference(toldSince, "26-000002"));
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, wrongly));
        // The jail says something more while the order is carried out: nothing is, and it goes with the rest the next time.
        Executor.BeforeCommit = async db =>
        {
            db.InterfaceOutsideReferences.Add(OutsideReference(connection, r.ArrestId, "26-000005"));
            await db.SaveChangesAsync();
        };
        Assert.Equal("court-order.busy", (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);
        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(since.MessageId, (await after.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().SingleAsync()).MessageId);
        var lines = await after.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking().Include(e => e.People).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.Equal(r.NameId, Assert.Single(lines.SelectMany(l => l.People)).NameId);
        Assert.Equal("26-000002", (await after.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().SingleAsync()).Value);
        // The try that was on its way is let go, and what the jail says of the arrest is of that person until it is told of it again. The other jail is heard.
        var forgotten = await after.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.ConnectionId == connection.Id);
        Assert.Equal((1L, null, null, null), (forgotten.Messages, forgotten.PendingMessageId, forgotten.PendingDigest, forgotten.TryId));
        Assert.Null(await JailSaysAsync(connection, r.ArrestId, "26-000001"));
        Assert.Equal("26-000003", await JailSaysAsync(await after.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id != connection.Id), r.ArrestId, "26-000003"));
    }

    /// <summary>
    /// Which jail is heard no more of an arrest that stays when a person who was once on it goes (roadmap 1G.0 PR 13b): one that has them on it still. That is the last message it took and
    /// what it did not answer since, whatever it refused; and a message that only cancels the arrest, which names nobody, leaves them there.
    /// </summary>
    [Theory]
    [InlineData("sent, then cancelled", true)]
    [InlineData("unanswered, then the correction was refused", true)]
    [InlineData("sent, then the correction was not answered", true)]
    [InlineData("sent, then corrected", false)]
    [InlineData("corrected before, and refused when it was wrong", false)]
    public async Task What_a_jail_says_is_dropped_while_it_has_the_person_who_went(string which, bool dropped)
    {
        var r = await WithoutTextArrestAsync();
        var wrongly = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        var state = InterfaceSendState.Due(connection, "arrest-for-booking", RestrictableRecordTypes.Arrest, r.ArrestId, DateTime.UtcNow);
        var lines = new List<InterfaceLedgerEntry>();
        switch (which)
        {
            case "sent, then cancelled":
                Hands("arrest-for-booking", wrongly, InterfaceLedgerOutcome.Sent);
                Hands("arrest-cancelled", null, InterfaceLedgerOutcome.Sent);
                break;
            case "unanswered, then the correction was refused":
                Hands("arrest-for-booking", wrongly, null);
                Hands("arrest-for-booking", r.NameId, InterfaceLedgerOutcome.Refused);
                break;
            case "sent, then the correction was not answered":
                Hands("arrest-for-booking", wrongly, InterfaceLedgerOutcome.Sent);
                Hands("arrest-for-booking", r.NameId, null);
                break;
            case "sent, then corrected":
                Hands("arrest-for-booking", wrongly, InterfaceLedgerOutcome.Sent);
                Hands("arrest-for-booking", r.NameId, InterfaceLedgerOutcome.Sent);
                break;
            default:
                Hands("arrest-for-booking", r.NameId, InterfaceLedgerOutcome.Sent);
                Hands("arrest-for-booking", wrongly, InterfaceLedgerOutcome.Refused);
                break;
        }
        await using (var db = CreateDb())
        {
            db.InterfaceConnections.Add(connection);
            db.InterfaceSendStates.Add(state);
            db.InterfaceLedgerEntries.AddRange(lines);
            await db.SaveChangesAsync();
        }
        Assert.Equal("26-000001", await JailSaysAsync(connection, r.ArrestId, "26-000001"));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.NameRecord, wrongly)));

        Assert.Equal(dropped ? null : "26-000002", await JailSaysAsync(connection, r.ArrestId, "26-000002"));
        if (!dropped)
            return;

        // The arrest as it is now goes to it. While it has not said that it took that, and when all it took is that the arrest is off, it has the person who went still.
        await HandsNowAsync("then not answered", s => s.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", 9, TimeSpan.Zero, DateTime.UtcNow));
        Assert.Null(await JailSaysAsync(connection, r.ArrestId, "26-000003"));
        await HandsNowAsync("then cancelled", s => s.Delivered(1, "TX-2", DateTime.UtcNow, cancels: true));
        Assert.Null(await JailSaysAsync(connection, r.ArrestId, "26-000004"));
        await HandsNowAsync("then taken", s => s.Delivered(1, "TX-3", DateTime.UtcNow));
        Assert.Equal("26-000005", await JailSaysAsync(connection, r.ArrestId, "26-000005"));

        async Task HandsNowAsync(string digest, Action<InterfaceSendState> answered)
        {
            await using var db = CreateDb();
            var now = await db.InterfaceSendStates.IgnoreQueryFilters().SingleAsync(s => s.Id == state.Id);
            now.Raise(DateTime.UtcNow);
            Assert.True(now.Claim(9, DateTime.UtcNow));
            Assert.False(now.EndIfNothingNew(digest, DateTime.UtcNow));
            now.HandOver(digest);
            answered(now);
            await db.SaveChangesAsync();
        }

        // One message, with the ledger's line of it, as the delivery worker writes them; its answer null where it was lost.
        void Hands(string type, Guid? person, InterfaceLedgerOutcome? answer)
        {
            var at = DateTime.UtcNow.AddMinutes(lines.Count - 10);
            if (state.DueSinceUtc is null)
                state.Raise(at);
            state.Claim(9, at);
            var message = state.HandOver($"{lines.Count}").MessageId;
            var line = InterfaceLedgerEntry.HandedOver(connection, new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail),
                type, 1, message, RestrictableRecordTypes.Arrest, r.ArrestId, 3, "TX-1", [], ["arrest-number"], person is { } named ? [named] : [], at);
            if (answer is { } said)
                line.Answered(said);
            lines.Add(line);
            if (answer == InterfaceLedgerOutcome.Sent)
                state.Delivered(1, "TX-1", at);
            else if (answer == InterfaceLedgerOutcome.Refused)
                state.Refused("It wants a date of birth.", at);
            else
                state.TryFailed(InterfaceFailureCause.TimedOut, "Too late.", 9, TimeSpan.Zero, at);
        }
    }

    [Fact]
    public async Task A_name_record_that_anything_still_refers_to_is_not_removed()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, r.NameId));
        Assert.Contains("Line 1: Something that stays still refers to it.", await LineRefusedAsync(orderId), StringComparison.Ordinal);

        // With the arrest on the order too, nothing refers to it any more.
        var both = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.NameId));
        await CarryOutAsync(both);
        Assert.Empty(await TracesAsync([r.ArrestId, r.NameId], [.. MayNameIt, "CourtOrderSetAsides", "RestrictedRefusalChecks"]));
    }

    [Theory]
    [InlineData("Attachments", "OwnerType", "OwnerId")]
    [InlineData("RecordOutputs", "SubjectRecordType", "SubjectId")]
    public async Task A_name_record_another_agency_keeps_something_of_its_own_on_is_not_removed(string table, string typeColumn, string idColumn)
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var row = await PlantAsync(table, ("JurisdictionId", JurisdictionId), ("AgencyId", AgencyB), (typeColumn, "Name"), (idColumn, name));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        Assert.Contains("Line 1: Something that stays still refers to it.", await LineRefusedAsync(orderId), StringComparison.Ordinal);

        // The agency's own goes with the record.
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync($"UPDATE \"{table}\" SET \"AgencyId\" = {{0}} WHERE \"Id\" = {{1}}", AgencyA, row);
        await CarryOutAsync(orderId);
        Assert.Empty(await TracesAsync([name, row], [.. MayNameIt, "CourtOrderSetAsides"]));
    }

    [Theory]
    [InlineData("another record's pointer")]
    [InlineData("a source of a detail")]
    [InlineData("a published list")]
    public async Task What_another_request_writes_about_the_record_before_the_commit_refuses_the_order(string written)
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var theirs = await CitationAsync(other, "CT-26-OTHER");
        await Send(new Modules.Records.Application.Names.Commands.SaveNameAlias.SaveNameAliasCommand(other, null, null, "Harbin", "Odie", null));
        await using (var db = CreateDb())
        {
            db.PreparedPublicOutputs.Add(PreparedPublicOutput.PrepareBlotter(
                JurisdictionId, AgencyA, Today, "{}", new string('a', PublicOutputs.Sha256Length), 1, 0, [], UserA, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.NameId));
        Executor.BeforeCommit = db => written switch
        {
            "another record's pointer" => db.Database.ExecuteSqlRawAsync(
                "UPDATE \"CitationNameSnapshots\" SET \"SourceNameId\" = {0} WHERE \"CitationId\" = {1}", r.NameId, theirs),
            "a source of a detail" => db.Set<NameAlias>().ExecuteUpdateAsync(s => s
                .SetProperty(a => a.SourceOwnerType, InvolvementOwnerTypes.Arrest).SetProperty(a => a.SourceOwnerId, r.ArrestId)),
            _ => db.PreparedPublicOutputs.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(p => p.ContentJson, r.ArrestId.ToString("D"))),
        };

        Assert.Equal("court-order.busy", (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);
        await using (var accounts = CreateAccountsDb())
            Assert.Empty(await accounts.CourtOrderJournalEntries.ToListAsync());

        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [Fact]
    public async Task What_stands_in_the_way_of_a_record_is_told_to_whoever_can_open_it()
    {
        var r = await WithoutTextArrestAsync();
        await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new RestrictRecordCommand(
            RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Officer involved."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Contains("Line 1: " + HoldsEvidence, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        // Somebody else who carries orders out, who did not write the arrest.
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        Assert.False(Assert.Single((await GetAsync(orderId)).ScopeLines).Readable);
        var said = await LineRefusedAsync(orderId);
        Assert.Contains("Line 1: Something stands in its way.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("evidence", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_record_merged_into_one_that_stays_is_not_removed()
    {
        var kept = await CreateNameAsync("Quillfeather", "Marlow", new DateTime(1990, 4, 12));
        var retired = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        await Send(new MergeNamesCommand(kept, retired, [], "The same person."));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, retired));

        Assert.Contains("Line 1: It was merged into another record, which stays.", await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_record_that_would_go_with_the_line_but_was_set_aside_stops_it()
    {
        var r = await WithoutTextArrestAsync();
        await OpenCaseAsync(r.IncidentId); // an incident's case goes with it; the search offers it, and the clerk set it aside
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("Removing it would also remove a record that this order keeps or that was set aside from it.",
            await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_defendants_filed_packet_on_a_report_that_stays_stops_the_line()
    {
        var r = await WithoutTextArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two were seen.")); // nothing is filed without one
        var codefendant = await CreateNameAsync("Partner", "Pat", new DateTime(1988, 8, 8));
        await Send(new Modules.Records.Application.Arrests.Commands.CreateArrest.CreateArrestCommand(
            codefendant, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO9"));
        await using (var db = CreateDb())
            await FileAsync(caseId, codefendant, await db.Arrests.Where(a => a.NameId == codefendant).Select(a => a.Id).SingleAsync());
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("Another filing that stays keeps the packet as it was sent", await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    /// <summary>
    /// A filing that names no arrest sends those of its defendant's on the report (roadmap 1.8; the owner's ruling of 26 December 2026). Once the arrest is
    /// off that report nothing but what was sent leads from it to the packet.
    /// </summary>
    [Theory]
    [InlineData(OfArrest.Narrative, "Something of it was disclosed under a filing that stays.")]
    [InlineData(OfArrest.File, "Another filing that stays keeps the packet as it was sent")]
    [InlineData(OfArrest.WordOfFile, "Another filing that stays keeps the packet as it was sent")]
    [InlineData(OfArrest.Photo, "Another filing that stays keeps the packet as it was sent")]
    [InlineData(OfArrest.Listed, "Another filing that stays keeps the packet as it was sent")]
    public async Task What_a_filing_that_stays_was_sent_of_the_arrest_stops_the_line_when_the_arrest_is_off_its_report(OfArrest sent, string refusal)
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two were seen."));
        await FileAndTakeOffReportAsync(r, sent);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains(refusal, await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    /// <summary>A filing sends the narratives and files of the report's citations too, whosever they are (the owner's second ruling of 26 December 2026).</summary>
    [Theory]
    [InlineData(OfArrest.Narrative, "Something of it was disclosed under a filing that stays.")]
    [InlineData(OfArrest.File, "Another filing that stays keeps the packet as it was sent")]
    [InlineData(OfArrest.Listed, "Another filing that stays keeps the packet as it was sent")]
    public async Task What_a_filing_that_stays_was_sent_of_a_citation_stops_the_line_when_the_citation_is_off_its_report(OfArrest sent, string refusal)
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two were seen."));
        var orderId = await ConfirmedAsync((CourtOrders.CitationRecord, await FileWithCitationTakenOffReportAsync(r, sent)));

        Assert.Contains(refusal, await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_packet_that_another_filing_sends_of_the_arrest_before_the_commit_refuses_the_order()
    {
        var r = await WithoutTextArrestAsync();
        var stays = await ArrestAsync("AR-26-STAYS", "Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, stays.IncidentId, "Report", "Two were seen."));
        await FileAsync(await OpenCaseAsync(stays.IncidentId), stays.NameId, stays.ArrestId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Executor.BeforeCommit = db => db.CaseFilingPackets.IgnoreQueryFilters()
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.Content, $"{{\"ArrestFiles\":[{{\"ArrestId\":\"{r.ArrestId:D}\"}}]}}"));

        Assert.Equal("court-order.busy", (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);

        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    public async Task A_proposed_update_that_may_be_from_a_removed_report_is_decided_first_when_it_is_somebody_elses(string on)
    {
        var r = await WithoutTextArrestAsync();
        var witness = await CreateNameAsync("Bystander", "Benedek", new DateTime(1982, 6, 7));
        await Send(new Modules.Records.Application.Involvements.Commands.LinkNameInvolvement.LinkNameInvolvementCommand(
            on, on == InvolvementOwnerTypes.Arrest ? r.ArrestId : r.IncidentId, witness, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await ProposeAsync(witness);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("Somebody on the record has a proposed update waiting", await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    private async Task ProposeAsync(Guid nameId, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, nameId, agencyId ?? AgencyA, UserA, ["Height"],
            new NameProposedValues { HeightInches = 70 }, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private const string HoldsEvidence = "It holds evidence that is still in custody. The evidence has to be dealt with first.";

    private const string HoldsForItsProsecution =
        "A prosecution that nobody has recorded as ended holds evidence of another report, and that hold would go with this record. "
        + "Record on this record that the prosecution has ended, or deal with the evidence, first.";

    private const string AFilingHolds =
        "A filing goes with it, and without that filing nothing holds evidence for a prosecution any more. "
        + "Record on the report of its case that the prosecution has ended, or deal with the evidence, first.";

    private long _planted = 9000;

    /// <summary>An item the agency holds, taken in on one report and listed on others.</summary>
    private async Task<Guid> EvidenceAsync(Guid takenInOn, params (string Type, Guid Id)[] listedOn)
    {
        var property = await PlantAsync("PropertyItems", ("RecordNumber", ++_planted), ("Status", RecordStatus.Open));
        foreach (var (type, id) in listedOn)
            await PlantAsync("PropertyInvolvements", ("PropertyItemId", property), ("OwnerType", type), ("OwnerId", id));
        return await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", takenInOn),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", $"E-{property:N}"[..12]), ("RetentionClass", EvidenceRetentionClasses.General));
    }

    private async Task DisposedAsync(Guid item)
    {
        await using var db = CreateDb();
        await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.Disposed));
    }

    [Theory]
    [InlineData(false)] // the incident's evidence, held for the arrest's prosecution through their link (1.11, D11): the hold would end with it
    [InlineData(true)] // an item the arrest lists, taken in on another report (D26)
    public async Task A_record_that_holds_evidence_in_custody_stays_until_the_evidence_is_dealt_with(bool listedOnTheArrest)
    {
        var r = await WithoutTextArrestAsync();
        var takenInOn = r.IncidentId;
        if (listedOnTheArrest)
        {
            takenInOn = await CreateIncidentAsync();
            await WithoutTextAsync(takenInOn);
        }
        var item = listedOnTheArrest
            ? await EvidenceAsync(takenInOn, (InvolvementOwnerTypes.Incident, takenInOn), (InvolvementOwnerTypes.Arrest, r.ArrestId))
            : await EvidenceAsync(takenInOn, (InvolvementOwnerTypes.Incident, takenInOn));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.EndsWith("Line 1: " + (listedOnTheArrest ? HoldsEvidence : HoldsForItsProsecution), await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Empty(await db.Arrests.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(item, (await db.EvidenceItems.IgnoreQueryFilters().SingleAsync()).Id);
        // The other report still lists the item; the arrest's own entry went with it.
        Assert.Equal(takenInOn, (await db.PropertyInvolvements.IgnoreQueryFilters().SingleAsync()).OwnerId);
    }

    /// <summary>The court's package leaves the custody of evidence out, as its cover says, though the clerk's own print of the incident names the tag (1.11 PR 7b-2).</summary>
    [Fact]
    public async Task A_return_package_does_not_name_the_evidence_that_the_incidents_own_print_does()
    {
        var incident = await CreateIncidentAsync();
        await WithoutTextAsync(incident);
        var item = await EvidenceAsync(incident, (InvolvementOwnerTypes.Incident, incident));
        await DisposedAsync(item);
        string tag;
        await using (var db = CreateDb())
            tag = (await db.EvidenceItems.IgnoreQueryFilters().SingleAsync(i => i.Id == item)).TagNumber;
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, incident));

        static RecordReport Checked(RecordReport report)
        {
            Assert.Contains(report.Sections, s => s.Code == PrintSections.Property && s.Blocks.OfType<ReportTable>().Any(t => t.Rows.Count > 0));
            return report;
        }
        static string Text(RecordReport report) => JsonSerializer.Serialize(report.Sections.SelectMany(s => s.Blocks).Select(b => (object)b).Append(report.NotIncluded).Append(report.AlsoNames));
        Assert.Contains($"{tag}, no longer in custody", Text(Checked(await Send(new PrintIncidentReportCommand(incident)))));
        Assert.DoesNotContain(tag, Text(Checked(await Send(new PrintCourtOrderReturnPackageCommand(orderId)))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_case_that_holds_its_incidents_evidence_stays_until_the_evidence_is_dealt_with()
    {
        var incident = await CreateIncidentAsync();
        await WithoutTextAsync(incident);
        var caseId = await OpenCaseAsync(incident);
        var item = await EvidenceAsync(incident, (InvolvementOwnerTypes.Incident, incident));
        var orderId = await ConfirmedAsync((CourtOrders.CaseRecord, caseId));
        Assert.Contains("Line 1: " + HoldsEvidence, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Empty(await db.Cases.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_citation_that_holds_its_incidents_evidence_stays_until_the_evidence_is_dealt_with()
    {
        var r = await WithoutTextArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-HOLD", r.IncidentNumber);
        var item = await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await ConfirmedAsync((CourtOrders.CitationRecord, citation));
        Assert.Contains("Line 1: " + HoldsForItsProsecution, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Empty(await db.Citations.IgnoreQueryFilters().ToListAsync());
    }

    /// <summary>The item is on the arrest, which stays: the incident's open case held it through their link.</summary>
    [Fact]
    public async Task An_incident_that_holds_a_linked_arrests_evidence_stays_until_the_evidence_is_dealt_with()
    {
        var r = await WithoutTextArrestAsync();
        await OpenCaseAsync(r.IncidentId);
        var takenInOn = await CreateIncidentAsync();
        await WithoutTextAsync(takenInOn);
        var item = await EvidenceAsync(takenInOn, (InvolvementOwnerTypes.Incident, takenInOn), (InvolvementOwnerTypes.Arrest, r.ArrestId));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Contains("Line 1: " + HoldsEvidence, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        Assert.DoesNotContain(HoldsEvidence, (await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)))?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// The filing goes with the arrest it names, and it was the only thing that held the incident's evidence: the arrest is no longer on
    /// the incident, so no link says so.
    /// </summary>
    [Fact]
    public async Task An_arrest_taken_off_its_incident_after_it_was_filed_still_holds_that_incidents_evidence()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        var item = await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Contains("Line 1: " + AFilingHolds, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        Assert.DoesNotContain(AFilingHolds, (await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)))?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// A filing goes with its sealed arrest, and what it holds stays held (PR 7b-1b): a later order that removes the arrest, the case or the report waits for the
    /// evidence as it would without the seal. The arrest is off the report, whose case is closed, so nothing but the filing holds it.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.ArrestRecord, false)]
    [InlineData(CourtOrders.ArrestRecord, true)]
    [InlineData(CourtOrders.CaseRecord, false)]
    [InlineData(CourtOrders.CaseRecord, true)]
    [InlineData(CourtOrders.IncidentRecord, false)]
    [InlineData(CourtOrders.IncidentRecord, true)]
    public async Task What_a_filing_holds_stays_in_the_way_of_a_removal_once_its_arrest_is_sealed(string removed, bool isSealed)
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        var other = await WithoutTextArrestAsync("AR-26-CO2", "Penhallow", "Dorian");
        await using (var db = CreateDb())
        {
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed));
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed));
            // Of the report itself the evidence is on another arrest, linked to it: held through that link, and by nothing the report lists.
            if (removed == CourtOrders.IncidentRecord)
                db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, r.IncidentId, other.ArrestId, UserA));
            if (isSealed)
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(r.ArrestId, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var item = removed == CourtOrders.IncidentRecord
            ? await EvidenceAsync(other.IncidentId, (InvolvementOwnerTypes.Arrest, other.ArrestId))
            : await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await ConfirmedAsync((removed, removed switch
        {
            CourtOrders.ArrestRecord => r.ArrestId,
            CourtOrders.CaseRecord => caseId,
            _ => r.IncidentId,
        }));

        var holds = removed == CourtOrders.ArrestRecord ? AFilingHolds : HoldsEvidence;
        Assert.Contains("Line 1: " + holds, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        Assert.DoesNotContain(holds, (await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)))?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The filing says of no arrest that it is for it, and goes with the only record of its person on the report: an arrest taken off since, or a citation.</summary>
    [Theory]
    [InlineData(CourtOrders.ArrestRecord)]
    [InlineData(CourtOrders.CitationRecord)]
    public async Task A_filing_that_says_no_arrest_and_goes_with_a_record_still_holds_its_reports_evidence(string recordType)
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        var recordId = recordType == CourtOrders.ArrestRecord ? r.ArrestId : await CitationAsync(r.NameId, "CT-26-FILED", r.IncidentNumber);
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, arrestId: null);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, r.IncidentId));
        await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        var item = await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Incident, r.IncidentId));
        if (recordType == CourtOrders.CitationRecord)
            // The prosecution of the citation is over, so it holds nothing itself.
            await Send(new ReleaseDerivedHoldCommand(
                EvidenceHoldReleaseKind.ProsecutionConcluded, InvolvementOwnerTypes.Citation, recordId, null, "Municipal Court", "C-26-1", Today.AddDays(-1)));
        var orderId = await ConfirmedAsync((recordType, recordId));

        Assert.Contains("Line 1: " + AFilingHolds, await LineRefusedAsync(orderId), StringComparison.Ordinal);

        await DisposedAsync(item);
        Assert.DoesNotContain(AFilingHolds, (await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)))?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>A filing that names another arrest of the person stays with that arrest, and what it holds is no reason to refuse the citation.</summary>
    [Fact]
    public async Task A_filing_for_another_arrest_holds_no_evidence_for_the_citation_an_order_removes()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        var citation = await CitationAsync(r.NameId, "CT-26-OTHER", r.IncidentNumber);
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Incident, r.IncidentId));
        await Send(new ReleaseDerivedHoldCommand(
            EvidenceHoldReleaseKind.ProsecutionConcluded, InvolvementOwnerTypes.Citation, citation, null, "Municipal Court", "C-26-2", Today.AddDays(-1)));
        var orderId = await ConfirmedAsync((CourtOrders.CitationRecord, citation));

        var refused = (await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)))?.Message ?? string.Empty;
        Assert.DoesNotContain(HoldsForItsProsecution, refused, StringComparison.Ordinal);
        Assert.DoesNotContain(AFilingHolds, refused, StringComparison.Ordinal);
    }

    /// <summary>
    /// The filing says of no arrest that it is for it, and goes with the wrongly named person, whose place nobody takes: the report the arrest was made on is one of the
    /// arrest's also when the two were unlinked since. While they are linked the arrest, which stays, holds the evidence itself. (With somebody else in their
    /// place: <see cref="CourtOrderEvidenceInCustodyTests"/>.)
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_filing_that_goes_with_a_wrongly_named_person_still_holds_its_reports_evidence(bool isLinked)
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(InvolvementOwnerTypes.Incident, r.IncidentId, "Report", "The door was open."));
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, arrestId: null);
        if (!isLinked)
        {
            await using (var db = CreateDb())
                await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, r.IncidentId));
            await Send(new UnlinkArrestFromIncidentCommand(r.ArrestId, r.IncidentId));
        }
        await EvidenceAsync(r.IncidentId, (InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasExpunctionIdentity);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.GivenFalsely));
        await ConfirmAsync(orderId);

        if (isLinked)
            Assert.DoesNotContain(AFilingHolds, (await Xunit.Record.ExceptionAsync(() => CarryOutAsync(orderId)))?.Message ?? string.Empty, StringComparison.Ordinal);
        else
            Assert.Contains("Line 1: " + AFilingHolds, await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_goes_while_the_agencys_month_is_being_prepared_for_the_state()
    {
        var r = await WithoutTextArrestAsync();
        await PlantAsync("NibrsSubmissions", ("AgencyId", AgencyB), ("Status", NibrsSubmissionStatus.Preparing)); // no matter to this agency
        var month = await PlantAsync("NibrsSubmissions", ("Status", NibrsSubmissionStatus.Preparing), ("ReportingYear", 2026));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("A monthly report to the state is being prepared. Try again when it is done.", await LineRefusedAsync(orderId),
            StringComparison.Ordinal);

        await using (var db = CreateDb())
            await db.NibrsSubmissions.IgnoreQueryFilters().Where(s => s.Id == month)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, NibrsSubmissionStatus.Failed));
        await CarryOutAsync(orderId);
        await using var after = CreateDb();
        Assert.False(await after.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
    }

    [Fact]
    public async Task The_agencys_proposed_updates_of_the_persons_own_records_go_with_the_arrest_and_another_agencys_stay()
    {
        var r = await WithoutTextArrestAsync();
        await ProposeAsync(r.NameId);
        await ProposeAsync(r.NameId);
        await using (var db = CreateDb())
        {
            var answered = await db.NameProposedUpdates.ToListAsync();
            answered[0].Dismiss(UserA, DateTime.UtcNow);
            answered[1].MarkApplied(UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        await ProposeAsync(r.NameId);
        await ProposeAsync(r.NameId, AgencyB); // from a report of its own: the name record is the jurisdiction's
        await ProposeAsync(r.NameId, AgencyB);
        await using (var db = CreateDb())
        {
            (await db.NameProposedUpdates.FirstAsync(p => p.ProposedByAgencyId == AgencyB)).Dismiss(UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);

        await using (var db = CreateDb())
        {
            // Another agency's stay, whether somebody has answered them or not: the ruling is about the order's own agency.
            Assert.Equal([NameProposedUpdateStatuses.Dismissed, NameProposedUpdateStatuses.Pending],
                (await db.NameProposedUpdates.Where(p => p.ProposedByAgencyId == AgencyB).Select(p => p.Status).ToListAsync()).Order(StringComparer.Ordinal));
            Assert.Equal(2, await db.NameProposedUpdates.CountAsync());
            // The three this agency entered went, the one waiting and the two answered, and the order says so.
            var count = await db.CourtOrderStoreCounts.SingleAsync(c => c.OrderId == orderId && c.Store == "NameProposedUpdates");
            Assert.Equal((3, 3), (count.Found, count.Cleared));
        }

        // And the name record is not removed over it.
        Assert.Contains("Line 1: Something that stays still refers to it.", await LineRefusedAsync(await ConfirmedAsync((CourtOrders.NameRecord, r.NameId))),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_state_holds_or_has_not_answered_refuses_the_order()
    {
        var r = await WithoutTextArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-ST");
        await AcceptByHandAsync(citation);
        Assert.Contains("Line 1: The state holds its crime report.",
            await LineRefusedAsync(await ConfirmedAsync((CourtOrders.CitationRecord, citation))), StringComparison.Ordinal);

        // A file made with the arrest in it, not sent, would still carry it to the state.
        var held = await WithoutTextArrestAsync("AR-26-HELD", "Holder", "Hal");
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Contains("Line 1: It is in a monthly report to the state that was made and not sent.", await LineRefusedAsync(orderId), StringComparison.Ordinal);

        // Sent as part of an incident's report, it is that incident's: the arrest can go.
        await SendStateReportAsync();
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.All((await db.NibrsSubmissions.SingleAsync()).Items, i => Assert.DoesNotContain(r.ArrestId.ToString("D"), i.ContributingRecords ?? "", StringComparison.OrdinalIgnoreCase));
    }
}
