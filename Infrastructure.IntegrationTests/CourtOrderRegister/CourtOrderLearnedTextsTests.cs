using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What was learned from a record on a court order and typed beside a vehicle or a place, which the agencies share, comes before the clerk like any text that stays
/// (roadmap 1.20 PR 10d, item 4): the remarks of a vehicle's status and of a hazard note, and why either was taken off.
/// </summary>
public sealed class CourtOrderLearnedTextsTests : CourtOrderPersonForgottenHarness
{
    private const string Said = "heron man";

    private sealed record Learned(Guid Car, Guid Place, Guid Status, Guid RemovedStatus, Guid Note, Guid RemovedNote);

    private async Task<Guid> CarAsync() => (await Send(new CreateVehicleCommand(
        new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
            PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        },
        new VehiclePlateInput("SLD7731", "TX", false, 2027, false, "PC", null, null, null, null)))).Id;

    private async Task<Guid> StatusAsync(Guid car, Guid? report, string remarks) => await Send(new RecordVehicleStatusCommand(
        car, await RoleAsync(PicklistTypes.VehicleStatus, VehicleStatusValues.Stolen), DateTime.UtcNow.Date.AddDays(-3),
        report is null ? null : InvolvementOwnerTypes.Incident, report, remarks));

    private Task<Guid> NoteAsync(Guid place, Guid? report, string remarks) => Send(new WritePremiseNoteCommand(place, "Dog", remarks,
        report is null ? PremiseNoteSources.Officer : PremiseNoteSources.Report, report is null ? null : InvolvementOwnerTypes.Incident, report));

    /// <summary>
    /// A vehicle and a place with what one report said of each, once still there and once taken off again, beside what another report and an officer say of them in
    /// the same words.
    /// </summary>
    private async Task<Learned> LearnedAsync(Guid report)
    {
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.PremiseHazard, "Dog", "Dog", 1, isSystemDefault: true));
            await db.SaveChangesAsync();
        }
        var other = await CreateIncidentAsync();
        var (car, place) = (await CarAsync(), await CreateLocationAsync());
        var status = await StatusAsync(car, report, "Taken by the heron man.");
        var gone = await StatusAsync(car, report, "Seen in Austin.");
        await Send(new RemoveVehicleStatusCommand(car, gone, "The heron man had it back."));
        var note = await NoteAsync(place, report, "The heron man keeps a large dog.");
        var goneNote = await NoteAsync(place, report, "A dog in the yard.");
        var version = (await Send(new GetPremiseNotesQuery(place, false)))!.Notes.Single(n => n.Id == goneNote).Version;
        await Send(new RemovePremiseNoteCommand(place, goneNote, "The heron man moved out.", version));
        foreach (var from in new Guid?[] { other, null })
        {
            await StatusAsync(car, from, "Another man.");
            await NoteAsync(place, from, "Another dog.");
        }
        await DeliverOutboxAsync();
        return new Learned(car, place, status, gone, note, goneNote);
    }

    private static readonly string[] Texts =
    [
        "PremiseNotes.Remarks: A dog in the yard.", "PremiseNotes.Remarks: The heron man keeps a large dog.", "PremiseNotes.RemovedReason: The heron man moved out.",
        "VehicleStatusEntries.Remarks: Seen in Austin.", "VehicleStatusEntries.Remarks: Taken by the heron man.",
        "VehicleStatusEntries.RemovedReason: The heron man had it back.",
    ];

    private static List<string> SaidIn(CourtOrderTextReviewDto review) =>
        [.. review.Texts.Select(t => $"{t.Store}.{t.Field}: {t.Text}").Order(StringComparer.Ordinal)];

    private async Task AssertTakenOutAsync(Learned at)
    {
        await using var db = CreateDb();
        var statuses = await db.VehicleStatusEntries.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(e => e.Id, e => (e.Remarks, e.RemovedReason));
        Assert.Equal(("Taken by the [redacted].", null), statuses[at.Status]);
        Assert.Equal(("Seen in Austin.", "The [redacted] had it back."), statuses[at.RemovedStatus]);
        Assert.Equal(2, statuses.Values.Count(s => s == ("Another man.", null)));
        var notes = await db.PremiseNotes.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(n => n.Id, n => (n.Remarks, n.RemovedReason));
        Assert.Equal(("The [redacted] keeps a large dog.", null), notes[at.Note]);
        Assert.Equal(("A dog in the yard.", "The [redacted] moved out."), notes[at.RemovedNote]);
        // Nor does the trail, the outbox or a read model keep the words.
        Assert.Empty(await TracesAsync([Said]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_learned_from_a_record_on_the_order_is_read_and_what_is_marked_goes_from_the_row_and_the_trail(bool reportGoes)
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        var at = await LearnedAsync(r.IncidentId);
        async Task<(Guid Car, Guid Place, Guid Note, List<string> Trail)> SharedAsync()
        {
            await using var db = CreateDb();
            return (await db.Vehicles.Where(v => v.Id == at.Car).Select(v => v.ContentVersion).SingleAsync(),
                await db.Locations.Where(l => l.Id == at.Place).Select(l => l.ContentVersion).SingleAsync(),
                await db.PremiseNotes.Where(n => n.Id == at.Note).Select(n => n.ContentVersion).SingleAsync(),
                await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.EventType.StartsWith("VehicleCreated") || a.EventType.StartsWith("LocationCreated"))
                    .OrderBy(a => a.Id).Select(a => a.EventType + a.Message + a.Payload).ToListAsync());
        }
        var before = await SharedAsync();
        Assert.Equal(2, before.Trail.Count);
        BackUp();

        var orderId = reportGoes
            ? await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId))
            : await TakingOutAsync(r.IncidentId, r.NameId, r.ArrestId);
        var review = await TextsAsync(orderId);
        Assert.Equal(Texts, SaidIn(review));
        Assert.All(review.Texts, t => Assert.True(t.CanRedact));
        // Each is said to be of the entry it is beside, and of the report while that stays.
        foreach (var (store, of) in new[] { ("VehicleStatusEntries", ("Vehicles", at.Car)), ("PremiseNotes", ("Locations", at.Place)) })
            Assert.All(review.Texts.Where(t => t.Store == store), t => Assert.Equal(
                [of, .. reportGoes ? Array.Empty<(string, Guid)>() : [("Incidents", r.IncidentId)]], t.Records.Select(x => (x.Table, x.Id))));
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);

        await ReadTextsAsync(orderId, Said);
        await CarryOutAsync(orderId);

        await AssertTakenOutAsync(at);
        // The vehicle and the place are every agency's: neither is changed, nor what the trail has of them. Whoever has the note open can't save it back as it was.
        var after = await SharedAsync();
        Assert.Equal((before.Car, before.Place), (after.Car, after.Place));
        Assert.Equal(before.Trail, after.Trail);
        Assert.NotEqual(before.Note, after.Note);

        await RestoreAsync();
        await CheckAsync();
        await AssertTakenOutAsync(at);
    }

    [Fact]
    public async Task They_are_read_by_whoever_reads_vehicles_and_places_and_only_counted_for_anybody_else()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        await LearnedAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        foreach (var (without, left) in new[] { (Permissions.VehicleRead, "PremiseNotes"), (Permissions.LocationRead, "VehicleStatusEntries") })
        {
            ActWith(new HashSet<string>(Clerk.Except([without])));
            var review = await TextsAsync(orderId);
            Assert.Equal((3, 3), (review.Texts.Count, review.HiddenUnread));
            Assert.All(review.Texts, t => Assert.Equal(left, t.Store));
        }
        // A sealed report of the agency's that has nothing to do with them doesn't close them to a clerk.
        ActWith(Clerk);
        var sealedOne = await QuietArrestAsync("AR-26-CO2", "Harrowgate", "Tamsin");
        await SealedAsync((CourtOrders.ArrestRecord, sealedOne.ArrestId), (CourtOrders.IncidentRecord, sealedOne.IncidentId));
        AsClerk();
        Assert.Equal((6, 0), ((await TextsAsync(orderId)).Texts.Count, (await TextsAsync(orderId)).HiddenUnread));
    }

    [Fact]
    public async Task A_note_that_names_a_victim_protected_at_the_place_is_read_by_whoever_may_see_the_name_and_that_is_on_the_trail()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        var at = await LearnedAsync(r.IncidentId);
        var named = await NoteAsync(at.Place, r.IncidentId, "Ask Odalys Harbinger to hold the dog.");
        // Protected on a report that has nothing to do with the order, and the place is their home.
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new AcquireNameLockCommand(victim));
        await Send(new SaveNameAddressCommand(victim, null, at.Place, null, null, null));
        await Send(new ReleaseNameLockCommand(victim));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))),
            "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        async Task<List<AuditLogReadModel>> OpensAsync()
        {
            await using var db = CreateDb();
            return await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().Where(a => a.EventType == nameof(GetPremiseNotesQuery)).ToListAsync();
        }
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();

        ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());
        var review = await TextsAsync(orderId);
        Assert.Equal(Texts, SaidIn(review));
        Assert.Equal(1, review.HiddenUnread);
        var itemId = CourtOrderTextReview.IdOf(orderId, "PremiseNotes", named, "Remarks");
        Assert.DoesNotContain(review.Texts, t => t.ItemId == itemId);
        Assert.Empty(await OpensAsync());

        ActWith(Clerk);
        review = await TextsAsync(orderId);
        Assert.Equal((7, 0), (review.Texts.Count, review.HiddenUnread));
        Assert.Equal("Ask Odalys Harbinger to hold the dog.", review.Texts.Single(t => t.ItemId == itemId).Text);
        // On a row of the place's own, which names no order.
        var opened = Assert.Single(await OpensAsync());
        Assert.Equal(new Guid?[] { at.Place, pseudonym }.Order(), Named(opened).Order());
        Assert.DoesNotContain(orderId.ToString(), opened.Message + opened.Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Those_of_a_sealed_report_are_a_custodians_to_read_and_an_order_to_seal_asks_nothing_of_them()
    {
        var r = await QuietArrestAsync("AR-26-CO1");
        await LearnedAsync(r.IncidentId);
        AnswersTexts = false;
        var sealing = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Assert.DoesNotContain((await TextsAsync(sealing)).Texts, t => t.Store is "VehicleStatusEntries" or "PremiseNotes");
        await CarryOutAsync(sealing);

        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Equal(Texts, SaidIn(await TextsAsync(orderId)));
        AsClerk();
        var review = await TextsAsync(orderId);
        Assert.DoesNotContain(review.Texts, t => t.Store is "VehicleStatusEntries" or "PremiseNotes");
    }
}
