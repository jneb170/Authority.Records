using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Postgres;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 2, D10: the storage location tree stays whole when two people change it at once, on SQLite and on a real
/// PostgreSQL. Each scenario reads locations in one context (as a handler does before its save), changes the tree through a
/// handler with another, then saves the first: the save must conflict rather than leave a cycle, a stale path or an active
/// location under an inactive one. Each handler that reads a parent writes the parent's concurrency token, which is what makes
/// the other side conflict; and a code taken between the check and the save is the code-taken refusal. A code changed while it is
/// being used for the first time (a label printed, an item put in a location beneath it) conflicts too (PR 7a). The scenarios run as the
/// tests of <see cref="SqliteEvidenceLocationConcurrencyTests"/> and <see cref="PostgresEvidenceLocationConcurrencyTests"/>.
/// </summary>
public abstract class EvidenceLocationConcurrencyScenarios
{
    protected static readonly Guid Jurisdiction = Guid.NewGuid();
    protected static readonly Guid Agency = Guid.NewGuid();
    protected readonly TestTenantProvider Tenant = new(Jurisdiction, Agency);

    protected abstract AppDbContext CreateContext();

    private async Task<Guid> CreateAsync(string code, Guid? parentId = null, EvidenceLocationKind kind = EvidenceLocationKind.Shelf)
    {
        await using var db = CreateContext();
        return await new CreateEvidenceLocationHandler(db, Tenant).Handle(
            new CreateEvidenceLocationCommand(code, code, kind, false, null, 0, parentId), CancellationToken.None);
    }

    private async Task<EvidenceStorageLocation> ReadAsync(Guid id)
    {
        await using var db = CreateContext();
        return await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == id);
    }

    private async Task<long> VersionAsync(Guid id) => (await ReadAsync(id)).Version;

    public async Task A_deactivation_read_before_a_child_was_added_beneath_it_conflicts()
    {
        var room = await CreateAsync("ROOM", kind: EvidenceLocationKind.Room);
        await using var stale = CreateContext();
        var staleRoom = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == room);

        var before = (await ReadAsync(room)).RowVersion;
        var shelf = await CreateAsync("SHELF", room);
        Assert.NotEqual(before, (await ReadAsync(room)).RowVersion);

        // What the deactivation handler does with what it read: no active child then.
        staleRoom.Deactivate(hasActiveChildren: false, holdsItems: false);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.True((await ReadAsync(room)).IsActive);
        Assert.Equal(room, (await ReadAsync(shelf)).ParentId);
    }

    public async Task Two_moves_that_cross_cannot_both_succeed()
    {
        var x = await CreateAsync("X");
        var y = await CreateAsync("Y");
        await using var stale = CreateContext();
        var staleX = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == x);
        var staleY = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == y);

        await using (var db = CreateContext())
            await new MoveEvidenceLocationHandler(db, Tenant).Handle(new MoveEvidenceLocationCommand(x, y, await VersionAsync(x)), CancellationToken.None);

        // Y under X, checked against X's old path, as the move handler does it.
        staleY.MoveTo(staleX, [], holdsItems: false);
        stale.TouchConcurrencyToken(staleX);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.Null((await ReadAsync(y)).ParentId);
        Assert.Equal(y, (await ReadAsync(x)).ParentId);
    }

    public async Task A_child_added_under_a_location_moved_meanwhile_conflicts_instead_of_keeping_a_stale_path()
    {
        var main = await CreateAsync("MAIN", kind: EvidenceLocationKind.Facility);
        var shelf = await CreateAsync("SHELF", main);
        var lot = await CreateAsync("LOT", kind: EvidenceLocationKind.Lot);
        await using var stale = CreateContext();
        var staleShelf = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == shelf);

        await using (var db = CreateContext())
            await new MoveEvidenceLocationHandler(db, Tenant).Handle(new MoveEvidenceLocationCommand(main, lot, await VersionAsync(main)), CancellationToken.None);
        Assert.StartsWith((await ReadAsync(lot)).Path, (await ReadAsync(shelf)).Path);

        // A bin under the shelf, with the shelf's path as read before the move, as the create handler builds it.
        var bin = EvidenceStorageLocation.Create(Jurisdiction, Agency, "BIN", "Bin", EvidenceLocationKind.Bin, false, null, 0, staleShelf);
        stale.TouchConcurrencyToken(staleShelf);
        stale.EvidenceStorageLocations.Add(bin);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
    }

    public async Task A_reactivation_read_while_its_parent_was_active_conflicts_with_the_parents_deactivation()
    {
        var room = await CreateAsync("ROOM", kind: EvidenceLocationKind.Room);
        var shelf = await CreateAsync("SHELF", room);
        await using (var db = CreateContext())
            await new DeactivateEvidenceLocationHandler(db, Tenant).Handle(new DeactivateEvidenceLocationCommand(shelf), CancellationToken.None);
        await using var stale = CreateContext();
        var staleShelf = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == shelf);
        var staleRoom = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == room);

        await using (var db = CreateContext())
            await new DeactivateEvidenceLocationHandler(db, Tenant).Handle(new DeactivateEvidenceLocationCommand(room), CancellationToken.None);

        staleShelf.Reactivate(staleRoom);
        stale.TouchConcurrencyToken(staleRoom);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());
        Assert.False((await ReadAsync(shelf)).IsActive);
    }

    public async Task Each_handler_that_reads_a_parent_writes_its_concurrency_token()
    {
        var room = await CreateAsync("ROOM", kind: EvidenceLocationKind.Room);
        var vault = await CreateAsync("VAULT", kind: EvidenceLocationKind.Vault);

        var before = (await ReadAsync(room)).RowVersion;
        var shelf = await CreateAsync("SHELF", room);
        Assert.NotEqual(before, (await ReadAsync(room)).RowVersion);

        before = (await ReadAsync(vault)).RowVersion;
        await using (var db = CreateContext())
            await new MoveEvidenceLocationHandler(db, Tenant).Handle(new MoveEvidenceLocationCommand(shelf, vault, await VersionAsync(shelf)), CancellationToken.None);
        Assert.NotEqual(before, (await ReadAsync(vault)).RowVersion);

        await using (var db = CreateContext())
            await new DeactivateEvidenceLocationHandler(db, Tenant).Handle(new DeactivateEvidenceLocationCommand(shelf), CancellationToken.None);
        before = (await ReadAsync(vault)).RowVersion;
        await using (var db = CreateContext())
            await new ReactivateEvidenceLocationHandler(db, Tenant).Handle(new ReactivateEvidenceLocationCommand(shelf), CancellationToken.None);
        Assert.NotEqual(before, (await ReadAsync(vault)).RowVersion);

        // The writes of the parent's token change neither its content version nor its history.
        Assert.Equal(1, await VersionAsync(vault));
    }

    public async Task A_lost_save_is_answered_as_a_stale_version()
    {
        var room = await CreateAsync("ROOM", kind: EvidenceLocationKind.Room);
        await using var stale = CreateContext();
        var staleRoom = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == room);
        await CreateAsync("SHELF", room);

        staleRoom.Update("ROOM", "Room one", EvidenceLocationKind.Room, false, null, 0, codeUsed: false);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => EvidenceLocationRules.SaveAsync(stale, CancellationToken.None));
        Assert.Equal(EvidenceLocationRules.ChangedMeanwhile, refused.Message);
    }

    public async Task A_code_taken_between_the_check_and_the_save_is_the_code_taken_refusal()
    {
        await using var late = CreateContext();
        await EvidenceLocationRules.EnsureCodeFreeAsync(late, Agency, null, "V1", CancellationToken.None);
        var mine = EvidenceStorageLocation.Create(Jurisdiction, Agency, "V1", "Mine", EvidenceLocationKind.Vault, false, null, 0, null);
        late.EvidenceStorageLocations.Add(mine);

        await CreateAsync("v1", kind: EvidenceLocationKind.Vault);

        var refused = await Assert.ThrowsAsync<DomainException>(() => EvidenceLocationRules.SaveWithCodeAsync(late, Agency, mine, CancellationToken.None));
        Assert.Equal(EvidenceLocationRules.CodeTakenCode, refused.Code);
    }

    public async Task A_label_printed_while_a_code_is_changed_conflicts_whichever_saves_first()
    {
        var room = await CreateAsync("ROOM", kind: EvidenceLocationKind.Room);
        async Task PrintAsync(AppDbContext db, EvidenceStorageLocation location)
        {
            // As the label handler does it: the token of the location, and the output that names it.
            db.TouchConcurrencyToken(location);
            db.RecordOutputs.Add(RecordOutput.PrintOfSeveral(Jurisdiction, Agency, 2026, 1, RecordOutputs.EvidenceLocationLabels, RecordOutputs.Pdf,
                RecordOutputSubject.EvidenceLocation, [location.Id], [(RecordOutputSubject.EvidenceLocation, location.Id)], Guid.NewGuid(),
                new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }

        // The label read before the code was changed: it would show the old code.
        await using (var stale = CreateContext())
        {
            var staleRoom = await stale.EvidenceStorageLocations.SingleAsync(l => l.Id == room);
            await using (var db = CreateContext())
                await new UpdateEvidenceLocationHandler(db, Tenant).Handle(
                    new UpdateEvidenceLocationCommand(room, "ROOM-1", "ROOM", EvidenceLocationKind.Room, false, null, 0, await VersionAsync(room)), CancellationToken.None);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => PrintAsync(stale, staleRoom));
        }

        // The change read before the label was printed: it would leave a label with a code the location no longer has.
        await using var late = CreateContext();
        var lateRoom = await late.EvidenceStorageLocations.SingleAsync(l => l.Id == room);
        Assert.False(await EvidenceLocationRules.CodeUsedAsync(late, Agency, lateRoom, CancellationToken.None));
        await using (var db = CreateContext())
            await PrintAsync(db, await db.EvidenceStorageLocations.SingleAsync(l => l.Id == room));
        lateRoom.Update("ROOM-2", "ROOM", EvidenceLocationKind.Room, false, null, 0, codeUsed: false);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => late.SaveChangesAsync());

        // And from then on the code is fixed.
        await using var after = CreateContext();
        var refused = await Assert.ThrowsAsync<DomainException>(async () => await new UpdateEvidenceLocationHandler(after, Tenant).Handle(
            new UpdateEvidenceLocationCommand(room, "ROOM-2", "ROOM", EvidenceLocationKind.Room, false, null, 0, await VersionAsync(room)), CancellationToken.None));
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, refused.Code);
    }

    public async Task A_change_of_a_code_conflicts_with_a_first_use_of_a_location_beneath_it()
    {
        // An act in the shelf keeps the room's code in its path, and writes the shelf's token only.
        var room = await CreateAsync("ROOM", kind: EvidenceLocationKind.Room);
        var shelf = await CreateAsync("SHELF", room);
        await using var act = CreateContext();
        var actShelf = await act.EvidenceStorageLocations.SingleAsync(l => l.Id == shelf);

        await using (var db = CreateContext())
            await new UpdateEvidenceLocationHandler(db, Tenant).Handle(
                new UpdateEvidenceLocationCommand(room, "ROOM-1", "ROOM", EvidenceLocationKind.Room, false, null, 0, await VersionAsync(room)), CancellationToken.None);

        act.TouchConcurrencyToken(actShelf);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => act.SaveChangesAsync());
        Assert.Equal(1, await VersionAsync(shelf));
    }

    public async Task The_descendant_query_finds_the_whole_subtree_and_nothing_beside_it()
    {
        var main = await CreateAsync("MAIN", kind: EvidenceLocationKind.Facility);
        var shelf = await CreateAsync("SHELF", main);
        var bin = await CreateAsync("BIN", shelf);
        await CreateAsync("LOT", kind: EvidenceLocationKind.Lot);

        await using var db = CreateContext();
        var location = await db.EvidenceStorageLocations.SingleAsync(l => l.Id == main);
        var descendants = await EvidenceLocationRules.DescendantsAsync(db, Agency, location, CancellationToken.None);
        Assert.Equal(new[] { shelf, bin }.Order(), descendants.Select(d => d.Id).Order());
    }
}

public sealed class SqliteEvidenceLocationConcurrencyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Scenarios _scenarios;

    public SqliteEvidenceLocationConcurrencyTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _scenarios = new Scenarios(new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options);
        using var context = _scenarios.Context();
        context.Database.EnsureCreated();
    }

    [Fact] public Task A_deactivation_read_before_a_child_was_added_beneath_it_conflicts() => _scenarios.A_deactivation_read_before_a_child_was_added_beneath_it_conflicts();
    [Fact] public Task Two_moves_that_cross_cannot_both_succeed() => _scenarios.Two_moves_that_cross_cannot_both_succeed();
    [Fact] public Task A_child_added_under_a_location_moved_meanwhile_conflicts_instead_of_keeping_a_stale_path() => _scenarios.A_child_added_under_a_location_moved_meanwhile_conflicts_instead_of_keeping_a_stale_path();
    [Fact] public Task A_reactivation_read_while_its_parent_was_active_conflicts_with_the_parents_deactivation() => _scenarios.A_reactivation_read_while_its_parent_was_active_conflicts_with_the_parents_deactivation();
    [Fact] public Task Each_handler_that_reads_a_parent_writes_its_concurrency_token() => _scenarios.Each_handler_that_reads_a_parent_writes_its_concurrency_token();
    [Fact] public Task A_lost_save_is_answered_as_a_stale_version() => _scenarios.A_lost_save_is_answered_as_a_stale_version();
    [Fact] public Task A_code_taken_between_the_check_and_the_save_is_the_code_taken_refusal() => _scenarios.A_code_taken_between_the_check_and_the_save_is_the_code_taken_refusal();
    [Fact] public Task The_descendant_query_finds_the_whole_subtree_and_nothing_beside_it() => _scenarios.The_descendant_query_finds_the_whole_subtree_and_nothing_beside_it();
    [Fact] public Task A_label_printed_while_a_code_is_changed_conflicts_whichever_saves_first() => _scenarios.A_label_printed_while_a_code_is_changed_conflicts_whichever_saves_first();
    [Fact] public Task A_change_of_a_code_conflicts_with_a_first_use_of_a_location_beneath_it() => _scenarios.A_change_of_a_code_conflicts_with_a_first_use_of_a_location_beneath_it();

    public void Dispose() => _connection.Dispose();

    private sealed class Scenarios(DbContextOptions<SqliteTestAppDbContext> options) : EvidenceLocationConcurrencyScenarios
    {
        public AppDbContext Context() => CreateContext();

        protected override AppDbContext CreateContext() => new SqliteTestAppDbContext(options, Tenant, new TestDomainEventDispatcher());
    }
}

/// <summary>The same on a real PostgreSQL: the prefix match on paths, the token writes and the unique index as PostgreSQL runs them.</summary>
public sealed class PostgresEvidenceLocationConcurrencyTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private readonly Scenarios? _scenarios;

    public PostgresEvidenceLocationConcurrencyTests()
    {
        if (PostgresTestServer.ConnectionString is null)
            return;
        _database = new PostgresTestDatabase();
        _scenarios = new Scenarios(_database);
        using var context = _scenarios.Context();
        context.Database.EnsureCreated();
    }

    [PostgresFact] public Task A_deactivation_read_before_a_child_was_added_beneath_it_conflicts() => _scenarios!.A_deactivation_read_before_a_child_was_added_beneath_it_conflicts();
    [PostgresFact] public Task Two_moves_that_cross_cannot_both_succeed() => _scenarios!.Two_moves_that_cross_cannot_both_succeed();
    [PostgresFact] public Task A_child_added_under_a_location_moved_meanwhile_conflicts_instead_of_keeping_a_stale_path() => _scenarios!.A_child_added_under_a_location_moved_meanwhile_conflicts_instead_of_keeping_a_stale_path();
    [PostgresFact] public Task A_reactivation_read_while_its_parent_was_active_conflicts_with_the_parents_deactivation() => _scenarios!.A_reactivation_read_while_its_parent_was_active_conflicts_with_the_parents_deactivation();
    [PostgresFact] public Task Each_handler_that_reads_a_parent_writes_its_concurrency_token() => _scenarios!.Each_handler_that_reads_a_parent_writes_its_concurrency_token();
    [PostgresFact] public Task A_lost_save_is_answered_as_a_stale_version() => _scenarios!.A_lost_save_is_answered_as_a_stale_version();
    [PostgresFact] public Task A_code_taken_between_the_check_and_the_save_is_the_code_taken_refusal() => _scenarios!.A_code_taken_between_the_check_and_the_save_is_the_code_taken_refusal();
    [PostgresFact] public Task The_descendant_query_finds_the_whole_subtree_and_nothing_beside_it() => _scenarios!.The_descendant_query_finds_the_whole_subtree_and_nothing_beside_it();
    [PostgresFact] public Task A_label_printed_while_a_code_is_changed_conflicts_whichever_saves_first() => _scenarios!.A_label_printed_while_a_code_is_changed_conflicts_whichever_saves_first();
    [PostgresFact] public Task A_change_of_a_code_conflicts_with_a_first_use_of_a_location_beneath_it() => _scenarios!.A_change_of_a_code_conflicts_with_a_first_use_of_a_location_beneath_it();

    public void Dispose() => _database?.Dispose();

    private sealed class Scenarios(PostgresTestDatabase database) : EvidenceLocationConcurrencyScenarios
    {
        public AppDbContext Context() => CreateContext();

        protected override AppDbContext CreateContext() =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options, Tenant, new TestDomainEventDispatcher());
    }
}
