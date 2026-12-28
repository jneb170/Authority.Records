using Infrastructure.IntegrationTests.Audit.Integrity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Npgsql;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence.Migrations;
using static Infrastructure.IntegrationTests.Audit.Integrity.AuditTombstoneScenarios;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Audit entries about a record that is gone (roadmap 1.20 PR 9) on PostgreSQL, where one database function replaces their content: that what it
/// writes is what the digests were made of, and what it refuses.
/// </summary>
public sealed class PostgresAuditTombstoneTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase? _records = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly PostgresTestDatabase? _accounts = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private AuditIntegrityHarness _h = null!;

    public async Task InitializeAsync()
    {
        if (_records is null || _accounts is null)
            return;
        _h = await AuditIntegrityHarness.PostgresAsync(_records.ConnectionString, _accounts.ConnectionString, () => ValueTask.CompletedTask);
        await _h.StartAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync()
    {
        if (_h is not null)
            await _h.DisposeAsync();
        _records?.Dispose();
        _accounts?.Dispose();
    }

    [PostgresFact]
    public Task Every_entry_that_names_a_removed_record_loses_it_and_every_chain_still_verifies() =>
        ReplacesEveryEntryThatNamesTheRecordAsync(_h, sealedFirst: true);

    [PostgresFact]
    public Task So_does_every_entry_that_was_not_sealed_yet() => ReplacesEveryEntryThatNamesTheRecordAsync(_h, sealedFirst: false);

    [PostgresFact]
    public Task The_row_of_a_file_that_failed_its_check_goes_with_the_file_and_no_other_integrity_row_does() =>
        EmptiesTheRowOfAFileThatFailedItsCheckAsync(_h);

    [PostgresFact]
    public async Task The_function_empties_an_entry_only_with_a_new_integrity_row_that_backs_it()
    {
        var gone = Guid.NewGuid();
        var entry = await _h.AccessAsync("Searched (SearchArrests): 2 results.", "{}", AuditKind.Search, subjects:
            [new AuditSubject(AuditSubjects.Arrest, gone, 5), new AuditSubject(AuditSubjects.Arrest, Guid.NewGuid(), 6)]);
        var other = await _h.ChangeAsync(Guid.NewGuid(), """{"Suspect":"Marlow"}""");
        await _h.TombstoneAsync(Removal(gone));
        var backing = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.Redaction)).Id;
        var before = await _h.EverythingAsync();

        // Its own backing row does for it, until that is in a chain.
        await CallAsync(entry, backing, 0, []);
        await RefusedAsync(entry, other, 15, []); // no integrity row
        await RefusedAsync(other, backing, 15, []); // another entry's
        await RefusedAsync(entry, Guid.NewGuid(), 15, []);
        await RefusedAsync(Guid.NewGuid(), backing, 15, []);
        await RefusedAsync(entry, backing, 0, [7]); // no such place in its list
        await RefusedAsync(entry, backing, 16, []);
        await RefusedAsync(entry, null, 1, []);
        await _h.SealAllAsync();
        await RefusedAsync(entry, backing, 15, []);

        Assert.Equal(before, await _h.EverythingAsync());
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
    }

    [PostgresFact]
    public async Task The_function_never_empties_an_integrity_row_that_names_no_record()
    {
        var gone = Guid.NewGuid();
        await _h.ChangeAsync(gone, "{}");
        await _h.TombstoneAsync(Removal(gone));
        var target = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.Redaction));
        // As the application's role could: a row that backs emptying the row that backs the first.
        var backing = Guid.NewGuid();
        await using (var db = _h.RawRecords())
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "AuditTrailEntries" SELECT (jsonb_populate_record(e, jsonb_build_object('Id', {backing}, 'AggregateId', {target.Id}))).*
                FROM "AuditTrailEntries" e WHERE e."Id" = {target.Id}
                """);

        await RefusedAsync(target.Id, backing, 15, []);

        Assert.Equal(target.Payload, (await _h.RowAsync(target.Id)).Payload);
    }

    [PostgresFact]
    public async Task Another_role_may_empty_entries_by_the_function_alone_once_it_is_granted()
    {
        // What 1.6 PR 13 builds: a role that may add to the audit trail and not change it.
        var role = "tombstone_test_" + Guid.NewGuid().ToString("N");
        var gone = Guid.NewGuid();
        var entry = await _h.ChangeAsync(gone, "{}");
        await _h.TombstoneAsync(Removal(gone));
        var backing = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.Redaction)).Id;
        await using var connection = new NpgsqlConnection(_records!.ConnectionString);
        await connection.OpenAsync();
        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        async Task DeniedAsync(string sql) =>
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => RunAsync(sql))).SqlState);
        var call = $"SELECT public.audit_entry_empty('{entry}', '{backing}', 3, '{{}}')";

        await RunAsync($"""CREATE ROLE {role}; GRANT SELECT, INSERT ON "AuditTrailEntries", "AuditEntrySubjects" TO {role};""");
        try
        {
            await RunAsync($"SET ROLE {role}");
            await DeniedAsync($"""UPDATE "AuditTrailEntries" SET "Message" = 'x' WHERE "Id" = '{entry}'""");
            await DeniedAsync(call); // nobody may who is not given it
            await RunAsync("RESET ROLE");
            await RunAsync($"GRANT EXECUTE ON FUNCTION public.audit_entry_empty(uuid, uuid, integer, integer[]) TO {role}");
            await RunAsync($"SET ROLE {role}");
            // A table of the caller's own, found first by the caller's path, is not the one it asks.
            await RunAsync("""CREATE TEMP TABLE "AuditTrailEntries" ("Id" uuid); SET search_path = pg_temp, public""");
            await RunAsync(call);
            await DeniedAsync($"""UPDATE public."AuditTrailEntries" SET "Message" = 'x' WHERE "Id" = '{entry}'""");
        }
        finally
        {
            await RunAsync("RESET ROLE; SET search_path = public");
            await RunAsync($"DROP OWNED BY {role}; DROP ROLE {role};");
        }
    }

    [PostgresFact]
    public async Task The_migrations_make_the_function_and_the_last_one_takes_it_away()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        const string there = "SELECT count(*)::text FROM pg_proc WHERE proname = 'audit_entry_empty' AND prosecdef";
        await db.Database.MigrateAsync();
        Assert.Equal("1", Assert.Single(database.Query(there)));

        await db.Database.ExecuteSqlRawAsync(AuditTombstoneFunction.Drop());
        Assert.Equal("0", Assert.Single(database.Query(there)));
    }

    private async Task CallAsync(Guid? entry, Guid? backing, int parts, int[] listed)
    {
        await using var db = _h.RawRecords();
        await db.Database.ExecuteSqlAsync($"SELECT public.audit_entry_empty({entry}::uuid, {backing}::uuid, {parts}, {listed})");
    }

    private async Task RefusedAsync(Guid? entry, Guid? backing, int parts, int[] listed) =>
        Assert.Equal(AuditTombstoneFunction.RefusedSqlState, (await Assert.ThrowsAsync<PostgresException>(() => CallAsync(entry, backing, parts, listed))).SqlState);
}
