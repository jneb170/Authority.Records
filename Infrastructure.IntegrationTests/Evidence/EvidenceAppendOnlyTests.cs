using Authority.Records.Testing;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Postgres;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Npgsql;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 3a, D6 and D9 on SQLite and on a real PostgreSQL: an item and its chain read back exactly as written (the
/// state replayed from the events read back equals the item's columns read back, so amounts, weights, dates and times survive
/// either database); the context refuses, in every save, a changed or deleted custody event and a deleted, soft deleted or
/// rewritten item; two acts on one item at once give one conflict and no gap or duplicate in the sequence; a location holding an
/// item is neither moved nor deactivated; tag numbers skip a used tag; the change rows name tags and kinds and hold no name or
/// typed text. PR 3a-2: each custody event's change row carries the event's keyed digest (D21), which an event read back recomputes
/// to on either database, a changed column of the event (or of what <c>Submitted</c> covers of the item) does not, and a key that
/// cannot be read answers "could not be checked"; on PostgreSQL, whose database here is built by the migrations, the triggers
/// refuse what bulk and hand-run SQL would do past the context. The scenarios run as the tests of
/// <see cref="SqliteEvidenceAppendOnlyTests"/> and <see cref="PostgresEvidenceAppendOnlyTests"/>.
/// </summary>
public abstract class EvidenceAppendOnlyScenarios : IDisposable
{
    protected static readonly Guid Jurisdiction = Guid.NewGuid();
    protected static readonly Guid Agency = Guid.NewGuid();
    protected readonly TestTenantProvider Tenant = new(Jurisdiction, Agency);

    /// <summary>The custody key every context here is given: without one, a context refuses to save a custody event.</summary>
    protected readonly TestCustodyKeys Keys = new();

    public void Dispose() => Keys.Dispose();

    private static readonly EvidencePerson Officer = new(Guid.NewGuid(), "Officer Quill", "QL-9");
    private static readonly EvidencePerson Custodian = new(Guid.NewGuid(), "Tech Marsh", "TM-3");
    private static readonly EvidencePerson Detective = new(Guid.NewGuid(), "Det. Vance", null);
    private static readonly DateTime Start = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);

    protected AppDbContext CreateContext() => CreateContext(Tenant, Keys.Ring);

    protected AppDbContext CreateContext(ITenantProvider tenant) => CreateContext(tenant, Keys.Ring);

    /// <summary>A context of this database for <paramref name="tenant"/>, given <paramref name="custodyKeys"/> (none: it saves no custody event).</summary>
    protected abstract AppDbContext CreateContext(ITenantProvider tenant, AuditCustodyKeyRing? custodyKeys);

    /// <summary>Whether this database's triggers refuse bulk and hand-run changes to the chain (PostgreSQL, built by the migrations).</summary>
    protected abstract bool HasTriggers { get; }

    private async Task<EvidenceStorageLocation> LocationAsync(string code, bool temporary = false, Guid? parentId = null)
    {
        await using var db = CreateContext();
        var id = await new CreateEvidenceLocationHandler(db, Tenant).Handle(
            new CreateEvidenceLocationCommand(code, code + " place", EvidenceLocationKind.Shelf, temporary, null, 0, parentId), CancellationToken.None);
        return await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == id);
    }

    private static EvidencePlace Place(EvidenceStorageLocation location) =>
        new(location.Id, $"{location.Code} {location.Name}", location.IsTemporary, location.IsActive);

    /// <summary>An item of class Currency taken in and accepted with a counted amount, saved; returns its id.</summary>
    private async Task<(Guid ItemId, EvidenceStorageLocation Shelf)> TakenInAndAcceptedAsync(string tag = "EV-2026-000001")
    {
        var locker = await LocationAsync("DROP-" + tag[^2..], temporary: true);
        var shelf = await LocationAsync("SHELF-" + tag[^2..]);
        await using var db = CreateContext();
        var property = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "20",
            SerialNumberState = PropertySerialStates.None,
            Description = "Cash in an envelope",
        });
        db.PropertyItems.Add(property);
        var report = await TestReports.SaveIncidentAsync(db, Jurisdiction, Agency);

        var intake = new EvidenceIntake(Jurisdiction, Agency, tag, property.Id, InvolvementOwnerTypes.Incident, report, 1,
            ReportPropertySnapshot.Of(property, Officer.UserId),
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Currency, EvidenceRetentionClasses.Currency, null, null),
            new EvidenceStateRules([], false, false),
            new EvidencePackage(1, "ENVELOPE", "S-1", 1250.5m, null, null),
            "Counted twice");
        var (item, submitted) = EvidenceItem.TakeIn(intake, EvidenceDropOff.IntoLocation(Place(locker)), null, new EvidenceAct(Officer, Start));
        var accepted = item.Accept(Place(shelf), item.Package with { CurrencyAmount = 1250.25m }, sealIntact: true,
            new EvidenceAct(Custodian, Start.AddMinutes(3).AddTicks(12_345)));
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.AddRange(submitted, accepted);
        await db.SaveChangesAsync();
        return (item.Id, shelf);
    }

    private async Task<(EvidenceItem Item, List<EvidenceCustodyEvent> Chain)> ReadAsync(Guid itemId)
    {
        await using var db = CreateContext();
        var item = await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        var chain = await db.EvidenceCustodyEvents.AsNoTracking().Where(e => e.EvidenceItemId == itemId).OrderBy(e => e.Sequence).ToListAsync();
        return (item, chain);
    }

    public async Task An_item_and_its_chain_read_back_as_written_and_replay_to_the_items_columns()
    {
        var (itemId, shelf) = await TakenInAndAcceptedAsync();
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            var checkout = item.CheckOut(Detective, "COURT", new DateOnly(2026, 12, 15), new EvidenceAct(Custodian, Start.AddMinutes(10)));
            db.EvidenceCustodyEvents.Add(checkout);
            await db.SaveChangesAsync();
        }

        var (read, chain) = await ReadAsync(itemId);
        var replay = EvidenceChainReplay.Replay(chain);
        Assert.True(replay.Succeeded, replay.Message);
        Assert.Equal(read.State, replay.State);

        Assert.Equal((EvidenceStatus.InTransit, (decimal?)1250.25m, (DateOnly?)new DateOnly(2026, 12, 15), 3),
            (read.Status, read.CurrencyAmount, read.DueOn, read.LastSequence));
        Assert.Equal(("Cash in an envelope", "EV-2026-000001", "Counted twice"), (read.IntakeCopy.Description, read.TagNumber, read.Notes));
        var accepted = chain[1];
        Assert.Equal(((decimal?)1250.5m, (decimal?)1250.25m, (Guid?)shelf.Id, "Tech Marsh", "TM-3"),
            (accepted.OldCurrencyAmount, accepted.NewCurrencyAmount, accepted.ToLocationId, accepted.RecordedByName, accepted.RecordedByNumber));
        // Recorded to the millisecond: the 1.2345 ms past the minute is kept as 1 ms.
        Assert.Equal(Start.AddMinutes(3).AddMilliseconds(1), accepted.RecordedAtUtc);
        Assert.Equal(DateTimeKind.Utc, accepted.RecordedAtUtc.Kind);
    }

    public async Task The_context_refuses_a_changed_or_deleted_custody_event_and_writes_nothing()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();

        await using (var db = CreateContext())
        {
            var e = await db.EvidenceCustodyEvents.SingleAsync(x => x.EvidenceItemId == itemId && x.Sequence == 2);
            db.Entry(e).Property(nameof(EvidenceCustodyEvent.ToLocationId)).CurrentValue = Guid.NewGuid();
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        await using (var db = CreateContext())
        {
            var e = await db.EvidenceCustodyEvents.SingleAsync(x => x.EvidenceItemId == itemId && x.Sequence == 2);
            db.EvidenceCustodyEvents.Remove(e);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        var (_, chain) = await ReadAsync(itemId);
        Assert.Equal(2, chain.Count);
        Assert.NotNull(chain[1].ToLocationId);
    }

    public async Task The_context_refuses_a_deleted_soft_deleted_or_rewritten_item()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();

        await AssertRefusedAsync(db => db.EvidenceItems.Remove(db.EvidenceItems.Local.Single()));
        await AssertRefusedAsync(db => db.Entry(db.EvidenceItems.Local.Single()).Property(nameof(EvidenceItem.IsDeleted)).CurrentValue = true);
        await AssertRefusedAsync(db => db.Entry(db.EvidenceItems.Local.Single()).Property(nameof(EvidenceItem.TagNumber)).CurrentValue = "EV-2026-999999");
        await AssertRefusedAsync(db => db.Entry(db.EvidenceItems.Local.Single()).Property(nameof(EvidenceItem.OwnerId)).CurrentValue = Guid.NewGuid());
        await AssertRefusedAsync(db =>
        {
            var copy = db.Entry(db.EvidenceItems.Local.Single()).Reference(i => i.IntakeCopy).TargetEntry!;
            copy.Property(nameof(ReportPropertySnapshot.Description)).CurrentValue = "Edited later";
        });

        // Not even beside an event that moves the item's state: what it is stays fixed.
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            var shelf = await LocationAsync("SHELF-FIX");
            db.EvidenceCustodyEvents.Add(item.Move(Place(shelf), new EvidenceAct(Custodian, Start.AddMinutes(40))));
            db.Entry(item).Property(nameof(EvidenceItem.TagNumber)).CurrentValue = "EV-2026-999998";
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("fixed when it is taken in", refusal.Message);
        }

        var (read, _) = await ReadAsync(itemId);
        Assert.Equal(("EV-2026-000001", false, "Cash in an envelope"), (read.TagNumber, read.IsDeleted, read.IntakeCopy.Description));

        // Its state columns move with an event, and its notes change on their own.
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            item.UpdateNotes("Recounted by the sergeant");
            await db.SaveChangesAsync();
        }
        Assert.Equal("Recounted by the sergeant", (await ReadAsync(itemId)).Item.Notes);

        async Task AssertRefusedAsync(Action<AppDbContext> change)
        {
            await using var db = CreateContext();
            await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            change(db);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }

    public async Task Two_acts_on_one_item_at_once_conflict_and_leave_no_gap_or_duplicate_in_the_sequence()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        var shelfB = await LocationAsync("SHELF-B");
        var shelfC = await LocationAsync("SHELF-C");

        await using (var first = CreateContext())
        await using (var second = CreateContext())
        {
            var a = await first.EvidenceItems.SingleAsync(i => i.Id == itemId);
            var b = await second.EvidenceItems.SingleAsync(i => i.Id == itemId);
            first.EvidenceCustodyEvents.Add(a.Move(Place(shelfB), new EvidenceAct(Custodian, Start.AddMinutes(20))));
            await first.SaveChangesAsync();

            // The second act was built on the same state: its item row's version is stale and its event takes a sequence number
            // already taken (D9). EF writes the event first, so the unique index answers, and the context turns it into the same
            // conflict as a stale version (AppDbContext.IsCustodySequenceRace).
            second.EvidenceCustodyEvents.Add(b.Move(Place(shelfC), new EvidenceAct(Custodian, Start.AddMinutes(20))));
            var conflict = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
            Assert.IsType<DbUpdateException>(conflict.InnerException);
        }
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal([1, 2, 3], chain.Select(e => e.Sequence));
        Assert.Equal(shelfB.Id, read.LocationId);

        // Nor can an event be saved without its item's state moving with it, or the state move without an event (D25).
        await using (var third = CreateContext())
        {
            var c = await third.EvidenceItems.SingleAsync(i => i.Id == itemId);
            var alone = c.Move(Place(shelfC), new EvidenceAct(Custodian, Start.AddMinutes(21)));
            third.Entry(c).State = EntityState.Unchanged;
            third.EvidenceCustodyEvents.Add(alone);
            await Assert.ThrowsAsync<InvalidOperationException>(() => third.SaveChangesAsync());
        }
        await using (var fourth = CreateContext())
        {
            var d = await fourth.EvidenceItems.SingleAsync(i => i.Id == itemId);
            fourth.Entry(d).Property(nameof(EvidenceItem.LocationId)).CurrentValue = shelfC.Id;
            await Assert.ThrowsAsync<InvalidOperationException>(() => fourth.SaveChangesAsync());
        }
        await using (var fifth = CreateContext())
        {
            var e = await fifth.EvidenceItems.SingleAsync(i => i.Id == itemId);
            e.Move(Place(shelfC), new EvidenceAct(Custodian, Start.AddMinutes(21)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => fifth.SaveChangesAsync());
        }
        await using (var sixth = CreateContext())
        {
            // Nor by winding the sequence back with it, which would leave the next act's number taken.
            var f = await sixth.EvidenceItems.SingleAsync(i => i.Id == itemId);
            sixth.Entry(f).Property(nameof(EvidenceItem.LastSequence)).CurrentValue = 1;
            sixth.Entry(f).Property(nameof(EvidenceItem.LocationId)).CurrentValue = shelfC.Id;
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => sixth.SaveChangesAsync());
            Assert.Contains("never goes back", refusal.Message);
        }
        var (after, unchanged) = await ReadAsync(itemId);
        Assert.Equal([1, 2, 3], unchanged.Select(x => x.Sequence));
        Assert.Equal(shelfB.Id, after.LocationId);
    }

    public async Task A_location_holding_an_item_is_neither_moved_nor_deactivated_until_the_item_leaves_it()
    {
        var room = await LocationAsync("ROOM");
        var shelf = await LocationAsync("SHELF", parentId: room.Id);
        var other = await LocationAsync("OTHER");
        var (itemId, accepted) = await TakenInAndAcceptedAsync();
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.Move(Place(shelf), new EvidenceAct(Custodian, Start.AddMinutes(30))));
            await db.SaveChangesAsync();
        }

        foreach (var location in new[] { room, shelf })
        {
            await using var db = CreateContext();
            var version = (await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == location.Id)).Version;
            var move = await Assert.ThrowsAsync<DomainException>(() => new MoveEvidenceLocationHandler(db, Tenant)
                .Handle(new MoveEvidenceLocationCommand(location.Id, other.Id, version), CancellationToken.None));
            Assert.Equal(EvidenceStorageLocation.HoldsItemsCode, move.Code);
        }
        await using (var db = CreateContext())
        {
            var refusal = await Assert.ThrowsAsync<DomainException>(() => new DeactivateEvidenceLocationHandler(db, Tenant)
                .Handle(new DeactivateEvidenceLocationCommand(shelf.Id), CancellationToken.None));
            Assert.Equal(EvidenceStorageLocation.HoldsItemsCode, refusal.Code);
        }

        // On its way to someone from the shelf, it is in no location, but a withdrawn hand-off puts it back there: the shelf stays.
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.CheckOut(Detective, "COURT", new DateOnly(2026, 12, 15), new EvidenceAct(Custodian, Start.AddMinutes(31))));
            await db.SaveChangesAsync();
        }
        await using (var db = CreateContext())
        {
            var refusal = await Assert.ThrowsAsync<DomainException>(() => new DeactivateEvidenceLocationHandler(db, Tenant)
                .Handle(new DeactivateEvidenceLocationCommand(shelf.Id), CancellationToken.None));
            Assert.Equal(EvidenceStorageLocation.HoldsItemsCode, refusal.Code);
        }
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            var handOff = await db.EvidenceCustodyEvents.SingleAsync(e => e.Id == item.PendingHandOffEventId);
            db.EvidenceCustodyEvents.Add(item.Withdraw(handOff, new EvidenceAct(Custodian, Start.AddMinutes(32))));
            await db.SaveChangesAsync();
        }

        // Checked out, it is in no location: the shelf, and the shelf it was accepted into, may go.
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.CheckOut(Custodian, "COURT", new DateOnly(2026, 12, 15), new EvidenceAct(Custodian, Start.AddMinutes(33))));
            await db.SaveChangesAsync();
        }
        await using (var db = CreateContext())
            await new DeactivateEvidenceLocationHandler(db, Tenant).Handle(new DeactivateEvidenceLocationCommand(shelf.Id), CancellationToken.None);
        await using (var db = CreateContext())
            await new DeactivateEvidenceLocationHandler(db, Tenant).Handle(new DeactivateEvidenceLocationCommand(accepted.Id), CancellationToken.None);
    }

    public async Task Another_agency_sees_neither_the_item_nor_its_chain()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        await using (var own = CreateContext(new SignedIn(Jurisdiction, Agency)))
        {
            Assert.True(await own.EvidenceItems.AnyAsync(i => i.Id == itemId));
            Assert.True(await own.EvidenceCustodyEvents.AnyAsync(e => e.EvidenceItemId == itemId));
        }
        await using var db = CreateContext(new SignedIn(Jurisdiction, Guid.NewGuid()));
        Assert.False(await db.EvidenceItems.AnyAsync(i => i.Id == itemId));
        Assert.False(await db.EvidenceCustodyEvents.AnyAsync(e => e.EvidenceItemId == itemId));
    }

    public async Task Each_change_row_names_the_tag_and_kind_and_holds_no_name_or_typed_text()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        // An outside party's person and reference, a late entry's reason, a missing report's reason and the notes.
        await using (var acts = CreateContext())
        {
            var item = await acts.EvidenceItems.SingleAsync(i => i.Id == itemId);
            acts.EvidenceCustodyEvents.Add(item.CheckOut(new EvidenceOutsideParty("DPS-LAB", "Analyst Rowe", "AR-55"), "LAB",
                new DateOnly(2026, 12, 20), "LABREF-77", new EvidenceAct(Custodian, Start.AddHours(1), Start.AddMinutes(10), "Paper log typed up later")));
            acts.EvidenceCustodyEvents.Add(item.ReportMissing(new EvidenceAct(Custodian, Start.AddHours(1), Reason: "Behind the cabinet")));
            item.UpdateNotes("Smells of smoke");
            await acts.SaveChangesAsync();
        }

        await using var db = CreateContext();
        var rows = await db.AuditLogReadModels.AsNoTracking().Where(r => r.AggregateId == itemId).OrderBy(r => r.AggregateVersion).ToListAsync();

        Assert.Equal(["TakenIn", "Submitted", "Accepted", "CheckedOut", "ReportedMissing", "NotesUpdated"], rows.Select(r => r.ActionType));
        Assert.All(rows, r =>
        {
            Assert.Equal(("EvidenceItem", (Guid?)Agency), (r.RecordType, r.AgencyId));
            Assert.Contains("EV-2026-000001", r.Message);
            // The ids and timestamps around them are blanked first, so a fragment with a digit never matches one at random.
            string[] typed = ["Quill", "QL-9", "Marsh", "TM-3", "Counted twice", "envelope", "S-1", "place", "Rowe", "AR-55", "LABREF-77",
                "Paper log", "cabinet", "smoke"];
            IdentifierLeakAssert.NotInText(r.Message ?? "", typed);
            // The item's own notes and who holds it are among its old and new values, for who may open it; what was typed on an act, and a person's number, are not.
            IdentifierLeakAssert.NotInText(AuditLogValues.WithoutValues(r.Payload ?? ""), typed);
            IdentifierLeakAssert.NotInText(r.Payload ?? "", ["QL-9", "TM-3", "AR-55", "LABREF-77", "Paper log", "cabinet"]);
        });
    }

    public async Task Generated_tags_skip_a_number_already_used_and_a_used_pre_printed_tag_is_refused()
    {
        await TakenInAndAcceptedAsync("EV-2026-000001");
        var chicago = new FixedZone(TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"));
        var now = new DateTime(2026, 12, 9, 18, 0, 0, DateTimeKind.Utc);

        await using (var db = CreateContext())
        {
            // The pre-printed bag took the first number this year's counter would give.
            Assert.Equal("EV-2026-000002", await EvidenceTagNumbers.NextGeneratedAsync(db, Tenant, chicago, null, now, CancellationToken.None));
            Assert.Equal("EV-2026-000003", await EvidenceTagNumbers.NextGeneratedAsync(db, Tenant, chicago, " EV-yyyy-xxxxxx ", now, CancellationToken.None));
            Assert.Equal("B-20261209-04", await EvidenceTagNumbers.NextGeneratedAsync(db, Tenant, chicago, "B-yyyymmdd-xx", now, CancellationToken.None));
        }
        await using (var db = CreateContext())
        {
            // A 30-character format whose run of two digits this year's numbers have outgrown: tag 100 would be 31 characters.
            var counter = await db.AgencySequenceCounters.SingleAsync(c => c.AgencyId == Agency && c.CounterKey == EvidenceTagNumbers.SequenceKey);
            counter.EnsureAtLeast(99);
            await db.SaveChangesAsync();
            var full = await Assert.ThrowsAsync<DomainException>(() =>
                EvidenceTagNumbers.NextGeneratedAsync(db, Tenant, chicago, "ABCDEFGHIJKLMNOPQRSTUV-yyyy-xx", now, CancellationToken.None));
            Assert.Equal("evidence.tag-format-full", full.Code);
        }
        await using (var db = CreateContext())
        {
            Assert.Equal("EV-77", await EvidenceTagNumbers.CheckPrePrintedAsync(db, Agency, " ev-77 ", CancellationToken.None));
            Assert.Equal("evidence.tag-used", (await Assert.ThrowsAsync<DomainException>(() =>
                EvidenceTagNumbers.CheckPrePrintedAsync(db, Agency, "ev-2026-000001", CancellationToken.None))).Code);
            Assert.Equal("evidence.tag", (await Assert.ThrowsAsync<DomainException>(() =>
                EvidenceTagNumbers.CheckPrePrintedAsync(db, Agency, "LOC:SHELF", CancellationToken.None))).Code);
        }
    }

    public async Task The_tag_and_the_active_item_are_unique_in_the_agency()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync("EV-2026-000011");
        var (read, _) = await ReadAsync(itemId);
        var locker = await LocationAsync("DROP-X", temporary: true);

        // A second active item of the same property item (D1), then another item with the same tag (D3).
        await AssertRefusedAsync(read.PropertyItemId, "EV-2026-000012", "IX_EvidenceItems_AgencyId_PropertyItemId_Active");
        Guid otherProperty;
        await using (var db = CreateContext())
        {
            var property = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
            {
                PropertyDescriptionCode = "20",
                SerialNumberState = PropertySerialStates.None,
            });
            db.PropertyItems.Add(property);
            await db.SaveChangesAsync();
            otherProperty = property.Id;
        }
        await AssertRefusedAsync(otherProperty, "EV-2026-000011", "IX_EvidenceItems_AgencyId_TagNumber");

        async Task AssertRefusedAsync(Guid propertyItemId, string tag, string index)
        {
            await using var db = CreateContext();
            var second = EvidenceItem.TakeIn(new EvidenceIntake(Jurisdiction, Agency, tag, propertyItemId, InvolvementOwnerTypes.Incident,
                    await TestReports.SaveIncidentAsync(db, Jurisdiction, Agency), 1, read.IntakeCopy, read.Classification, new EvidenceStateRules([], false, false), read.Package, null),
                EvidenceDropOff.IntoLocation(Place(locker)), null, new EvidenceAct(Officer, Start));
            db.EvidenceItems.Add(second.Item);
            db.EvidenceCustodyEvents.Add(second.Submitted);
            var refusal = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.True(ViolatesIndex(refusal, index), $"Expected {index} to refuse it: {refusal.InnerException?.Message}");
        }
    }

    public async Task Each_event_is_saved_with_its_keyed_digest_and_recomputes_to_it_when_read_back()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        await using (var db = CreateContext())
        {
            // An outside party's person and reference, a due date, a late entry's reason: every kind of column, read back.
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.CheckOut(new EvidenceOutsideParty("DPS-LAB", "Analyst Rowe", "AR-55"), "LAB",
                new DateOnly(2026, 12, 20), "LABREF-77", new EvidenceAct(Custodian, Start.AddHours(1), Start.AddMinutes(10), "Paper log typed up later")));
            await db.SaveChangesAsync();
        }

        var key = await Keys.Ring.CurrentAsync();
        var rows = await CustodyRowsAsync(itemId);
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal(3, chain.Count);
        Assert.Equal(chain.Select(e => e.Id).Order(), rows.Keys.Order());
        foreach (var e in chain)
        {
            var stamp = CustodyDigest.Read(rows[e.Id].Payload);
            Assert.NotNull(stamp);
            Assert.Matches("^[0-9a-f]{64}$", stamp.Digest);
            Assert.Equal((key.Id, CustodyDigest.CurrentVersion), (stamp.KeyId, stamp.Version));
            Assert.Equal(CustodyDigestCheck.Matches, await CustodyDigest.CheckAsync(Keys.Ring, e, read, rows[e.Id]));
        }

        // Another event's row is not this event's, and a row with no digest vouches for nothing.
        Assert.Equal(CustodyDigestCheck.Differs, await CustodyDigest.CheckAsync(Keys.Ring, chain[1], read, rows[chain[2].Id]));
        var bare = rows[chain[1].Id];
        bare.ScrubPayload(payload => RemoveStamp(payload));
        Assert.Equal(CustodyDigestCheck.Differs, await CustodyDigest.CheckAsync(Keys.Ring, chain[1], read, bare));

        // A version this build does not know (a newer image's row, after a rollback) is said to be that; none below 1 exists.
        var newer = rows[chain[2].Id];
        var stamped = CustodyDigest.Read(newer.Payload)!;
        newer.ScrubPayload(payload => CustodyDigest.WithStamp(payload, stamped with { Version = CustodyDigest.CurrentVersion + 1 }));
        Assert.Equal(CustodyDigestCheck.KeyOrFormUnknown, await CustodyDigest.CheckAsync(Keys.Ring, chain[2], read, newer));
        newer.ScrubPayload(payload => CustodyDigest.WithStamp(payload, stamped with { Version = 0 }));
        Assert.Equal(CustodyDigestCheck.Differs, await CustodyDigest.CheckAsync(Keys.Ring, chain[2], read, newer));

        // An event digested before the review day, the method of destruction, the attestations or a return's recipient were columns is
        // checked under its own version, and one of them set on it since, which that version does not cover, is no less a change.
        var (review, method, attested) = ((nameof(EvidenceCustodyEvent.ReviewOn), (object)new DateOnly(2027, 1, 4)), (nameof(EvidenceCustodyEvent.DestructionMethodCode), (object)"Shredding"),
            (nameof(EvidenceCustodyEvent.Attestations), (object)nameof(EvidenceAttestation.SoldToLicensedDealer)));
        var returned = new[]
        {
            (nameof(EvidenceCustodyEvent.RecipientName), (object)"Brooks, Hannah"), (nameof(EvidenceCustodyEvent.ReceivedByName), (object)"Theo Brooks"),
            (nameof(EvidenceCustodyEvent.IdentificationSeen), (object)EvidenceIdentification.Passport),
        };
        foreach (var (version, uncovered) in new (int, (string, object)[])[] { (1, [review, method, attested, .. returned]), (2, [attested, .. returned]), (3, returned) })
        {
            newer.ScrubPayload(payload => CustodyDigest.WithStamp(payload, new CustodyDigestStamp(key.Mac(CustodyDigest.Canonical(chain[2], read, version)), key.Id, version)));
            Assert.Equal(CustodyDigestCheck.Matches, await CustodyDigest.CheckAsync(Keys.Ring, chain[2], read, newer));
            foreach (var (column, value) in uncovered)
            {
                var set = typeof(EvidenceCustodyEvent).GetProperty(column)!;
                set.SetValue(chain[2], value);
                Assert.Equal(CustodyDigestCheck.Differs, await CustodyDigest.CheckAsync(Keys.Ring, chain[2], read, newer));
                set.SetValue(chain[2], null);
            }
        }
    }

    public async Task A_weight_and_a_barrel_length_read_back_to_the_digests_made_from_them()
    {
        // A drug weight is kept at scale 3 and a firearm's barrel length at scale 1: each digest was made from the value as
        // written (12.5, 4.5) and is checked against what this database reads back (12.500 or 12.5; 4.5).
        var drugs = await TakenInAndAcceptedAsync("EV-2026-000021",
            new PropertyItemDetails { PropertyDescriptionCode = "10", SerialNumberState = PropertySerialStates.None },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Drugs, EvidenceRetentionClasses.Drugs, null, null),
            new EvidencePackage(1, "BAG", "S-1", null, 12.5m, "g"));
        var firearm = await TakenInAndAcceptedAsync("EV-2026-000022",
            new PropertyItemDetails { PropertyDescriptionCode = "13", SerialNumberState = PropertySerialStates.None, GunTypeCode = "P", BarrelLength = 4.5m },
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Firearm, EvidenceRetentionClasses.Firearm, null, null),
            new EvidencePackage(1, "BOX", "S-2", null, null, null));

        foreach (var itemId in new[] { drugs, firearm })
        {
            var rows = await CustodyRowsAsync(itemId);
            var (read, chain) = await ReadAsync(itemId);
            Assert.Equal(2, chain.Count);
            foreach (var e in chain)
                Assert.Equal(CustodyDigestCheck.Matches, await CustodyDigest.CheckAsync(Keys.Ring, e, read, rows[e.Id]));
        }
        var (_, weighed) = await ReadAsync(drugs);
        Assert.Equal(((decimal?)12.5m, (decimal?)12.5m, "g"), (weighed[0].NewGrossWeight, weighed[1].NewGrossWeight, weighed[1].NewWeightUnit));
        Assert.Equal(4.5m, (await ReadAsync(firearm)).Item.IntakeCopy.BarrelLength);
    }

    /// <summary>An item of the given property, class and values, taken into a drop locker and accepted onto a shelf; its id.</summary>
    private async Task<Guid> TakenInAndAcceptedAsync(string tag, PropertyItemDetails details, EvidenceClassification classification, EvidencePackage package)
    {
        var locker = await LocationAsync("DROP-" + tag[^2..], temporary: true);
        var shelf = await LocationAsync("SHELF-" + tag[^2..]);
        await using var db = CreateContext();
        var property = new PropertyItem(Jurisdiction, Agency, details);
        db.PropertyItems.Add(property);
        var report = await TestReports.SaveIncidentAsync(db, Jurisdiction, Agency);

        var intake = new EvidenceIntake(Jurisdiction, Agency, tag, property.Id, InvolvementOwnerTypes.Incident, report, 1,
            ReportPropertySnapshot.Of(property, Officer.UserId), classification, new EvidenceStateRules([], false, false), package, null);
        var (item, submitted) = EvidenceItem.TakeIn(intake, EvidenceDropOff.IntoLocation(Place(locker)), null, new EvidenceAct(Officer, Start));
        var accepted = item.Accept(Place(shelf), item.Package, sealIntact: true, new EvidenceAct(Custodian, Start.AddMinutes(3)));
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.AddRange(submitted, accepted);
        await db.SaveChangesAsync();
        return item.Id;
    }

    public async Task A_changed_column_of_an_event_or_of_what_its_submission_covers_no_longer_matches_its_digest()
    {
        var (itemId, shelf) = await TakenInAndAcceptedAsync();
        var rows = await CustodyRowsAsync(itemId);

        // Each change as read, never saved, in a context of its own: the event's columns, ids and sequence included.
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.NewCurrencyAmount)).CurrentValue = 1250.26m);
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.RecordedByName)).CurrentValue = "Tech Marsh Jr");
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.ToLocationPath)).CurrentValue = "SHELF-01 Elsewhere");
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.SealIntact)).CurrentValue = false);
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.OccurredAtUtc)).CurrentValue = e.OccurredAtUtc.AddMilliseconds(1));
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.Sequence)).CurrentValue = 3);
        await AssertAsync(CustodyDigestCheck.Differs, 1, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.NewRetentionClass)).CurrentValue = EvidenceRetentionClasses.General);

        // What the submission covers of the item: its report, tag and intake copy.
        await AssertAsync(CustodyDigestCheck.Differs, 1, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.OwnerId)).CurrentValue = Guid.NewGuid());
        await AssertAsync(CustodyDigestCheck.Differs, 1, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.TagNumber)).CurrentValue = "EV-2026-999999");
        await AssertAsync(CustodyDigestCheck.Differs, 1, (db, item, _) =>
            db.Entry(item).Reference(i => i.IntakeCopy).TargetEntry!.Property(nameof(ReportPropertySnapshot.Description)).CurrentValue = "Edited later");
        // Its tenant and owning unit, which decide who may see it: the submission covers them, and an event whose tenant is not
        // its item's fails whatever it covers.
        await AssertAsync(CustodyDigestCheck.Differs, 1, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.OwningUnitId)).CurrentValue = Guid.NewGuid());
        await AssertAsync(CustodyDigestCheck.Differs, 1, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.AgencyId)).CurrentValue = Guid.NewGuid());
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.AgencyId)).CurrentValue = Guid.NewGuid());
        await AssertAsync(CustodyDigestCheck.Differs, 2, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.JurisdictionId)).CurrentValue = Guid.NewGuid());
        // The acceptance does not cover the item, and the item's state is checked by its replay, not by a digest.
        await AssertAsync(CustodyDigestCheck.Matches, 2, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.OwnerId)).CurrentValue = Guid.NewGuid());
        await AssertAsync(CustodyDigestCheck.Matches, 1, (db, item, _) => db.Entry(item).Property(nameof(EvidenceItem.LocationId)).CurrentValue = null);
        // An amount is compared at its column's scale: the same value written another way is the same.
        await AssertAsync(CustodyDigestCheck.Matches, 2, (db, _, e) => db.Entry(e).Property(nameof(EvidenceCustodyEvent.NewCurrencyAmount)).CurrentValue = 1250.250m);

        async Task AssertAsync(CustodyDigestCheck expected, int sequence, Action<AppDbContext, EvidenceItem, EvidenceCustodyEvent> change)
        {
            await using var db = CreateContext();
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            var e = await db.EvidenceCustodyEvents.SingleAsync(x => x.EvidenceItemId == itemId && x.Sequence == sequence);
            Assert.Equal(CustodyDigestCheck.Matches, await CustodyDigest.CheckAsync(Keys.Ring, e, item, rows[e.Id]));
            change(db, item, e);
            Assert.Equal(expected, await CustodyDigest.CheckAsync(Keys.Ring, e, item, rows[e.Id]));
        }
    }

    public async Task Bulk_sql_that_rewrites_an_event_is_refused_by_the_triggers_and_otherwise_breaks_its_digest()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        var rows = await CustodyRowsAsync(itemId);

        // ExecuteUpdate never passes the context's guard. Where no trigger stops it (SQLite), the event no longer matches the
        // digest its change row carries.
        await using (var db = CreateContext())
        {
            Task Rewrite() => db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == itemId && e.Sequence == 2)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.NewSealNumber, "S-2"));
            if (HasTriggers)
                AssertRefusedByTrigger(await Assert.ThrowsAsync<PostgresException>(Rewrite), "EvidenceCustodyEvents");
            else
                await Rewrite();
        }
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal(HasTriggers ? "S-1" : "S-2", chain[1].NewSealNumber);
        Assert.Equal(HasTriggers ? CustodyDigestCheck.Matches : CustodyDigestCheck.Differs,
            await CustodyDigest.CheckAsync(Keys.Ring, chain[1], read, rows[chain[1].Id]));

        // An item's columns are not refused by a trigger (its state moves), so bulk SQL can point it at another report: its
        // submission no longer matches. A class changed with no event leaves every digest matching (what a reclassification
        // changes is on the events), but the item no longer replays from its chain.
        await using (var db = CreateContext())
            await db.EvidenceItems.Where(i => i.Id == itemId).ExecuteUpdateAsync(set => set
                .SetProperty(i => i.OwnerId, Guid.NewGuid())
                .SetProperty(i => i.RetentionClass, EvidenceRetentionClasses.General));
        (read, chain) = await ReadAsync(itemId);
        Assert.Equal(CustodyDigestCheck.Differs, await CustodyDigest.CheckAsync(Keys.Ring, chain[0], read, rows[chain[0].Id]));
        Assert.Equal(HasTriggers ? CustodyDigestCheck.Matches : CustodyDigestCheck.Differs,
            await CustodyDigest.CheckAsync(Keys.Ring, chain[1], read, rows[chain[1].Id]));
        var replay = EvidenceChainReplay.Replay(chain);
        Assert.True(replay.Succeeded, replay.Message);
        Assert.Equal((EvidenceRetentionClasses.Currency, EvidenceRetentionClasses.General),
            (replay.State!.Classification.RetentionClass, read.State.Classification.RetentionClass));
    }

    public async Task An_event_whose_key_cannot_be_read_could_not_be_checked_and_later_events_take_the_new_key()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        var other = await LocationAsync("SHELF-NEW");
        var lost = (await Keys.Ring.CurrentAsync()).Id;

        // The next process cannot read the key its Data Protection keys protected: it makes a new one for what it saves.
        Keys.LoseDataProtectionKeys();
        await using (var db = CreateContext())
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.Move(Place(other), new EvidenceAct(Custodian, Start.AddMinutes(40))));
            await db.SaveChangesAsync();
        }

        var current = (await Keys.Ring.CurrentAsync()).Id;
        Assert.NotEqual(lost, current);
        var rows = await CustodyRowsAsync(itemId);
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal([lost, lost, current], chain.Select(e => CustodyDigest.Read(rows[e.Id].Payload)!.KeyId));
        var checks = new List<CustodyDigestCheck>();
        foreach (var e in chain)
            checks.Add(await CustodyDigest.CheckAsync(Keys.Ring, e, read, rows[e.Id]));
        Assert.Equal([CustodyDigestCheck.CouldNotBeChecked, CustodyDigestCheck.CouldNotBeChecked, CustodyDigestCheck.Matches], checks);

        // A key id no key of the installation has: said to be that, never verified.
        var row = rows[chain[2].Id];
        var stamp = CustodyDigest.Read(row.Payload)!;
        row.ScrubPayload(payload => CustodyDigest.WithStamp(payload, stamp with { KeyId = Guid.NewGuid() }));
        Assert.Equal(CustodyDigestCheck.KeyOrFormUnknown, await CustodyDigest.CheckAsync(Keys.Ring, chain[2], read, row));
    }

    public async Task A_context_without_the_custody_key_saves_no_custody_event()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        var other = await LocationAsync("SHELF-NOKEY");
        await using (var db = CreateContext(Tenant, custodyKeys: null))
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.Move(Place(other), new EvidenceAct(Custodian, Start.AddMinutes(40))));
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("keyed digest", refusal.Message);
        }
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal((2, 2), (chain.Count, read.LastSequence));
        Assert.Equal(2, (await CustodyRowsAsync(itemId)).Count);
    }

    public async Task A_custody_event_saved_with_no_change_row_is_refused()
    {
        var (itemId, _) = await TakenInAndAcceptedAsync();
        var other = await LocationAsync("SHELF-NOROW");
        await using (var db = CreateContext())
        {
            // As an act that recorded its event but raised no domain event would leave it: no change row, so no digest.
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
            db.EvidenceCustodyEvents.Add(item.Move(Place(other), new EvidenceAct(Custodian, Start.AddMinutes(40))));
            item.ClearDomainEvents();
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            Assert.Contains("change row and keyed digest", refusal.Message);
        }
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal((2, 2), (chain.Count, read.LastSequence));
    }

    /// <summary>PostgreSQL only (<see cref="HasTriggers"/>): the triggers of the migration <c>AddEvidenceAppendOnlyTriggers</c>.</summary>
    public async Task The_triggers_refuse_changing_deleting_or_truncating_the_chain_and_deleting_or_truncating_an_item()
    {
        Assert.True(HasTriggers);
        var (itemId, _) = await TakenInAndAcceptedAsync();

        (string Sql, string Table)[] refused =
        [
            ("UPDATE \"EvidenceCustodyEvents\" SET \"Reason\" = 'Edited by hand'", "EvidenceCustodyEvents"),
            ("DELETE FROM \"EvidenceCustodyEvents\" WHERE \"Sequence\" = 2", "EvidenceCustodyEvents"),
            // With the table that references it: PostgreSQL truncates it alone for nobody.
            ("TRUNCATE \"EvidenceCustodyEvents\", \"EvidenceDispositionOutcomes\"", "Evidence"),
            ("DELETE FROM \"EvidenceItems\"", "EvidenceItems"),
            ("TRUNCATE \"EvidenceItems\", \"EvidenceCustodyEvents\", \"EvidenceInventoryLines\", \"EvidenceHolds\", \"EvidenceHoldReleases\", "
             + "\"EvidenceDispositionItems\", \"EvidenceSignOffs\", \"EvidenceDispositionDecisions\", \"EvidenceDispositionOutcomes\"", "Evidence"),
            ("TRUNCATE \"EvidenceItems\" CASCADE", "Evidence"),
            // A table the items reference, truncated with everything that references it.
            ("TRUNCATE \"EvidenceStorageLocations\" CASCADE", "Evidence"),
        ];
        foreach (var (sql, table) in refused)
        {
            await using var db = CreateContext();
            AssertRefusedByTrigger(await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql)), table);
        }

        // EF's bulk methods never pass the context's guard: the triggers refuse them as well.
        await using (var db = CreateContext())
        {
            AssertRefusedByTrigger(await Assert.ThrowsAsync<PostgresException>(() => db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == itemId).ExecuteDeleteAsync()), "EvidenceCustodyEvents");
            AssertRefusedByTrigger(await Assert.ThrowsAsync<PostgresException>(() => db.EvidenceItems.Where(i => i.Id == itemId).ExecuteDeleteAsync()), "EvidenceItems");
        }

        // Nothing was removed, and the item's state still moves as its events record (no UPDATE trigger on items).
        var (read, chain) = await ReadAsync(itemId);
        Assert.Equal([1, 2], chain.Select(e => e.Sequence));
        Assert.Null(chain[1].Reason);
        Assert.Equal(EvidenceStatus.InStorage, read.Status);
    }

    private static void AssertRefusedByTrigger(PostgresException refusal, string table)
    {
        Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, refusal.SqlState);
        Assert.Contains("roadmap 1.11, D6", refusal.MessageText);
        Assert.Contains(table, refusal.MessageText);
    }

    /// <summary>Each custody change row of <paramref name="itemId"/>, by the event it names.</summary>
    private async Task<Dictionary<Guid, Modules.Records.Application.ReadModels.AuditLogReadModel>> CustodyRowsAsync(Guid itemId)
    {
        await using var db = CreateContext();
        var rows = await db.AuditLogReadModels.AsNoTracking().Where(r => r.AggregateId == itemId).ToListAsync();
        return rows.Where(r => EventIdOf(r.Payload) is not null).ToDictionary(r => EventIdOf(r.Payload)!.Value);

        static Guid? EventIdOf(string payload)
        {
            using var json = System.Text.Json.JsonDocument.Parse(payload);
            return json.RootElement.TryGetProperty("CustodyEventId", out var id) ? id.GetGuid() : null;
        }
    }

    private static string RemoveStamp(string payload)
    {
        var properties = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(payload)!;
        properties.Remove(CustodyDigest.DigestProperty);
        properties.Remove(CustodyDigest.KeyIdProperty);
        properties.Remove(CustodyDigest.VersionProperty);
        return properties.ToJsonString();
    }

    /// <summary>Which unique index refused a save: PostgreSQL names it; SQLite names its columns.</summary>
    private static bool ViolatesIndex(DbUpdateException refusal, string index) => refusal.InnerException switch
    {
        Npgsql.PostgresException pg => pg.ConstraintName == index,
        SqliteException lite => index switch
        {
            "IX_EvidenceItems_AgencyId_TagNumber" => lite.Message.Contains("EvidenceItems.AgencyId, EvidenceItems.TagNumber"),
            "IX_EvidenceItems_AgencyId_PropertyItemId_Active" => lite.Message.Contains("EvidenceItems.AgencyId, EvidenceItems.PropertyItemId"),
            _ => false,
        },
        _ => false,
    };

    /// <summary>A signed-in user of <paramref name="agency"/>: the agency filter applies only to a save or read with one.</summary>
    private sealed class SignedIn(Guid jurisdiction, Guid agency) : ITenantProvider
    {
        private readonly Guid _user = Guid.NewGuid();
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetAgencyId() => agency;
        public Guid GetUserId() => _user;
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }

    private sealed class FixedZone(TimeZoneInfo zone) : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => zone;
    }
}

public sealed class SqliteEvidenceAppendOnlyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Scenarios _scenarios;

    public SqliteEvidenceAppendOnlyTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _scenarios = new Scenarios(new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options);
        using var context = _scenarios.Context();
        context.Database.EnsureCreated();
    }

    [Fact] public Task An_item_and_its_chain_read_back_as_written_and_replay_to_the_items_columns() => _scenarios.An_item_and_its_chain_read_back_as_written_and_replay_to_the_items_columns();
    [Fact] public Task The_context_refuses_a_changed_or_deleted_custody_event_and_writes_nothing() => _scenarios.The_context_refuses_a_changed_or_deleted_custody_event_and_writes_nothing();
    [Fact] public Task The_context_refuses_a_deleted_soft_deleted_or_rewritten_item() => _scenarios.The_context_refuses_a_deleted_soft_deleted_or_rewritten_item();
    [Fact] public Task Two_acts_on_one_item_at_once_conflict_and_leave_no_gap_or_duplicate_in_the_sequence() => _scenarios.Two_acts_on_one_item_at_once_conflict_and_leave_no_gap_or_duplicate_in_the_sequence();
    [Fact] public Task A_location_holding_an_item_is_neither_moved_nor_deactivated_until_the_item_leaves_it() => _scenarios.A_location_holding_an_item_is_neither_moved_nor_deactivated_until_the_item_leaves_it();
    [Fact] public Task Another_agency_sees_neither_the_item_nor_its_chain() => _scenarios.Another_agency_sees_neither_the_item_nor_its_chain();
    [Fact] public Task Each_change_row_names_the_tag_and_kind_and_holds_no_name_or_typed_text() => _scenarios.Each_change_row_names_the_tag_and_kind_and_holds_no_name_or_typed_text();
    [Fact] public Task Generated_tags_skip_a_number_already_used_and_a_used_pre_printed_tag_is_refused() => _scenarios.Generated_tags_skip_a_number_already_used_and_a_used_pre_printed_tag_is_refused();
    [Fact] public Task The_tag_and_the_active_item_are_unique_in_the_agency() => _scenarios.The_tag_and_the_active_item_are_unique_in_the_agency();
    [Fact] public Task Each_event_is_saved_with_its_keyed_digest_and_recomputes_to_it_when_read_back() => _scenarios.Each_event_is_saved_with_its_keyed_digest_and_recomputes_to_it_when_read_back();
    [Fact] public Task A_changed_column_of_an_event_or_of_what_its_submission_covers_no_longer_matches_its_digest() => _scenarios.A_changed_column_of_an_event_or_of_what_its_submission_covers_no_longer_matches_its_digest();
    [Fact] public Task Bulk_sql_that_rewrites_an_event_breaks_its_digest_where_no_trigger_refuses_it() => _scenarios.Bulk_sql_that_rewrites_an_event_is_refused_by_the_triggers_and_otherwise_breaks_its_digest();
    [Fact] public Task An_event_whose_key_cannot_be_read_could_not_be_checked_and_later_events_take_the_new_key() => _scenarios.An_event_whose_key_cannot_be_read_could_not_be_checked_and_later_events_take_the_new_key();
    [Fact] public Task A_context_without_the_custody_key_saves_no_custody_event() => _scenarios.A_context_without_the_custody_key_saves_no_custody_event();
    [Fact] public Task A_weight_and_a_barrel_length_read_back_to_the_digests_made_from_them() => _scenarios.A_weight_and_a_barrel_length_read_back_to_the_digests_made_from_them();
    [Fact] public Task A_custody_event_saved_with_no_change_row_is_refused() => _scenarios.A_custody_event_saved_with_no_change_row_is_refused();

    public void Dispose()
    {
        _scenarios.Dispose();
        _connection.Dispose();
    }

    private sealed class Scenarios(DbContextOptions<SqliteTestAppDbContext> options) : EvidenceAppendOnlyScenarios
    {
        public AppDbContext Context() => CreateContext();
        protected override bool HasTriggers => false;
        protected override AppDbContext CreateContext(ITenantProvider tenant, AuditCustodyKeyRing? custodyKeys) =>
            new SqliteTestAppDbContext(options, tenant, new TestDomainEventDispatcher(), custodyKeys: custodyKeys);
    }
}

/// <summary>
/// The same on a real PostgreSQL: numeric and date columns, the filtered unique index and the token as PostgreSQL runs them, on a
/// database built by the migrations, so the triggers are there and every scenario shows they refuse nothing the application does.
/// </summary>
public sealed class PostgresEvidenceAppendOnlyTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly Scenarios? _scenarios;

    public PostgresEvidenceAppendOnlyTests()
    {
        if (PostgresTestServer.ConnectionString is null)
            return;
        _database = new PostgresTestDatabase();
        _scenarios = new Scenarios(_database);
        using var context = _scenarios.Context();
        context.Database.Migrate();
    }

    [PostgresFact] public Task An_item_and_its_chain_read_back_as_written_and_replay_to_the_items_columns() => _scenarios!.An_item_and_its_chain_read_back_as_written_and_replay_to_the_items_columns();
    [PostgresFact] public Task The_context_refuses_a_changed_or_deleted_custody_event_and_writes_nothing() => _scenarios!.The_context_refuses_a_changed_or_deleted_custody_event_and_writes_nothing();
    [PostgresFact] public Task The_context_refuses_a_deleted_soft_deleted_or_rewritten_item() => _scenarios!.The_context_refuses_a_deleted_soft_deleted_or_rewritten_item();
    [PostgresFact] public Task Two_acts_on_one_item_at_once_conflict_and_leave_no_gap_or_duplicate_in_the_sequence() => _scenarios!.Two_acts_on_one_item_at_once_conflict_and_leave_no_gap_or_duplicate_in_the_sequence();
    [PostgresFact] public Task A_location_holding_an_item_is_neither_moved_nor_deactivated_until_the_item_leaves_it() => _scenarios!.A_location_holding_an_item_is_neither_moved_nor_deactivated_until_the_item_leaves_it();
    [PostgresFact] public Task Another_agency_sees_neither_the_item_nor_its_chain() => _scenarios!.Another_agency_sees_neither_the_item_nor_its_chain();
    [PostgresFact] public Task Each_change_row_names_the_tag_and_kind_and_holds_no_name_or_typed_text() => _scenarios!.Each_change_row_names_the_tag_and_kind_and_holds_no_name_or_typed_text();
    [PostgresFact] public Task Generated_tags_skip_a_number_already_used_and_a_used_pre_printed_tag_is_refused() => _scenarios!.Generated_tags_skip_a_number_already_used_and_a_used_pre_printed_tag_is_refused();
    [PostgresFact] public Task The_tag_and_the_active_item_are_unique_in_the_agency() => _scenarios!.The_tag_and_the_active_item_are_unique_in_the_agency();
    [PostgresFact] public Task Each_event_is_saved_with_its_keyed_digest_and_recomputes_to_it_when_read_back() => _scenarios!.Each_event_is_saved_with_its_keyed_digest_and_recomputes_to_it_when_read_back();
    [PostgresFact] public Task A_changed_column_of_an_event_or_of_what_its_submission_covers_no_longer_matches_its_digest() => _scenarios!.A_changed_column_of_an_event_or_of_what_its_submission_covers_no_longer_matches_its_digest();
    [PostgresFact] public Task Bulk_sql_that_rewrites_an_event_is_refused_by_the_triggers() => _scenarios!.Bulk_sql_that_rewrites_an_event_is_refused_by_the_triggers_and_otherwise_breaks_its_digest();
    [PostgresFact] public Task An_event_whose_key_cannot_be_read_could_not_be_checked_and_later_events_take_the_new_key() => _scenarios!.An_event_whose_key_cannot_be_read_could_not_be_checked_and_later_events_take_the_new_key();
    [PostgresFact] public Task A_context_without_the_custody_key_saves_no_custody_event() => _scenarios!.A_context_without_the_custody_key_saves_no_custody_event();
    [PostgresFact] public Task A_weight_and_a_barrel_length_read_back_to_the_digests_made_from_them() => _scenarios!.A_weight_and_a_barrel_length_read_back_to_the_digests_made_from_them();
    [PostgresFact] public Task A_custody_event_saved_with_no_change_row_is_refused() => _scenarios!.A_custody_event_saved_with_no_change_row_is_refused();
    [PostgresFact] public Task The_triggers_refuse_changing_deleting_or_truncating_the_chain_and_deleting_or_truncating_an_item() => _scenarios!.The_triggers_refuse_changing_deleting_or_truncating_the_chain_and_deleting_or_truncating_an_item();

    [PostgresFact]
    public async Task The_migrations_down_removes_exactly_its_triggers_and_functions_and_up_makes_them_again()
    {
        await using var db = _scenarios!.Context();
        string[] triggers = ["EvidenceCustodyEvents_append_only", "EvidenceCustodyEvents_no_truncate", "EvidenceItems_never_deleted", "EvidenceItems_no_truncate"];
        string[] functions = ["EvidenceCustodyEvents_append_only", "EvidenceItems_never_deleted"];
        Assert.Equal(triggers, Triggers());
        Assert.Equal(functions, Functions());

        // This migration's own steps, run alone, so a later migration's Down never enters this test. It changes no model: SQL only.
        var migrations = db.GetInfrastructure().GetRequiredService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsAssembly>();
        var type = Assert.Single(migrations.Migrations, m => m.Key.EndsWith("_AddEvidenceAppendOnlyTriggers", StringComparison.Ordinal)).Value;
        var migration = migrations.CreateMigration(type, db.Database.ProviderName!);
        var down = migration.DownOperations.Select(o => Assert.IsType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>(o).Sql).ToList();
        var up = migration.UpOperations.Select(o => Assert.IsType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>(o).Sql).ToList();

        foreach (var sql in down)
            await db.Database.ExecuteSqlRawAsync(sql);
        Assert.Empty(Triggers());
        Assert.Empty(Functions());

        foreach (var sql in up)
            await db.Database.ExecuteSqlRawAsync(sql);
        Assert.Equal(triggers, Triggers());
        Assert.Equal(functions, Functions());

        string[] Triggers() => _database!.Query(
            "SELECT tgname FROM pg_trigger WHERE NOT tgisinternal AND (tgname LIKE 'EvidenceCustodyEvents%' OR tgname LIKE 'EvidenceItems%') ORDER BY tgname COLLATE \"C\"").Select(n => n!).ToArray();
        string[] Functions() => _database!.Query(
            "SELECT proname FROM pg_proc WHERE proname LIKE 'EvidenceCustodyEvents%' OR proname LIKE 'EvidenceItems%' ORDER BY proname COLLATE \"C\"").Select(n => n!).ToArray();
    }

    public void Dispose()
    {
        _scenarios?.Dispose();
        _database?.Dispose();
    }

    private sealed class Scenarios(PostgresTestDatabase database) : EvidenceAppendOnlyScenarios
    {
        public AppDbContext Context() => CreateContext();
        protected override bool HasTriggers => true;
        protected override AppDbContext CreateContext(ITenantProvider tenant, AuditCustodyKeyRing? custodyKeys) =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options, tenant, new TestDomainEventDispatcher(),
                custodyKeys: custodyKeys);
    }
}
