using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Carrying out an order for a mistaken identity (roadmap 1.20 PR 8b, D17): the arrest or the citation stays, whoever was wrongly named is on it
/// nowhere, and whoever was really arrested is in their place, or nobody where nobody knows.
/// </summary>
public sealed class CourtOrderReIdentifyCarryOutTests : CourtOrderSharedReportHarness
{
    private readonly TestFieldKeys _keys = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    /// <summary>What is the wrongly named person's own and stays: their name record is another line's (D11).</summary>
    private static readonly string[] OwnRecord =
        ["Names", "NameReadModels", "NameMatchKeyReadModels", "UserRecordChanges", "OutboxMessages", "AuditTrailEntries", "AuditEntrySubjects", "CourtOrders", .. MayNameIt];

    /// <summary>A photograph of them that no arrest brought is on their name record still.</summary>
    private static readonly string[] OwnPhoto = ["MugshotLinks", "MugshotLinkReadModels"];

    // ---- Who is on the arrest ----

    [Fact]
    public async Task Whoever_was_arrested_takes_the_place_of_the_person_whose_name_was_given()
    {
        var r = await ArrestWithEverythingAsync();
        var real = await RealAsync();
        await SetReportedAsync(r.ArrestId);
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filing = await FileAsync(caseId, r.NameId, r.ArrestId);
        await Send(new ExportFilingPacketCommand(filing, 1));
        var ownEntry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, r.ArrestId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var toTheJail = await SentToTheJailAsync(r.ArrestId, r.NameId, r.WitnessId);
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await DecideAllAsync(orderId, lineId, CourtOrders.KeepRow);
        await LineAsync(orderId, r.IncidentId, r.NameId, real, CourtOrders.IncidentRecord);
        await LineAsync(orderId, caseId, r.NameId, real, CourtOrders.CaseRecord);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await DecideFilesAsync(orderId);
        await using (var before = CreateDb())
            Assert.NotEmpty(await before.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).SelectMany(l => l.RowDecisions).AsNoTracking().ToListAsync());

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, ownEntry, "Quillfeather", "Marlowe", "Wexcombe"], [.. OwnRecord, .. OwnPhoto]));
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == r.ArrestId);
        Assert.Equal((Guid?)real, arrest.NameId);
        Assert.All([arrest.NibrsAge, arrest.NibrsSex, arrest.NibrsRace, arrest.NibrsEthnicity, arrest.NibrsResidentStatus, arrest.NibrsJuvenileDisposition], Assert.Null);
        var copy = await db.ArrestNameSnapshots.AsNoTracking().SingleAsync(s => s.ArrestId == r.ArrestId);
        Assert.Equal(((Guid?)real, "Vexley", "Orson", (DateTime?)new DateTime(1979, 9, 1)), (copy.SourceNameId, copy.LastOrBusinessName, copy.FirstName, copy.DateOfBirth));
        var entries = await db.NameInvolvements.AsNoTracking().Where(x => x.OwnerId == r.ArrestId).Select(x => new { x.Id, x.NameId }).ToListAsync();
        Assert.Equal([r.WitnessId, real], entries.Select(x => x.NameId).OrderBy(x => x == real));
        Assert.DoesNotContain(entries, x => x.Id == ownEntry); // the entry that says so is a new one
        // The photograph is of whoever was arrested, and so is what the jail numbered; what the state numbered is the person's.
        Assert.Equal([r.PhotoId], await db.MugshotLinks.Where(l => l.OwnerId == r.ArrestId).Select(l => l.MugshotId).ToListAsync());
        Assert.Equal(2, StoredFiles.Files.Count);
        var tracking = await db.ArrestTrackings.AsNoTracking().SingleAsync(t => t.ArrestId == r.ArrestId);
        Assert.Equal((null, "123456789X", "B-118"), (tracking.StateIdNumber, tracking.StateTrackingNumber, tracking.BookingNumber));
        // The prosecutor's filing is against them, and the packet that told of the other is gone.
        Assert.Equal((filing, real), await db.CaseFilings.Select(f => ValueTuple.Create(f.Id, f.DefendantNameId)).SingleAsync());
        Assert.Equal(0, await db.CaseFilingPackets.CountAsync());
        Assert.Equal(1, await db.CaseFilingExports.CountAsync());
        // The interface engine's ledger still says that the arrest went to the jail, and no longer that it was theirs.
        var left = await db.InterfaceLedgerEntries.Include(e => e.People).AsNoTracking().SingleAsync();
        Assert.Equal((toTheJail, r.ArrestId, r.WitnessId), (left.Id, left.RecordId, Assert.Single(left.People).NameId));
        // What the message said named the other, and is gone.
        Assert.Empty(await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        // So is what the jail said back: its number leads to the other there. It is not told of the order, so what it says next is of them too, and is not put beside the
        // arrest until it has a message about the arrest as it is now.
        Assert.Empty(await db.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        var jail = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var forgotten = await db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        Assert.Equal((1L, null, null, null), (forgotten.Messages, forgotten.SentMessageId, forgotten.SentReference, forgotten.SentDigest));
        Assert.Null(await JailSaysAsync(jail, r.ArrestId, "26-000001"));
        var state = await db.InterfaceSendStates.IgnoreQueryFilters().SingleAsync();
        state.Raise(DateTime.UtcNow);
        HandOver(state, "TX-2");
        await db.SaveChangesAsync();
        Assert.Equal("26-000007", await JailSaysAsync(jail, r.ArrestId, "26-000007"));
        Assert.Equal(["Taken from the till.", "[redacted] was found behind the shed."], (await db.Narratives.Select(n => n.Content).ToListAsync()).Order(StringComparer.Ordinal));

        // Found under whoever it is of, and not under the other; the decisions about details are gone with the need for them.
        Assert.Equal((Guid?)real, (await Send(new GetArrestByIdQuery(r.ArrestId)))!.NameId);
        Assert.Equal((Guid?)real, (await db.ArrestReadModels.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.Contains(await db.InvolvementReadModels.Where(x => x.OwnerId == r.ArrestId).ToListAsync(), x => x.IndexEntryId == real);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Empty(await db.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).SelectMany(l => l.RowDecisions).AsNoTracking().ToListAsync());
        Assert.Equal([r.KeptPhotoId], await db.MugshotLinks.Where(l => l.OwnerId == r.NameId).Select(l => l.MugshotId).ToListAsync());

        // Neither what was not delivered yet nor a rebuild brings the other back.
        await DeliverOutboxAsync();
        await Send(new RebuildReadModelsCommand());
        Assert.Equal([], await TracesAsync([r.NameId, ownEntry, "Quillfeather", "Marlowe", "Wexcombe"], [.. OwnRecord, .. OwnPhoto]));
        await NobodyIsSaidToBeAnotherAsync(r.NameId, real);
        await NoEntryPutsThemOnAsync(r.NameId, r.ArrestId, r.IncidentId, caseId, filing);
    }

    /// <summary>A message about an arrest that the interface engine sent, as its ledger has it (roadmap 1G.0).</summary>
    private async Task<Guid> SentToTheJailAsync(Guid arrestId, params Guid[] people)
    {
        var connection = InterfaceConnection.Create(JurisdictionId, AgencyA, "loopback", "Jail booking", UserA, DateTime.UtcNow);
        var entry = InterfaceLedgerEntry.HandedOver(connection, new InterfaceLedgerDestination("Example County Sheriff", null, InterfaceDestinationKind.Jail),
            "arrest-for-booking", 1, Guid.NewGuid(), RestrictableRecordTypes.Arrest, arrestId, 1, "TX-1", [], ["last-name"], people, DateTime.UtcNow);
        await using var db = CreateDb();
        db.InterfaceConnections.Add(connection);
        db.InterfaceLedgerEntries.Add(entry);
        db.InterfaceSentContents.Add(InterfaceSentContent.For(
            InterfaceSendState.Due(connection, "arrest-for-booking", RestrictableRecordTypes.Arrest, arrestId, DateTime.UtcNow), entry.MessageId!.Value, [1, 2, 3], DateTime.UtcNow));
        var state = HandedOver(connection, arrestId, "TX-1");
        db.InterfaceSendStates.Add(state);
        db.InterfaceOutsideReferences.Add(OutsideReference(state));
        await db.SaveChangesAsync();
        return entry.Id;
    }

    /// <summary>The arrest is somebody's nobody knows, until somebody does.</summary>
    [Fact]
    public async Task Where_nobody_knows_who_was_arrested_the_arrest_is_nobodys_and_is_found_by_its_number()
    {
        var r = await ArrestWithEverythingAsync();
        await SetReportedAsync(r.ArrestId);
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        await DecideAllAsync(orderId, await LineAsync(orderId, r.ArrestId, r.NameId), CourtOrders.DeleteRow);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await DecideFilesAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather", "Wexcombe", "Harbour"], [.. OwnRecord, .. OwnPhoto]));
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == r.ArrestId);
        Assert.Equal((null, null, "AR-26-ALL"), (arrest.NameId, arrest.NibrsAge, arrest.ArrestNum));
        Assert.Equal(0, await db.ArrestNameSnapshots.IgnoreQueryFilters().CountAsync(s => s.ArrestId == r.ArrestId));
        Assert.Equal(0, await db.CaseFilings.CountAsync()); // no filing is without a defendant
        Assert.Equal([r.PhotoId], await db.MugshotLinks.Where(l => l.OwnerId == r.ArrestId).Select(l => l.MugshotId).ToListAsync());
        Assert.Equal("AR-26-ALL", (await db.ArrestReadModels.SingleAsync(a => a.Id == r.ArrestId)).ArrestNum);
        Assert.Null((await Send(new GetArrestByIdQuery(r.ArrestId)))!.NameId);
    }

    /// <summary>
    /// Evidence taken in on the arrest stays with it whoever is on it (roadmap 1.20 PR 4d, second part), and what its chain of custody says of the wrongly named person
    /// in typed words is read and taken out like the rest.
    /// </summary>
    [Fact]
    public async Task Evidence_of_the_arrest_stays_and_its_chain_no_longer_names_the_wrong_person()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId), ("Status", EvidenceStatus.Disposed),
            ("IntakeCopy_Description", "Keys that Quillfeather had"));
        var taken = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Reason", "Taken from Quillfeather at the door"));
        await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId), ("Note", "Asked for by the court"));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await DecideFilesAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
        await using var db = CreateDb();
        var kept = await db.EvidenceItems.IgnoreQueryFilters().SingleAsync(i => i.Id == item);
        Assert.Equal((InvolvementOwnerTypes.Arrest, r.ArrestId, "Keys that [redacted] had"), (kept.OwnerType, kept.OwnerId, kept.IntakeCopy.Description));
        Assert.Equal("Taken from [redacted] at the door", (await db.EvidenceCustodyEvents.IgnoreQueryFilters().SingleAsync(e => e.Id == taken)).Reason);
        Assert.Equal("Asked for by the court", (await db.EvidenceHolds.IgnoreQueryFilters().SingleAsync()).Note);
    }

    /// <summary>The police had the wrong person: what they took down of them, and took of them, is that person's.</summary>
    [Fact]
    public async Task Where_the_police_had_the_wrong_person_their_photographs_and_description_go_too()
    {
        var r = await ArrestWithEverythingAsync();
        await SetReportedAsync(r.ArrestId);
        var orderId = await MistakenAsync();
        await DecideAllAsync(orderId, await LineAsync(orderId, r.ArrestId, r.NameId, basis: CourtOrders.ClericalError), CourtOrders.KeepRow);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await DecideFilesAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, r.PhotoId, "Quillfeather"], [.. OwnRecord, .. OwnPhoto]));
        await using var db = CreateDb();
        Assert.Null((await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.Equal(0, await db.ArrestNameSnapshots.IgnoreQueryFilters().CountAsync());
        Assert.Empty(await db.IndexFacts.AsNoTracking().Where(f => f.SubjectId == r.NameId).OfDescriptions().ToListAsync());
        // The photograph that no arrest brought is theirs still, in the index and on disk.
        Assert.Equal([r.KeptPhotoId], await db.Mugshots.IgnoreQueryFilters().Select(m => m.Id).ToListAsync());
        Assert.Contains(r.KeptPhotoId.ToString("N"), Assert.Single(StoredFiles.Files.Keys), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A photograph of the arrest that somebody put on the name record too stays with the arrest, and is not one of the person named: nor does the name its
    /// file was given say so.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.GivenFalsely)]
    [InlineData(CourtOrders.ClericalError)]
    public async Task A_photograph_of_the_arrest_is_not_on_the_wrong_persons_name_record(string basis)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var photo = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, r.ArrestId, "quillfeather-marlowe.jpg", "image/jpeg", TestUploads.Jpeg(), MakePrimary: true));
        await using (var db = CreateDb())
        {
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, photo, MugshotOwnerTypes.Name, r.NameId, UserA, true, 0));
            await db.SaveChangesAsync();
        }
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, await RealAsync(), basis);

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        var isKept = basis == CourtOrders.GivenFalsely;
        Assert.Equal(isKept ? [r.ArrestId] : Array.Empty<Guid>(), await after.MugshotLinks.IgnoreQueryFilters().Select(l => l.OwnerId).ToListAsync());
        Assert.Equal(isKept ? 1 : 0, StoredFiles.Files.Count);
        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
        Assert.Equal([], await TracesAsync(["quillfeather-marlowe"], MayNameIt)); // nor the events and the trail of the photograph
        string[] names = isKept ? ["photograph.jpg"] : [];
        Assert.Equal(names, await after.Mugshots.IgnoreQueryFilters().Select(m => m.FileName).ToListAsync());
        Assert.Equal(names, await after.MugshotReadModels.IgnoreQueryFilters().Select(m => m.FileName).ToListAsync());
    }

    [Fact]
    public async Task A_citation_is_of_whoever_was_stopped()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var real = await RealAsync();
        var citation = await CitationAsync(person, "CT-26-1");
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.Description, string.Empty)
                .SetProperty(c => c.NibrsAge, "36").SetProperty(c => c.NibrsSex, "M"));
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, citation, person, real, CourtOrders.CitationRecord);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([person, "Quillfeather"], OwnRecord));
        await using var after = CreateDb();
        var row = await after.Citations.AsNoTracking().SingleAsync(c => c.Id == citation);
        Assert.Equal(((Guid?)real, null, null), (row.DefendantNameId, row.NibrsAge, row.NibrsSex));
        var copy = await after.CitationNameSnapshots.AsNoTracking().SingleAsync(s => s.CitationId == citation);
        Assert.Equal(((Guid?)real, "Vexley"), (copy.SourceNameId, copy.LastOrBusinessName));
        Assert.Equal((Guid?)real, (await after.CitationReadModels.SingleAsync(c => c.Id == citation)).DefendantNameId);
    }

    /// <summary>An arrest in the recycle bin still says who was arrested (owner, Q10).</summary>
    [Fact]
    public async Task A_deleted_arrest_is_put_right_as_one_that_is_not()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var real = await RealAsync();
        await Send(new AcquireArrestLockCommand(r.ArrestId));
        await Send(new SoftDeleteArrestCommand(r.ArrestId));
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, real);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
        await using var db = CreateDb();
        var arrest = await db.Arrests.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == r.ArrestId);
        Assert.Equal((true, (Guid?)real), (arrest.IsDeleted, arrest.NameId));
    }

    [Fact]
    public async Task Every_name_record_that_was_merged_into_the_persons_is_taken_off()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (other, real) = (await CreateNameAsync("Quillfether", "Marlow", new DateTime(1990, 4, 21)), await RealAsync());
        await PlantAsync("NameInvolvements", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId), ("NameId", other),
            ("RoleId", await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")), ("SequenceNumber", 1), ("UnlinkedAtUtc", DateTime.UtcNow));
        await MergeAsync(survivor: other, retired: r.NameId);
        await DeliverOutboxAsync();
        await using (var before = CreateDb())
            Assert.Equal(1, await before.NameMerges.SelectMany(m => m.Entries).CountAsync(e => e.ItemId == r.ArrestId));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, other, real);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId); // why the records were merged, which can tell of the arrest

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal((Guid?)real, (await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
        Assert.Equal((Guid?)real, (await db.ArrestNameSnapshots.SingleAsync(s => s.ArrestId == r.ArrestId)).SourceNameId);
        // An entry that was over is history of the wrong person, and nobody's to be given.
        Assert.Empty(await db.NameInvolvements.IgnoreQueryFilters().Where(x => x.OwnerId == r.ArrestId).ToListAsync());
        // The merge is of two name records, and does not say any more that an arrest moved from the one to the other.
        Assert.Equal(1, await db.NameMerges.CountAsync());
        Assert.Equal(0, await db.NameMerges.SelectMany(m => m.Entries).CountAsync(e => e.ItemId == r.ArrestId));
    }

    // ---- An arrest that was changed by hand ----

    /// <summary>Somebody put the link right by hand: what the arrest copied of the wrong person goes, and the link stays as it is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_arrest_whose_link_was_put_right_already_keeps_it_and_loses_the_rest(bool lineNamesThem)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var real = await RealAsync();
        await SetReportedAsync(r.ArrestId);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, r.ArrestId, r.NameId, real, "Wrong person chosen"));
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, lineNamesThem ? real : null);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
        await using var db = CreateDb();
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == r.ArrestId);
        Assert.Equal(((Guid?)real, null), (arrest.NameId, arrest.NibrsAge));
        Assert.Equal((Guid?)real, (await db.ArrestNameSnapshots.SingleAsync(s => s.ArrestId == r.ArrestId)).SourceNameId);
    }

    [Fact]
    public async Task An_arrest_that_names_a_third_person_by_now_is_nobodys_to_give_away()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var third = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, r.ArrestId, r.NameId, third, "Wrong person chosen"));
        var orderId = await OrderedAsync(r, await RealAsync());

        Assert.Contains("names somebody else already", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("the person was replaced on the arrest page")]
    [InlineData("the substitute was deleted")]
    [InlineData("the substitute was merged into the person")]
    [InlineData("a detail was learned")]
    [InlineData("a detail was corrected")]
    [InlineData("the line has no basis")]
    public async Task What_changed_since_the_scope_was_confirmed_refuses_the_order_at_its_line(string since)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var real = await RealAsync();
        var third = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var alias = await AliasAsync(third, r.ArrestId, "Harbour", "Ody");
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await DecideAsync(orderId, lineId, (alias, CourtOrders.DeleteRow));
        await ConfirmAsync(orderId);

        var expected = "";
        switch (since)
        {
            case "the person was replaced on the arrest page":
                await Send(new AcquireArrestLockCommand(r.ArrestId));
                var arrest = (await Send(new GetArrestByIdQuery(r.ArrestId)))!;
                await Send(Versioned(new SaveArrestPageCommand(r.ArrestId, third, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum ?? string.Empty)));
                expected = "is not on it any more";
                break;
            case "the substitute was deleted":
                await Send(new SoftDeleteNameCommand(real));
                expected = "Whoever takes the person's place on the record cannot";
                break;
            case "the substitute was merged into the person":
                await MergeAsync(survivor: r.NameId, retired: real);
                expected = "Whoever takes the person's place on the record cannot";
                break;
            case "a detail was learned":
                await AliasAsync(third, r.ArrestId, "Harbin", "Odie");
                expected = "Details learned from the record are undecided";
                break;
            case "a detail was corrected":
                await using (var db = CreateDb())
                    await db.Database.ExecuteSqlAsync($"UPDATE \"NameAliases\" SET \"LastOrBusinessName\" = 'Harbor' WHERE \"Id\" = {alias}");
                expected = "Details learned from the record are undecided";
                break;
            default: // confirmed before a line could say it
                await using (var db = CreateDb())
                    await db.Database.ExecuteSqlAsync($"UPDATE \"CourtOrderScopeLines\" SET \"IdentityBasis\" = NULL WHERE \"Id\" = {lineId}");
                expected = "does not say how the person came to be named";
                break;
        }

        var refused = await RefusedForAsync(orderId);

        Assert.Contains("Line 1: ", refused, StringComparison.Ordinal);
        Assert.Contains(expected, refused, StringComparison.Ordinal);
        Assert.DoesNotContain("Vexley", refused, StringComparison.OrdinalIgnoreCase);
    }

    // ---- The details learned from the record ----

    /// <summary>What the arrest told the person's own name record goes; what it told of others stays, goes or is the arrested one's, as somebody decided.</summary>
    [Fact]
    public async Task A_detail_learned_from_the_arrest_goes_stays_or_is_moved_as_it_was_decided()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        await AliasAsync(r.NameId, r.ArrestId, "Wexcombe", "Mo");
        await LearnEverythingAsync(r.ArrestId, third, await CreateNameAsync("Bystander", "Benedek", new DateTime(1982, 6, 7)));
        var (kept, gone) = (await AliasAsync(third, r.ArrestId, "Harbour", "Ody"), await AliasAsync(third, r.ArrestId, "Quillfeather", "Marlowe"));
        // The arrested person's name record says one of them already, in the same words.
        await Send(new SaveNameAliasCommand(real, null, null, "vexen", "Orson", null));
        await Send(new RecordNameDescriptorsCommand(real, DateTime.UtcNow.Date.AddDays(-60), 70, 175, null, null, null));
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        var details = (await RowsAsync(orderId, lineId)).Rows;
        await DecideAsync(orderId, lineId, [.. details.Select(d => (d.RowId,
            d.RowId == kept || d.Kind == NameProfileItemKinds.OrganizationContact ? CourtOrders.KeepRow : d.RowId == gone ? CourtOrders.DeleteRow : CourtOrders.MoveRow))]);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([gone, "Wexcombe", "Quillfeather"], OwnRecord));
        await using var db = CreateDb();
        var names = await db.Names.AsNoTracking().Include(n => n.Aliases).Include(n => n.AdditionalDatesOfBirth).Include(n => n.Identifiers).Include(n => n.ScarsMarksTattoos)
            .Include(n => n.Addresses).Include(n => n.Emails).Include(n => n.Employers).AsSplitQuery().ToDictionaryAsync(n => n.Id);
        Assert.Empty(names[r.NameId].Aliases);
        Assert.Equal(["Harbour"], names[third].Aliases.Select(a => a.LastOrBusinessName));
        Assert.Equal(["vexen"], names[real].Aliases.Select(a => a.LastOrBusinessName)); // said once
        Assert.Equal((0, 0, 0, 0, 0, 0), CountsOf(names[third]));
        Assert.Equal((1, 1, 1, 1, 1, 1), CountsOf(names[real]));
        // A height and a weight, each a past value of its own, beside those that were typed of them.
        var described = await db.IndexFacts.AsNoTracking().OfDescriptions().OrderBy(f => f.Field).ThenBy(f => f.RecordedAtUtc).ToListAsync();
        Assert.Equal([("height", "71", r.ArrestId), ("height", "70", null), ("weight", "180", r.ArrestId), ("weight", "175", null)],
            described.Where(f => f.SubjectId == real).Select(f => (f.Field, f.Value!, f.SourceOwnerId)));
        Assert.DoesNotContain(described, f => f.SubjectId == third);
        // Under them it is a row of its own, learned from the same arrest.
        var number = Assert.Single(names[real].Identifiers);
        Assert.Equal(("TX7654321", (Guid?)r.ArrestId), (number.Value, number.SourceOwnerId));
        Assert.DoesNotContain(details, d => d.RowId == number.Id);
        Assert.Equal("Feather, left wrist", Assert.Single(names[real].ScarsMarksTattoos).Description);
        Assert.Equal([real], await db.VehiclePersonLinks.Select(l => l.NameId).ToListAsync());
        Assert.Equal(1, await db.Names.SelectMany(n => n.OrganizationContacts).CountAsync());
        // The index finds them by it, and not the one it was with.
        var keys = await db.NameMatchKeyReadModels.AsNoTracking().Where(k => k.NameId == real || k.NameId == third).ToListAsync();
        Assert.Equal([real], keys.Where(k => k.KeySource == NameMatchKeyReadModel.StateIdKeySource).Select(k => k.NameId));
        Assert.Equal([real], keys.Where(k => k.KeySource == NameMatchKeyReadModel.AdditionalDateOfBirthKeySource).Select(k => k.NameId));
        await NobodyIsSaidToBeAnotherAsync(r.NameId, real);

        static (int, int, int, int, int, int) CountsOf(Name n) => (n.AdditionalDatesOfBirth.Count, n.Identifiers.Count, n.ScarsMarksTattoos.Count, n.Addresses.Count,
            n.Emails.Count, n.Employers.Count);
    }

    /// <summary>Whoever takes the place is said to use the vehicle already, since another day: they are not on it twice.</summary>
    [Fact]
    public async Task A_role_on_a_vehicle_that_the_arrested_person_has_now_is_not_given_them_twice()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        await LearnEverythingAsync(r.ArrestId, third, await CreateNameAsync("Bystander", "Benedek", new DateTime(1982, 6, 7)));
        Guid own;
        await using (var before = CreateDb())
            own = await Send(new LinkVehiclePersonCommand(await before.VehiclePersonLinks.Select(l => l.VehicleId).SingleAsync(), real, VehiclePersonRoles.KnownUser,
                VehiclePersonBases.Report, FromDate: new DateTime(2024, 5, 6)));
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        var details = (await RowsAsync(orderId, lineId)).Rows;
        await DecideAsync(orderId, lineId, [.. details.Select(d => (d.RowId, d.Kind == NameProfileItemKinds.OrganizationContact ? CourtOrders.KeepRow : CourtOrders.MoveRow))]);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal([own], await db.VehiclePersonLinks.Select(l => l.Id).ToListAsync());
    }

    /// <summary>A merge of two name records says of each detail it moved that it did: that goes with the detail, wherever the merge put it.</summary>
    [Theory]
    [InlineData("somebody else")]
    [InlineData("whoever takes the place")]
    [InlineData("the wrongly named person")]
    public async Task A_detail_that_a_merge_moved_goes_with_what_the_merge_says_of_it(string survivor)
    {
        string[] ofDetails = [NameMergeEntryKinds.ProfileItem, NameMergeEntryKinds.VehiclePerson];
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var (real, third, retired) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)), await CreateNameAsync("Harbingr", "Odalys", new DateTime(1971, 2, 3)));
        await LearnEverythingAsync(r.ArrestId, retired, await CreateNameAsync("Bystander", "Benedek", new DateTime(1982, 6, 7)));
        await MergeAsync(survivor switch { "somebody else" => third, "whoever takes the place" => real, _ => r.NameId }, retired);
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        var decided = (await RowsAsync(orderId, lineId)).Rows.Where(d => d.Kind != NameProfileItemKinds.OrganizationContact).ToList();
        Assert.Equal(survivor == "the wrongly named person" ? 0 : 10, decided.Count); // a height and a weight are two
        await DecideAllAsync(orderId, lineId, CourtOrders.KeepRow);
        if (decided.Count > 0)
            await DecideAsync(orderId, lineId, [.. decided.Select(d => (d.RowId, survivor == "somebody else" ? CourtOrders.MoveRow : CourtOrders.DeleteRow))]);
        await using (var before = CreateDb())
            Assert.Equal(8, await before.NameMerges.SelectMany(m => m.Entries).CountAsync(e => ofDetails.Contains(e.Kind)));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId); // why the records were merged

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(1, await db.NameMerges.CountAsync());
        Assert.Equal(0, await db.NameMerges.SelectMany(m => m.Entries).CountAsync(e => ofDetails.Contains(e.Kind)));
        Assert.Equal(survivor == "somebody else" ? [real] : [], await db.Names.SelectMany(n => n.Aliases).Where(a => a.SourceOwnerId == r.ArrestId).Select(a => EF.Property<Guid>(a, "NameId")).ToListAsync());
        Assert.Equal(survivor == "somebody else" ? [real] : [], await db.VehiclePersonLinks.Where(l => l.SourceOwnerId == r.ArrestId).Select(l => l.NameId).ToListAsync());
    }

    // ---- The report and its case ----

    /// <summary>The report and the case are lines of their own: there too, who was arrested takes the other's place, as an offender and as what they were besides.</summary>
    [Fact]
    public async Task On_the_report_whoever_was_arrested_takes_the_persons_entries_and_nobody_elses()
    {
        var r = await SharedReportAsync();
        var real = await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8));
        var startKey = await SavedByOneRequestAsync(r.IncidentId);
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.PersonId, real);
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            Instruction: "Adviser: do.", InvolvementIds: [r.Suspect, r.Witness], IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real));
        await DecideAllAsync(orderId, report, CourtOrders.KeepRow);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        Assert.Equal((startKey, null), await StartOfAsync(r.IncidentId)); // the request it was saved from named the wrong person
        await using var db = CreateDb();
        var entries = await db.NameInvolvements.AsNoTracking().Where(x => x.OwnerId == r.IncidentId).ToListAsync();
        var theirs = entries.Where(x => x.NameId == real).ToList();
        Assert.Equal(new[] { await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect"), await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness") }.Order(),
            theirs.Select(x => x.RoleId).Order());
        Assert.All(theirs, x => Assert.Equal(("Larkwright", "Tobin"), (x.Snapshot!.LastOrBusinessName, x.Snapshot.FirstName)));
        Assert.Equal(2, entries.Count(x => x.NameId == r.OtherId || x.NameId == r.VictimId));
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        // As the state is told: the same offender's number, so what the victim was to them stays said, and how old they were is entered again.
        Assert.Equal([(1, (Guid?)real, null), (2, r.OtherId, "47")], incident.Offenders.OrderBy(o => o.SequenceNumber).Select(o => (o.SequenceNumber, o.NameId, o.Age)));
        Assert.Equal("01AQ,02ST", string.Join(',', Assert.Single(incident.Victims).Details.Relationships));
        Assert.Contains(await db.InvolvementReadModels.Where(x => x.OwnerId == r.IncidentId).ToListAsync(), x => x.IndexEntryId == real);
        Assert.Equal(["Harbour"], await db.Set<NameAlias>().IgnoreQueryFilters().Select(a => a.LastOrBusinessName).ToListAsync());
        await NobodyIsSaidToBeAnotherAsync(r.PersonId, real);
        await NoEntryPutsThemOnAsync(r.PersonId, r.ArrestId, r.IncidentId);

        await DeliverOutboxAsync();
        await Send(new RebuildReadModelsCommand());
        Assert.Empty(await PlacesOfPersonAsync(r));
    }

    /// <summary>
    /// The person's entry as a victim goes to whoever was arrested with the answers the entry page filled in on it (4.13 entry by type, E13). Nobody chose
    /// those now either, so they are listed on the entry it is now. Where the other is an offender already, the person's own offender is off the report
    /// and no relationship names it, on the list no more than in the answer.
    /// </summary>
    [Theory]
    [InlineData(false, "01AQ,02ST")]
    [InlineData(true, "02ST")]
    public async Task The_answers_filled_in_on_an_entry_that_goes_to_somebody_else_are_still_listed(bool isOffenderAlready, string relationships)
    {
        var r = await SharedReportAsync();
        var real = await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8));
        if (isOffenderAlready)
            await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 3), ("NameId", real), ("Age", "37"), ("Sex", "M"), ("Race", "W"));
        var asVictim = await PutOnReportAsync(r.IncidentId, r.PersonId, "Victim");
        var victim = await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 2), ("NameId", r.PersonId), ("VictimType", "I"),
            ("Injuries", "M"), ("Relationships", "01AQ,02ST"));
        foreach (var (answer, value) in new[] { ("25", "I"), ("33", "M"), ("35", "01AQ,02ST") })
            await PlantAsync("IncidentFilledAnswers", ("IncidentId", r.IncidentId), ("Answer", answer), ("EntryId", victim), ("Value", value), ("Kind", FilledAnswerKind.FromEntries));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.PersonId, real);
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            Instruction: "Adviser: do.", InvolvementIds: [r.Suspect, r.Witness, asVictim], IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real));
        await DecideAllAsync(orderId, report, CourtOrders.KeepRow);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        var theirs = incident.Victims.Single(v => v.SequenceNumber == 2);
        Assert.NotEqual(victim, theirs.Id);
        Assert.Equal((real, "I", "M", relationships), (theirs.NameId!.Value, theirs.VictimType, theirs.Injuries, theirs.Relationships));
        Assert.Equal([("25", theirs.Id, "I"), ("33", theirs.Id, "M"), ("35", theirs.Id, relationships)],
            incident.FilledAnswers.Select(a => (a.Answer, a.EntryId, a.Value)).Order());
    }

    /// <summary>Two name records of the person were merged: nothing the merge says it moved from the one to the other leads to the arrest, the report or the filing.</summary>
    [Fact]
    public async Task A_merge_of_the_persons_name_records_no_longer_says_what_it_moved_on_what_they_are_taken_off()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filing = await FileAsync(caseId, r.PersonId, r.ArrestId);
        var (person, real) = (await CreateNameAsync("Quillfether", "Marlow", new DateTime(1990, 4, 21)), await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8)));
        await MergeAsync(survivor: person, retired: r.PersonId);
        await DeliverOutboxAsync();
        string[] onRecords = [NameMergeEntryKinds.Arrest, NameMergeEntryKinds.CaseFiling, NameMergeEntryKinds.IncidentOffender, NameMergeEntryKinds.Involvement,
            NameMergeEntryKinds.VehicleDriver, NameMergeEntryKinds.VehicleOwner];
        await using (var before = CreateDb())
            Assert.Equal(onRecords, (await before.NameMerges.SelectMany(m => m.Entries).Select(e => e.Kind).Distinct().ToListAsync()).Intersect(onRecords).Order(StringComparer.Ordinal));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, person, real);
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, person,
            Instruction: "Adviser: do.", InvolvementIds: [r.Suspect, r.Witness], IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real));
        await DecideAllAsync(orderId, report, CourtOrders.KeepRow);
        await LineAsync(orderId, caseId, person, real, CourtOrders.CaseRecord, instruction: "Adviser: do.");
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal((filing, real), await db.CaseFilings.Select(f => ValueTuple.Create(f.Id, f.DefendantNameId)).SingleAsync());
        Assert.Equal(1, await db.NameMerges.CountAsync());
        Assert.Empty((await db.NameMerges.SelectMany(m => m.Entries).Select(e => e.Kind).ToListAsync()).Intersect(onRecords));
    }

    [Fact]
    public async Task A_filing_on_a_case_of_its_own_line_is_against_whoever_was_arrested()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var own = await FileAsync(caseId, r.PersonId, r.ArrestId);
        var others = await FileAsync(caseId, r.OtherId, r.OtherArrestId);
        await DeliverOutboxAsync();
        var real = await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.PersonId, real);
        await LineAsync(orderId, caseId, r.PersonId, real, CourtOrders.CaseRecord, instruction: "Adviser: do.");
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(new Dictionary<Guid, Guid> { [own] = real, [others] = r.OtherId },
            await db.CaseFilings.ToDictionaryAsync(f => f.Id, f => f.DefendantNameId));
        Assert.Equal(2, await db.CaseFilings.SelectMany(f => f.Charges).CountAsync());
        Assert.Empty(await TracesAsync([r.PersonId], [.. OwnRecord, "NameInvolvements", "InvolvementReadModels", "IncidentOffenders", "VehicleInvolvements", "NameAliases",
            "CourtOrderLineInvolvements"]));
    }

    /// <summary>
    /// The filing says of no arrest that it is for it, and the report and its case are not on the order: who the defendant was is still not said anywhere beside it.
    /// </summary>
    [Fact]
    public async Task The_trail_of_a_filing_that_names_no_arrest_does_not_say_who_the_defendant_was()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var filing = await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, arrestId: null);
        await Send(new ExportFilingPacketCommand(filing, 1));
        await DeliverOutboxAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => NoEntryPutsThemOnAsync(r.NameId, filing)); // the packet's

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(real, (await db.CaseFilings.SingleAsync(f => f.Id == filing)).DefendantNameId);
        await NoEntryPutsThemOnAsync(r.NameId, filing, r.ArrestId);
        await NobodyIsSaidToBeAnotherAsync(r.NameId, real);
    }

    /// <summary>A filing against the wrong person keeps the packet that names the arrest beside them, on a report the arrest is off by now.</summary>
    [Fact]
    public async Task A_packet_that_names_the_arrest_beside_the_wrong_person_stops_the_line_when_the_arrest_is_off_its_report()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        await FileAndTakeOffReportAsync(r, OfArrest.File);
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, await RealAsync());

        Assert.Contains("Another filing that stays keeps the packet as it was sent", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    /// <summary>The person was arrested and cited on one report, somebody else takes their place on the arrest alone, and a filing does not say which of the two it is for.</summary>
    [Fact]
    public async Task A_filing_that_can_be_for_either_of_two_records_is_given_to_nobody_on_a_guess()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var citation = await CitationAsync(r.NameId, "CT-26-1", r.IncidentNumber);
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, arrestId: null);
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        var onCitation = await LineAsync(orderId, citation, r.NameId, type: CourtOrders.CitationRecord);
        await ConfirmAsync(orderId);

        Assert.Contains("the person's place on the two does not go to the same person", await RefusedForAsync(orderId), StringComparison.Ordinal);

        // With the same person on both there is nothing to choose.
        await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, onCitation, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.GivenFalsely,
            SubstituteNameId: (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.ArrestRecord).SubstituteNameId));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Equal((await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId, (await db.CaseFilings.SingleAsync()).DefendantNameId);
    }

    /// <summary>
    /// The person has two name records that nobody merged. The arrest is under the one and has an entry under the other; the arrest's line takes the other off it, and
    /// the report's line the one: they would be out of the report with their arrest still on it.
    /// </summary>
    [Fact]
    public async Task An_arrest_whose_line_takes_another_name_record_off_it_still_puts_the_person_on_the_report()
    {
        var r = await SharedReportAsync();
        var twin = await CreateNameAsync("Quillfeather", "Marlo", new DateTime(1990, 4, 12));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, r.ArrestId, twin, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await DeliverOutboxAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, twin, instruction: "Adviser: do.");
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            Instruction: "Adviser: do.", InvolvementIds: [r.Suspect, r.Witness], IdentityBasis: CourtOrders.GivenFalsely));
        await DecideAllAsync(orderId, report, CourtOrders.KeepRow);
        await ConfirmAsync(orderId);

        Assert.Contains("An arrest or a citation of the person that stays is on this report", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    /// <summary>What stands for a victim's name was given to them: whoever takes their place on the report does not get it.</summary>
    [Fact]
    public async Task A_pseudonym_is_not_given_to_somebody_else()
    {
        var r = await SharedReportAsync();
        await Send(new RecordVictimPseudonymCommand(await PutOnReportAsync(r.IncidentId, r.PersonId, "Victim"), "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var entries = new List<Guid>();
        await using (var db = CreateDb())
            entries.AddRange(await EntriesOf(db, r.IncidentId, r.PersonId).ToListAsync());
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.PersonId);
        var report = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            Instruction: "Adviser: do.", InvolvementIds: entries, IdentityBasis: CourtOrders.GivenFalsely,
            SubstituteNameId: await CreateNameAsync("Larkwright", "Tobin", new DateTime(1988, 8, 8))));
        await DecideAllAsync(orderId, report, CourtOrders.KeepRow);
        await ConfirmAsync(orderId);

        Assert.Contains("under a pseudonym", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    // ---- The copies that were made of it ----

    /// <summary>A copy given out with the arrest in it said who was arrested: its file goes, that it left stays, and one that was being prepared starts again.</summary>
    [Fact]
    public async Task Copies_that_carried_the_arrest_go_and_that_they_left_stays()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var issued = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueReleaseCopyAsync(issued);
        var draft = await DraftReleaseCopyAsync(r.IncidentId);
        var without = await DraftReleaseCopyAsync(await CreateIncidentAsync()); // of another report
        await IssueReleaseCopyAsync(without);
        await IssueBlotterAsync(r.ArrestId);
        await DeliverOutboxAsync();
        await using (var before = CreateDb())
            Assert.NotEmpty(await before.ReleaseCopies.SelectMany(c => c.Decisions).Where(d => d.ElementKey.Contains(r.ArrestId.ToString())).AsNoTracking().ToListAsync());
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
        await using var db = CreateDb();
        Assert.Equal([without], await db.ReleaseCopyFiles.IgnoreQueryFilters().Select(f => f.CopyId).ToListAsync());
        Assert.Equal((ReleaseCopies.Issued, ReleaseCopies.Discarded), (await db.ReleaseCopies.Where(c => c.Id == issued).Select(c => c.Status).SingleAsync(),
            await db.ReleaseCopies.Where(c => c.Id == draft).Select(c => c.Status).SingleAsync()));
        // What was decided on each about the arrest goes, with the digest of a name that can be guessed; what was decided about the rest of the report stays.
        var decided = await db.ReleaseCopies.AsNoTracking().Where(c => c.Id == issued).SelectMany(c => c.Decisions).Select(d => d.ElementKey).ToListAsync();
        Assert.NotEmpty(decided);
        Assert.Empty(await db.ReleaseCopies.SelectMany(c => c.Decisions).Where(d => d.ElementKey.Contains(r.ArrestId.ToString())).AsNoTracking().ToListAsync());
        Assert.Equal((1, 0), (await db.IssuedPublicOutputs.CountAsync(), await db.IssuedPublicOutputFiles.CountAsync()));
        Assert.Contains((await CopiesAsync(orderId)).Copies, c => c.Kind == CourtOrders.ReleasedCopy);
    }

    // ---- What points at the arrest ----

    /// <summary>A protection order is the court's: only where it names the wrong person too does it stop saying which arrest it came from.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_protection_order_keeps_its_arrest_unless_it_names_the_wrong_person_too(bool namedThem)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var protection = await PlantAsync("ProtectionOrders", ("RecordNumber", 9001L), ("ArrestId", r.ArrestId));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync(), protectionOrder: namedThem);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(namedThem ? null : r.ArrestId, await db.ProtectionOrders.IgnoreQueryFilters().Where(p => p.Id == protection).Select(p => p.ArrestId).SingleAsync());
    }

    /// <summary>
    /// A warrant for the person and a contact with them are records of their own and stay, but the arrest, the report and the case do not lead to them any
    /// more: beside whoever was arrested they would say who was taken for whom. Those of somebody else are left as they are.
    /// </summary>
    [Fact]
    public async Task A_warrant_for_the_person_and_a_contact_with_them_are_not_the_arrests_any_more()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var real = await RealAsync();
        var third = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var caseId = await OpenCaseAsync(r.IncidentId);
        async Task<(Guid Warrant, Guid Service, Guid Contact, Guid Link)> OfAsync(Guid person, long number)
        {
            var warrant = await PlantAsync("Warrants", ("RecordNumber", number), ("SubjectNameId", person), ("IncidentId", r.IncidentId), ("CaseId", caseId));
            var contact = await PlantAsync("FieldContacts", ("RecordNumber", number), ("ContactNumber", $"FC-{number}"));
            await PlantAsync("FieldContactPersons", ("FieldContactId", contact), ("NameId", person), ("Sequence", 1));
            return (warrant, await PlantAsync("WarrantServices", ("WarrantId", warrant), ("ArrestId", r.ArrestId)), contact,
                await PlantAsync("FieldContactLinks", ("FieldContactId", contact), ("RecordType", CourtOrders.ArrestRecord), ("RecordId", r.ArrestId)));
        }
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await LineAsync(orderId, r.IncidentId, r.NameId, real, CourtOrders.IncidentRecord);
        await LineAsync(orderId, caseId, r.NameId, real, CourtOrders.CaseRecord);
        var (theirs, others) = (await OfAsync(r.NameId, 9001), await OfAsync(third, 9002));
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null,
            [new(CourtOrders.WarrantRecord, theirs.Warrant), new(CourtOrders.FieldContactRecord, theirs.Contact), new(CourtOrders.FieldContactRecord, others.Contact)],
            CourtOrders.HandledByHand, "The court was asked."));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var warrants = await db.Warrants.IgnoreQueryFilters().Select(w => new { w.Id, w.SubjectNameId, w.IncidentId, w.CaseId }).ToDictionaryAsync(w => w.Id);
        Assert.Equal((r.NameId, null, null), (warrants[theirs.Warrant].SubjectNameId, warrants[theirs.Warrant].IncidentId, warrants[theirs.Warrant].CaseId));
        Assert.Equal((third, (Guid?)r.IncidentId, (Guid?)caseId), (warrants[others.Warrant].SubjectNameId, warrants[others.Warrant].IncidentId, warrants[others.Warrant].CaseId));
        var services = await db.Warrants.IgnoreQueryFilters().SelectMany(w => w.Services).Select(s => new { s.Id, s.ArrestId }).ToDictionaryAsync(s => s.Id, s => s.ArrestId);
        Assert.Equal((null, (Guid?)r.ArrestId), (services[theirs.Service], services[others.Service]));
        Assert.Equal([others.Link], await db.FieldContacts.IgnoreQueryFilters().SelectMany(c => c.Links).Select(l => l.Id).ToListAsync());
        Assert.Equal(2, await db.FieldContacts.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>What is written while the order is carried out is not left behind: the order waits, and nothing of it was done.</summary>
    [Theory]
    [InlineData("the person is on the arrest again")]
    [InlineData("a detail nobody decided about")]
    public async Task What_is_written_while_the_order_is_carried_out_stops_it(string written)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var third = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new SaveNameAliasCommand(third, null, null, "Harbin", "Oda", null, null, null));
        var orderId = await OrderedAsync(r, await RealAsync());
        Executor.BeforeCommit = written.StartsWith("the person", StringComparison.Ordinal)
            ? db => db.Database.ExecuteSqlAsync($"UPDATE \"Arrests\" SET \"NameId\" = {r.NameId} WHERE \"Id\" = {r.ArrestId}")
            : db => db.Database.ExecuteSqlAsync($"UPDATE \"NameAliases\" SET \"SourceOwnerType\" = {InvolvementOwnerTypes.Arrest}, \"SourceOwnerId\" = {r.ArrestId}");

        await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);

        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);
        Assert.Equal([], await TracesAsync([r.NameId, "Quillfeather"], OwnRecord));
    }

    /// <summary>The person's own name record is a line of its own, that goes once nothing else names them (D11).</summary>
    [Fact]
    public async Task The_persons_name_record_goes_with_the_same_order()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await DeliverOutboxAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, r.NameId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([r.NameId, "Quillfeather"], [.. MayNameIt, "CourtOrders"]));
        await using var db = CreateDb();
        Assert.Equal((Guid?)real, (await db.Arrests.SingleAsync(a => a.Id == r.ArrestId)).NameId);
    }

    // ---- Helpers ----

    /// <summary>A final order, confirmed, that takes the person off the arrest.</summary>
    private async Task<Guid> OrderedAsync(Record r, Guid? substitute, string basis = CourtOrders.GivenFalsely)
    {
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, substitute, basis: basis);
        await ConfirmAsync(orderId);
        return orderId;
    }

    private async Task DecideAllAsync(Guid orderId, Guid lineId, string decision) =>
        await DecideAsync(orderId, lineId, [.. (await RowsAsync(orderId, lineId)).Rows.Select(d => (d.RowId, decision))]);

    private async Task<string> RefusedForAsync(Guid orderId)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.DoesNotContain("Quillfeather", refused.Message, StringComparison.OrdinalIgnoreCase);
        return refused.Message;
    }

    /// <summary>What the arrest tells the state of the arrestee.</summary>
    private async Task SetReportedAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NibrsAge, "36").SetProperty(a => a.NibrsSex, "M")
            .SetProperty(a => a.NibrsRace, "W").SetProperty(a => a.NibrsEthnicity, "N").SetProperty(a => a.NibrsResidentStatus, "R"));
    }

    /// <summary>Nothing in the trail, the events, the journal or the counts puts the one beside the other: that one was taken for the other is the order's to say.</summary>
    private async Task NobodyIsSaidToBeAnotherAsync(Guid person, Guid substitute)
    {
        static bool Says(string? text, Guid id) => text?.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase) == true;
        await using var db = CreateDb();
        foreach (var row in await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync())
        {
            var text = $"{row.AggregateId} {row.RestrictedRecordId} {row.Message} {row.Payload} {string.Join(' ', row.Subjects.Select(s => s.RecordId))}";
            Assert.False(Says(text, person) && Says(text, substitute), $"{row.EventType}: {row.Message}");
        }
        foreach (var message in await db.OutboxMessages.AsNoTracking().ToListAsync())
            Assert.False(Says(message.Content, person) && Says(message.Content, substitute), message.Type);
        await using var accounts = CreateAccountsDb();
        foreach (var entry in await accounts.CourtOrderJournalEntries.AsNoTracking().ToListAsync())
            Assert.False(Says(entry.Content, person), "The journal names who was wrongly named.");
    }
}
