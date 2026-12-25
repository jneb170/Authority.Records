using System.Data.Common;
using System.Diagnostics;
using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ValueObjects;
using Npgsql;
using Shared.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Roadmap 1.14 PR 3a on PostgreSQL at an agency's volume (<see cref="SearchVolumeFixture"/>, A2): for a selective term of
/// each reading the report, location, vehicle and property groups take, every statement the handler sends is planned,
/// with the planner's own settings, without a sequential scan of a searched table, and the whole search returns within 2
/// seconds (<see cref="TimedAsync"/>); case is ignored on each number, address, model and make field the groups match; <c>%</c> and <c>_</c> typed
/// are no wildcards. The terms are taken from the fixture's rows, which the tests only read.
/// </summary>
[Collection(SearchVolumeCollection.Name)]
public sealed class PostgresSearchAllTests(SearchVolumeFixture fixture, ITestOutputHelper output)
{
    private static readonly string[] SearchedTables =
        ["IncidentReadModels", "ArrestReadModels", "CitationReadModels", "FieldContactReadModels", "CaseReadModels", "LocationReadModels",
            "VehicleReadModels", "VehiclePlates", "PropertyItemReadModels", "NameReadModels", "NameMatchKeyReadModels"];

    /// <summary>The reads of a records clerk, agency-wide, who qualifies for no restriction.</summary>
    private static readonly IReadOnlySet<string> Reads = new HashSet<string>
    {
        Permissions.RecordsRead, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead,
        Permissions.CaseRead, Permissions.LocationRead, Permissions.VehicleRead, Permissions.PropertyRead, Permissions.NameRead,
        Permissions.FieldContactRead,
    };

    private string Value(string sql) => fixture.Database.Query(sql).Single()!;

    private string Of(string table, string column, string kind, int g) =>
        Value($"SELECT \"{column}\" FROM \"{table}\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf(kind, g)}'");

    [PostgresFact]
    public async Task For_a_selective_term_of_each_reading_no_searched_table_is_scanned_and_the_search_takes_under_two_seconds()
    {
        // Row 4583 of each kind: no Sensitive incident, no juvenile arrest; its location has an invented street, 4587 a
        // place name (the fixture's choices).
        const int g = 4583;
        var street = $"{Of("LocationReadModels", "StreetNumber", "location", g)} {Of("LocationReadModels", "StreetAddress", "location", g)}";
        // A street number with a letter, which none of the fixture's has: the plan only (its digits serve the index).
        (string Term, string Kind, Guid? Expected)[] terms =
        [
            (Of("LocationReadModels", "StreetNumber", "location", g) + "B " + Of("LocationReadModels", "StreetAddress", "location", g),
                SearchKinds.Location, null),
            (Of("IncidentReadModels", "IncidentNum", "incident", g), SearchKinds.Incident, SearchVolumeFixture.IdOf("incident", g)),
            (Of("IncidentReadModels", "CFSNum", "incident", g).ToLowerInvariant(), SearchKinds.Incident, SearchVolumeFixture.IdOf("incident", g)),
            (Of("IncidentReadModels", "LocalNum", "incident", g), SearchKinds.Incident, SearchVolumeFixture.IdOf("incident", g)),
            (Of("ArrestReadModels", "ArrestNum", "arrest", g), SearchKinds.Arrest, SearchVolumeFixture.IdOf("arrest", g)),
            (Of("CitationReadModels", "CitationNum", "citation", g), SearchKinds.Citation, SearchVolumeFixture.IdOf("citation", g)),
            (Of("CaseReadModels", "IncidentNum", "case", g), SearchKinds.Case, SearchVolumeFixture.IdOf("case", g)),
            (Of("IncidentReadModels", "RecordNumber", "incident", g), SearchKinds.Incident, SearchVolumeFixture.IdOf("incident", g)),
            (Of("LocationReadModels", "RecordNumber", "location", g), SearchKinds.Location, SearchVolumeFixture.IdOf("location", g)),
            (Of("FieldContactReadModels", "RecordNumber", "contact", g), SearchKinds.FieldContact, SearchVolumeFixture.IdOf("contact", g)),
            (street, SearchKinds.Location, SearchVolumeFixture.IdOf("location", g)),
            (Of("LocationReadModels", "CommonPlaceName", "location", 4587), SearchKinds.Location, SearchVolumeFixture.IdOf("location", 4587)),
            (Of("LocationReadModels", "CrossStreetKey", "location", 4589).ToLowerInvariant(), SearchKinds.Location, SearchVolumeFixture.IdOf("location", 4589)),
            (Of("LocationReadModels", "Zip", "location", g) + " " + Of("LocationReadModels", "StreetAddress", "location", g),
                SearchKinds.Location, SearchVolumeFixture.IdOf("location", g)),
            // Vehicles: a plate (current, and a pattern), a VIN and its end, an owner-applied number (row 4580's), the record
            // number, and row 4580's invented model with its make and year.
            (Of("VehiclePlates", "Number", "plate", g), SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", g)),
            (Of("VehiclePlates", "Number", "plate", g)[..5] + "*", SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", g)),
            (Of("VehicleReadModels", "Vin", "vehicle", g), SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", g)),
            (Of("VehicleReadModels", "Vin", "vehicle", g)[^7..], SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", g)),
            ("OAN4580", SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", 4580)),
            (Of("VehicleReadModels", "RecordNumber", "vehicle", g), SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", g)),
            ($"{Of("VehicleReadModels", "ModelYear", "vehicle", 4580)} {Of("VehicleReadModels", "MakeCode", "vehicle", 4580)} {Of("VehicleReadModels", "Model", "vehicle", 4580)}",
                SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", 4580)),
            // Property: a serial whole and a run of it, an owner-applied number (row 4581's), the record number, and row 4580's
            // invented make and model.
            (Of("PropertyItemReadModels", "SerialNumber", "property", g), SearchKinds.Property, SearchVolumeFixture.IdOf("property", g)),
            (Of("PropertyItemReadModels", "SerialNumber", "property", g)[2..8], SearchKinds.Property, SearchVolumeFixture.IdOf("property", g)),
            ("OAN4581", SearchKinds.Property, SearchVolumeFixture.IdOf("property", 4581)),
            (Of("PropertyItemReadModels", "RecordNumber", "property", g), SearchKinds.Property, SearchVolumeFixture.IdOf("property", g)),
            ($"{Of("PropertyItemReadModels", "Make", "property", 4580)} {Of("PropertyItemReadModels", "Model", "property", 4580)}",
                SearchKinds.Property, SearchVolumeFixture.IdOf("property", 4580)),
            // Names (PR 3b): row 4583's invented surname, with its first name, its date of birth, a comma; the record number;
            // row 4580's business; and, the plan only, a common surname with an initial (A2's "Smith J") and the surname
            // misspelt (sounds-like is on by default; the fixture's Soundex is a stand-in, so it finds nothing). Every Johnson in
            // the fixture is a Patricia (Smith and Lee fall on its businesses).
            (Of("NameReadModels", "LastOrBusinessName", "name", g), SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            ($"{Of("NameReadModels", "FirstName", "name", g)} {Of("NameReadModels", "LastOrBusinessName", "name", g)}",
                SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            ($"{Of("NameReadModels", "LastOrBusinessName", "name", g)}, {Of("NameReadModels", "FirstName", "name", g)[..1]}",
                SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            ($"{Of("NameReadModels", "LastOrBusinessName", "name", g)} {DateOnly.FromDateTime(DateTime.Parse(Of("NameReadModels", "DateOfBirth", "name", g), System.Globalization.CultureInfo.InvariantCulture)):M/d/yyyy}",
                SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            ($"{Of("NameReadModels", "LastOrBusinessName", "name", g)} {DateTime.Parse(Of("NameReadModels", "DateOfBirth", "name", g), System.Globalization.CultureInfo.InvariantCulture).Year}",
                SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            (Of("NameReadModels", "RecordNumber", "name", g), SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            (Of("NameReadModels", "LastOrBusinessName", "name", 4580), SearchKinds.Organization, SearchVolumeFixture.IdOf("name", 4580)),
            // A year beside a business name is a word of the name (the plan only).
            (Of("NameReadModels", "LastOrBusinessName", "name", 4580) + " 1999", SearchKinds.Organization, null),
            // PR 6: an organization's legal-form and article words left out, and (the plan only) a final S read as its
            // organization form, which a key must equal.
            ($"The {Of("NameReadModels", "LastOrBusinessName", "name", 4580)} Co.", SearchKinds.Organization, SearchVolumeFixture.IdOf("name", 4580)),
            (Of("NameReadModels", "LastOrBusinessName", "name", 4580) + "s", SearchKinds.Organization, null),
            // Two words: each word's set also holds the keys the words joined start or equal (an alias's), the plan only.
            ($"{Of("NameReadModels", "LastOrBusinessName", "name", 4580)} Pharmacy", SearchKinds.Organization, null),
            ("Johnson P", SearchKinds.Person, null),
            (Of("NameReadModels", "LastOrBusinessName", "name", g)[..^1] + "x", SearchKinds.Person, null),
        ];

        // PR 6: the organizations alone, narrowed to those whose type is not recorded (every business of the fixture), and to
        // a type none has (the plan only).
        var filtered = new (string Term, string? Type, bool NotRecorded, Guid? Expected)[]
        {
            (Of("NameReadModels", "LastOrBusinessName", "name", 4580), null, true, SearchVolumeFixture.IdOf("name", 4580)),
            (Of("NameReadModels", "LastOrBusinessName", "name", 4580), OrganizationTypes.School, false, null),
        };

        foreach (var (term, kind, expected) in terms)
            await CheckAsync(term, kind, expected, () => SearchAsync(term));
        foreach (var (term, type, notRecorded, expected) in filtered)
            await CheckAsync(term, SearchKinds.Organization, expected,
                () => SearchAsync(term, SearchKinds.Organization, organizationType: type, organizationTypeNotRecorded: notRecorded));
    }

    /// <summary>The wall-clock budget of one whole search.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A search after one run that compiles its queries. The clock also counts whatever else holds the runner's cores (the
    /// test classes beside this one), so a run at or over <see cref="Budget"/> is measured again, twice at most, and the
    /// fastest is returned: a search that is itself too slow is too slow each time.
    /// </summary>
    private static async Task<(SearchAllResult Result, TimeSpan Elapsed, List<CapturedCommand> Commands)> TimedAsync(
        Func<Task<(SearchAllResult Result, TimeSpan Elapsed, List<CapturedCommand> Commands)>> search)
    {
        await search();
        var fastest = await search();
        for (var again = 0; again < 2 && fastest.Elapsed >= Budget; again++)
        {
            var next = await search();
            if (next.Elapsed < fastest.Elapsed)
                fastest = next;
        }
        return fastest;
    }

    /// <summary>
    /// Runs a search (<see cref="TimedAsync"/>) and checks it: it found the record a term was taken from, took under
    /// <see cref="Budget"/>, and no statement of it scans a searched table.
    /// </summary>
    private async Task CheckAsync(
        string term, string kind, Guid? expected, Func<Task<(SearchAllResult Result, TimeSpan Elapsed, List<CapturedCommand> Commands)>> search)
    {
        var (result, elapsed, commands) = await TimedAsync(search);
        output.WriteLine($"{term}: {elapsed.TotalMilliseconds:F0} ms, {commands.Count} statements");

        Assert.True(expected is null || result.Groups.SingleOrDefault(r => r.Kind == kind)?.Items.Any(i => i.RecordId == expected) == true,
            $"\"{term}\" did not find the {kind} it was taken from.");
        Assert.True(elapsed < Budget, $"\"{term}\" took {elapsed.TotalSeconds:F2} s.");
        var searching = commands.Where(c => SearchedTables.Any(t => c.Text.Contains($"\"{t}\"", StringComparison.Ordinal))).ToList();
        Assert.NotEmpty(searching);
        foreach (var command in searching)
        {
            var plan = Explain(command);
            foreach (var table in SearchedTables)
                Assert.False(plan.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal),
                    $"\"{term}\" scans {table}:\n{command.Text}\n{plan}");
        }
    }

    [PostgresFact]
    public async Task With_direction_and_street_type_items_a_term_keeps_its_selective_words_index_and_one_of_such_words_alone_stays_within_the_budget()
    {
        // The fixture holds no picklist items; these two are taken out again, as the other tests read the same database.
        var database = fixture.Database;
        var items = new[]
        {
            new PicklistItem(database.TenantId, database.AgencyId, PicklistTypes.Direction, "E", "E", 1),
            new PicklistItem(database.TenantId, database.AgencyId, PicklistTypes.StreetType, "St", "St", 1),
        };
        await using (var app = database.CreateAppContext())
        {
            app.PicklistItems.AddRange(items);
            await app.SaveChangesAsync();
        }
        try
        {
            const int g = 4583;
            var term = $"{Of("LocationReadModels", "StreetNumber", "location", g)} E {Of("LocationReadModels", "StreetAddress", "location", g)} St";
            await SearchAsync(term);
            var (_, _, commands) = await SearchAsync(term);
            var locations = Assert.Single(commands, c => c.Text.Contains("\"LocationReadModels\"", StringComparison.Ordinal)
                                                         && c.Text.Contains("\"PreDirectionId\"", StringComparison.Ordinal));
            var plan = Explain(locations);
            Assert.False(plan.Contains("Seq Scan on \"LocationReadModels\"", StringComparison.Ordinal), $"\"{term}\" scans the locations:\n{plan}");

            var (_, alone, _) = await TimedAsync(() => SearchAsync("E St"));
            output.WriteLine($"E St: {alone.TotalMilliseconds:F0} ms");
            Assert.True(alone < Budget, $"\"E St\" took {alone.TotalSeconds:F2} s.");
        }
        finally
        {
            database.Query($"DELETE FROM \"PicklistItems\" WHERE \"Id\" IN ('{items[0].Id}', '{items[1].Id}')");
        }
    }

    [PostgresFact]
    public async Task A_common_year_make_and_model_and_a_make_or_a_year_alone_stay_within_the_budget()
    {
        // Row 4583's year, make (by the first word of its name in the NCIC table) and model: in the fixture every vehicle of
        // that year and make is that model, so the term matches hundreds, as a make or a year alone matches thousands.
        const int g = 4583;
        var code = Of("VehicleReadModels", "MakeCode", "vehicle", g);
        var make = Modules.Records.Application.Picklists.Ncic.NcicCodeTables.For(PicklistTypes.VehicleMake)!.Codes
            .First(c => c.Value == code).Label.Split(' ')[0];
        var common = $"{Of("VehicleReadModels", "ModelYear", "vehicle", g)} {make} {Of("VehicleReadModels", "Model", "vehicle", g)}";

        var year = Of("VehicleReadModels", "ModelYear", "vehicle", g);
        foreach (var (term, kind) in new[] { (common, SearchKinds.Vehicle), (make, (string?)null), (year, null) })
        {
            var (result, elapsed, _) = await TimedAsync(() => SearchAsync(term, kind));
            output.WriteLine($"{term}: {elapsed.TotalMilliseconds:F0} ms");
            Assert.True(elapsed < Budget, $"\"{term}\" took {elapsed.TotalSeconds:F2} s.");
            Assert.True(result.Groups.Single(r => r.Kind == SearchKinds.Vehicle).CountIsCapped, $"\"{term}\" found fewer than expected.");
        }
    }

    [PostgresFact]
    public async Task A_common_surname_alone_with_an_initial_or_with_its_first_name_stays_within_the_budget()
    {
        // About 830 persons each (the fixture gives every Johnson the first name Patricia).
        foreach (var term in new[] { "Johnson", "Johnson P", "Patricia Johnson", "Johnson, Patricia" })
        {
            var (result, elapsed, _) = await TimedAsync(() => SearchAsync(term));
            output.WriteLine($"{term}: {elapsed.TotalMilliseconds:F0} ms");
            Assert.True(elapsed < Budget, $"\"{term}\" took {elapsed.TotalSeconds:F2} s.");
            Assert.True(result.Groups.Single(r => r.Kind == SearchKinds.Person).CountIsCapped, $"\"{term}\" found fewer than expected.");
        }
    }

    [PostgresFact]
    public async Task A_protected_victim_is_left_out_unless_the_grant_covers_the_incident_with_no_scan_and_within_the_budget()
    {
        // Name 5005 (an invented surname) is a victim with a pseudonym in force ("V.6") on an incident of this agency that
        // no one recorded as theirs (the fixture's choices).
        const int g = 5005;
        Assert.True(SearchVolumeFixture.HasPseudonym(g));
        var victim = SearchVolumeFixture.IdOf("name", g);
        var holder = new HashSet<string>(Reads) { Permissions.RecordsPseudonym };
        (string Who, IReadOnlySet<string> Held, Func<string, PermissionScope?>? ScopeOf, bool Finds)[] readers =
        [
            ("a reader without records.pseudonym", Reads, null, false),
            ("a holder agency-wide", holder, null, true),
            ("a holder of their own records", holder, p => p == Permissions.RecordsPseudonym ? PermissionScope.Own : PermissionScope.Agency, false),
        ];
        var surname = Of("NameReadModels", "LastOrBusinessName", "name", g);
        foreach (var term in new[] { surname, $"{Of("NameReadModels", "FirstName", "name", g)} {surname}", Of("NameReadModels", "RecordNumber", "name", g) })
        foreach (var (who, held, scopeOf, finds) in readers)
        {
            var (result, elapsed, commands) = await TimedAsync(() => SearchAsync(term, held: held, scopeOf: scopeOf));
            output.WriteLine($"{term}, {who}: {elapsed.TotalMilliseconds:F0} ms, {commands.Count} statements");

            var row = result.Groups.SingleOrDefault(r => r.Kind == SearchKinds.Person)?.Items.SingleOrDefault(i => i.RecordId == victim);
            Assert.True(finds == row is not null, $"\"{term}\", {who}: found {row is not null}.");
            if (row is not null)
                Assert.Equal("V.6", row.Pseudonym);
            Assert.True(elapsed < Budget, $"\"{term}\", {who}: took {elapsed.TotalSeconds:F2} s.");
            foreach (var command in commands.Where(c => SearchedTables.Any(t => c.Text.Contains($"\"{t}\"", StringComparison.Ordinal))))
            {
                var plan = Explain(command);
                foreach (var table in SearchedTables)
                    Assert.False(plan.Contains($"Seq Scan on \"{table}\"", StringComparison.Ordinal),
                        $"\"{term}\", {who}: scans {table}:\n{command.Text}\n{plan}");
            }
        }
    }

    [PostgresFact]
    public async Task Case_is_ignored_on_each_number_and_address_field()
    {
        const int g = 4583;
        (string Value, string Kind, Guid Expected)[] fields =
        [
            (Of("IncidentReadModels", "CFSNum", "incident", g), SearchKinds.Incident, SearchVolumeFixture.IdOf("incident", g)),
            (Of("IncidentReadModels", "LocalNum", "incident", g), SearchKinds.Incident, SearchVolumeFixture.IdOf("incident", g)),
            (Of("ArrestReadModels", "ArrestNum", "arrest", g), SearchKinds.Arrest, SearchVolumeFixture.IdOf("arrest", g)),
            (Of("CitationReadModels", "CitationNum", "citation", g), SearchKinds.Citation, SearchVolumeFixture.IdOf("citation", g)),
            (Of("LocationReadModels", "StreetAddress", "location", g), SearchKinds.Location, SearchVolumeFixture.IdOf("location", g)),
            (Of("LocationReadModels", "CommonPlaceName", "location", 4587), SearchKinds.Location, SearchVolumeFixture.IdOf("location", 4587)),
            (Of("VehicleReadModels", "Model", "vehicle", 4580), SearchKinds.Vehicle, SearchVolumeFixture.IdOf("vehicle", 4580)),
            (Of("PropertyItemReadModels", "Make", "property", 4580), SearchKinds.Property, SearchVolumeFixture.IdOf("property", 4580)),
            (Of("PropertyItemReadModels", "Model", "property", 4580), SearchKinds.Property, SearchVolumeFixture.IdOf("property", 4580)),
            (Of("NameReadModels", "LastOrBusinessName", "name", g), SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            (Of("NameReadModels", "FirstName", "name", g) + " " + Of("NameReadModels", "LastOrBusinessName", "name", g),
                SearchKinds.Person, SearchVolumeFixture.IdOf("name", g)),
            (Of("NameReadModels", "LastOrBusinessName", "name", 4580), SearchKinds.Organization, SearchVolumeFixture.IdOf("name", 4580)),
        ];

        foreach (var (value, kind, expected) in fields)
        {
            var mixed = string.Concat(value.Select((c, i) => i % 2 == 0 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)));
            foreach (var typed in new[] { value.ToUpperInvariant(), value.ToLowerInvariant(), mixed })
            {
                var (result, _, _) = await SearchAsync(typed, kind);
                Assert.True(result.Groups.SingleOrDefault()?.Items.Any(i => i.RecordId == expected) == true,
                    $"\"{typed}\" did not find the {kind} whose field holds \"{value}\".");
            }
        }

        // A city holds thousands of locations; one is enough here, through the kind's cap.
        var city = Of("LocationReadModels", "City", "location", g);
        var (byCity, _, _) = await SearchAsync(city.ToUpperInvariant(), SearchKinds.Location);
        Assert.True(Assert.Single(byCity.Groups).CountIsCapped);
    }

    [PostgresFact]
    public async Task A_percent_sign_or_underscore_typed_is_no_wildcard()
    {
        const int g = 4583;
        var arrest = Of("ArrestReadModels", "ArrestNum", "arrest", g);
        var citation = Of("CitationReadModels", "CitationNum", "citation", g);
        Assert.Contains('-', arrest);

        // "_" in place of the dash, and "%" in place of a run, would match as wildcards.
        Assert.Empty((await SearchAsync(arrest.Replace('-', '_'), SearchKinds.Arrest)).Result.Groups);
        Assert.Empty((await SearchAsync(citation[..2] + "%" + citation[^4..], SearchKinds.Citation)).Result.Groups);
    }

    /// <param name="held">The permissions held (<see cref="Reads"/> by default), each at <paramref name="scopeOf"/>'s scope or agency-wide.</param>
    private async Task<(SearchAllResult Result, TimeSpan Elapsed, List<CapturedCommand> Commands)> SearchAsync(
        string term, string? kind = null, IReadOnlySet<string>? held = null, Func<string, PermissionScope?>? scopeOf = null,
        string? organizationType = null, bool organizationTypeNotRecorded = false)
    {
        held ??= Reads;
        var database = fixture.Database;
        var capture = new CommandCapture();
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).AddInterceptors(capture).Options,
            new TestTenantProvider(database.TenantId, database.AgencyId),
            new TestDomainEventDispatcher(),
            recordAccess: new FixedAccess(RecordAccess.For(database.AgencyId, SearchVolumeFixture.Clerk, held.Contains,
                scopeOf: scopeOf is null ? null : p => held.Contains(p) ? scopeOf(p) : null,
                // The fixture's contacts are of the 900 days before 2 January 2026: within their period, which the search still has to ask.
                fieldContactCutoffs: () => new FieldContactRetention(36, 12, TimeZoneInfo.Utc).At(new DateTime(2026, 1, 3, 18, 0, 0, DateTimeKind.Utc)))));
        var handler = new SearchAllHandler(db, new TestTenantProvider(database.TenantId, database.AgencyId), new ReadsUser(held));

        var clock = Stopwatch.StartNew();
        var result = await handler.Handle(
            new SearchAllQuery(term, kind, OrganizationType: organizationType, OrganizationTypeNotRecorded: organizationTypeNotRecorded),
            CancellationToken.None);
        return (result, clock.Elapsed, capture.Commands);
    }

    /// <summary>The plan of a statement the handler sent, with its own parameter values, one line of text per plan line.</summary>
    private string Explain(CapturedCommand command)
    {
        using var connection = new NpgsqlConnection(fixture.Database.ConnectionString);
        connection.Open();
        using var explain = new NpgsqlCommand("EXPLAIN " + command.Text, connection);
        foreach (var parameter in command.Parameters)
            explain.Parameters.Add(parameter.Clone());
        using var reader = explain.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
            lines.Add(reader.GetString(0));
        return string.Join('\n', lines);
    }

    private sealed record CapturedCommand(string Text, IReadOnlyList<NpgsqlParameter> Parameters);

    /// <summary>Keeps each query the context sends, with copies of its parameters.</summary>
    private sealed class CommandCapture : DbCommandInterceptor
    {
        public List<CapturedCommand> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(new CapturedCommand(command.CommandText, command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToList()));
            return ValueTask.FromResult(result);
        }
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }
}

/// <summary>
/// Roadmap 1.14 PR 3a on PostgreSQL, on a small database of its own: a number holding <c>%</c>, <c>_</c> or <c>\</c> is
/// found by typing those characters, which match only themselves (D10), whatever their case around them; a street
/// number, stored as typed, is found whatever the case of its letter.
/// </summary>
public sealed class PostgresSearchTermTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresSearchTermTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    private async Task<Guid> IncidentAsync(string number)
    {
        await using var app = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, Description = "Search term test", CFSNum = "", LocalNum = "" },
        });
        app.Incidents.Add(incident);
        await app.SaveChangesAsync();
        app.IncidentReadModels.Add(IncidentReadModel.From(incident, 0, 0));
        await app.SaveChangesAsync();
        return incident.Id;
    }

    private async Task<Guid> LocationAsync(string streetNumber, string street)
    {
        await using var app = Database.CreateAppContext();
        var location = new LocationFactory().Create(Database.TenantId, street, "Plano", streetNumber: streetNumber);
        app.Locations.Add(location);
        await app.SaveChangesAsync();
        app.LocationReadModels.Add(LocationReadModel.From(location));
        await app.SaveChangesAsync();
        return location.Id;
    }

    private async Task<IReadOnlyList<Guid>> FoundAsync(string term, string kind = SearchKinds.Incident)
    {
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId),
            new TestDomainEventDispatcher(),
            recordAccess: new FixedAccess(RecordAccess.For(Database.AgencyId, Guid.NewGuid(),
                p => p is Permissions.RecordsRead or Permissions.IncidentRead or Permissions.LocationRead)));
        var result = await new SearchAllHandler(db, new TestTenantProvider(Database.TenantId, Database.AgencyId),
                new ReadsUser(new HashSet<string> { Permissions.RecordsRead, Permissions.IncidentRead, Permissions.LocationRead }))
            .Handle(new SearchAllQuery(term, kind), CancellationToken.None);
        return result.Groups.SelectMany(g => g.Items).Select(i => i.RecordId).ToList();
    }

    [PostgresFact]
    public async Task Percent_underscore_and_backslash_match_only_themselves()
    {
        var percent = await IncidentAsync("26-LIT%001");
        var underscore = await IncidentAsync("26-LIT_002");
        var backslash = await IncidentAsync(@"26-LIT\003");
        await IncidentAsync("26-LITX001");
        await IncidentAsync("26-LITX002");
        await IncidentAsync("26-LITX003");

        Assert.Equal([percent], await FoundAsync("lit%001"));
        Assert.Equal([underscore], await FoundAsync("Lit_002"));
        Assert.Equal([backslash], await FoundAsync(@"LIT\003"));
        Assert.Equal(6, (await FoundAsync("26-lit")).Count);
    }

    [PostgresFact]
    public async Task A_street_number_with_a_letter_is_found_whatever_the_case_typed()
    {
        var lower = await LocationAsync("100b", "Elm");
        var upper = await LocationAsync("12A", "Elm");
        await LocationAsync("100", "Elm");

        foreach (var typed in new[] { "100b", "100B", "100B elm" })
            Assert.Equal([lower], await FoundAsync(typed, SearchKinds.Location));
        Assert.Equal([upper], await FoundAsync("12a Elm", SearchKinds.Location));
        Assert.Equal(2, (await FoundAsync("100 Elm", SearchKinds.Location)).Count);
    }

    private sealed class FixedAccess(RecordAccess access) : IRecordAccessContext
    {
        public RecordAccess Current => access;
    }

}

/// <summary>A user holding exactly the permissions given, agency-wide: the reader the tests' record access is made for.</summary>
file sealed class ReadsUser(IReadOnlySet<string> held) : ICurrentUserContext
{
    public bool IsInRole(string roleName) => false;
    public bool HasPermission(string permission) => held.Contains(permission);
    public bool IsDemoUser => false;
}
