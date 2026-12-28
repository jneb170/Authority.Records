using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order to seal carried out (roadmap 1.20 PR 7b-1b; decisions D18, D21, D31 and amendments B6, B7 and B15 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): by a custodian of records alone, all of it or none, with the record itself untouched; what the names
/// on it keep; and what becomes of it when the attempt fails halfway, is made twice, stops in the middle, or a backup from before it is restored.
/// The register's side, up to the confirmation, is in <see cref="CourtOrderSealRegisterTests"/>.
/// </summary>
public sealed class CourtOrderSealTests : CourtOrderSealHarness
{
    // ---- The seal ----

    [Fact]
    public async Task A_seal_marks_its_records_touches_nothing_else_of_them_and_closes_them_and_the_order_to_everybody_but_a_custodian()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await DeliverOutboxAsync();
        var before = (await IdsOfAsync(r.ArrestId), Arrest: await RowAsync("Arrests", r.ArrestId), Incident: await RowAsync("Incidents", r.IncidentId));
        var started = DateTime.UtcNow;

        await CarryOutAsync(orderId);

        Assert.Equal((Sealed, Sealed, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId), await MarksOfAsync(caseId)));
        // The record itself is as it was, its version too (D31).
        Assert.Equal((before.Arrest, before.Incident), (await RowAsync("Arrests", r.ArrestId), await RowAsync("Incidents", r.IncidentId)));
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, UserA), (order.Status, order.CarriedOutByUserId));
        Assert.All(order.ScopeLines, l => Assert.True(l is { DoneAtUtc: not null, JournalEntryId: not null, WasSealed: true, WasRestricted: false }));

        // One journal entry a line, complete, in the form of a seal: which record, under which order, and that nothing went.
        var journal = await JournalAsync();
        Assert.Equal(order.ScopeLines.Select(l => l.JournalEntryId!.Value).Order(), journal.Select(e => e.Id).Order());
        Assert.All(journal, e => Assert.True(e is { Disposition: CourtOrders.Seal, Format: CourtOrderJournalEntry.FormatOfSeal, CompletedAtUtc: not null }));
        Assert.All(journal, e => Assert.Contains("\"mark\"", e.Content));

        await using (var db = CreateDb())
        {
            Assert.Equal([("RestrictedRecords", 1, 1), ("RestrictedRecords", 1, 1)],
                (await db.CourtOrderStoreCounts.IgnoreQueryFilters().Where(c => c.OrderId == orderId).ToListAsync()).Select(c => (c.Store, c.Found, c.Cleared)));
            // No event and no audit row says which records the order reached (D21, D31, B15 c).
            var said = await db.OutboxMessages.IgnoreQueryFilters().Where(m => m.OccurredOnUtc >= started).ToListAsync();
            Assert.NotEmpty(said);
            Assert.All(said, m => Assert.Equal(orderId, m.AggregateId));
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.OccurredOnUtc >= started && a.Category == AuditCategories.Change).ToListAsync();
            Assert.All(rows, a => Assert.DoesNotContain(new[] { r.ArrestId, r.IncidentId, caseId, r.NameId },
                id => $"{a.AggregateId} {a.Payload} {a.Message}".Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)));
        }

        // Closed to whoever is no custodian, with the order itself (D18, D21).
        AsClerk();
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Null(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
        AsCustodian();
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);

        // A save of the record by its custodian leaves the seal where it is: the stamper works out the other marks and keeps this one.
        await Send(new AcquireArrestLockCommand(r.ArrestId));
        await Send(new ReleaseArrestLockCommand(r.ArrestId));
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
    }

    private async Task<string> RowAsync(string table, Guid id)
    {
        await using var db = CreateDb();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table}\" WHERE \"Id\" = @id";
        var parameter = command.CreateParameter();
        (parameter.ParameterName, parameter.Value) = ("@id", id);
        command.Parameters.Add(parameter);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => $"{reader.GetName(i)}={(reader.IsDBNull(i) ? "null" : reader.GetValue(i))}"));
    }

    [Fact]
    public async Task Only_a_custodian_of_records_carries_out_a_seal_and_the_refusal_comes_before_anything_of_the_order()
    {
        var r = await ArrestAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var scope = Guid.Parse((await GetAsync(orderId)).ScopeVersion);

        AsClerk();
        // The agency has no custodian: the words say what to do about it.
        var nobody = await RefusedWithAsync(CourtOrders.NoCustodianCode, orderId);
        Assert.Contains("no custodian of records", nobody.Message);
        Custodians.Count = 1;
        await RefusedWithAsync(CourtOrders.CustodianCode, orderId);
        // Before the scope is compared: a scope that is not the order's gets the same answer, so the refusal tells nothing of it.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CarryOutCourtOrderCommand(orderId, Guid.NewGuid())));
        Assert.Equal(CourtOrders.CustodianCode, refused.Code);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));

        AsCustodian();
        await Send(new CarryOutCourtOrderCommand(orderId, scope));
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task An_order_whose_lines_all_exempt_their_record_is_carried_out_writes_nothing_to_a_record_and_becomes_the_custodians()
    {
        var r = await ArrestAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Exempt));
        var before = await ContentAsync("CourtOrders", "CourtOrderScopeLines", "OutboxMessages");

        await CarryOutAsync(orderId);

        Assert.Equal(before, await ContentAsync("CourtOrders", "CourtOrderScopeLines", "OutboxMessages"));
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        Assert.Empty(await JournalAsync());
        var order = await OrderInDbAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, order.Status);
        Assert.True(Assert.Single(order.ScopeLines) is { DoneAtUtc: not null, JournalEntryId: null, WasSealed: false });
        // The record stays in everybody's use, and the order is a custodian's alone (D21, B15 e).
        AsClerk();
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
    }

    [Fact]
    public async Task A_line_that_seals_and_one_that_exempts_are_carried_out_together()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-CO2", "Quillfeather", "Marlowe");
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal), (CourtOrders.ArrestRecord, other.ArrestId, CourtOrders.Exempt));

        await CarryOutAsync(orderId);

        Assert.Equal((Sealed, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(other.ArrestId)));
        Assert.Equal(r.ArrestId, Guid.Parse(System.Text.Json.JsonDocument.Parse(Assert.Single(await JournalAsync()).Content).RootElement.GetProperty("recordId").GetString()!));
    }

    // ---- Failing halfway, twice, stopping in the middle ----

    [Fact]
    public async Task Nothing_is_sealed_when_the_journal_cannot_be_written_a_record_is_gone_or_in_the_demo()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        await DecideEveryNameFieldAsync(orderId, clear: true);
        await ConfirmAsync(orderId);

        ActAsDemoVisitor();
        await RefusedWithAsync(CourtOrderRules.DemoCode, orderId);
        ActAsDemoVisitor(false);
        // Everything was written inside the transaction by then, the emptied field too: all of it is undone.
        Executor.JournalFails = new IOException("No space left on device");
        await RefusedWithAsync("court-order.journal", orderId);
        Executor.JournalFails = null;
        Assert.Equal((None, Fbi), (await MarksOfAsync(r.ArrestId), (await NameAsync(r.NameId)).FbiNumber));
        Assert.Empty(await JournalAsync());

        await CarryOutAsync(orderId);
        Assert.Equal((Sealed, null), (await MarksOfAsync(r.ArrestId), (await NameAsync(r.NameId)).FbiNumber));
    }

    [Fact]
    public async Task A_seal_is_carried_out_once_and_a_second_order_on_the_same_record_finds_it_sealed()
    {
        var r = await ArrestAsync();
        var first = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var second = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var scope = Guid.Parse((await GetAsync(first)).ScopeVersion);

        await CarryOutAsync(first);
        var after = await ContentAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new CarryOutCourtOrderCommand(first, scope)));
        Assert.Equal(after, await ContentAsync());

        await CarryOutAsync(second);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.True(Assert.Single((await OrderInDbAsync(second)).ScopeLines).WasSealed);
        Assert.Equal(2, (await JournalAsync()).Count);
    }

    [Fact]
    public async Task An_attempt_that_stopped_before_its_commit_seals_nothing_and_the_order_can_be_carried_out_afterwards()
    {
        var r = await ArrestAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Executor.AfterIntent = _ => throw new IOException("The process stopped here.");
        await Assert.ThrowsAnyAsync<Exception>(() => CarryOutAsync(orderId));
        Executor.AfterIntent = null;

        // What the start after it finds: an intent nothing completed, of an order that was not carried out.
        await CheckAsync();
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        Assert.Equal(CourtOrders.Confirmed, (await OrderInDbAsync(orderId)).Status);
        AsClerk();
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));

        AsCustodian();
        await CarryOutAsync(orderId);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
    }

    // ---- A restore from a backup ----

    /// <summary>
    /// The check runs at every start and in every maintenance window, with nothing restored: a record that carries its seal is as the order left it, and nobody
    /// is told anything. A version from before the seal, back after a rollback, cannot read the entry and hides the record: this one shows it again.
    /// </summary>
    [Fact]
    public async Task With_nothing_restored_the_check_leaves_a_sealed_record_as_it_is_and_takes_off_what_an_older_version_hid_it_with()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var contact = await ContactAsync(r.NameId);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId),
            (CourtOrders.FieldContactRecord, contact));
        await CarryOutAsync(orderId);

        var report = await CheckAsync();

        Assert.Equal((4, 0, 0, 0, false), (report.Entries, report.Unresolved, report.Held, report.MarksSet, report.NeedsAttention));
        Assert.All(new[] { r.ArrestId, r.IncidentId, contact }, id => Assert.Equal(Sealed, MarksOfAsync(id).GetAwaiter().GetResult()));
        Assert.Equal(None, await MarksOfAsync(caseId));
        Assert.Empty(await RowsOfTheCheckAsync());
        Assert.Empty(await AlertsAsync());

        await using (var db = CreateDb())
        {
            foreach (var mark in await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(m => m.RecordId == r.ArrestId || m.RecordId == contact).ToListAsync())
                mark.Set(mark.Flags | RecordRestrictions.HeldForCourtOrder, DateTime.UtcNow);
            db.Set<RestrictedRecord>().Add(RestrictedRecord.HeldForCourtOrder(caseId, JurisdictionId, AgencyA, CourtOrders.CaseRecord, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.False((await CheckAsync()).NeedsAttention);

        Assert.Equal((Sealed, Sealed, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact), await MarksOfAsync(caseId)));
        Assert.Equal(IntegrityActions.RestoredRecordsShown, Assert.Single(await RowsOfTheCheckAsync()).ActionType);
    }

    /// <summary>
    /// Until the check after a restore is taught to seal again (PR 7b-2, B6), it can only find that a record is without its seal, and holds it (A4): closed to
    /// everybody but those who carry court orders out, a field contact alone on its order as well. The order carried out again by hand seals it, and the next check
    /// shows it to its custodian again.
    /// </summary>
    [Fact]
    public async Task After_a_backup_from_before_the_seal_is_restored_the_check_holds_the_record_closed()
    {
        var r = await ArrestAsync();
        var contact = await ContactAsync(r.NameId);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var ofContact = await SealingAsync((CourtOrders.FieldContactRecord, contact));
        BackUp();
        await CarryOutAsync(orderId);
        await CarryOutAsync(ofContact);

        await RestoreAsync();
        Assert.Equal((None, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
        var report = await CheckAsync();

        Assert.Equal((2, 2, true), (report.Unresolved, report.Held, report.NeedsAttention));
        const RecordRestrictions held = RecordRestrictions.HeldForCourtOrder;
        Assert.Equal((held, held), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
        var rows = await RowsOfTheCheckAsync();
        Assert.Equal(new[] { orderId, ofContact }.Order(), rows.Select(a => a.AggregateId).Order());
        // Whoever reads it must not take the records for ones a court order had removed.
        Assert.All(rows, a => Assert.True(a.ActionType == IntegrityActions.RestoredRecordsHeld && a.Message!.Contains("The order removed nothing", StringComparison.Ordinal)));
        Assert.DoesNotContain(await AlertsAsync(), a => a.Detail!.Contains("removed", StringComparison.Ordinal));
        // A held record is open to whoever carries court orders out, a custodian or not: that is the limit until PR 7b-2 seals again from the journal.
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string>(NoCustodian.Except([Permissions.CourtOrderCarryOut])));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));

        AsCustodian();
        await CarryOutAsync(orderId);
        await CarryOutAsync(ofContact);
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal((Sealed, Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
    }

    private async Task<Guid> ContactAsync(Guid nameId)
    {
        var place = await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]);
        await using var db = CreateDb();
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, UserA, TestFieldContacts.Named(await NameAsync(nameId), UserA));
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return contact.Id;
    }

    /// <summary>Until a seal can be lifted as a seal (PR 7b-2, D20, B11), no lift of an order that seals is taken: nothing here would take a seal off.</summary>
    [Fact]
    public async Task An_order_that_sealed_cannot_be_lifted_before_the_lift_of_a_seal_is_built()
    {
        var r = await ArrestAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new LiftCourtOrderCommand(orderId, null, Vacated)));

        Assert.Equal("court-order.status", refused.Code);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.Null((await OrderInDbAsync(orderId)).Lift);
    }

    // ---- Somebody at the record at that moment ----

    [Fact]
    public async Task A_seal_ends_the_lock_of_anybody_but_a_custodian_on_the_record()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-CO2", "Quillfeather", "Marlowe");
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, other.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var custodian = Guid.NewGuid();
        Custodians.Count = 1;
        Custodians.Ids.Add(custodian);
        AsClerk();
        await Send(new AcquireArrestLockCommand(r.ArrestId));        // an officer, in the middle of an edit
        await Send(new AcquireIncidentLockCommand(r.IncidentId));
        ActAs(custodian, AgencyA);
        ActWith(Clerk);
        await Send(new AcquireArrestLockCommand(other.ArrestId));    // another custodian

        AsCustodian();
        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Null((await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == r.ArrestId)).LockedByUserId);
        Assert.Null((await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == r.IncidentId)).LockedByUserId);
        Assert.Equal(custodian, (await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == other.ArrestId)).LockedByUserId);
        Assert.Null((await db.ArrestReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == r.ArrestId)).LockedByUserId);
    }

    // ---- What the names on the record keep (B7) ----

    [Fact]
    public async Task A_scope_that_seals_waits_for_a_custodian_to_decide_what_the_names_on_the_record_keep()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi, local: "L-4471");
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;

        var undecided = await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(orderId));
        Assert.Equal(CourtOrders.NameFieldsCode, undecided.Code);

        // Nobody but a custodian is shown them, or decides them.
        AsClerk();
        Custodians.Count = 1;
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.NewGuid(), line,
            [new CourtOrderNameFieldInput(r.NameId, CourtOrders.NameFbiNumber, new string('0', CourtOrders.DigestLength), true)])));
        Assert.Equal(CourtOrders.CustodianCode, refused.Code);
        AsCustodian();

        var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!;
        Assert.Equal([(CourtOrders.NameFbiNumber, Fbi, (bool?)null), (CourtOrders.NameLocalNumber, "L-4471", null)], read.Fields.Select(f => (f.Field, f.Value, f.Clear)));
        Assert.All(read.Fields, f => Assert.Equal(r.NameId, f.NameId));
        // A decision about other content than was shown is refused, and one field decided leaves the other waiting.
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line,
            [new CourtOrderNameFieldInput(r.NameId, CourtOrders.NameFbiNumber, new string('0', CourtOrders.DigestLength), true)])));
        Assert.Equal(CourtOrders.NameFieldsCode, stale.Code);
        await Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line,
            [new CourtOrderNameFieldInput(r.NameId, CourtOrders.NameFbiNumber, read.Fields[0].Digest, true)]));
        Assert.Equal(CourtOrders.NameFieldsCode, (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(orderId))).Code);
        read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!;
        await Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line,
            [new CourtOrderNameFieldInput(r.NameId, CourtOrders.NameLocalNumber, read.Fields[1].Digest, false)]));
        Assert.Equal([true, false], (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!.Fields.Select(f => f.Clear));
        await ConfirmAsync(orderId);

        // A field that changed since is undecided again: the order waits, and nothing is sealed.
        await SetNameFieldsAsync(r.NameId, "999999ZZ9", local: "L-4471");
        await RefusedWithAsync(CourtOrders.NameFieldsCode, orderId);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
    }

    /// <summary>Somebody on two of the order's records has one name record: a field of it that one line keeps and another clears stops the order.</summary>
    [Fact]
    public async Task A_field_kept_on_one_line_and_cleared_on_another_stops_the_order_and_nothing_is_emptied()
    {
        var r = await ArrestAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await SetNameFieldsAsync(r.NameId, Fbi);
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        foreach (var (type, id) in new[] { (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId) })
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        var clear = true;
        foreach (var line in (await GetAsync(orderId)).ScopeLines)
        {
            var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line.Id)))!;
            Assert.Equal(CourtOrders.NameFbiNumber, Assert.Single(read.Fields).Field);
            await Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line.Id,
                read.Fields.Select(f => new CourtOrderNameFieldInput(f.NameId, f.Field, f.Digest, clear)).ToList()));
            clear = !clear;
        }

        var refused = await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(orderId));

        Assert.Equal(CourtOrders.NameFieldsCode, refused.Code);
        Assert.Contains("kept on one line and cleared on another", refused.Message);
        Assert.Equal(Fbi, (await NameAsync(r.NameId)).FbiNumber);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task What_a_custodian_decided_to_clear_is_emptied_kept_on_the_line_and_journaled_and_what_they_kept_stays()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi, local: "L-4471", method: "Enters by the back window.");
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;
        var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!;
        await Send(new DecideCourtOrderNameFieldsCommand(orderId, Guid.Parse(read.Version), line,
            read.Fields.Select(f => new CourtOrderNameFieldInput(f.NameId, f.Field, f.Digest, Clear: f.Field != CourtOrders.NameLocalNumber)).ToList()));
        await ConfirmAsync(orderId);
        await Send(new AcquireNameLockCommand(r.NameId)); // somebody has the name open, with the number on their form
        var version = (await NameAsync(r.NameId)).ContentVersion;

        await CarryOutAsync(orderId);

        var name = await NameAsync(r.NameId);
        Assert.Equal((null, "L-4471", null), (name.FbiNumber, name.LocalNumber, name.ModusOperandi));
        // Their form is refused when it saves: the lock is gone, and the version is another.
        Assert.Null(name.LockedByUserId);
        Assert.NotEqual(version, name.ContentVersion);
        await using (var db = CreateDb())
            Assert.Null((await db.NameReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == r.NameId)).FbiNumber);

        // Kept on the line for a lift, with nothing of what was only a decision; the journal says which fields, never what they held.
        var kept = Assert.Single((await OrderInDbAsync(orderId)).ScopeLines).NameFields;
        Assert.Equal([(CourtOrders.NameFbiNumber, Fbi), (CourtOrders.NameModusOperandi, "Enters by the back window.")],
            kept.OrderBy(f => f.Field, StringComparer.Ordinal).Select(f => (f.Field, f.Kept!)));
        Assert.All(kept, f => Assert.Equal(string.Empty, f.Digest));
        var entry = Assert.Single(await JournalAsync());
        Assert.Contains("\"FbiNumber\"", entry.Content);
        Assert.Contains("\"ModusOperandi\"", entry.Content);
        Assert.DoesNotContain("LocalNumber", entry.Content);
        Assert.DoesNotContain(Fbi, entry.Content);
        Assert.DoesNotContain("back window", entry.Content);
    }

    /// <summary>A name record retired by a merge can still be opened and keeps the number it had: it is asked about, and cleared, with the one that stands.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_name_merged_with_the_one_on_the_record_is_decided_and_cleared_with_it(bool onTheRetired)
    {
        var r = await ArrestAsync();
        var other = await CreateNameAsync("Quillfeather", "Marlo", new DateTime(1990, 4, 12));
        await Send(new MergeNamesCommand(onTheRetired ? other : r.NameId, onTheRetired ? r.NameId : other, [], "Same person: fingerprints match"));
        await SetNameFieldsAsync(r.NameId, Fbi);
        await SetNameFieldsAsync(other, Fbi, local: "L-4471");
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;

        var fields = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!.Fields;
        Assert.Equal(new[] { (r.NameId, CourtOrders.NameFbiNumber), (other, CourtOrders.NameFbiNumber), (other, CourtOrders.NameLocalNumber) }.Order(), fields.Select(f => (f.NameId, f.Field)).Order());
        await DecideEveryNameFieldAsync(orderId, clear: true);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);

        foreach (var id in new[] { r.NameId, other })
            Assert.Equal((null, null), ((await NameAsync(id)).FbiNumber, (await NameAsync(id)).LocalNumber));
        Assert.Equal(3, Assert.Single((await OrderInDbAsync(orderId)).ScopeLines).NameFields.Count(f => f.Kept is not null));
    }

    /// <summary>A name record that was deleted is still on the record: what it holds is shown to a custodian and decided, or the order could never be confirmed.</summary>
    [Fact]
    public async Task What_a_deleted_name_on_the_record_holds_is_decided_and_cleared_too()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsDeleted, true));
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;

        var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!;
        Assert.Equal((0, r.NameId, Fbi), (read.Hidden, Assert.Single(read.Fields).NameId, read.Fields[0].Value));
        await DecideEveryNameFieldAsync(orderId, clear: true);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
    }

    /// <summary>
    /// A name that was taken off the report, and stands only on one that another agency's court sealed, is opened by nobody of this agency: none of them is asked
    /// about it, or told of it, and the order goes on. What a custodian decided before the other seal holds.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_name_that_only_another_agency_can_open_does_not_keep_the_order_from_being_carried_out(bool decidedBefore)
    {
        var r = await ArrestAsync();
        var gone = await CreateNameAsync("Harrowgate", "Simone", new DateTime(1984, 2, 9));
        await SetNameFieldsAsync(gone, Fbi);
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, gone,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")))));
        ActAs(UserB, AgencyB);
        var theirs = await CreateIncidentAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, theirs, gone, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        AsCustodian();
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;
        Assert.Equal(gone, Assert.Single((await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!.Fields).NameId);
        if (decidedBefore)
            await DecideEveryNameFieldAsync(orderId, clear: true);

        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(theirs, JurisdictionId, AgencyB, RestrictableRecordTypes.Incident, Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var read = (await Send(new GetCourtOrderNameFieldsQuery(orderId, line)))!;
        Assert.Equal((0, 0, 0), (read.Fields.Count, read.Hidden, read.HiddenUndecided));
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.NotNull((await OrderInDbAsync(orderId)).CarriedOutAtUtc);
        Assert.Equal(decidedBefore ? null : Fbi, (await NameAsync(gone)).FbiNumber);
    }

    [Fact]
    public async Task A_name_shows_the_description_that_no_sealed_record_gave()
    {
        var r = await ArrestAsync();
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        Assert.Equal((71, 185), ((await NameAsync(r.NameId)).HeightInches, (await NameAsync(r.NameId)).WeightLbs));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        var name = await NameAsync(r.NameId);
        Assert.Equal((70, 160), (name.HeightInches, name.WeightLbs));
        await using var db = CreateDb();
        Assert.Equal(2, await db.Names.IgnoreQueryFilters().Where(n => n.Id == r.NameId).SelectMany(n => n.DescriptorHistory).CountAsync());
    }

    /// <summary>
    /// The description a sealed record gave stays in the name's history, the newest there is. What is recorded of the person later, by a report, by the form or by a
    /// custodian from the sealed record itself, neither builds on it nor shows it.
    /// </summary>
    [Fact]
    public async Task A_description_recorded_after_the_seal_brings_nothing_of_the_sealed_records_back()
    {
        var r = await ArrestAsync();
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        // On the report as well, which stays open: a name that only a sealed record holds is closed with it.
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await CarryOutAsync(await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        async Task<(int? Height, int? Weight)> ShownAsync() => ((await NameAsync(r.NameId)).HeightInches, (await NameAsync(r.NameId)).WeightLbs);

        AsClerk();
        // Of a day before the sealed record's: the newest that is told of all the same.
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-50), 72, 170, null, null, null));
        Assert.Equal((72, 170), await ShownAsync());
        // A height alone: the weight is the one the name shows, and not the sealed record's.
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-20), 69, null, null, null, null));
        Assert.Equal((69, 170), await ShownAsync());
        // What the sealed record said, of the days after it: recorded as anything else is, where "nothing changed" would tell of it.
        Assert.NotNull(await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-25), 71, 185, null, null, null)));
        Assert.Equal((69, 170), await ShownAsync());

        AsCustodian();
        Assert.NotNull(await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-1), 75, 200, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId)));
        Assert.Equal((69, 170), await ShownAsync());
    }

    /// <summary>
    /// A second order seals the report that gave what the name shows since the first. The newest descriptions came from a record that was sealed before, one of
    /// them recorded after that seal, and do not hide that the name shows something of the report.
    /// </summary>
    [Fact]
    public async Task A_second_seal_takes_the_description_its_record_gave_off_the_name_too()
    {
        var r = await ArrestAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-60), 72, 170, null, null, null, InvolvementOwnerTypes.Incident, r.IncidentId));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        async Task<(int? Height, int? Weight)> ShownAsync() => ((await NameAsync(r.NameId)).HeightInches, (await NameAsync(r.NameId)).WeightLbs);
        await CarryOutAsync(await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-1), 75, 200, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        Assert.Equal((72, 170), await ShownAsync());

        await CarryOutAsync(await SealingAsync((CourtOrders.IncidentRecord, r.IncidentId)));

        Assert.Equal((70, 160), await ShownAsync());
    }

    /// <summary>
    /// The description a record gave stays on the name it was recorded on, also once the record's person was found to be somebody else and it was linked to another name:
    /// that name is on no record the order seals, and nobody is asked about its fields.
    /// </summary>
    [Fact]
    public async Task A_name_that_is_not_on_the_record_any_more_loses_the_description_the_record_gave_it()
    {
        var r = await ArrestAsync();
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        var other = await CreateNameAsync("Pruitt", "Dale", new DateTime(1980, 4, 4));
        await using (var db = CreateDb())
        {
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NameId, other));
            await db.NameInvolvements.IgnoreQueryFilters().Where(i => i.OwnerId == r.ArrestId && i.NameId == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(i => i.NameId, other));
            await db.ArrestReadModels.IgnoreQueryFilters().Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NameId, other));
        }

        await CarryOutAsync(await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        var name = await NameAsync(r.NameId);
        Assert.Equal((70, 160), (name.HeightInches, name.WeightLbs));
    }
}
