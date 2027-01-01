using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Pins;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.RecentRecords;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A name record is the jurisdiction's, so another agency's people enter, open, pin and edit it in the course of their own work. None of that is a reason to keep it,
/// nothing of it stays behind, and the order says nothing of it to the agency that removes the record.
/// </summary>
public sealed class CourtOrderSharedNameTests : CourtOrderRestoreHarness
{
    private Task<Guid> PersonAsync(string last = "Quillfeather") => CreateNameAsync(last, "Marlowe", new DateTime(1990, 4, 12));

    private async Task EditAsync(Guid nameId, string phone)
    {
        await using var db = CreateDb();
        db.Entry(await db.Names.SingleAsync(n => n.Id == nameId)).Property(n => n.PrimaryPhone).CurrentValue = phone;
        await db.SaveChangesAsync();
    }

    private async Task LookAtAsync(Guid nameId)
    {
        await Send(new NoteRecentRecordCommand(PinnedRecordTypes.Name, nameId, RecentRecordAct.Opened));
        await Send(new PinRecordCommand(PinnedRecordTypes.Name, nameId));
    }

    /// <summary>What a user does with a name record in an ordinary day, each of which puts it on a list of theirs.</summary>
    private async Task WorkOnAsync(Guid nameId, string phone)
    {
        await EditAsync(nameId, phone);
        await LookAtAsync(nameId);
    }

    /// <summary>The rows of people's lists, by whose they are.</summary>
    private async Task<List<(Guid Agency, Guid Id)>> ListedAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return
        [
            .. (await db.Set<UserRecordChange>().IgnoreQueryFilters().Where(c => c.RecordId == nameId).ToListAsync()).Select(c => (c.AgencyId, c.Id)),
            .. (await db.Set<PinnedRecord>().IgnoreQueryFilters().Where(c => c.RecordId == nameId).ToListAsync()).Select(c => (c.AgencyId, c.Id)),
            .. (await db.Set<RecentRecord>().IgnoreQueryFilters().Where(c => c.RecordId == nameId).ToListAsync()).Select(c => (c.AgencyId, c.Id)),
        ];
    }

    private async Task<Guid> ViewedAsync(Guid nameId, Guid user, Guid agency, DateTime? atUtc = null)
    {
        await using var db = CreateDb();
        var row = AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.View), ActionType = "View", EventType = "GetNameByIdQuery", RequestName = "GetNameByIdQuery",
            Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = atUtc ?? DateTime.UtcNow, JurisdictionId = JurisdictionId, AgencyId = agency, UserId = user,
            Source = AuditSources.Web, CorrelationId = Guid.NewGuid(), Subjects = [AuditSubject.ById(AuditSubjects.Name, nameId)], Message = "Viewed a name.", Payload = "{}",
        }, "Officer Tester");
        db.AuditLogReadModels.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<Dictionary<string, (int Found, int Cleared)>> CountsAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return (await db.CourtOrderStoreCounts.AsNoTracking().Where(c => c.OrderId == orderId).ToListAsync()).ToDictionary(c => c.Store, c => (c.Found, c.Cleared));
    }

    private async Task<string> JournalAsync(Guid orderId)
    {
        await using var accounts = CreateAccountsDb();
        return Assert.Single(await accounts.CourtOrderJournalEntries.AsNoTracking().Where(e => e.OrderId == orderId).ToListAsync()).Content;
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("opened")]
    [InlineData("pinned")]
    [InlineData("entered")]
    public async Task What_another_agencys_user_did_with_the_record_does_not_stop_its_removal(string did)
    {
        if (did == "entered")
            ActAs(UserB, AgencyB);
        var name = await PersonAsync();
        ActAs(UserB, AgencyB);
        if (did == "edited")
            await EditAsync(name, "806-555-0142");
        else if (did == "opened")
            await Send(new NoteRecentRecordCommand(PinnedRecordTypes.Name, name, RecentRecordAct.Opened));
        else if (did == "pinned")
            await Send(new PinRecordCommand(PinnedRecordTypes.Name, name));
        ActAs(UserA, AgencyA);
        Assert.Equal(did != "entered", (await ListedAsync(name)).Exists(l => l.Agency == AgencyB));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.NameRecord, name)));

        Assert.Empty(await TracesAsync([name], MayNameIt));
    }

    /// <summary>
    /// The certificate prints what the order found in each store, and the journal lists what it removed: both are of the agency that carries the order out. Neither is
    /// any different for what another agency's people did with the record, their entries in the audit log among it.
    /// </summary>
    [Fact]
    public async Task The_order_counts_and_journals_nothing_of_what_another_agencys_people_did()
    {
        var (shared, alone) = (await PersonAsync(), await PersonAsync("Harrowgate"));
        foreach (var name in new[] { shared, alone })
        {
            await WorkOnAsync(name, "806-555-0177");
            await ViewedAsync(name, UserA, AgencyA);
        }
        ActAs(UserB, AgencyB);
        await WorkOnAsync(shared, "806-555-0142");
        ActAs(UserA, AgencyA);
        var theirView = await ViewedAsync(shared, UserB, AgencyB);
        var listed = await ListedAsync(shared);
        Assert.Equal((3, 3), (listed.Count(l => l.Agency == AgencyA), listed.Count(l => l.Agency == AgencyB)));
        var (ofShared, ofAlone) = (await ConfirmedAsync((CourtOrders.NameRecord, shared)), await ConfirmedAsync((CourtOrders.NameRecord, alone)));

        await CarryOutAsync(ofShared);
        await CarryOutAsync(ofAlone);

        Assert.Empty(await ListedAsync(shared));
        Assert.Empty(await TracesAsync([shared], MayNameIt));
        var counts = await CountsAsync(ofShared);
        // What the record was before their edit, and the message that it changed, are the record's own, whose changes every agency can see.
        string[] ofTheRecord = ["IndexFacts", "OutboxMessages"];
        Assert.Equal(new SortedDictionary<string, (int, int)>((await CountsAsync(ofAlone)).ExceptBy(ofTheRecord, c => c.Key).ToDictionary()),
            new SortedDictionary<string, (int, int)>(counts.ExceptBy(ofTheRecord, c => c.Key).ToDictionary()));
        Assert.All(CourtOrderStoreRules.ListsOfPeople, table => Assert.Equal((1, 1), counts[table]));
        Assert.True(counts["AuditTrailEntries"].Found > 0);
        var journal = await JournalAsync(ofShared);
        Assert.All(listed, l => Assert.Equal(l.Agency == AgencyA, journal.Contains(l.Id.ToString(), StringComparison.OrdinalIgnoreCase)));
        await using var db = CreateDb();
        var emptied = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == theirView);
        Assert.Equal((Guid.Empty, AuditTombstone.Message), (emptied.AggregateId, emptied.Message));
    }

    /// <summary>A name that another agency entered as well, and that was merged into this one, is the same person's and goes with it.</summary>
    [Fact]
    public async Task A_record_of_the_person_that_another_agency_entered_and_was_merged_into_it_goes_with_it()
    {
        var name = await PersonAsync();
        ActAs(UserB, AgencyB);
        var theirs = await PersonAsync();
        await WorkOnAsync(theirs, "806-555-0142");
        ActAs(UserA, AgencyA);
        await MergeAsync(name, theirs);

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.NameRecord, name)));

        Assert.Empty(await ListedAsync(theirs));
        Assert.Empty(await TracesAsync([name, theirs], MayNameIt));
    }

    /// <summary>
    /// Another agency sent a message about an arrest of its own that the person was on by mistake: its ledger still says whom the message named. That goes with the name,
    /// with what the other system calls the arrest, and neither the certificate nor the journal says that there was any such message.
    /// </summary>
    [Fact]
    public async Task The_order_says_nothing_of_a_message_of_another_agency_that_named_the_person()
    {
        var (shared, alone) = (await PersonAsync(), await PersonAsync("Harrowgate"));
        ActAs(UserB, AgencyB);
        var arrest = (await ArrestAsync("AR-26-THEIRS", "Bystander", "Ollie", new DateTime(1971, 2, 3))).ArrestId;
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyB, "loopback", "Jail booking", UserB, DateTime.UtcNow);
        await using (var db = CreateDb())
        {
            db.InterfaceConnections.Add(connection);
            db.InterfaceLedgerEntries.Add(InterfaceLedgerEntry.HandedOver(
                connection, new InterfaceLedgerDestination("Example County Sheriff", "TX0570000", InterfaceDestinationKind.Jail), "arrest-for-booking", 1, Guid.NewGuid(),
                RestrictableRecordTypes.Arrest, arrest, 3, "TX-1", [], ["last-name"], [shared], DateTime.UtcNow));
            db.InterfaceSendStates.Add(HandedOver(connection, arrest, "TX-9"));
            await db.SaveChangesAsync();
        }
        ActAs(UserA, AgencyA);
        var (ofShared, ofAlone) = (await ConfirmedAsync((CourtOrders.NameRecord, shared)), await ConfirmedAsync((CourtOrders.NameRecord, alone)));

        await CarryOutAsync(ofShared);
        await CarryOutAsync(ofAlone);

        Assert.Empty(await TracesAsync([shared, "TX-9"], MayNameIt));
        Assert.Equal((await CountsAsync(ofAlone)).Keys.Order(), (await CountsAsync(ofShared)).Keys.Order());
        Assert.DoesNotContain("Interface", await JournalAsync(ofShared), StringComparison.Ordinal);
        // The line stays: it is of the other agency's arrest.
        await using var after = CreateDb();
        Assert.Empty((await after.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking().Include(e => e.People).SingleAsync()).People);
    }

    /// <summary>What an order that seals a record was to do with the fields of a name on it goes with the name, and nothing says that there is such an order.</summary>
    [Fact]
    public async Task The_order_says_nothing_of_another_order_that_held_a_field_of_the_name()
    {
        var name = await PersonAsync();
        ActAs(UserB, AgencyB);
        var theirs = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(theirs, null, CourtOrders.IncidentRecord, await CreateIncidentAsync(), CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        var line = Assert.Single((await GetAsync(theirs)).ScopeLines).Id;
        await PlantAsync("CourtOrderLineNameFields", ("LineId", line), ("NameId", name), ("Field", CourtOrders.NameFields[0]), ("Digest", "read"));
        ActAs(UserA, AgencyA);
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([name], MayNameIt));
        Assert.DoesNotContain("CourtOrderLineNameFields", (await CountsAsync(orderId)).Keys);
    }

    /// <summary>
    /// A detail says which report it was learned from. Another agency's report that does not have the person on it stays as it is, and its text is not this order's to
    /// read: nobody here can open it, so the order would wait for good, and say how many texts there are.
    /// </summary>
    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task A_detail_learned_from_another_agencys_report_goes_and_the_report_is_left_to_that_agency(string type)
    {
        var name = await PersonAsync();
        ActAs(UserB, AgencyB);
        var r = await ArrestAsync("AR-26-THEIRS", "Bystander", "Ollie", new DateTime(1971, 2, 3));
        var report = type switch
        {
            InvolvementOwnerTypes.Incident => r.IncidentId,
            InvolvementOwnerTypes.Arrest => r.ArrestId,
            _ => await CitationAsync(r.NameId, "CT-26-THEIRS", r.IncidentNumber),
        };
        await Send(new CreateNarrativeCommand(type, report, "Report", "Fennimore ran from the car."));
        await Send(new SaveNameAliasCommand(name, null, null, "Fennimore", "Marlowe", null, type, report));
        ActAs(UserA, AgencyA);
        var before = await SaidAsync();
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));

        var texts = await TextsAsync(orderId);
        Assert.Equal((0, 0), (texts.HiddenUnread, texts.Texts.Count));
        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([name], MayNameIt));
        await using (var db = CreateDb())
            Assert.Empty(await db.Set<NameAlias>().IgnoreQueryFilters().ToListAsync());
        Assert.Equal(before, await SaidAsync());

        // What the three reports say, and which version of each it is.
        async Task<string> SaidAsync()
        {
            await using var db = CreateDb();
            var incident = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
            var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == r.ArrestId);
            var citation = await db.Citations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(c => c.Id == report);
            var narrative = await db.Narratives.IgnoreQueryFilters().AsNoTracking().SingleAsync();
            return string.Join('|', incident.Description, incident.ContentVersion, arrest.ContentVersion, citation?.Description, citation?.ContentVersion, narrative.Content);
        }
    }

    /// <summary>
    /// The digest of the request that started the other agency's report goes (4.13 entry by type, E22): the detail was learned there, so the person can have been in it,
    /// and a guess at them could be held against it. Nothing else of that report is touched, and no count says that it was.
    /// </summary>
    [Fact]
    public async Task The_start_digest_of_another_agencys_report_that_a_detail_was_learned_from_is_emptied()
    {
        var name = await PersonAsync();
        ActAs(UserB, AgencyB);
        var report = await CreateIncidentAsync();
        var key = await SavedByOneRequestAsync(report);
        await Send(new SaveNameAliasCommand(name, null, null, "Fennimore", "Marlowe", null, InvolvementOwnerTypes.Incident, report));
        ActAs(UserA, AgencyA);
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));

        await CarryOutAsync(orderId);

        Assert.Equal((key, null), await StartOfAsync(report));
        Assert.DoesNotContain("Incidents", (await CountsAsync(orderId)).Keys);
        Assert.DoesNotContain(report.ToString(), await JournalAsync(orderId), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A past value of a shared name can come from a report of each agency. An order on this one's report reads this one's texts, and does not say that the other is there.</summary>
    [Fact]
    public async Task A_past_value_that_a_report_of_each_agency_gave_brings_no_text_of_the_other_one()
    {
        var name = await PersonAsync();
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        var r = await ArrestAsync("AR-26-OURS", "Bystander", "Ollie", new DateTime(1971, 2, 3));
        await PlantAsync("IndexFacts", ("SubjectId", name), ("SourceOwnerType", InvolvementOwnerTypes.Arrest), ("SourceOwnerId", r.ArrestId),
            ("AlsoSourceOwnerType", InvolvementOwnerTypes.Incident), ("AlsoSourceOwnerId", theirs));

        var texts = await TextsAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Equal(0, texts.HiddenUnread);
        Assert.Equal(new CourtOrderTextRecordDto("Incidents", r.IncidentId), Assert.Single(Assert.Single(texts.Texts).Records));
    }

    /// <summary>What closed the name to people was a record of the other agency's that is gone by now: the marks are of the name, and are no record of theirs.</summary>
    [Fact]
    public async Task A_name_that_a_record_of_another_agency_closed_before_it_went_is_removed()
    {
        var name = await PersonAsync();
        await using (var db = CreateDb())
        {
            db.Add(RestrictedRecord.NameStillClosed(name, JurisdictionId, AgencyB, RecordRestrictions.Juvenile, DateTime.UtcNow));
            db.Add(new JuvenileOnlyNameRecord(name, name, CourtOrders.NameRecord, JurisdictionId, AgencyB, recordDeleted: true, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.NameRecord, name)));

        Assert.Empty(await TracesAsync([name], MayNameIt));
    }

    /// <summary>A backup brings the other agency's lists back with the record. The check takes them as the order did, and its row in the log does not count them.</summary>
    [Fact]
    public async Task After_a_restore_the_record_goes_again_with_what_another_agencys_people_had_of_it()
    {
        ActAs(UserB, AgencyB);
        var name = await PersonAsync();
        await EditAsync(name, "806-555-0142");
        ActAs(UserA, AgencyA);
        await WorkOnAsync(name, "806-555-0177");
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        Assert.Single(await ListedAsync(name), l => l.Agency == AgencyB);
        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());
        Assert.Empty(await ListedAsync(name));
        var alone = await RowsRemovedAgainAsync();

        // The same again, with somebody of the other agency who opens and pins the record while it is back.
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        ActAs(UserB, AgencyB);
        await LookAtAsync(name);
        ActAs(UserA, AgencyA);
        Assert.Equal(3, (await ListedAsync(name)).Count(l => l.Agency == AgencyB));
        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        Assert.Empty(await ListedAsync(name));
        Assert.Empty(await TracesAsync([name], MayNameIt));
        Assert.Equal(alone, await RowsRemovedAgainAsync());
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        // The log of the restored database: what an earlier check wrote went with it.
        async Task<int> RowsRemovedAgainAsync()
        {
            var row = Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);
            return System.Text.Json.Nodes.JsonNode.Parse(row.Payload)!["rows"]!.GetValue<int>();
        }
    }

    /// <summary>The audit tables restored by themselves: the check empties every agency's entries, and counts for the order those of its own agency.</summary>
    [Fact]
    public async Task A_restored_audit_trail_loses_another_agencys_entries_too_and_the_check_does_not_count_them()
    {
        var name = await PersonAsync();
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        await CarryOutAsync(orderId);
        var before = DateTime.UtcNow.AddDays(-3);
        var back = new[] { await ViewedAsync(name, UserA, AgencyA, before), await ViewedAsync(name, UserB, AgencyB, before) };

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        var told = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal(IntegrityActions.RestoredEntriesEmptied, told.ActionType);
        Assert.Equal(1, System.Text.Json.Nodes.JsonNode.Parse(told.Payload)!["entries"]!.GetValue<int>());
        await using var db = CreateDb();
        Assert.All(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => back.Contains(a.Id)).ToListAsync(),
            a => Assert.Equal((Guid.Empty, AuditTombstone.Message), (a.AggregateId, a.Message)));
    }

    /// <summary>Where all that came back of the trail was another agency's, it is emptied, and nobody at the agency of the order is told that there was any.</summary>
    [Fact]
    public async Task A_restored_audit_trail_with_another_agencys_entries_alone_is_emptied_and_the_check_tells_nobody()
    {
        var name = await PersonAsync();
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        await CarryOutAsync(orderId);
        var back = await ViewedAsync(name, UserB, AgencyB, DateTime.UtcNow.AddDays(-3));

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        Assert.Empty(await RowsOfTheCheckAsync());
        Assert.Empty(await AlertsAsync());
        await using var db = CreateDb();
        var entry = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == back);
        Assert.Equal((Guid.Empty, AuditTombstone.Message), (entry.AggregateId, entry.Message));
    }

    /// <summary>
    /// While a restored record waits for what stops its removal it is hidden, by a mark that names the agency that entered it. The mark is the order's own, and does not
    /// stop the next check, once the other agency's entry is gone.
    /// </summary>
    [Fact]
    public async Task A_restored_record_that_another_agency_entered_is_removed_once_nothing_of_theirs_stops_it()
    {
        ActAs(UserB, AgencyB);
        var name = await PersonAsync();
        ActAs(UserA, AgencyA);
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await DrainRefusalChecksAsync();
        var theirs = await PlantAsync("NameOrganizationContacts", ("NameId", name), ("RecordedByAgencyId", AgencyB));
        Assert.Equal(0, (await CheckAsync()).RemovedAgain);
        await using (var db = CreateDb())
        {
            var held = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.RecordId == name);
            Assert.Equal((AgencyB, RecordRestrictions.HeldForCourtOrder), (held.AgencyId, held.Flags));
            Assert.Equal(1, await db.Set<NameOrganizationContact>().IgnoreQueryFilters().Where(c => c.Id == theirs).ExecuteDeleteAsync());
        }

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);

        Assert.Empty(await TracesAsync([name], MayNameIt));
    }
}
