using System.Data.Common;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Postgres;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Npgsql;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 6, D19: counts of storage locations through their handlers, on SQLite and on a real PostgreSQL (whose database
/// here is built by the migrations, so the triggers are there). Each outcome of a scan and of completion; an audit's independence;
/// one open count of a location at a time, two opened at once included; a scan and a completion at the same moment; a counted
/// location that cannot move; a location's code that cannot change while a scan or its label first uses it; another agency's tag; and that nothing changes or removes a line, or a closed count. The scenarios run
/// as the tests of <see cref="SqliteEvidenceInventoryTests"/> and <see cref="PostgresEvidenceInventoryTests"/>. Who may do what over
/// HTTP is <c>EvidenceInventoryApiTests</c>'s; what a reader sees of an item they may not see, <see cref="EvidenceVisibilityTests"/>'s.
/// </summary>
public abstract class EvidenceInventoryScenarios : IDisposable
{
    protected static readonly Guid Jurisdiction = Guid.NewGuid();
    protected static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid OtherAgency = Guid.NewGuid();
    protected readonly TestCustodyKeys Keys = new();

    // Everything recorded at Start is before any count here, which opens now.
    private static readonly DateTime Start = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);

    /// <summary>A seeded user: who they are, and the evidence permissions they hold.</summary>
    protected sealed record User(EvidencePerson Person, Guid AgencyId, params string[] Holds) : ITenantProvider, ICurrentUserContext
    {
        public Guid Id => Person.UserId;
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetAgencyId() => AgencyId;
        public Guid GetUserId() => Id;
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => Holds.Contains(permission);
        public PermissionScope? ScopeOf(string permission) =>
            !HasPermission(permission) ? null : permission == Permissions.EvidenceRead ? ReadScope : PermissionScope.Agency;
        public PermissionScope ReadScope { get; init; } = PermissionScope.Agency;
        public bool IsActive { get; init; } = true;
        public bool IsDemoUser => false;
    }

    private static User Person(string name, Guid agency, params string[] holds) => new(new EvidencePerson(Guid.NewGuid(), name, null), agency, holds);

    private static readonly User Officer = Person("Officer Quill", Agency, Permissions.EvidenceRead);
    protected static readonly User Tech = Person("Tech Marsh", Agency, Permissions.EvidenceRead, Permissions.EvidenceCustody);
    private static readonly User Tech2 = Person("Tech Ruiz", Agency, Permissions.EvidenceRead, Permissions.EvidenceCustody);
    private static readonly User Clerk = Person("Clerk Hale", Agency, Permissions.EvidenceRead, Permissions.EvidenceManage, Permissions.RecordsPrint);
    private static readonly User Auditor = Person("Auditor Bell", Agency, Permissions.EvidenceRead, Permissions.EvidenceAudit);
    private static readonly User Commander = Person("Cmdr. Voss", Agency, Permissions.EvidenceRead, Permissions.EvidenceAudit);
    private static readonly User OtherTech = Person("Tech Elsewhere", OtherAgency, Permissions.EvidenceRead, Permissions.EvidenceCustody);
    private static readonly User Retired = Person("Tech Oakes", Agency, Permissions.EvidenceRead, Permissions.EvidenceCustody) with { IsActive = false };
    private static readonly User[] Everyone = [Officer, Tech, Tech2, Clerk, Auditor, Commander, OtherTech, Retired];

    public void Dispose() => Keys.Dispose();

    /// <summary>How long a real PostgreSQL lets a statement of this scenario run, its rows read included; 0 is no limit.</summary>
    protected int StatementSeconds { get; private set; }

    /// <summary>A context of this database for <paramref name="user"/>, its options built with <paramref name="interceptors"/>.</summary>
    protected abstract AppDbContext CreateContext(ITenantProvider user, params IInterceptor[] interceptors);

    /// <summary>Runs something once, just before the context's first save: what someone else saved between a handler's reads and its save.</summary>
    private sealed class JustBeforeSaving(Func<Task> work, Func<DbContext, bool>? when = null) : SaveChangesInterceptor
    {
        private Func<Task>? _work = work;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if ((when is null || when(eventData.Context!)) && Interlocked.Exchange(ref _work, null) is { } once)
                await once();
            return result;
        }
    }

    /// <summary>
    /// Runs something once, before the first read that follows a read of <paramref name="table"/>: what someone else saved just after
    /// a handler looked for an open count, or at the items in the room.
    /// </summary>
    private sealed class JustAfterReading(string table, Func<Task> work) : DbCommandInterceptor
    {
        private Func<Task>? _work = work;
        private bool _looked;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_looked && Interlocked.Exchange(ref _work, null) is { } once)
                await once();
            _looked |= command.CommandText.Contains($"\"{table}\"", StringComparison.Ordinal);
            return result;
        }
    }

    // ---- The handlers, as a user ----

    private sealed class Directory : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(Everyone.Where(u => u.AgencyId == agencyId)
                .Select(u => new AgencyUserDto(u.Id, u.Person.Name, null, u.IsActive, u.Holds)).ToList());

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>A user's roles here are the permissions they hold.</summary>
    private sealed class HeldAsRoles : IAgencyRolePermissions
    {
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => isInRole(permission);
        public IReadOnlySet<string> For(Guid agencyId, string role) => new HashSet<string> { role };
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class AllModules : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => true;
        public bool IsEnabled(Guid agencyId, string moduleKey) => true;
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    private static TestUserNames Names() => new(Everyone.ToDictionary(u => u.Id, u => u.Person.Name));

    private async Task<EvidenceInventoryOpened> OpenAsync(User by, EvidenceInventoryKind kind, Guid locationId, User? conductor = null, User? witness = null,
        Func<Task>? justBeforeSaving = null, Func<Task>? justAfterChecking = null, Func<Task>? justAfterReadingTheItems = null)
    {
        await using var db = justAfterChecking is not null ? CreateContext(by, new JustAfterReading("EvidenceInventories", justAfterChecking))
            : justAfterReadingTheItems is not null ? CreateContext(by, new JustAfterReading("EvidenceItems", justAfterReadingTheItems))
            : Context(by, justBeforeSaving);
        return await new OpenEvidenceInventoryHandler(db, by, by, new AllModules(), Names(), new Directory(), new HeldAsRoles(), null!)
            .Handle(new OpenEvidenceInventoryCommand(kind, locationId, conductor?.Id, witness?.Id), CancellationToken.None);
    }

    private async Task<EvidenceInventoryScansRecorded> ScanAsync(User by, Guid count, Guid locationId, string[] tags, Func<Task>? justBeforeSaving = null)
    {
        await using var db = Context(by, justBeforeSaving);
        return await new RecordInventoryScansHandler(db, by, by, new AllModules(), Names())
            .Handle(new RecordInventoryScansCommand(count, locationId, tags), CancellationToken.None);
    }

    private async Task CompleteAsync(User by, Guid count, Func<Task>? justBeforeSaving = null)
    {
        await using var db = Context(by, justBeforeSaving);
        await new CompleteEvidenceInventoryHandler(db, by, by, new AllModules(), Names()).Handle(new CompleteEvidenceInventoryCommand(count), CancellationToken.None);
    }

    private async Task CancelAsync(User by, Guid count)
    {
        await using var db = Context(by);
        await new CancelEvidenceInventoryHandler(db, by, by, new AllModules(), Names())
            .Handle(new CancelEvidenceInventoryCommand(count, "Fire alarm"), CancellationToken.None);
    }

    private async Task<EvidenceInventoryDto?> ReadAsync(User by, Guid count, EvidenceInventoryShow show = EvidenceInventoryShow.All, int page = 1, int pageSize = 200)
    {
        await using var db = Context(by);
        return await new GetEvidenceInventoryHandler(db, by, by).Handle(new GetEvidenceInventoryQuery(count, show, page, pageSize), CancellationToken.None);
    }

    private AppDbContext Context(User by, Func<Task>? justBeforeSaving = null) =>
        justBeforeSaving is null ? CreateContext(by) : CreateContext(by, new JustBeforeSaving(justBeforeSaving));

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    // ---- The property room ----

    private async Task<Guid> LocationAsync(string code, Guid? parentId = null, User? by = null)
    {
        await using var db = Context(by ?? Tech);
        return await new CreateEvidenceLocationHandler(db, by ?? Tech).Handle(
            new CreateEvidenceLocationCommand(code, code + " place", EvidenceLocationKind.Shelf, false, null, 0, parentId), CancellationToken.None);
    }

    /// <summary>MAIN with a vault, a shelf and bulk storage in it, and the lot beside it.</summary>
    private sealed record Room(Guid Main, Guid Vault, Guid Shelf, Guid Bulk, Guid Lot);

    private async Task<Room> RoomAsync()
    {
        var main = await LocationAsync("MAIN");
        return new Room(main, await LocationAsync("VAULT", main), await LocationAsync("SHELF", main), await LocationAsync("BULK", main), await LocationAsync("LOT"));
    }

    private static async Task<EvidencePlace> PlaceAsync(AppDbContext db, Guid locationId)
    {
        var location = await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == locationId);
        return new EvidencePlace(location.Id, $"{location.Code} {location.Name}", location.IsTemporary, location.IsActive);
    }

    /// <summary>
    /// An item the officer submitted in the past to <paramref name="by"/> (the technician unless named), who accepted it into
    /// <paramref name="locationId"/> then; returns its id.
    /// </summary>
    private async Task<Guid> ItemAsync(string tag, Guid locationId, User? by = null, DateTime? at = null)
    {
        by ??= Tech;
        await using var db = Context(by);
        var property = new PropertyItem(Jurisdiction, by.AgencyId, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07",
            SerialNumberState = PropertySerialStates.None,
            Description = "A backpack",
        });
        db.PropertyItems.Add(property);
        var report = await TestReports.SaveIncidentAsync(db, Jurisdiction, by.AgencyId);
        var intake = new EvidenceIntake(Jurisdiction, by.AgencyId, tag, property.Id, InvolvementOwnerTypes.Incident, report, 1,
            ReportPropertySnapshot.Of(property, Officer.Id),
            new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, EvidenceRetentionClasses.General, null, null),
            new EvidenceStateRules([], false, false), new EvidencePackage(1, "PaperBag", "S-1", null, null, null), null);
        var when = at ?? Start;
        var (item, submitted) = EvidenceItem.TakeIn(intake, EvidenceDropOff.ToCustodian(by.Person), null, new EvidenceAct(Officer.Person, when));
        var accepted = item.Accept(await PlaceAsync(db, locationId), item.Package, sealIntact: true, new EvidenceAct(by.Person, when.AddMinutes(1)));
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.AddRange(submitted, accepted);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task ActAsync(Guid itemId, Func<EvidenceItem, AppDbContext, Task<EvidenceCustodyEvent>> act, User? by = null)
    {
        await using var db = Context(by ?? Tech);
        var item = await db.EvidenceItems.SingleAsync(i => i.Id == itemId);
        db.EvidenceCustodyEvents.Add(await act(item, db));
        await db.SaveChangesAsync();
    }

    /// <summary>Corrects the item's last act of <paramref name="kind"/>: where it really went, or nowhere, which sets the act aside.</summary>
    private Task CorrectAsync(Guid itemId, EvidenceCustodyKind kind, Guid? to, User? by = null) => ActAsync(itemId, async (i, db) =>
    {
        var chain = await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == itemId).OrderBy(e => e.Sequence).ToListAsync();
        return i.Correct(chain, chain.Last(e => e.Kind == kind).Id, null, to is { } place ? EvidenceEndpoint.At(await PlaceAsync(db, place)) : null, NowBy(by ?? Tech));
    }, by);

    private static EvidenceAct NowBy(User by) => new(by.Person, DateTime.UtcNow, Reason: "In a test");

    private Task MoveAsync(Guid itemId, Guid to, User? by = null) =>
        ActAsync(itemId, async (i, db) => i.Move(await PlaceAsync(db, to), NowBy(by ?? Tech)), by);

    private Task CheckOutAsync(Guid itemId, User by) =>
        ActAsync(itemId, (i, _) => Task.FromResult(i.CheckOut(by.Person, "Court", new DateOnly(2099, 1, 15), NowBy(by))), by);

    // ---- What a count finds ----

    public async Task A_count_says_where_each_tag_was_found_and_changes_no_item()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-FOUND", room.Vault);
        await ItemAsync("EV-ELSEWHERE", room.Bulk);
        await ItemAsync("EV-MISSING", room.Shelf);
        var moved = await ItemAsync("EV-MOVED", room.Shelf);
        var back = await ItemAsync("EV-BACK", room.Shelf);
        var reported = await ItemAsync("EV-REPORTED", room.Shelf);
        await ItemAsync("EV-LOT", room.Lot);
        var outside = await ItemAsync("EV-OUT", room.Shelf);
        await CheckOutAsync(outside, Tech);
        var theirShelf = await LocationAsync("SHELF", by: OtherTech);
        await ItemAsync("EV-THEIRS", theirShelf, OtherTech);

        var opened = await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main, witness: Officer);
        Assert.Equal(6, opened.ExpectedCount);
        Assert.True(opened.RecordNumber >= 80000);

        Assert.Equal([("EV-FOUND", EvidenceInventoryResult.Found)], Of(await ScanAsync(Tech, opened.Id, room.Vault, ["ev-found"])));
        var shelf = await ScanAsync(Tech2, opened.Id, room.Shelf, ["EV-ELSEWHERE", "EV-LOT", "EV-OUT", "EV-THEIRS", "NO-SUCH-TAG", "EV-LOT"]);
        Assert.Equal(5, shelf.LinesAdded);
        // Another agency's tag reads as one that does not exist.
        Assert.Equal([("EV-ELSEWHERE", EvidenceInventoryResult.FoundElsewhere), ("EV-LOT", EvidenceInventoryResult.Unexpected),
            ("EV-OUT", EvidenceInventoryResult.Unexpected), ("EV-THEIRS", EvidenceInventoryResult.UnknownTag), ("NO-SUCH-TAG", EvidenceInventoryResult.UnknownTag)], Of(shelf));
        // The same batch again, its answer lost: nothing added.
        var again = await ScanAsync(Tech2, opened.Id, room.Shelf, ["EV-ELSEWHERE", "EV-LOT", "EV-OUT", "EV-THEIRS", "NO-SUCH-TAG"]);
        Assert.Equal((0, Of(shelf)), (again.LinesAdded, Of(again)), new SameTags());

        // Before it is completed, what no scan found is still to find.
        var open = (await ReadAsync(Tech, opened.Id, EvidenceInventoryShow.StillToFind))!;
        Assert.Equal(["EV-BACK", "EV-MISSING", "EV-MOVED", "EV-REPORTED"], open.Lines.Items.Select(l => l.TagNumber));
        Assert.Equal((4, 0, 5, (int?)null), (open.Totals.StillToFind, open.Totals.Missing, open.Totals.Discrepancies, await DiscrepanciesAsync(opened.Id)));

        // During the count: one is moved within the room, one goes out and comes back, and one is reported missing, which moves nothing.
        await MoveAsync(moved, room.Bulk);
        await MoveAsync(back, room.Bulk);
        await MoveAsync(back, room.Shelf);
        await ActAsync(reported, (i, _) => Task.FromResult(i.ReportMissing(NowBy(Tech))));

        var chains = await EventsAsync();
        await CompleteAsync(Tech, opened.Id);
        Assert.Equal(chains, await EventsAsync());

        var done = (await ReadAsync(Tech, opened.Id))!;
        Assert.Equal(new Dictionary<string, EvidenceInventoryResult>
        {
            ["EV-BACK"] = EvidenceInventoryResult.MovedDuringCount,
            ["EV-ELSEWHERE"] = EvidenceInventoryResult.FoundElsewhere,
            ["EV-FOUND"] = EvidenceInventoryResult.Found,
            ["EV-LOT"] = EvidenceInventoryResult.Unexpected,
            ["EV-MISSING"] = EvidenceInventoryResult.Missing,
            ["EV-MOVED"] = EvidenceInventoryResult.MovedDuringCount,
            ["EV-OUT"] = EvidenceInventoryResult.Unexpected,
            ["EV-REPORTED"] = EvidenceInventoryResult.Missing,
            ["EV-THEIRS"] = EvidenceInventoryResult.UnknownTag,
            ["NO-SUCH-TAG"] = EvidenceInventoryResult.UnknownTag,
        }, done.Lines.Items.ToDictionary(l => l.TagNumber, l => l.Result));
        Assert.Equal(new EvidenceInventoryTotalsDto(0, 1, 1, 2, 2, 2, 2, 7), done.Totals);
        Assert.Equal((7, EvidenceInventoryStatus.Completed, Tech.Person.Name, Officer.Person.Name),
            (await DiscrepanciesAsync(opened.Id), done.Status, done.ClosedByName, done.WitnessName));
        Assert.Equal(["EV-ELSEWHERE", "EV-LOT", "EV-MISSING", "EV-OUT", "EV-REPORTED", "EV-THEIRS", "NO-SUCH-TAG"],
            (await ReadAsync(Tech, opened.Id, EvidenceInventoryShow.Discrepancies))!.Lines.Items.Select(l => l.TagNumber));
        // Nothing of the other agency's item is named: its line holds the tag alone.
        var theirs = done.Lines.Items.Single(l => l.TagNumber == "EV-THEIRS");
        Assert.Null(theirs.Item);
        await using (var db = Context(Tech))
            Assert.Null((await db.EvidenceInventoryLines.AsNoTracking().SingleAsync(l => l.TagNumber == "EV-THEIRS")).EvidenceItemId);

        // Resolved by an ordinary custody act later: the count says what it said, and shows where the item is now.
        var misplaced = done.Lines.Items.Single(l => l.TagNumber == "EV-ELSEWHERE").Item!;
        Assert.Equal((room.Bulk, room.Bulk), (misplaced.LocationIdThen, misplaced.LocationIdNow));
        await MoveAsync(misplaced.Id, room.Shelf);
        var after = (await ReadAsync(Tech, opened.Id, EvidenceInventoryShow.Discrepancies))!.Lines.Items.Single(l => l.TagNumber == "EV-ELSEWHERE");
        Assert.Equal((EvidenceInventoryResult.FoundElsewhere, room.Bulk, room.Shelf), (after.Result, after.Item!.LocationIdThen, after.Item.LocationIdNow));

        // A page at a time, in tag order, with the whole count's totals.
        var second = (await ReadAsync(Tech, opened.Id, page: 2, pageSize: 4))!;
        Assert.Equal((10, 2, 7), (second.Lines.TotalCount, second.Lines.PageNumber, second.Totals.Discrepancies));
        Assert.Equal(["EV-MISSING", "EV-MOVED", "EV-OUT", "EV-REPORTED"], second.Lines.Items.Select(l => l.TagNumber));
    }

    /// <summary>A tag scanned again is what its last scan found; and one put away in the counted place after opening is simply found.</summary>
    public async Task A_tag_is_what_its_last_scan_found()
    {
        var room = await RoomAsync();
        var item = await ItemAsync("EV-1001", room.Vault);
        var lateItem = await ItemAsync("EV-1002", room.Lot);
        var count = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)).Id;
        Assert.Equal([("EV-1001", EvidenceInventoryResult.FoundElsewhere)], Of(await ScanAsync(Tech, count, room.Shelf, ["EV-1001"])));
        // Put where it was found by a custody act, and scanned there again.
        await MoveAsync(item, room.Shelf);
        await MoveAsync(lateItem, room.Shelf);
        Assert.Equal([("EV-1001", EvidenceInventoryResult.Found), ("EV-1002", EvidenceInventoryResult.Found)],
            Of(await ScanAsync(Tech, count, room.Shelf, ["EV-1001", "EV-1002"])));
        await CompleteAsync(Tech, count);
        var read = (await ReadAsync(Tech, count))!;
        Assert.Equal(new EvidenceInventoryTotalsDto(0, 2, 0, 0, 0, 0, 0, 0), read.Totals);
        Assert.Equal(1, read.ExpectedCount);

        // Only the counted locations are scanned in.
        var vaultOnly = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)).Id;
        Assert.Equal(EvidenceInventory.ScanLocationCode, await RefusedAsync(() => ScanAsync(Tech, vaultOnly, room.Shelf, ["EV-1001"])));
        Assert.Equal("evidence.location.unknown", await RefusedAsync(() => ScanAsync(Tech, vaultOnly, Guid.NewGuid(), ["EV-1001"])));
    }

    /// <summary>
    /// What was not scanned is explained only by an act that stands and put it somewhere else: not by a move corrected away, nor by
    /// reporting it missing and found where it was.
    /// </summary>
    public async Task An_act_that_was_set_aside_or_left_the_item_in_place_does_not_explain_a_missing_item()
    {
        var room = await RoomAsync();
        var undone = await ItemAsync("EV-UNDONE", room.Shelf);
        var redone = await ItemAsync("EV-REDONE", room.Shelf);
        var refound = await ItemAsync("EV-REFOUND", room.Shelf);
        var refiled = await ItemAsync("EV-REFILED", room.Shelf);
        var corrected = await ItemAsync("EV-CORRECTED", room.Shelf);
        var lost = await ItemAsync("EV-LOST", room.Shelf);
        var count = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)).Id;

        await MoveAsync(undone, room.Bulk);
        await CorrectAsync(undone, EvidenceCustodyKind.Moved, to: null);
        await MoveAsync(redone, room.Bulk);
        await CorrectAsync(redone, EvidenceCustodyKind.Moved, to: room.Vault);
        foreach (var (item, into) in new[] { (refound, room.Shelf), (refiled, room.Bulk) })
        {
            await ActAsync(item, (i, _) => Task.FromResult(i.ReportMissing(NowBy(Tech))));
            await ActAsync(item, async (i, db) => i.Found(await PlaceAsync(db, into), NowBy(Tech)));
        }
        await CorrectAsync(refiled, EvidenceCustodyKind.Found, to: room.Shelf); // found where it was, after all
        await CorrectAsync(corrected, EvidenceCustodyKind.Accepted, to: room.Lot); // never was on the shelf
        await MoveAsync(lost, room.Bulk);
        await ActAsync(lost, (i, _) => Task.FromResult(i.ReportMissing(NowBy(Tech))));
        await ActAsync(lost, async (i, db) => i.ConfirmMissing(
            await db.EvidenceCustodyEvents.SingleAsync(e => e.EvidenceItemId == lost && e.Kind == EvidenceCustodyKind.ReportedMissing), NowBy(Tech2)), Tech2);

        await CompleteAsync(Tech, count);
        Assert.Equal(new Dictionary<string, EvidenceInventoryResult>
        {
            ["EV-CORRECTED"] = EvidenceInventoryResult.MovedDuringCount,
            ["EV-LOST"] = EvidenceInventoryResult.Missing,
            ["EV-REDONE"] = EvidenceInventoryResult.MovedDuringCount,
            ["EV-REFILED"] = EvidenceInventoryResult.Missing,
            ["EV-REFOUND"] = EvidenceInventoryResult.Missing,
            ["EV-UNDONE"] = EvidenceInventoryResult.Missing,
        }, (await ReadAsync(Tech, count))!.Lines.Items.ToDictionary(l => l.TagNumber, l => l.Result));
        Assert.Equal(4, await DiscrepanciesAsync(count));
    }

    // ---- Audits (D19) ----

    /// <summary>A location's own completed audit still counts after the location has been moved, empty, and filled again.</summary>
    public async Task A_locations_last_audit_still_counts_once_the_location_has_moved()
    {
        var room = await RoomAsync();
        var item = await ItemAsync("EV-2050", room.Lot);
        await CompleteAsync(Auditor, (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Lot)).Id);
        await MoveAsync(item, room.Shelf, Tech2);
        await using (var db = Context(Tech))
        {
            var lot = await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == room.Lot);
            await new MoveEvidenceLocationHandler(db, Tech).Handle(new MoveEvidenceLocationCommand(room.Lot, room.Main, lot.Version), CancellationToken.None);
        }
        await MoveAsync(item, room.Lot, Tech2);

        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Lot, witness: Tech2)));
        await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Lot, witness: Tech);
    }

    /// <summary>A correction can take an item out of the room without an event that says it left: it is handling it all the same.</summary>
    public async Task A_correction_that_takes_an_item_out_of_the_room_is_handling_it()
    {
        var room = await RoomAsync();
        var accepted = await ItemAsync("EV-2101", room.Shelf);
        var moved = await ItemAsync("EV-2102", room.Lot);
        await MoveAsync(moved, room.Shelf);
        var elsewhere = await ItemAsync("EV-2103", room.Lot);
        async Task AuditedAsync() => await CompleteAsync(Auditor, (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main)).Id);
        async Task<Guid> WithTechAsWitnessAsync() => (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main, witness: Tech)).Id;

        await AuditedAsync();
        await CancelAsync(Auditor, await WithTechAsWitnessAsync());
        await CorrectAsync(accepted, EvidenceCustodyKind.Accepted, to: room.Lot);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(WithTechAsWitnessAsync));

        await AuditedAsync();
        await CancelAsync(Auditor, await WithTechAsWitnessAsync());
        await CorrectAsync(moved, EvidenceCustodyKind.Moved, to: null);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(WithTechAsWitnessAsync));

        // A correction of what was never in the room is not.
        await AuditedAsync();
        await CorrectAsync(elsewhere, EvidenceCustodyKind.Accepted, to: await LocationAsync("YARD"));
        await CancelAsync(Auditor, await WithTechAsWitnessAsync());
    }

    public async Task An_audit_is_by_people_who_recorded_nothing_on_its_items_since_the_last_completed_one()
    {
        var room = await RoomAsync();
        var item = await ItemAsync("EV-2001", room.Vault);
        await ItemAsync("EV-2002", room.Lot, Tech2);
        var auditingTech = Tech with { Holds = [.. Tech.Holds, Permissions.EvidenceAudit] };
        var auditingTech2 = Tech2 with { Holds = [.. Tech2.Holds, Permissions.EvidenceAudit] };

        // The technician accepted the item: no audit of the room or of the vault by them, as conductor or as witness, nor with the
        // officer who submitted it. An inventory by the same person is fine.
        foreach (var location in new[] { room.Main, room.Vault })
        {
            Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(auditingTech, EvidenceInventoryKind.Audit, location)));
            Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(Auditor, EvidenceInventoryKind.Audit, location, witness: Tech)));
            Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(Auditor, EvidenceInventoryKind.Audit, location, witness: Officer)));
        }
        await CancelAsync(Tech, (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main, witness: Officer)).Id);
        // Having handled only what is elsewhere, or nothing in an empty shelf, does not matter.
        await CancelAsync(Auditor, (await OpenAsync(auditingTech2, EvidenceInventoryKind.Audit, room.Main)).Id);
        await CancelAsync(Auditor, (await OpenAsync(auditingTech, EvidenceInventoryKind.Audit, room.Shelf)).Id);

        // An audit of the vault completed by someone independent: from then on the technician may audit the vault, and still not the room.
        var first = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Vault, witness: Commander)).Id;
        await ScanAsync(Auditor, first, room.Vault, ["EV-2001"]);
        await CompleteAsync(Auditor, first);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(auditingTech, EvidenceInventoryKind.Audit, room.Main)));
        await CancelAsync(Auditor, (await OpenAsync(auditingTech, EvidenceInventoryKind.Audit, room.Vault)).Id);

        // One act since, and no more: though the act took the item out of the vault altogether.
        await CheckOutAsync(item, auditingTech);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(auditingTech, EvidenceInventoryKind.Audit, room.Vault)));

        // An audit of the room is one of the vault too. A cancelled one is not an audit.
        await CancelAsync(Auditor, (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main)).Id);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(auditingTech, EvidenceInventoryKind.Audit, room.Vault)));
        await CompleteAsync(Auditor, (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main)).Id);
        await CancelAsync(Auditor, (await OpenAsync(auditingTech, EvidenceInventoryKind.Audit, room.Vault)).Id);
    }

    public async Task An_audit_whose_conductor_or_witness_handles_an_item_meanwhile_is_cancelled_not_completed()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-3000", room.Vault);
        var auditingTech2 = Tech2 with { Holds = [.. Tech2.Holds, Permissions.EvidenceAudit] };
        var audit = (await OpenAsync(Commander, EvidenceInventoryKind.Audit, room.Main, conductor: Auditor, witness: Tech2)).Id;
        // The conductor alone scans and completes it; whoever opened it does not.
        Assert.Equal(EvidenceInventory.NotConductorCode, await RefusedAsync(() => ScanAsync(Commander, audit, room.Vault, ["EV-3000"])));
        Assert.Equal(EvidenceInventory.NotConductorCode, await RefusedAsync(() => CompleteAsync(auditingTech2, audit)));
        await ScanAsync(Auditor, audit, room.Vault, ["EV-3000"]);

        // The witness accepts an item into the room during the audit.
        await ItemAsync("EV-3001", room.Shelf, Tech2, DateTime.UtcNow);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => CompleteAsync(Auditor, audit)));
        Assert.Equal(EvidenceInventoryStatus.Open, (await ReadAsync(Auditor, audit))!.Status);
        await CancelAsync(Commander, audit);
        var cancelled = (await ReadAsync(Auditor, audit))!;
        Assert.Equal((EvidenceInventoryStatus.Cancelled, "Fire alarm", Commander.Person.Name), (cancelled.Status, cancelled.CancelReason, cancelled.ClosedByName));
        Assert.Equal(1, cancelled.Totals.Found);
    }

    /// <summary>
    /// What the conductor and the witness did before an audit was judged as it opened: someone else moving in an item they handled
    /// long ago does not leave the audit to be cancelled. What they do themselves during it still does, that item included.
    /// </summary>
    public async Task An_item_moved_in_during_an_audit_does_not_make_an_old_act_spoil_it()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-3100", room.Vault, Tech);
        var old = await ItemAsync("EV-3101", room.Lot, Tech2);
        var first = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main, witness: Tech2)).Id;
        await MoveAsync(old, room.Shelf);
        await CompleteAsync(Auditor, first);
        Assert.Equal(EvidenceInventoryStatus.Completed, (await ReadAsync(Auditor, first))!.Status);

        var back = await ItemAsync("EV-3102", room.Lot, Tech2);
        var second = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main, witness: Tech2)).Id;
        await MoveAsync(back, room.Shelf);
        await CheckOutAsync(back, Tech2);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => CompleteAsync(Auditor, second)));
    }

    /// <summary>An act saved while an audit is being opened is one done after it opened: the next audit counts it as handling.</summary>
    public async Task An_act_saved_as_an_audit_opens_is_not_before_it()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-3200", room.Vault, Tech2);
        var item = await ItemAsync("EV-3201", room.Lot, Tech2);
        var first = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main, justAfterReadingTheItems: () => MoveAsync(item, room.Vault))).Id;
        Assert.Equal(1, (await ReadAsync(Auditor, first))!.ExpectedCount);
        await CompleteAsync(Auditor, first);
        Assert.Equal(EvidenceInventory.NotIndependentCode, await RefusedAsync(() => OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main, witness: Tech)));
        await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main, witness: Tech2);
    }

    /// <summary>Someone who reads their own evidence only reads the inventories they took part in, and no other. An inactive user is named to none.</summary>
    public async Task An_inventory_is_read_by_who_took_part_in_it_and_names_active_people_only()
    {
        var room = await RoomAsync();
        var item = await ItemAsync("EV-3300", room.Vault);
        var own = Officer with { ReadScope = PermissionScope.Own };
        var witnessed = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault, witness: Officer)).Id;
        var other = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Shelf)).Id;
        Assert.Equal("EV-3300", Assert.Single((await ReadAsync(own, witnessed))!.Lines.Items).TagNumber);
        Assert.Null(await ReadAsync(own, other));
        Assert.NotNull(await ReadAsync(Officer, other));
        await using (var db = Context(own))
        {
            var listed = await new GetEvidenceInventoriesPageHandler(db, own, own, new AllModules()).Handle(new GetEvidenceInventoriesPageQuery(), CancellationToken.None);
            Assert.Equal(witnessed, Assert.Single(listed.Items).Id);
        }

        Assert.Equal("evidence.person.inactive", await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Bulk, conductor: Retired)));
        Assert.Equal("evidence.person.inactive", await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Bulk, witness: Retired)));
        Assert.Equal("evidence.person.inactive", await RefusedAsync(() => OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Bulk, witness: Retired)));
    }

    public async Task Each_kind_is_run_and_read_by_those_who_hold_its_permission()
    {
        var room = await RoomAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OpenAsync(Auditor, EvidenceInventoryKind.Inventory, room.Main));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OpenAsync(Tech, EvidenceInventoryKind.Audit, room.Main));
        // Someone named to conduct it could not.
        Assert.Equal("evidence.person.cannot-act", await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main, conductor: Auditor)));
        Assert.Equal("evidence.person.unknown", await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main, witness: OtherTech)));
        Assert.Equal(EvidenceInventory.WitnessCode, await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main, witness: Tech)));

        // An audit is not there for a technician, by any act; an inventory is there for an auditor to read, not to run.
        var audit = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Vault)).Id;
        Assert.Null(await ReadAsync(Tech, audit));
        foreach (var act in new Func<Task>[] { () => ScanAsync(Tech, audit, room.Vault, ["EV-1"]), () => CompleteAsync(Tech, audit), () => CancelAsync(Tech, audit) })
            Assert.Equal(EvidenceInventoryRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);
        var inventory = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Shelf, conductor: Tech2)).Id;
        Assert.Equal(Tech2.Person.Name, (await ReadAsync(Auditor, inventory))!.ConductorName);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ScanAsync(Auditor, inventory, room.Shelf, ["EV-1"]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CompleteAsync(Auditor, inventory));

        // Another agency's are never found.
        Assert.Null(await ReadAsync(OtherTech, inventory));
        Assert.Equal(EvidenceInventoryRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => CancelAsync(OtherTech, inventory))).Message);
        Assert.Equal("evidence.location.unknown", await RefusedAsync(() => OpenAsync(OtherTech, EvidenceInventoryKind.Inventory, room.Main)));

        await using var db = Context(Tech);
        async Task<Guid[]> ListedAsync(User by, GetEvidenceInventoriesPageQuery query)
        {
            await using var own = Context(by);
            return (await new GetEvidenceInventoriesPageHandler(own, by, by, new AllModules()).Handle(query, CancellationToken.None)).Items.Select(c => c.Id).ToArray();
        }
        Assert.Equal([inventory], await ListedAsync(Tech, new GetEvidenceInventoriesPageQuery()));
        Assert.Equal([inventory, audit], await ListedAsync(Auditor, new GetEvidenceInventoriesPageQuery()));
        Assert.Equal([audit, inventory], await ListedAsync(Auditor, new GetEvidenceInventoriesPageQuery(SortField: EvidenceInventorySortFields.Number, SortDescending: false)));
        Assert.Equal([audit], await ListedAsync(Auditor, new GetEvidenceInventoriesPageQuery(LocationId: room.Vault, Status: EvidenceInventoryStatus.Open)));
        Assert.Equal([inventory, audit], await ListedAsync(Auditor, new GetEvidenceInventoriesPageQuery(LocationId: room.Main)));
        Assert.Empty(await ListedAsync(Auditor, new GetEvidenceInventoriesPageQuery(Status: EvidenceInventoryStatus.Completed)));
        Assert.Empty(await ListedAsync(OtherTech, new GetEvidenceInventoriesPageQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ListedAsync(Tech, new GetEvidenceInventoriesPageQuery(Kind: EvidenceInventoryKind.Audit)));

        // An inventory left open keeps an audit of the location out, until the auditor cancels it.
        Assert.Equal(EvidenceInventoryCodes.AlreadyOpen, await RefusedAsync(() => OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Shelf)));
        await CancelAsync(Auditor, inventory);
        await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Shelf);
        Assert.Equal(Auditor.Person.Name, (await ReadAsync(Tech, inventory))!.ClosedByName);
    }

    // ---- At the same moment ----

    public async Task One_count_of_a_location_is_open_at_a_time_two_opened_at_once_included()
    {
        var room = await RoomAsync();
        var main = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main)).Id;
        // Beneath, above and the same: refused, without saying what is open.
        var refusal = await Assert.ThrowsAsync<DomainException>(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault));
        Assert.Equal(EvidenceInventoryCodes.AlreadyOpen, refusal.Code);
        Assert.DoesNotContain("audit", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(EvidenceInventoryCodes.AlreadyOpen, await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)));
        var lot = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Lot)).Id;
        await CancelAsync(Auditor, main);
        var vault = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)).Id;
        Assert.Equal(EvidenceInventoryCodes.AlreadyOpen, await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)));
        await CancelAsync(Tech, vault);
        await CancelAsync(Tech, lot);

        // Each checked while the other was not yet saved: the second is refused, whichever holds the other.
        foreach (var (mine, theirs) in new[] { (room.Main, room.Vault), (room.Vault, room.Main), (room.Vault, room.Vault) })
        {
            var first = Guid.Empty;
            Assert.Equal(EvidenceInventoryCodes.AlreadyOpen, await RefusedAsync(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, mine,
                justAfterChecking: async () => first = (await OpenAsync(Tech2, EvidenceInventoryKind.Inventory, theirs)).Id)));
            await using (var db = Context(Tech))
                Assert.Equal(first, (await db.EvidenceInventories.AsNoTracking().SingleAsync(c => c.Status == EvidenceInventoryStatus.Open)).Id);
            await CancelAsync(Tech, first);
        }

        // Two of locations apart that share the one above them write the same row: the second is told to try again, and then opens.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Shelf,
            justAfterChecking: () => OpenAsync(Tech2, EvidenceInventoryKind.Inventory, room.Vault)));
        await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Shelf);
    }

    public async Task Two_people_scanning_at_once_are_both_recorded_and_a_scan_never_joins_a_closed_count()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-4001", room.Vault);
        await ItemAsync("EV-4002", room.Shelf);
        var count = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)).Id;

        var mine = await ScanAsync(Tech, count, room.Vault, ["EV-4001"],
            justBeforeSaving: () => ScanAsync(Tech2, count, room.Shelf, ["EV-4002", "EV-4001"]));
        Assert.Equal((1, EvidenceInventoryResult.Found), (mine.LinesAdded, Assert.Single(mine.Tags).Result));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, await SequencesAsync(count));
        Assert.Equal(2, (await ReadAsync(Tech, count))!.Totals.Found);

        // Completed between a scan's reads and its save: the scan is refused, and the count stays as it was completed.
        Assert.Equal(EvidenceInventory.ClosedCode, await RefusedAsync(() => ScanAsync(Tech, count, room.Vault, ["LATE-TAG"],
            justBeforeSaving: () => CompleteAsync(Tech2, count))));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, await SequencesAsync(count));

        // The other way about: the completion is told the count changed, and is made again with the scan in it.
        var next = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)).Id;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => CompleteAsync(Tech, next,
            justBeforeSaving: () => ScanAsync(Tech2, next, room.Vault, ["EV-4001"])));
        await CompleteAsync(Tech, next);
        var done = (await ReadAsync(Tech, next))!;
        Assert.Equal((1, 1), (done.Totals.Found, done.Totals.Missing));
    }

    private async Task RecodeAsync(Guid location, string code, Func<Task>? justBeforeSaving = null)
    {
        await using var db = Context(Tech, justBeforeSaving);
        var now = await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == location);
        await new UpdateEvidenceLocationHandler(db, Tech).Handle(new UpdateEvidenceLocationCommand(
            location, code, now.Name, now.Kind, now.IsTemporary, now.Address, now.SortOrder, now.Version), CancellationToken.None);
    }

    public async Task A_code_never_changes_while_its_label_is_printed()
    {
        var room = await RoomAsync();
        async Task PrintAsync(Guid location, Func<Task>? justBeforeSavingTheOutput = null)
        {
            await using var db = justBeforeSavingTheOutput is null ? CreateContext(Clerk) : CreateContext(Clerk,
                new JustBeforeSaving(justBeforeSavingTheOutput, saving => saving.ChangeTracker.Entries<RecordOutput>().Any()));
            await new PrintEvidenceLocationLabelsHandler(db, Clerk, Clerk, new AllModules(), new Utc())
                .Handle(new PrintEvidenceLocationLabelsCommand([location]), CancellationToken.None);
        }

        // The change of the code saved first, after the label's code was read: no label is handed out, and none is in the log.
        Assert.Equal(EvidenceLocationRules.ChangedMeanwhile, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PrintAsync(room.Shelf, () => RecodeAsync(room.Shelf, "SHELF-9")))).Message);
        await using (var read = Context(Tech))
            Assert.False(await read.RecordOutputs.AnyAsync());

        // The label saved first: the change, which found the code unused, is told that something changed, and then that it is used.
        Assert.Equal(EvidenceLocationRules.ChangedMeanwhile, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RecodeAsync(room.Vault, "VAULT-9", justBeforeSaving: () => PrintAsync(room.Vault)))).Message);
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RefusedAsync(() => RecodeAsync(room.Vault, "VAULT-9")));
    }

    private sealed class Utc : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => TimeZoneInfo.Utc;
    }

    public async Task A_code_never_changes_while_a_scan_uses_it_for_the_first_time()
    {
        var room = await RoomAsync();
        var count = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)).Id;

        // The scan saved first: the change of the code, which found it unused, is told that something changed, and then that it is used.
        await Assert.ThrowsAsync<InvalidOperationException>(() => RecodeAsync(room.Shelf, "SHELF-9",
            justBeforeSaving: () => ScanAsync(Tech2, count, room.Shelf, ["STRAY-1"])));
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RefusedAsync(() => RecodeAsync(room.Shelf, "SHELF-9")));

        // The change saved first: the scan is recorded again, under the new code.
        await ScanAsync(Tech, count, room.Bulk, ["STRAY-2"], justBeforeSaving: () => RecodeAsync(room.Bulk, "BULK-9"));
        await using var read = Context(Tech);
        Assert.Contains("BULK-9", (await read.EvidenceInventoryLines.SingleAsync(l => l.TagNumber == "STRAY-2")).ScannedLocationPath);
    }

    public async Task A_location_being_counted_does_not_move()
    {
        var room = await RoomAsync();
        async Task MoveLocationAsync(Guid location, Guid? to, Func<Task>? justBeforeSaving = null)
        {
            await using var db = Context(Tech, justBeforeSaving);
            var version = (await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == location)).Version;
            await new MoveEvidenceLocationHandler(db, Tech).Handle(new MoveEvidenceLocationCommand(location, to, version), CancellationToken.None);
        }
        var count = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Vault)).Id;
        foreach (var location in new[] { room.Vault, room.Main })
        {
            var refusal = await Assert.ThrowsAsync<DomainException>(() => MoveLocationAsync(location, room.Lot));
            Assert.Equal(EvidenceLocationRules.BeingCountedCode, refusal.Code);
            Assert.DoesNotContain("audit", refusal.Message, StringComparison.OrdinalIgnoreCase);
        }
        await MoveLocationAsync(room.Shelf, room.Lot); // beside it
        // Nor does another location join the ones being counted.
        Assert.Equal(EvidenceLocationRules.BeingCountedCode, await RefusedAsync(() => MoveLocationAsync(room.Lot, room.Vault)));
        await MoveLocationAsync(room.Shelf, room.Main); // above it, not in it
        await CancelAsync(Auditor, count);

        // Moved between a count's reads and its save, and the other way about: one of the two is refused.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault,
            justBeforeSaving: () => MoveLocationAsync(room.Main, room.Lot)));
        Assert.Equal(EvidenceLocationRules.ChangedMeanwhile, (await Assert.ThrowsAsync<InvalidOperationException>(() => MoveLocationAsync(room.Main, null,
            justBeforeSaving: () => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)))).Message);
        await CancelAsync(Tech, await OnlyOpenAsync());

        // The same for one leaving or joining a counted location from beneath it, which the count itself does not write.
        foreach (var (location, to) in new[] { (room.Shelf, room.Lot), (await LocationAsync("YARD"), room.Vault) })
        {
            Assert.Equal(EvidenceLocationRules.ChangedMeanwhile, (await Assert.ThrowsAsync<InvalidOperationException>(() => MoveLocationAsync(location, to,
                justBeforeSaving: () => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main)))).Message);
            await CancelAsync(Tech, await OnlyOpenAsync());
        }
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Main,
            justBeforeSaving: () => MoveLocationAsync(room.Shelf, room.Lot)));
    }

    private async Task<Guid> OnlyOpenAsync()
    {
        await using var db = Context(Tech);
        return (await db.EvidenceInventories.AsNoTracking().SingleAsync(c => c.Status == EvidenceInventoryStatus.Open)).Id;
    }

    // ---- What was recorded stays ----

    public async Task A_line_a_closed_count_and_what_a_count_is_never_change()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-5001", room.Vault);
        var open = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)).Id;
        var closed = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Lot)).Id;
        await CompleteAsync(Tech, closed);

        async Task RefusesAsync(Func<AppDbContext, Task> change)
        {
            await using var db = Context(Tech);
            await change(db);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        async Task<EvidenceInventoryLine> LineAsync(AppDbContext db) => await db.EvidenceInventoryLines.SingleAsync(l => l.EvidenceInventoryId == open);
        Task<EvidenceInventory> CountAsync(AppDbContext db, Guid id) => db.EvidenceInventories.SingleAsync(c => c.Id == id);

        await RefusesAsync(async db => db.Entry(await LineAsync(db)).Property(nameof(EvidenceInventoryLine.Result)).CurrentValue = EvidenceInventoryResult.Found);
        await RefusesAsync(async db => db.EvidenceInventoryLines.Remove(await LineAsync(db)));
        await RefusesAsync(async db => db.EvidenceInventories.Remove(await CountAsync(db, closed)));
        await RefusesAsync(async db => db.Entry(await CountAsync(db, open)).Property(nameof(EvidenceInventory.ConductorUserId)).CurrentValue = Tech2.Id);
        await RefusesAsync(async db => db.Entry(await CountAsync(db, closed)).Property(nameof(EvidenceInventory.DiscrepancyCount)).CurrentValue = 9);
        await RefusesAsync(async db => db.Entry(await CountAsync(db, closed)).Property(nameof(EvidenceInventory.Status)).CurrentValue = EvidenceInventoryStatus.Open);
        // A line without its count's sequence, and the sequence without its lines.
        await RefusesAsync(async db =>
        {
            var count = await CountAsync(db, open);
            db.EvidenceInventoryLines.AddRange(count.RecordScans(await PlaceAsync(db, room.Vault), count.SubtreePath, [new("NEW-TAG", null, null)], Tech.Person, DateTime.UtcNow));
            db.Entry(count).State = EntityState.Unchanged;
        });
        await RefusesAsync(async db =>
        {
            var count = await CountAsync(db, open);
            count.RecordScans(await PlaceAsync(db, room.Vault), count.SubtreePath, [new("NEW-TAG", null, null)], Tech.Person, DateTime.UtcNow);
        });
        Assert.Equal(new[] { 1 }, await SequencesAsync(open));
        Assert.Equal((0, EvidenceInventoryStatus.Completed), (await DiscrepanciesAsync(closed), (await ReadAsync(Tech, closed))!.Status));
    }

    public async Task The_triggers_refuse_changing_deleting_or_truncating_lines_and_deleting_or_truncating_counts()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-6001", room.Vault);
        var count = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)).Id;
        foreach (var sql in new[]
                 {
                     "UPDATE \"EvidenceInventoryLines\" SET \"Result\" = 'Found'",
                     "DELETE FROM \"EvidenceInventoryLines\"",
                     "TRUNCATE \"EvidenceInventoryLines\"",
                     "DELETE FROM \"EvidenceInventories\"",
                     "TRUNCATE \"EvidenceInventories\" CASCADE",
                 })
        {
            await using var db = Context(Tech);
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, refusal.SqlState);
            Assert.Contains("\"EvidenceInventor", refusal.MessageText);
        }
        Assert.Equal(new[] { 1 }, await SequencesAsync(count));
    }

    /// <summary>
    /// A room of 20,000 items, opened, read and completed at once: PostgreSQL has no statistics on the count's lines yet, and a query
    /// that compared each line with every other took 15 seconds or more. No statement here takes one; PostgreSQL cancels a slow
    /// one, so there is no assertion on the time.
    /// </summary>
    public async Task A_large_count_is_read_and_completed_at_once()
    {
        const int Copies = 20_000;
        var room = await RoomAsync();
        var item = await ItemAsync("EV-8000", room.Shelf);
        await using (var db = Context(Tech))
        {
            // Copies of the item and of its property item, with no chain of their own: a count reads the items.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "PropertyItems"
                SELECT copy.* FROM "PropertyItems" p JOIN "EvidenceItems" i ON i."PropertyItemId" = p."Id", generate_series(1, {Copies}) n,
                    jsonb_populate_record(p, jsonb_build_object('Id', md5('property' || n), 'RecordNumber', p."RecordNumber" + n)) copy
                WHERE i."Id" = {item}
                """);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "EvidenceItems"
                SELECT copy.* FROM "EvidenceItems" i, generate_series(1, {Copies}) n,
                    jsonb_populate_record(i, jsonb_build_object('Id', gen_random_uuid(), 'PropertyItemId', md5('property' || n),
                        'TagNumber', 'COPY-' || lpad(n::text, 5, '0'))) copy
                WHERE i."Id" = {item}
                """);
        }

        // Set after the copies are in: a busy runner can need more than this to insert them. Every context made from here on has it.
        StatementSeconds = 5;

        var count = (await OpenAsync(Auditor, EvidenceInventoryKind.Audit, room.Main)).Id;
        await ScanAsync(Auditor, count, room.Shelf, ["COPY-00001", "COPY-00002"]);
        await MoveAsync(item, room.Lot);
        var open = (await ReadAsync(Auditor, count, EvidenceInventoryShow.StillToFind, page: 2))!;
        Assert.Equal((Copies + 1, 2, Copies - 1), (open.ExpectedCount, open.Totals.Found, open.Totals.StillToFind));
        Assert.Equal(("COPY-00203", Copies - 1), (open.Lines.Items[0].TagNumber, open.Lines.TotalCount));

        await CompleteAsync(Auditor, count);
        var completed = (await ReadAsync(Auditor, count, EvidenceInventoryShow.MovedDuringCount))!;
        Assert.Equal((2, Copies - 2, 1), (completed.Totals.Found, completed.Totals.Missing, completed.Totals.MovedDuringCount));
        Assert.Equal("EV-8000", Assert.Single(completed.Lines.Items).TagNumber);
    }

    /// <summary>The change rows of a count say what was counted and how much was found, and hold no tag and no typed reason.</summary>
    public async Task Each_change_row_names_the_count_and_holds_no_tag_and_a_reason_only_among_its_values()
    {
        var room = await RoomAsync();
        await ItemAsync("EV-7001", room.Vault);
        var count = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)).Id;
        await ScanAsync(Tech, count, room.Vault, ["FOREIGN-77"]);
        await CompleteAsync(Tech, count);
        var other = (await OpenAsync(Tech, EvidenceInventoryKind.Inventory, room.Vault)).Id;
        await CancelAsync(Tech, other);

        await using var db = Context(Tech);
        var rows = await db.AuditLogReadModels.AsNoTracking().Where(r => r.AggregateId == count || r.AggregateId == other).ToListAsync();
        Assert.Equal(
            [
                "Evidence inventory cancelled (1 items expected).",
                "Evidence inventory completed (1 items expected): 0 found, 0 found elsewhere, 0 unexpected, 1 unknown, 0 moved during the count, 1 missing.",
                "Evidence inventory opened (1 items expected).",
                "Evidence inventory opened (1 items expected).",
            ],
            rows.Select(r => r.Message).Order(StringComparer.Ordinal));
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain("EV-7001", r.Payload + r.Message);
            Assert.DoesNotContain("FOREIGN-77", r.Payload + r.Message);
            Assert.DoesNotContain("Fire alarm", AuditLogValues.WithoutValues(r.Payload) + r.Message);
        });
        // Why it was cancelled is among the values, which take opening the count.
        Assert.Contains("\"Fire alarm\"", rows.Single(r => r.ActionType == "Cancelled").Payload, StringComparison.Ordinal);
    }

    // ---- Reading what was saved ----

    private static IReadOnlyList<(string, EvidenceInventoryResult)> Of(EvidenceInventoryScansRecorded recorded) =>
        recorded.Tags.Select(t => (t.TagNumber, t.Result)).ToList();

    private sealed class SameTags : IEqualityComparer<(int, IReadOnlyList<(string, EvidenceInventoryResult)>)>
    {
        public bool Equals((int, IReadOnlyList<(string, EvidenceInventoryResult)>) x, (int, IReadOnlyList<(string, EvidenceInventoryResult)>) y) =>
            x.Item1 == y.Item1 && x.Item2.SequenceEqual(y.Item2);

        public int GetHashCode((int, IReadOnlyList<(string, EvidenceInventoryResult)>) obj) => obj.Item1;
    }

    private async Task<int?> DiscrepanciesAsync(Guid count)
    {
        await using var db = Context(Tech);
        return (await db.EvidenceInventories.AsNoTracking().SingleAsync(c => c.Id == count)).DiscrepancyCount;
    }

    private async Task<int[]> SequencesAsync(Guid count)
    {
        await using var db = Context(Tech);
        return await db.EvidenceInventoryLines.AsNoTracking().Where(l => l.EvidenceInventoryId == count).OrderBy(l => l.Sequence).Select(l => l.Sequence).ToArrayAsync();
    }

    private async Task<List<string>> EventsAsync()
    {
        await using var db = Context(Tech);
        return await db.EvidenceCustodyEvents.AsNoTracking().OrderBy(e => e.Id).Select(e => e.EvidenceItemId + " " + e.Sequence).ToListAsync();
    }
}

public sealed class SqliteEvidenceInventoryTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Scenarios _scenarios;

    public SqliteEvidenceInventoryTests()
    {
        _connection.Open();
        _scenarios = new Scenarios(_connection);
        using var context = _scenarios.New();
        context.Database.EnsureCreated();
    }

    [Fact] public Task A_count_says_where_each_tag_was_found_and_changes_no_item() => _scenarios.A_count_says_where_each_tag_was_found_and_changes_no_item();
    [Fact] public Task A_tag_is_what_its_last_scan_found() => _scenarios.A_tag_is_what_its_last_scan_found();
    [Fact] public Task An_audit_is_by_people_who_recorded_nothing_on_its_items_since_the_last_completed_one() => _scenarios.An_audit_is_by_people_who_recorded_nothing_on_its_items_since_the_last_completed_one();
    [Fact] public Task An_audit_whose_conductor_or_witness_handles_an_item_meanwhile_is_cancelled_not_completed() => _scenarios.An_audit_whose_conductor_or_witness_handles_an_item_meanwhile_is_cancelled_not_completed();
    [Fact] public Task An_item_moved_in_during_an_audit_does_not_make_an_old_act_spoil_it() => _scenarios.An_item_moved_in_during_an_audit_does_not_make_an_old_act_spoil_it();
    [Fact] public Task An_act_saved_as_an_audit_opens_is_not_before_it() => _scenarios.An_act_saved_as_an_audit_opens_is_not_before_it();
    [Fact] public Task An_inventory_is_read_by_who_took_part_in_it_and_names_active_people_only() => _scenarios.An_inventory_is_read_by_who_took_part_in_it_and_names_active_people_only();
    [Fact] public Task A_locations_last_audit_still_counts_once_the_location_has_moved() => _scenarios.A_locations_last_audit_still_counts_once_the_location_has_moved();
    [Fact] public Task Each_kind_is_run_and_read_by_those_who_hold_its_permission() => _scenarios.Each_kind_is_run_and_read_by_those_who_hold_its_permission();
    [Fact] public Task One_count_of_a_location_is_open_at_a_time_two_opened_at_once_included() => _scenarios.One_count_of_a_location_is_open_at_a_time_two_opened_at_once_included();
    [Fact] public Task Two_people_scanning_at_once_are_both_recorded_and_a_scan_never_joins_a_closed_count() => _scenarios.Two_people_scanning_at_once_are_both_recorded_and_a_scan_never_joins_a_closed_count();
    [Fact] public Task An_act_that_was_set_aside_or_left_the_item_in_place_does_not_explain_a_missing_item() => _scenarios.An_act_that_was_set_aside_or_left_the_item_in_place_does_not_explain_a_missing_item();
    [Fact] public Task A_correction_that_takes_an_item_out_of_the_room_is_handling_it() => _scenarios.A_correction_that_takes_an_item_out_of_the_room_is_handling_it();
    [Fact] public Task A_code_never_changes_while_its_label_is_printed() => _scenarios.A_code_never_changes_while_its_label_is_printed();
    [Fact] public Task A_code_never_changes_while_a_scan_uses_it_for_the_first_time() => _scenarios.A_code_never_changes_while_a_scan_uses_it_for_the_first_time();
    [Fact] public Task A_location_being_counted_does_not_move() => _scenarios.A_location_being_counted_does_not_move();
    [Fact] public Task A_line_a_closed_count_and_what_a_count_is_never_change() => _scenarios.A_line_a_closed_count_and_what_a_count_is_never_change();
    [Fact] public Task Each_change_row_names_the_count_and_holds_no_tag_and_a_reason_only_among_its_values() => _scenarios.Each_change_row_names_the_count_and_holds_no_tag_and_a_reason_only_among_its_values();

    public void Dispose()
    {
        _scenarios.Dispose();
        _connection.Dispose();
    }

    private sealed class Scenarios(SqliteConnection connection) : EvidenceInventoryScenarios
    {
        public AppDbContext New() => CreateContext(Tech);

        protected override AppDbContext CreateContext(ITenantProvider user, params IInterceptor[] interceptors) =>
            new SqliteTestAppDbContext(new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(connection).AddInterceptors(interceptors).Options,
                user, new TestDomainEventDispatcher(), custodyKeys: Keys.Ring);
    }
}

/// <summary>The same on a real PostgreSQL built by the migrations: the prefix match, the last-line query, the token writes and the triggers as it runs them.</summary>
public sealed class PostgresEvidenceInventoryTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly Scenarios? _scenarios;

    public PostgresEvidenceInventoryTests()
    {
        if (PostgresTestServer.ConnectionString is null)
            return;
        _database = new PostgresTestDatabase();
        _scenarios = new Scenarios(_database);
        using var context = _scenarios.New();
        context.Database.Migrate();
    }

    [PostgresFact] public Task A_count_says_where_each_tag_was_found_and_changes_no_item() => _scenarios!.A_count_says_where_each_tag_was_found_and_changes_no_item();
    [PostgresFact] public Task A_tag_is_what_its_last_scan_found() => _scenarios!.A_tag_is_what_its_last_scan_found();
    [PostgresFact] public Task An_audit_is_by_people_who_recorded_nothing_on_its_items_since_the_last_completed_one() => _scenarios!.An_audit_is_by_people_who_recorded_nothing_on_its_items_since_the_last_completed_one();
    [PostgresFact] public Task An_audit_whose_conductor_or_witness_handles_an_item_meanwhile_is_cancelled_not_completed() => _scenarios!.An_audit_whose_conductor_or_witness_handles_an_item_meanwhile_is_cancelled_not_completed();
    [PostgresFact] public Task An_item_moved_in_during_an_audit_does_not_make_an_old_act_spoil_it() => _scenarios!.An_item_moved_in_during_an_audit_does_not_make_an_old_act_spoil_it();
    [PostgresFact] public Task An_act_saved_as_an_audit_opens_is_not_before_it() => _scenarios!.An_act_saved_as_an_audit_opens_is_not_before_it();
    [PostgresFact] public Task An_inventory_is_read_by_who_took_part_in_it_and_names_active_people_only() => _scenarios!.An_inventory_is_read_by_who_took_part_in_it_and_names_active_people_only();
    [PostgresFact] public Task A_large_count_is_read_and_completed_at_once() => _scenarios!.A_large_count_is_read_and_completed_at_once();
    [PostgresFact] public Task A_locations_last_audit_still_counts_once_the_location_has_moved() => _scenarios!.A_locations_last_audit_still_counts_once_the_location_has_moved();
    [PostgresFact] public Task Each_kind_is_run_and_read_by_those_who_hold_its_permission() => _scenarios!.Each_kind_is_run_and_read_by_those_who_hold_its_permission();
    [PostgresFact] public Task One_count_of_a_location_is_open_at_a_time_two_opened_at_once_included() => _scenarios!.One_count_of_a_location_is_open_at_a_time_two_opened_at_once_included();
    [PostgresFact] public Task Two_people_scanning_at_once_are_both_recorded_and_a_scan_never_joins_a_closed_count() => _scenarios!.Two_people_scanning_at_once_are_both_recorded_and_a_scan_never_joins_a_closed_count();
    [PostgresFact] public Task An_act_that_was_set_aside_or_left_the_item_in_place_does_not_explain_a_missing_item() => _scenarios!.An_act_that_was_set_aside_or_left_the_item_in_place_does_not_explain_a_missing_item();
    [PostgresFact] public Task A_correction_that_takes_an_item_out_of_the_room_is_handling_it() => _scenarios!.A_correction_that_takes_an_item_out_of_the_room_is_handling_it();
    [PostgresFact] public Task A_code_never_changes_while_its_label_is_printed() => _scenarios!.A_code_never_changes_while_its_label_is_printed();
    [PostgresFact] public Task A_code_never_changes_while_a_scan_uses_it_for_the_first_time() => _scenarios!.A_code_never_changes_while_a_scan_uses_it_for_the_first_time();
    [PostgresFact] public Task A_location_being_counted_does_not_move() => _scenarios!.A_location_being_counted_does_not_move();
    [PostgresFact] public Task A_line_a_closed_count_and_what_a_count_is_never_change() => _scenarios!.A_line_a_closed_count_and_what_a_count_is_never_change();
    [PostgresFact] public Task Each_change_row_names_the_count_and_holds_no_tag_and_a_reason_only_among_its_values() => _scenarios!.Each_change_row_names_the_count_and_holds_no_tag_and_a_reason_only_among_its_values();
    [PostgresFact] public Task The_triggers_refuse_changing_deleting_or_truncating_lines_and_deleting_or_truncating_counts() => _scenarios!.The_triggers_refuse_changing_deleting_or_truncating_lines_and_deleting_or_truncating_counts();

    public void Dispose()
    {
        _scenarios?.Dispose();
        _database?.Dispose();
    }

    private sealed class Scenarios(PostgresTestDatabase database) : EvidenceInventoryScenarios
    {
        public AppDbContext New() => CreateContext(Tech);

        private string ConnectionString() => StatementSeconds == 0 ? database.ConnectionString
            : new NpgsqlConnectionStringBuilder(database.ConnectionString) { Options = $"-c statement_timeout={StatementSeconds}s" }.ConnectionString;

        protected override AppDbContext CreateContext(ITenantProvider user, params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString()).AddInterceptors(interceptors).Options, user,
                new TestDomainEventDispatcher(), custodyKeys: Keys.Ring);
    }
}
