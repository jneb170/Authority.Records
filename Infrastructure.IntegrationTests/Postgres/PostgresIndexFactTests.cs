using System.Data.Common;
using System.Diagnostics;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Npgsql;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The store of past values on PostgreSQL (roadmap 1.29): what the migration writes, that two saves at once can't both write a first value, and that a
/// save and a reader find a record's facts by an index however many there are (D23). What is kept is in <c>IndexFactCaptureTests</c>, on SQLite; what a reader is
/// told is in <c>NameHistoryReaderTests</c>.
/// </summary>
public sealed class PostgresIndexFactTests(ITestOutputHelper output) : MasterIndexHarness
{
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;
    private readonly ReadsOfTheStore _reads = new();

    /// <summary>As the application connects: a new connection for each read would be most of what is measured here.</summary>
    private string Pooled => new NpgsqlConnectionStringBuilder(_database!.ConnectionString) { Pooling = true }.ConnectionString;

    protected override void ConfigureServices(IServiceCollection services)
    {
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.RemoveAll<IApplicationDbContext>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseNpgsql(Pooled, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery))
            .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), _reads), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
    }

    public override void Dispose()
    {
        base.Dispose();
        if (_database is null)
            return;
        using (var connection = new NpgsqlConnection(Pooled))
            NpgsqlConnection.ClearPool(connection);
        _database.Dispose();
    }

    private async Task SetPhoneAsync(AppDbContext db, Guid nameId, string phone)
    {
        var name = await db.Names.SingleAsync(n => n.Id == nameId);
        db.Entry(name).Property(n => n.PrimaryPhone).CurrentValue = phone;
    }

    [PostgresFact]
    public async Task The_migration_says_when_the_store_began_only_where_a_record_is_older()
    {
        // The migration just before, whichever it is.
        List<string> all;
        await using (var db = _database!.CreateAppContext())
            all = db.GetInfrastructure().GetRequiredService<IMigrationsAssembly>().Migrations.Keys.ToList();
        var own = all.FindIndex(id => id.EndsWith("_AddIndexFacts", StringComparison.Ordinal));
        async Task<string?> BeganAsync(bool withARecord)
        {
            using var database = new PostgresTestDatabase();
            await using var db = database.CreateAppContext();
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync(all[own - 1]);
            if (withARecord)
                await db.Database.ExecuteSqlRawAsync(
                    "SET session_replication_role = replica; INSERT INTO \"Locations\" SELECT (jsonb_populate_record(NULL::\"Locations\", jsonb_object_agg(a.attname, CASE "
                    + "WHEN a.atttypid = 'uuid'::regtype THEN to_jsonb(gen_random_uuid()) WHEN a.atttypid = 'boolean'::regtype THEN 'false'::jsonb "
                    + "WHEN a.atttypid IN ('integer'::regtype, 'bigint'::regtype, 'numeric'::regtype) THEN '1'::jsonb "
                    + "WHEN a.atttypid IN ('timestamptz'::regtype, 'timestamp'::regtype, 'date'::regtype) THEN to_jsonb(now()) "
                    + "WHEN a.atttypid = 'bytea'::regtype THEN to_jsonb('\\x00'::text) ELSE to_jsonb('x'::text) END))).* "
                    + "FROM pg_attribute a WHERE a.attrelid = '\"Locations\"'::regclass AND a.attnum > 0 AND NOT a.attisdropped AND a.attnotnull; "
                    + "RESET session_replication_role;");
            await migrator.MigrateAsync(all[own]);
            return database.Query("SELECT string_agg(\"Id\"::text || ' ' || (\"BeganAtUtc\" BETWEEN now() - interval '1 hour' AND now())::text, ',') FROM \"IndexFactState\"").Single();
        }

        Assert.Null(await BeganAsync(withARecord: false));
        Assert.Equal("1 true", await BeganAsync(withARecord: true));
    }

    [PostgresFact]
    public async Task Two_saves_at_once_write_one_first_value_for_a_field_and_for_a_detail_row()
    {
        var name = await CreateNameAsync("Carter", "Marcus", phone: "512-555-0100");
        var email = await Send(new SaveNameEmailCommand(name, null, "old@example.test"));

        await using (var one = CreateDb())
        await using (var other = CreateDb())
        {
            await SetPhoneAsync(one, name, "512-555-0111");
            await SetPhoneAsync(other, name, "512-555-0122");
            await one.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
        }
        await using (var one = CreateDb())
        await using (var other = CreateDb())
        {
            async Task ChangeAsync(AppDbContext db, string address) =>
                (await db.Names.Include(n => n.Emails).SingleAsync(n => n.Id == name))
                    .UpdateEmail(email, address, source: null, new UserModificationContext(UserA));
            await ChangeAsync(one, "one@example.test");
            await ChangeAsync(other, "other@example.test");
            await one.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
        }

        await using var db = CreateDb();
        Assert.Equal(["email:Changed", "email:First", "primary-phone:Changed", "primary-phone:First"],
            await db.IndexFacts.OrderBy(f => f.Field).ThenBy(f => f.Kind).Select(f => f.Field + ":" + f.Kind).ToListAsync());
    }

    /// <summary>The old list of descriptions, copied at a start (PR 2b-1): a row is known again by the moment it was recorded, as PostgreSQL keeps it.</summary>
    [PostgresFact]
    public async Task The_old_list_of_descriptions_is_copied_once_with_what_a_merge_gave_and_what_a_sealed_report_did()
    {
        var made = new DateTime(DateTime.UtcNow.Date.AddDays(-60).AddHours(18).Ticks + 1_234_567, DateTimeKind.Utc); // a tenth of a microsecond more than is kept
        var (gave, closed) = (new SourceReport(InvolvementOwnerTypes.Incident, await CreateIncidentAsync()), new SourceReport(InvolvementOwnerTypes.Incident, await CreateIncidentAsync()));
        var (survivor, retired) = (await CreateNameAsync("Harbinger", "Odalys"), await CreateNameAsync("Harbingr", "Odalys"));
        await using (var db = CreateDb())
            await db.Names.ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, made).SetProperty(n => n.HeightInches, 70));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == retired).ExecuteUpdateAsync(s => s.SetProperty(n => n.WeightLbs, 170));
        var merge = (await Send(new MergeNamesCommand(survivor, retired, [NameMergeFields.WeightLbs], "Same person: fingerprints match"))).MergeId;
        DateTime mergedAt;
        await using (var db = CreateDb())
        {
            mergedAt = (await db.NameMerges.SingleAsync(m => m.Id == merge)).MergedAtUtc;
            await db.IndexFacts.ExecuteDeleteAsync();
        }
        OldDescriptionList ListOf(Guid name) => new((day, at, said, source) => PlantOldDescriptionAsync(name, day, at, said, source));
        var (ours, theirs) = (ListOf(survivor), ListOf(retired));
        await theirs.FirstAsync(made, new(70, null, null, null, null));
        await theirs.ReportAsync(made.AddDays(5), made.AddDays(5), new(null, 170, null, null, null), gave);
        await ours.FirstAsync(made, new(70, null, null, null, null));
        await ours.ReportAsync(made.AddDays(7), made.AddDays(7), new(72, null, null, null, null), closed);
        await ours.EditAsync(mergedAt.AddMilliseconds(-2), d => d with { WeightLbs = 170 });
        await SealAsync(InvolvementOwnerTypes.Incident, closed.OwnerId);

        Assert.Equal(5, await CopyOldDescriptionsAsync());
        Assert.Equal(0, await CopyOldDescriptionsAsync());

        await using var after = CreateDb();
        Assert.Equal(
            [("height", "70", null, null), ("height", "72", closed.OwnerId, null), ("weight", "170", (Guid?)gave.OwnerId, (Guid?)merge)],
            (await after.IndexFacts.Where(f => f.SubjectId == survivor).OrderBy(f => f.Field).ThenBy(f => f.RecordedAtUtc).ToListAsync())
                .Select(f => (f.Field, f.Value!, f.SourceOwnerId, f.MergeId)));
        Assert.Equal(2, await after.IndexFacts.CountAsync(f => f.SubjectId == retired));
    }

    /// <summary>Forty thousand facts of other records, or as many as AUTHORITY_TEST_INDEX_FACTS says: ten to a record, one in five of a detail row, one in ten from a report.</summary>
    private async Task<int> PlantFactsAsync()
    {
        var facts = int.TryParse(Environment.GetEnvironmentVariable("AUTHORITY_TEST_INDEX_FACTS"), out var asked) ? asked : 40_000;
        await using var db = CreateDb();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(20));
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"IndexFacts\" (\"Id\", \"JurisdictionId\", \"SubjectType\", \"SubjectId\", \"ItemId\", \"Field\", \"Value\", \"DateBasis\", \"RecordedAtUtc\", \"Kind\", "
            + "\"KindSaidBy\", \"SourceOwnerType\", \"SourceOwnerId\", \"Origin\", \"BesideOnly\") "
            + "SELECT gen_random_uuid(), {0}, 'Name', md5((i / 10)::text)::uuid, CASE WHEN i % 5 = 0 THEN md5('i' || (i / 10))::uuid END, "
            + "(ARRAY['name','primary-phone','primary-address','email','drivers-license'])[1 + i % 5], 'value ' || i, 'Recorded', now(), 'Changed', 'Default', "
            + "CASE WHEN i % 10 = 0 THEN 'Incident' END, CASE WHEN i % 10 = 0 THEN md5('r' || (i / 30))::uuid END, 'Edit', false FROM generate_series(1, {1}) AS i",
            JurisdictionId, facts);
        await db.Database.ExecuteSqlRawAsync("ANALYZE \"IndexFacts\"");
        return facts;
    }

    /// <summary>How PostgreSQL goes about each of these reads, with what it was asked for.</summary>
    private async Task<List<(string Sql, string Plan)>> PlansAsync(IEnumerable<(string Sql, NpgsqlParameter[] Parameters)> reads)
    {
        var plans = new List<(string, string)>();
        await using var connection = new NpgsqlConnection(_database!.ConnectionString);
        await connection.OpenAsync();
        foreach (var (sql, parameters) in reads.DistinctBy(s => s.Sql))
        {
            await using var command = new NpgsqlCommand("EXPLAIN " + sql, connection);
            command.Parameters.AddRange(parameters.Select(p => p.Clone()).ToArray());
            await using var reader = await command.ExecuteReaderAsync();
            var plan = new List<string>();
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(0));
            plans.Add((sql, string.Join('\n', plan)));
        }
        return plans;
    }

    /// <summary>
    /// D23's budget, kept as what makes it true: the save's reads of the store use an index. Measured once on five million facts, with
    /// AUTHORITY_TEST_INDEX_FACTS=5000000; the figures are in the specification's "As built".
    /// </summary>
    [PostgresFact]
    public async Task A_save_finds_a_records_facts_by_an_index_however_many_there_are()
    {
        var name = await CreateNameAsync("Carter", "Marcus", phone: "512-555-0100");
        var email = await Send(new SaveNameEmailCommand(name, null, "old@example.test"));
        var facts = await PlantFactsAsync();

        _reads.Seen.Clear();
        var took = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            _reads.Time = TimeSpan.Zero;
            await using var db = CreateDb();
            await SetPhoneAsync(db, name, $"512-555-01{i + 10}");
            var watch = Stopwatch.StartNew();
            await db.SaveChangesAsync();
            watch.Stop();
            output.WriteLine($"save {watch.Elapsed.TotalMilliseconds:F1} ms, of which the store's reads {_reads.Time.TotalMilliseconds:F1} ms");
            took.Add(_reads.Time.TotalMilliseconds);
        }
        await Send(new SaveNameEmailCommand(name, email, "new@example.test"));
        output.WriteLine($"{facts} facts: the store's reads, median {took.Order().ElementAt(took.Count / 2):F2} ms");

        var plans = (await PlansAsync(_reads.Seen)).Select(p => p.Plan).ToList();
        Assert.Equal(2, plans.Count); // a name's own fields, and a detail row's
        Assert.All(plans, plan => Assert.DoesNotContain("Seq Scan", plan));
        Assert.Contains(plans, plan => plan.Contains("IX_IndexFacts_SubjectId_Field", StringComparison.Ordinal));
        Assert.Contains(plans, plan => plan.Contains("IX_IndexFacts_ItemId_Field", StringComparison.Ordinal));
    }

    /// <summary>
    /// The other half of D23's budget, kept the same way: one record's history of a hundred facts, over its own and its merged records' rows, is read by indexes, however
    /// many facts and people there are. Every read the reader makes runs here on PostgreSQL. The figures are in the specification's "As built: PR 2a-2".
    /// </summary>
    [PostgresFact]
    public async Task A_history_is_read_by_indexes_however_many_facts_and_people_there_are()
    {
        ActWith(Permissions.Agency.ToHashSet());
        var (name, sealedEmail) = await PersonWithAHistoryAsync();
        var shop = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        await Send(new SaveNameOrganizationContactCommand(shop, null, name, OrganizationContactRoles.KeyHolder, null, null, null, null, null));
        var facts = await PlantFactsAsync();
        var people = await PlantPeopleAsync(Math.Min(facts / 10, 100_000));

        async Task<IndexHistory> ReadAsync(Guid nameId)
        {
            using var scope = Provider.CreateScope();
            var history = await NameHistoryReader.ReadAsync(
                scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), nameId, tellsErrors: true, CancellationToken.None);
            return history!;
        }

        foreach (var (reader, permissions) in new (string, IReadOnlySet<string>)[]
        {
            ("a custodian", Permissions.Agency.ToHashSet()),
            ("an officer", Permissions.Agency.Except([Permissions.RestrictedSealed, Permissions.RestrictedJuvenile, Permissions.RecordsPseudonym]).ToHashSet()),
        })
        {
            ActWith(permissions);
            _reads.All = true;
            await ReadAsync(name); // the first compiles the queries
            var took = new List<(double All, double Reads)>();
            IndexHistory? history = null;
            for (var i = 0; i < 20; i++)
            {
                _reads.Seen.Clear();
                _reads.Time = TimeSpan.Zero;
                var watch = Stopwatch.StartNew();
                history = await ReadAsync(name);
                Assert.NotNull(history.ShownOn(AgencyDay));
                took.Add((watch.Elapsed.TotalMilliseconds, _reads.Time.TotalMilliseconds));
            }
            var (reads, entries) = (_reads.Seen.Count, history!.Fields.Sum(f => f.Entries.Count));
            Assert.Single((await ReadAsync(shop)).Fields, f => f.Field.Key == "contact"); // one more read: who the contacts are
            _reads.All = false;
            output.WriteLine(
                $"{facts} facts, {people} people, {reader}: {entries} entries in {took.Select(t => t.All).Order().ElementAt(took.Count / 2):F1} ms (at most {took.Max(t => t.All):F1}), of which "
                + $"{reads} reads {took.Select(t => t.Reads).Order().ElementAt(took.Count / 2):F1} ms");

            // What a sealed report gave is there for the one and not for the other, so the reads that decide it are among these.
            var isCustodian = permissions.Contains(Permissions.RestrictedSealed);
            Assert.Equal(isCustodian, history.Fields.Any(f => f.ItemId == sealedEmail));
            Assert.True(entries > 90);
            var plans = await PlansAsync(_reads.Seen);
            foreach (var (sql, plan) in plans)
                Assert.False(Planted.Any(table => plan.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal)), plan + "\n" + sql);
            Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_SubjectId_Field", StringComparison.Ordinal));
            Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_ItemId_Field", StringComparison.Ordinal));
        }
    }

    /// <summary>What a mistaken identity asks of the store (1.20, D17): what its arrest said of a detail before, and which name record the detail is on now.</summary>
    [PostgresFact]
    public async Task What_an_order_asks_about_past_values_is_read_by_indexes_however_many_facts_and_people_there_are()
    {
        var (witness, arrest) = (await CreateNameAsync("Harbour", "Odette"), Guid.NewGuid());
        await using (var db = CreateDb())
        {
            var email = await Send(new SaveNameEmailCommand(witness, null, "quill@example.test"));
            await Send(new SaveNameEmailCommand(witness, email, "odette@example.test"));
            await db.IndexFacts.Where(f => f.ItemId == email && f.Kind == IndexFactKinds.First).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.AlsoSourceOwnerType, InvolvementOwnerTypes.Arrest).SetProperty(f => f.AlsoSourceOwnerId, arrest));
        }
        var facts = await PlantFactsAsync();
        await PlantPeopleAsync(Math.Min(facts / 10, 100_000));

        using var scope = Provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        _reads.Seen.Clear();
        _reads.All = true;
        var past = Assert.Single(await CourtOrderPastDetails.ReadAsync(context, context.Access, [arrest], CancellationToken.None));
        _reads.All = false;

        Assert.Equal(("quill@example.test", witness), (past.Fact.Value, past.NameId));
        var plans = await PlansAsync(_reads.Seen);
        Assert.True(plans.Count >= 3);
        foreach (var (sql, plan) in plans)
            Assert.False(Planted.Any(table => plan.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal)), plan + "\n" + sql);
        Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_SourceOwnerId", StringComparison.Ordinal));
        Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_AlsoSourceOwnerId", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same of an order that takes a person out of a report, or removes their name record: whom a contact's past values mean, which were typed while the person's record was
    /// merged, by mistake, into another's (1.29, D15).
    /// </summary>
    [PostgresFact]
    public async Task What_was_typed_of_a_contact_while_they_were_merged_is_found_by_indexes_however_many_facts_and_people_there_are()
    {
        var (person, witness, report) = (await CreateNameAsync("Carter", "Marcus"), await CreateNameAsync("Harbour", "Odette"), Guid.NewGuid());
        var shop = await CreateNameAsync("Acme Supply", null, nameType: NameTypes.Business);
        var row = await Send(new SaveNameOrganizationContactCommand(shop, null, person, OrganizationContactRoles.KeyHolder, null, null, null));
        var merge = (await Send(new MergeNamesCommand(witness, person, [], "Same person: fingerprints match"))).MergeId;
        foreach (var phone in new[] { "512-555-0177", "512-555-0188" })
            await Send(new SaveNameOrganizationContactCommand(shop, row, witness, OrganizationContactRoles.KeyHolder, null, null, phone));
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.IndexFacts.Where(f => f.ItemId == row && f.Value!.Contains("512-555-0177")).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.SourceOwnerType, InvolvementOwnerTypes.Incident).SetProperty(f => f.SourceOwnerId, report)));
        var facts = await PlantFactsAsync();
        await PlantPeopleAsync(Math.Min(facts / 10, 100_000));
        // Every detail that the other facts are of names somebody too: otherwise those few that do are found by that alone.
        await using (var db = CreateDb())
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(20));
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"IndexFacts\" SET \"RefersToNameId\" = md5('n' || \"SubjectId\")::uuid WHERE \"ItemId\" IS NOT NULL AND \"RefersToNameId\" IS NULL; ANALYZE \"IndexFacts\"");
        }

        using var scope = Provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        _reads.Seen.Clear();
        _reads.All = true;
        var ofReport = await CourtOrderPastValues.TypedAsContactAsync(context, context.Access, report, new HashSet<Guid> { person }, CancellationToken.None);
        var ofEvery = await CourtOrderPastValues.TypedAsContactAsync(context, context.Access, [merge], new HashSet<Guid> { person }, CancellationToken.None);
        _reads.All = false;

        Assert.Single(ofReport);
        Assert.Equal(3, ofEvery.Count); // what the row said first, and the two phones
        var plans = await PlansAsync(_reads.Seen);
        Assert.True(plans.Count >= 5);
        foreach (var (sql, plan) in plans)
            Assert.False(Planted.Any(table => plan.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal)), plan + "\n" + sql);
        Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_SourceOwnerId", StringComparison.Ordinal));
        Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_ItemId_Field", StringComparison.Ordinal));
    }

    /// <summary>What a screen that shows a report with a protected victim reads each time: what their records said of them before (D17).</summary>
    [PostgresFact]
    public async Task What_a_protected_victims_records_said_before_is_read_by_indexes()
    {
        ActWith(Permissions.Agency.ToHashSet());
        var (name, _) = await PersonWithAHistoryAsync();
        var facts = await PlantFactsAsync();
        await PlantPeopleAsync(Math.Min(facts / 10, 100_000));

        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        _reads.Seen.Clear();
        _reads.All = true;
        var records = await EarlierDetails.RecordsOfAsync(db, [name], CancellationToken.None);
        var earlier = (await EarlierDetails.ReadAsync(db, records, CancellationToken.None))[name];
        var homes = await EarlierDetails.HomesAsync(db, [name], CancellationToken.None);
        _reads.All = false;

        Assert.Equal(2, records.Count); // the one merged into theirs, and not the one whose merge was undone
        Assert.Equal(["Cartwright", "Karter"], earlier.Names.Select(n => n.Last).Order());
        Assert.Equal((41, 11), (earlier.Phones.Count(p => !p.EndsWith("0101", StringComparison.Ordinal)), homes.Count));
        var plans = await PlansAsync(_reads.Seen);
        output.WriteLine(string.Join("\n\n", plans.Select(p => p.Sql + "\n" + p.Plan)));
        foreach (var (sql, plan) in plans)
            Assert.False(Planted.Any(table => plan.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal)), plan + "\n" + sql);
        Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_SubjectId_Field", StringComparison.Ordinal));
        Assert.Contains(plans, p => p.Plan.Contains("IX_IndexFacts_ItemId_Field", StringComparison.Ordinal));
    }

    /// <summary>The tables that <see cref="PlantFactsAsync"/> and <see cref="PlantPeopleAsync"/> fill.</summary>
    private static readonly string[] Planted =
        ["IndexFacts", "Names", "NameReadModels", "NameEmails", "NameAliases", "NameAddresses", "NameEmployers", "NameMerges", "NameMergeEntries"];

    private static DateOnly AgencyDay => DateOnly.FromDateTime(AgencyToday);

    /// <summary>A person with about a hundred facts, details of every kind and two merges, one of them undone; a value and a detail from a sealed report, and a value an order closed.</summary>
    private async Task<(Guid Name, Guid SealedEmail)> PersonWithAHistoryAsync()
    {
        var name = await CreateNameAsync("Carter", "Marcus", new DateTime(1988, 4, 12), phone: "512-555-0100");
        var other = await CreateNameAsync("Karter", "Marcus", new DateTime(1988, 4, 12), phone: "512-555-0101");
        var stranger = await CreateNameAsync("Cartier", "Marc", phone: "512-555-0102");
        var email = await Send(new SaveNameEmailCommand(name, null, "first@example.test"));
        await Send(new SaveNameEmailCommand(other, null, "other@example.test"));
        await Send(new SaveNameAliasCommand(other, null, null, "Cartwright", "Marc", null));
        await Send(new SaveNameAliasCommand(stranger, null, null, "Carton", "Marc", null));
        var address = await Send(new SaveNameAddressCommand(name, null, await CreateLocationAsync("Juniper Rd"), null, null, null));
        var employer = await Send(new SaveNameEmployerCommand(name, null, "Acme Supply", null, "Driver", null, null));
        for (var i = 0; i < 40; i++)
        {
            await using var db = CreateDb();
            await SetPhoneAsync(db, name, $"512-555-02{i:00}");
            await db.SaveChangesAsync();
        }
        for (var i = 0; i < 25; i++)
            await Send(new SaveNameEmailCommand(name, email, $"e{i}@example.test"));
        for (var i = 0; i < 10; i++)
            await Send(new SaveNameAddressCommand(name, address, await CreateLocationAsync($"Cypress {i} Ave"), null, null, null));
        for (var i = 0; i < 10; i++)
            await Send(new SaveNameEmployerCommand(name, employer, $"Shop {i}", null, "Driver", null, null));
        await Send(new MergeNamesCommand(name, other, [NameMergeFields.PrimaryPhone], "Same person: fingerprints match"));
        var undone = await Send(new MergeNamesCommand(name, stranger, [NameMergeFields.PrimaryPhone], "Same person: fingerprints match"));
        await Send(new UnmergeNameCommand(undone.MergeId, "Different people after all"));

        var incident = await CreateIncidentAsync();
        var sealedEmail = await Send(new SaveNameEmailCommand(name, null, "sealed@example.test", InvolvementOwnerTypes.Incident, incident));
        await SealAsync(InvolvementOwnerTypes.Incident, incident);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, await CreateIncidentAsync());
        await using (var db = CreateDb())
        {
            var changed = await db.IndexFacts.Where(f => f.SubjectId == name && f.Field == "primary-phone" && f.Kind == IndexFactKinds.Changed).OrderBy(f => f.RecordedAtUtc).Select(f => f.Id).Take(2).ToListAsync();
            await db.IndexFacts.Where(f => f.Id == changed[0]).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.SourceOwnerType, InvolvementOwnerTypes.Incident).SetProperty(f => f.SourceOwnerId, incident));
            var line = await db.CourtOrders.SelectMany(o => o.ScopeLines).Select(l => l.Id).SingleAsync();
            await db.IndexFacts.Where(f => f.Id == changed[1]).ExecuteUpdateAsync(s => s.SetProperty(f => f.ClosedByOrderLineId, line));
            return (name, sealedEmail);
        }
    }

    /// <summary>
    /// That many more people, those the planted facts are of: each a copy of one there is, with details of their own, and every other one with another one merged into it, so that
    /// PostgreSQL has a reason to use an index of each table a history is read from.
    /// </summary>
    private async Task<int> PlantPeopleAsync(int people)
    {
        await using var db = CreateDb();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(20));
        async Task CopyAsync(string table, string changes, string where = "true", string each = "1")
        {
            // The names and the numbers are written here; nothing in it comes from outside.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync(
                $"INSERT INTO \"{table}\" SELECT made.* FROM (SELECT t AS row FROM \"{table}\" AS t WHERE {where} LIMIT 1) AS one "
                + $"CROSS JOIN generate_series({each}, {people}, {each}) AS i CROSS JOIN LATERAL jsonb_populate_record(one.row, jsonb_build_object({changes})) AS made; ANALYZE \"{table}\"");
#pragma warning restore EF1002
        }

        const string Self = "md5(i::text)::uuid", Previous = "md5((i - 1)::text)::uuid", Merge = "md5('m' || i)::uuid";
        await CopyAsync("Names", $"'Id', {Self}, 'RecordNumber', 5000000 + i, 'MergedIntoNameId', NULL", "\"MergedIntoNameId\" IS NULL");
        await CopyAsync("NameReadModels", $"'Id', {Self}, 'RecordNumber', 5000000 + i, 'MergedIntoNameId', NULL", "\"MergedIntoNameId\" IS NULL");
        foreach (var table in new[] { "NameEmails", "NameAliases", "NameAddresses", "NameEmployers" })
            await CopyAsync(table, $"'Id', md5('{table}' || i)::uuid, 'NameId', {Self}");
        await CopyAsync("NameMerges", $"'Id', {Merge}, 'SurvivorNameId', {Self}, 'RetiredNameId', {Previous}", each: "2");
        await CopyAsync("NameMergeEntries", $"'Id', md5('e' || i)::uuid, 'MergeId', {Merge}, 'ItemId', md5('NameEmails' || i)::uuid", "\"ItemId\" IS NOT NULL", "2");
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Names\" AS n SET \"MergedIntoNameId\" = m.\"SurvivorNameId\" FROM \"NameMerges\" AS m WHERE m.\"RetiredNameId\" = n.\"Id\" AND m.\"UnmergedAtUtc\" IS NULL; ANALYZE \"Names\"");
        return people;
    }

    /// <summary>Every read of the store, or every read there is, with what it asked for, and how long they took.</summary>
    private sealed class ReadsOfTheStore : DbCommandInterceptor
    {
        public List<(string Sql, NpgsqlParameter[] Parameters)> Seen { get; } = [];
        public TimeSpan Time { get; set; }

        /// <summary>Not those of the store alone.</summary>
        public bool All { get; set; }

        private bool IsOne(DbCommand command) =>
            command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) && (All || command.CommandText.Contains("\"IndexFacts\"", StringComparison.Ordinal));

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (IsOne(command))
            {
                Seen.Add((command.CommandText, command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToArray()));
                Time += eventData.Duration;
            }
            return ValueTask.FromResult(result);
        }
    }
}
