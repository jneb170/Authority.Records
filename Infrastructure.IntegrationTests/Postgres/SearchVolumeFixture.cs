using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.FieldContacts;
using Npgsql;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// A migrated PostgreSQL database holding the search's tables at an agency's volume (roadmap 1.14, amendment A2): about
/// 100,000 names with their match keys and about 50,000 rows of each other table the search reads, with what its
/// visibility filters read (involvements for three names in twenty, juvenile-only names on their own juvenile arrests
/// under 1.3 D15, sensitive incidents under 1.3 D11, pseudonyms in force under 1.27), loaded by one
/// <c>INSERT ... SELECT generate_series</c> a table and then vacuumed and analysed, so a test can read the planner's own
/// plan for a search predicate. Shared by the test classes of <see cref="SearchVolumeCollection"/>, so it loads once a run:
/// PR 2's index tests use it; PRs 3a and 3b assert their plans on it.
/// </summary>
/// <remarks>
/// <para>Every value is derived from the row's number <c>g</c> (1 to the table's count), never random, so a test can
/// name what it searches for: ids are <see cref="IdOf"/>; record numbers are <c>10000 + g</c> (names, incidents,
/// arrests, citations), <c>20000 + g</c> (locations), <c>40000 + g</c> (property) and <c>50000 + g</c> (vehicles);
/// incident numbers <c>26-</c> and six digits, CFS numbers <c>CFS</c> and the number, local numbers <c>L</c> and the
/// number, arrest numbers <c>AR-</c> and six digits, citation numbers <c>CT</c> and seven digits. A name's surname is one
/// of forty common ones for every third name (<see cref="CommonSurnames"/>) and an invented one otherwise; a twentieth
/// of the names are businesses. Half the middle names, and a quarter of the vehicle models and property makes and
/// models, are invented too, so a selective term reaches each indexed column but the city. Every twentieth report belongs to
/// <see cref="OtherAgencyId"/>. Arrest <c>a</c>'s subject is name <c>2a - 1</c>; citation <c>c</c>'s defendant an even
/// name, so a juvenile-only name is on its arrest alone.</para>
/// <para>The aggregate rows the read models are made from (names, incidents, arrests, citations, vehicles and their
/// plates, property) are loaded too, so <c>RebuildReadModelsCommand</c> can be timed on it (A3). Columns a row does not
/// set are filled with a neutral value for their type (<see cref="InsertAsync"/>): the rows are for searching and
/// planning, not for opening a record's page. The record-number counters are moved past the loaded rows (the
/// locations' past their read models', the only location rows loaded), so a test may add records through the
/// application.</para>
/// <para>About 40 seconds to load on a four-core machine. Skipped, with nothing created, when no PostgreSQL server is
/// configured (<see cref="PostgresTestServer"/>).</para>
/// </remarks>
public sealed class SearchVolumeFixture : IDisposable
{
    public const int NameCount = 100_000;

    public const int RowCount = 50_000;

    /// <summary>The surnames every third name takes, in turn: a surname shared by hundreds of people, as at an agency.</summary>
    public static readonly IReadOnlyList<string> CommonSurnames =
    [
        "Smith", "Johnson", "Williams", "Brown", "Jones", "Garcia", "Miller", "Davis", "Rodriguez", "Martinez",
        "Hernandez", "Lopez", "Gonzalez", "Wilson", "Anderson", "Thomas", "Taylor", "Moore", "Jackson", "Martin",
        "Lee", "Perez", "Thompson", "White", "Harris", "Sanchez", "Clark", "Ramirez", "Lewis", "Robinson",
        "Walker", "Young", "Allen", "King", "Wright", "Scott", "Torres", "Nguyen", "Hill", "Flores",
    ];

    /// <summary>The first names four names in five take, in turn; the rest have an invented one.</summary>
    public static readonly IReadOnlyList<string> CommonFirstNames =
    [
        "James", "Mary", "John", "Patricia", "Robert", "Jennifer", "Michael", "Linda", "William", "Elizabeth",
        "David", "Barbara", "Richard", "Susan", "Joseph", "Jessica", "Thomas", "Sarah", "Charles", "Karen",
        "Christopher", "Nancy", "Daniel", "Lisa", "Matthew", "Betty", "Anthony", "Margaret", "Mark", "Sandra",
        "Jose", "Maria", "Juan", "Ana", "Luis", "Carmen", "Kevin", "Ashley", "Brian", "Emily",
    ];

    private static readonly string[] Streets =
    [
        "Main", "Elm", "Oak", "Pecan", "Cedar", "Maple", "Park", "Washington", "Lake", "Hill",
        "Preston", "Spring Creek", "Legacy", "Coit", "Independence", "Custer", "Alma", "Jupiter", "Parker", "Plano",
    ];

    private static readonly string[] Cities =
    [
        "Plano", "Dallas", "Frisco", "Allen", "McKinney", "Richardson", "Garland", "Irving", "Austin", "Houston",
        "Denton", "Wylie", "Murphy", "Sachse", "Lewisville",
    ];

    private static readonly string[] VehicleMakes = ["FORD", "TOYT", "HOND", "CHEV", "NISS", "DODG", "JEEP", "HYUN"];

    private static readonly string[] VehicleModels =
        ["F150", "Camry", "Civic", "Silverado", "Altima", "Ram", "Wrangler", "Elantra", "Accord", "Corolla"];

    private static readonly string[] PropertyMakes = ["Apple", "Samsung", "DeWalt", "Glock", "Milwaukee", "Sony", "Canon"];

    private static readonly string[] PropertyModels = ["iPhone 14", "Galaxy S22", "DCD791", "G19", "M18", "PS5", "EOS R6"];

    private readonly PostgresTestDatabase? _database;
    private IRelationalModel? _model;

    public SearchVolumeFixture() : this(NameCount, RowCount)
    {
    }

    private SearchVolumeFixture(int names, int rows)
    {
        Names = names;
        Rows = rows;
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            var clock = Stopwatch.StartNew();
            using (var app = _database.CreateAppContext())
                app.Database.Migrate();
            LoadAsync().GetAwaiter().GetResult();
            LoadTime = clock.Elapsed;
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    /// <summary>A fixture of another size, for a test that changes its database (the rebuild timing) or wants it small.</summary>
    public static SearchVolumeFixture Create(int names, int rows) => new(names, rows);

    public int Names { get; }

    public int Rows { get; }

    public TimeSpan LoadTime { get; }

    public PostgresTestDatabase Database =>
        _database ?? throw new InvalidOperationException($"{PostgresTestServer.EnvironmentVariable} is not set.");

    /// <summary>The second agency of the jurisdiction, which every twentieth report belongs to.</summary>
    public Guid OtherAgencyId { get; } = Guid.NewGuid();

    /// <summary>The user every row names as its creator, linker or recorder.</summary>
    public static readonly Guid Clerk = IdOf("clerk", 1);

    /// <summary>The involvement role every name involvement holds.</summary>
    public static readonly Guid VictimRole = IdOf("victim-role", 1);

    /// <summary>
    /// The id the fixture gives row <paramref name="g"/> of a kind (<c>name</c>, <c>incident</c>, <c>arrest</c>,
    /// <c>citation</c>, <c>case</c>, <c>location</c>, <c>vehicle</c>, <c>plate</c>, <c>property</c>, <c>key</c>,
    /// <c>alias-key</c>, <c>involvement</c>, <c>pseudonym</c>): the MD5 of "kind:g" read as a UUID, as the SQL makes it.
    /// </summary>
    public static Guid IdOf(string kind, int g) =>
        Guid.ParseExact(Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes($"{kind}:{g}"))), "N");

    /// <summary>A name involved in a report: every fifth name that is not a business, three names in twenty.</summary>
    public static bool IsInvolved(int g) => g % 5 == 0 && !IsBusiness(g);

    /// <summary>A business, not a person: every twentieth name.</summary>
    public static bool IsBusiness(int g) => g % 20 == 0;

    /// <summary>A name that is only a juvenile subject (1.3 D15): every hundredth name, from its first.</summary>
    public static bool IsJuvenileOnly(int g) => g % 100 == 1;

    /// <summary>The arrest whose subject name <paramref name="g"/> is (an odd name; arrest <c>a</c>'s subject is <c>2a - 1</c>).</summary>
    public int ArrestOf(int g) => (g - 1) / 2 % Rows + 1;

    /// <summary>An arrest restricted as Juvenile (1.3 D11, D12): the arrest of each juvenile-only name.</summary>
    public bool IsJuvenileArrest(int a) => IsJuvenileOnly(2 * a - 1) && 2 * a - 1 <= Names;

    /// <summary>An incident restricted as Sensitive (1.3 D11): one in fifty.</summary>
    public static bool IsSensitiveIncident(int g) => g % 50 == 7;

    /// <summary>The incident a name's involvement is on.</summary>
    public int IncidentOfInvolvement(int g) => g / 5 % Rows + 1;

    /// <summary>A name with a pseudonym in force on its involvement's incident: one in every thousand names, involved ones.</summary>
    public static bool HasPseudonym(int g) => g % 1000 == 5;

    public void Dispose() => _database?.Dispose();

    private async Task LoadAsync()
    {
        var tenant = Database.TenantId;
        var agency = Database.AgencyId;
        var reportAgency = $"CASE WHEN g % 20 = 0 THEN '{OtherAgencyId}'::uuid ELSE '{agency}'::uuid END";
        var created = "timestamptz '2026-01-02 15:00:00+00' - (g % 900) * interval '1 day'";
        var occurred = "timestamp '2026-01-02 09:00:00' - (g % 900) * interval '1 day'";

        // A name: a common surname every third, an invented one otherwise; a common first name four in five.
        var surname = $"CASE WHEN g % 3 = 0 THEN (ARRAY[{Array(CommonSurnames)}])[1 + g / 3 % {CommonSurnames.Count}] ELSE {Invented("'last:' || g")} END";
        var lastName = $"CASE WHEN g % 20 = 0 THEN {Invented("'business:' || g")} || ' ' || (ARRAY['Motors', 'Market', 'Supply', 'Grill', 'Storage'])[1 + g % 5] ELSE {surname} END";
        var firstName = $"CASE WHEN g % 20 = 0 THEN NULL WHEN g % 5 = 4 THEN {Invented("'first:' || g")} ELSE (ARRAY[{Array(CommonFirstNames)}])[1 + g % {CommonFirstNames.Count}] END";
        // A middle name for every fourth person: a common first name, or an invented one for every eighth.
        var middleName = $"CASE WHEN g % 20 = 0 OR g % 4 <> 1 THEN NULL WHEN g % 8 = 5 THEN {Invented("'middle:' || g")} ELSE (ARRAY[{Array(CommonFirstNames)}])[1 + g / 7 % {CommonFirstNames.Count}] END";
        var nameType = $"CASE WHEN g % 20 = 0 THEN '{NameTypes.Business}' ELSE '{NameTypes.Person}' END";
        // A juvenile-only name is fourteen; every other person is born between 1950 and 2018.
        var birth = $"CASE WHEN g % 20 = 0 THEN NULL WHEN g % 100 = 1 THEN timestamp '2012-03-01' + (g % 300) * interval '1 day' ELSE timestamp '1950-01-01' + (g * 7919 % 25000) * interval '1 day' END";

        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        // Generated once, here, as text: the table a row's name comes from, so the read model and its keys agree.
        await ExecuteAsync(connection, $"""
            CREATE TEMPORARY TABLE {NamesTable} AS
            SELECT g, ({lastName})::varchar AS last, ({firstName})::varchar AS first,
                   ({middleName})::varchar AS middle, ({nameType})::varchar AS name_type, ({birth})::timestamp AS birth
            FROM generate_series(1, {Names}) AS g
            """);

        await InsertAsync(connection, "Names", NamesTable, new()
        {
            ["Id"] = Id("name"),
            ["RecordNumber"] = "10000 + g",
            ["NameType"] = "name_type",
            ["LastOrBusinessName"] = "last",
            ["FirstName"] = "first",
            ["MiddleName"] = "middle",
            ["DateOfBirth"] = "birth",
            ["Status"] = ((int)RecordStatus.Open).ToString(),
            ["CreatedAt"] = created,
        });
        await InsertAsync(connection, "NameReadModels", NamesTable, new()
        {
            ["Id"] = Id("name"),
            ["RecordNumber"] = "10000 + g",
            ["NameType"] = "name_type",
            ["LastOrBusinessName"] = "last",
            ["FirstName"] = "first",
            ["MiddleName"] = "middle",
            ["DateOfBirth"] = "birth",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // Every name's primary key row, and an alias for every tenth person. The keys are the letters of the name in
        // capitals, as MatchNormalizer.Name makes them; the Soundex is a stand-in of the same shape, the same for the
        // same surname.
        const string key = "upper(regexp_replace({0}, '[^A-Za-z]', '', 'g'))";
        var lastKey = string.Format(key, "last");
        var firstKey = string.Format(key, "first");
        await InsertAsync(connection, "NameMatchKeyReadModels", NamesTable, new()
        {
            ["Id"] = Id("key"),
            ["NameId"] = Id("name"),
            ["KeySource"] = $"'{NameMatchKeyReadModel.PrimaryKeySource}'",
            ["SourceItemId"] = Id("name"),
            ["NameType"] = "name_type",
            ["LastNameKey"] = lastKey,
            ["LastNameSoundex"] = Soundex(lastKey),
            ["FirstNameKey"] = $"NULLIF({firstKey}, '')",
            ["FirstNameSoundex"] = $"CASE WHEN {firstKey} = '' THEN NULL ELSE {Soundex(firstKey)} END",
            ["DateOfBirth"] = "birth",
        });
        var aliasKey = string.Format(key, Invented("'alias:' || g"));
        await InsertAsync(connection, "NameMatchKeyReadModels", NamesTable, new()
        {
            ["Id"] = Id("alias-key"),
            ["NameId"] = Id("name"),
            ["KeySource"] = $"'{NameMatchKeyReadModel.AliasKeySource}'",
            ["SourceItemId"] = Id("alias"),
            ["NameType"] = $"'{NameTypes.Person}'",
            ["LastNameKey"] = aliasKey,
            ["LastNameSoundex"] = Soundex(aliasKey),
            ["FirstNameKey"] = $"NULLIF({firstKey}, '')",
            ["FirstNameSoundex"] = $"CASE WHEN {firstKey} = '' THEN NULL ELSE {Soundex(firstKey)} END",
            ["DateOfBirth"] = "birth",
        }, where: "g % 10 = 3");

        await InsertAsync(connection, "Incidents", Series(Rows), new()
        {
            ["Id"] = Id("incident"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["IncidentNum"] = "'26-' || lpad(g::text, 6, '0')",
            ["CFSNum"] = "'CFS' || g",
            ["LocalNum"] = "'L' || g",
            ["OccurredOn"] = $"({occurred}) AT TIME ZONE 'America/Chicago'",
            ["Status"] = ((int)RecordStatus.Open).ToString(),
            ["CreatedAt"] = created,
        });
        await InsertAsync(connection, "IncidentReadModels", Series(Rows), new()
        {
            ["Id"] = Id("incident"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["IncidentNum"] = "'26-' || lpad(g::text, 6, '0')",
            ["CFSNum"] = "'CFS' || g",
            ["LocalNum"] = "'L' || g",
            ["OccurredOn"] = $"({occurred}) AT TIME ZONE 'America/Chicago'",
            ["Status"] = $"'{RecordStatus.Open}'",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // Three names in twenty, persons all, are on an incident (five names an incident), a hundredth of the names are
        // only a juvenile subject (on their own arrest, below), and one in every thousand names, an involved one, is a
        // victim with a pseudonym in force on the incident.
        var involvedIncident = $"md5('incident:' || (g / 5 % {Rows} + 1))::uuid";
        var involvedAgency = $"CASE WHEN (g / 5 % {Rows} + 1) % 20 = 0 THEN '{OtherAgencyId}'::uuid ELSE '{agency}'::uuid END";
        await InsertAsync(connection, "NameInvolvements", Series(Names), new()
        {
            ["Id"] = Id("involvement"),
            ["NameId"] = Id("name"),
            ["AgencyId"] = involvedAgency,
            ["OwnerType"] = $"'{InvolvementOwnerTypes.Incident}'",
            ["OwnerId"] = involvedIncident,
            ["RoleId"] = $"'{VictimRole}'::uuid",
            ["SequenceNumber"] = "1",
            ["LinkedAtUtc"] = created,
            ["LinkedByUserId"] = $"'{Clerk}'::uuid",
            ["CreatedAt"] = created,
        }, where: "g % 5 = 0 AND g % 20 <> 0");
        await InsertAsync(connection, "InvolvementReadModels", Series(Names), new()
        {
            ["Id"] = Id("involvement"),
            ["AgencyId"] = involvedAgency,
            ["IndexType"] = $"'{MasterIndexTypes.Name}'",
            ["IndexEntryId"] = Id("name"),
            ["OwnerType"] = $"'{InvolvementOwnerTypes.Incident}'",
            ["OwnerId"] = involvedIncident,
            ["RoleId"] = $"'{VictimRole}'::uuid",
            ["SequenceNumber"] = "1",
            ["LinkedAtUtc"] = created,
            ["LinkedByUserId"] = $"'{Clerk}'::uuid",
        }, where: "g % 5 = 0 AND g % 20 <> 0");
        await InsertAsync(connection, "VictimPseudonyms", Series(Names), new()
        {
            ["Id"] = Id("pseudonym"),
            ["AgencyId"] = involvedAgency,
            ["InvolvementId"] = Id("involvement"),
            ["OwnerType"] = $"'{InvolvementOwnerTypes.Incident}'",
            ["OwnerId"] = involvedIncident,
            ["NameId"] = Id("name"),
            ["Pseudonym"] = "'V.' || (g / 1000 + 1)",
            ["Basis"] = $"'{VictimPseudonyms.SexOffense}'",
            ["FormReceivedOn"] = "date '2026-01-02'",
            ["RecordedAtUtc"] = created,
            ["RecordedByUserId"] = $"'{Clerk}'::uuid",
            ["CreatedAt"] = created,
        }, where: "g % 1000 = 5");

        await InsertAsync(connection, "Arrests", Series(Rows), new()
        {
            ["Id"] = Id("arrest"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["ArrestNum"] = "'AR-' || lpad(g::text, 6, '0')",
            ["NameId"] = $"md5('name:' || ((g - 1) * 2 % {Names} + 1))::uuid",
            ["ArrestedAt"] = occurred,
            ["Status"] = ((int)RecordStatus.Open).ToString(),
            ["CreatedAt"] = created,
        });
        await InsertAsync(connection, "ArrestReadModels", Series(Rows), new()
        {
            ["Id"] = Id("arrest"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["ArrestNum"] = "'AR-' || lpad(g::text, 6, '0')",
            ["NameId"] = $"md5('name:' || ((g - 1) * 2 % {Names} + 1))::uuid",
            ["ArrestedAt"] = occurred,
            ["Status"] = $"'{RecordStatus.Open}'",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });
        // A juvenile-only name is the subject of its own arrest (ArrestOf), which is restricted as Juvenile; one incident
        // in fifty is Sensitive. The rows the visibility rule reads with EXISTS (1.3 D11, D15).
        var arrestOfName = $"((g - 1) / 2 % {Rows} + 1)";
        await InsertAsync(connection, "JuvenileOnlyNameRecords", Series(Names), new()
        {
            ["NameId"] = Id("name"),
            ["RecordId"] = $"md5('arrest:' || {arrestOfName})::uuid",
            ["RecordType"] = $"'{RestrictableRecordTypes.Arrest}'",
            ["AgencyId"] = $"CASE WHEN {arrestOfName} % 20 = 0 THEN '{OtherAgencyId}'::uuid ELSE '{agency}'::uuid END",
            ["RecordDeleted"] = "false",
            ["StampedAtUtc"] = created,
        }, where: $"g % 100 = 1 AND g <= 2 * {Rows}");
        await InsertAsync(connection, "RestrictedRecords", Series(Rows), new()
        {
            ["RecordId"] = Id("arrest"),
            ["AgencyId"] = reportAgency,
            ["RecordType"] = $"'{RestrictableRecordTypes.Arrest}'",
            ["Restrictions"] = ((int)RecordRestrictions.Juvenile).ToString(),
            ["ChangedAtUtc"] = created,
        }, where: $"(2 * g - 1) % 100 = 1 AND 2 * g - 1 <= {Names}");
        await InsertAsync(connection, "RestrictedRecords", Series(Rows), new()
        {
            ["RecordId"] = Id("incident"),
            ["AgencyId"] = reportAgency,
            ["RecordType"] = $"'{RestrictableRecordTypes.Incident}'",
            ["Restrictions"] = ((int)RecordRestrictions.Sensitive).ToString(),
            ["ChangedAtUtc"] = created,
        }, where: "g % 50 = 7");

        await InsertAsync(connection, "Citations", Series(Rows), new()
        {
            ["Id"] = Id("citation"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["CitationNum"] = "'CT' || lpad(g::text, 7, '0')",
            ["DefendantNameId"] = $"md5('name:' || (g * 2 % {Names} + 2))::uuid",
            ["IssueDate"] = occurred,
            ["IsIssued"] = "true",
            ["Status"] = ((int)RecordStatus.Open).ToString(),
            ["CreatedAt"] = created,
        });
        await InsertAsync(connection, "CitationReadModels", Series(Rows), new()
        {
            ["Id"] = Id("citation"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["CitationNum"] = "'CT' || lpad(g::text, 7, '0')",
            ["DefendantNameId"] = $"md5('name:' || (g * 2 % {Names} + 2))::uuid",
            ["IssueDate"] = occurred,
            ["IsIssued"] = "true",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // The field contacts, read model only, as the cases: the search finds one by its record number (roadmap 1.17, PR 9).
        await InsertAsync(connection, "FieldContactReadModels", Series(Rows), new()
        {
            ["Id"] = Id("contact"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "10000 + g",
            ["Kind"] = $"'{FieldContactKind.Consensual}'",
            ["ContactStatus"] = $"'{FieldContactStatus.Submitted}'",
            ["ContactedAtUtc"] = occurred,
            ["TimeZoneId"] = "'America/Chicago'",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // A case on every incident, read model only (cases gain no index here; the search reads their read model).
        await InsertAsync(connection, "CaseReadModels", Series(Rows), new()
        {
            ["Id"] = Id("case"),
            ["AgencyId"] = reportAgency,
            ["IncidentId"] = Id("incident"),
            ["IncidentRecordNumber"] = "10000 + g",
            ["IncidentNum"] = "'26-' || lpad(g::text, 6, '0')",
            ["Status"] = $"'{CaseStatus.Unassigned}'",
            ["OpenedAtUtc"] = created,
            ["StatusChangedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // Locations, read model only (the rebuild does not write them).
        await InsertAsync(connection, "LocationReadModels", Series(Rows), new()
        {
            ["Id"] = Id("location"),
            ["RecordNumber"] = "20000 + g",
            ["StreetNumber"] = "(g * 37 % 9000 + 100)::text",
            ["StreetAddress"] = $"CASE WHEN g % 2 = 0 THEN (ARRAY[{Array(Streets)}])[1 + g / 2 % {Streets.Length}] ELSE {Invented("'street:' || g")} END",
            ["City"] = $"(ARRAY[{Array(Cities)}])[1 + g % {Cities.Length}]",
            ["Zip"] = "'75' || lpad((g * 13 % 1000)::text, 3, '0')",
            ["CommonPlaceName"] = $"CASE WHEN g % 20 = 7 THEN {Invented("'place:' || g")} || ' Park' END",
            // Row 4589's kind is an intersection: its second street's match key (roadmap 1.12, D31).
            ["CrossStreetKey"] = $"CASE WHEN g % 20 = 9 THEN upper({Invented("'cross:' || g")}) || ' ST' END",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // Vehicles with one current plate each, and their read models.
        var vin = Characters("'vin:' || g", 17);
        var plate = Characters("'plate:' || g", 7);
        var make = $"(ARRAY[{Array(VehicleMakes)}])[1 + g % {VehicleMakes.Length}]";
        var model = $"CASE WHEN g % 4 = 0 THEN {Invented("'model:' || g")} ELSE (ARRAY[{Array(VehicleModels)}])[1 + g / 3 % {VehicleModels.Length}] END";
        await InsertAsync(connection, "Vehicles", Series(Rows), new()
        {
            ["Id"] = Id("vehicle"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "50000 + g",
            ["VinState"] = $"'{VehicleVinStates.Known}'",
            ["Vin"] = vin,
            ["IsIdentified"] = "true",
            ["MakeCode"] = make,
            ["Model"] = model,
            ["ModelYear"] = "1995 + g % 30",
            ["OwnerAppliedNumber"] = "CASE WHEN g % 10 = 0 THEN 'OAN' || g END",
            ["Status"] = ((int)RecordStatus.Open).ToString(),
            ["CreatedAt"] = created,
        });
        await InsertAsync(connection, "VehiclePlates", Series(Rows), new()
        {
            ["Id"] = Id("plate"),
            ["VehicleId"] = Id("vehicle"),
            ["Number"] = plate,
            ["LookAlikeKey"] = plate,
            ["StateCode"] = "'TX'",
            ["RecordedAtUtc"] = created,
            ["RecordedByUserId"] = $"'{Clerk}'::uuid",
            ["RecordedByAgencyId"] = reportAgency,
        });
        await InsertAsync(connection, "VehicleReadModels", Series(Rows), new()
        {
            ["Id"] = Id("vehicle"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "50000 + g",
            ["VinState"] = $"'{VehicleVinStates.Known}'",
            ["Vin"] = vin,
            ["VinLookAlikeKey"] = vin,
            ["IsIdentified"] = "true",
            ["MakeCode"] = make,
            ["Model"] = model,
            ["ModelYear"] = "1995 + g % 30",
            ["OwnerAppliedNumber"] = "CASE WHEN g % 10 = 0 THEN 'OAN' || g END",
            ["CurrentPlateNumber"] = plate,
            ["CurrentPlateStateCode"] = "'TX'",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        // Property: four items in five identifiable, with a serial.
        var serial = $"CASE WHEN g % 5 <> 0 THEN {Characters("'serial:' || g", 10)} END";
        var serialState = $"CASE WHEN g % 5 <> 0 THEN '{PropertySerialStates.Known}' ELSE '{PropertySerialStates.None}' END";
        var propertyMake = $"CASE WHEN g % 4 = 0 THEN {Invented("'make:' || g")} ELSE (ARRAY[{Array(PropertyMakes)}])[1 + g % {PropertyMakes.Length}] END";
        var propertyModel = $"CASE WHEN g % 4 = 0 THEN {Invented("'property-model:' || g")} ELSE (ARRAY[{Array(PropertyModels)}])[1 + g % {PropertyModels.Length}] END";
        await InsertAsync(connection, "PropertyItems", Series(Rows), new()
        {
            ["Id"] = Id("property"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "40000 + g",
            ["PropertyDescriptionCode"] = "lpad((1 + g % 70)::text, 2, '0')",
            ["IsIdentifiable"] = "g % 5 <> 0",
            ["SerialNumberState"] = serialState,
            ["SerialNumber"] = serial,
            ["Make"] = propertyMake,
            ["Model"] = propertyModel,
            ["OwnerAppliedNumber"] = "CASE WHEN g % 10 = 1 THEN 'OAN' || g END",
            ["Status"] = ((int)RecordStatus.Open).ToString(),
            ["CreatedAt"] = created,
        });
        await InsertAsync(connection, "PropertyItemReadModels", Series(Rows), new()
        {
            ["Id"] = Id("property"),
            ["AgencyId"] = reportAgency,
            ["RecordNumber"] = "40000 + g",
            ["PropertyDescriptionCode"] = "lpad((1 + g % 70)::text, 2, '0')",
            ["IsIdentifiable"] = "g % 5 <> 0",
            ["SerialNumberState"] = serialState,
            ["SerialNumber"] = serial,
            ["SerialLookAlikeKey"] = serial,
            ["Make"] = propertyMake,
            ["MakeKey"] = $"upper({propertyMake})",
            ["Model"] = propertyModel,
            ["OwnerAppliedNumber"] = "CASE WHEN g % 10 = 1 THEN 'OAN' || g END",
            ["CreatedAtUtc"] = created,
            ["UpdatedAtUtc"] = created,
        });

        await ExecuteAsync(connection, $"DROP TABLE {NamesTable}");
        await MoveRecordNumbersPastTheRowsAsync(connection);
        // VACUUM as well as ANALYZE: rows added after a GIN index was built wait in its pending list, which the planner
        // prices as unindexed, until a VACUUM (or autovacuum's analyze, in production) moves them into the index.
        // The statistics target is raised so ANALYZE reads every row (300 rows a unit of target, more than the largest
        // table holds). At the default it samples 30,000 at random, and now and then one matching plate lands in the
        // histogram, the planner expects 1 row in 99 to match a five-character pattern, not a handful, and scans.
        await ExecuteAsync(connection, "SET default_statistics_target = 1000");
        await ExecuteAsync(connection, "VACUUM ANALYZE");
    }

    /// <summary>
    /// Moves each identity column's counter (the record numbers) past the largest value loaded, since rows inserted
    /// with their own number leave it where it was; the locations' past their read models' numbers, since only those
    /// are loaded.
    /// </summary>
    private static async Task MoveRecordNumbersPastTheRowsAsync(NpgsqlConnection connection)
    {
        var identities = new List<(string Table, string Column)>();
        await using (var command = new NpgsqlCommand(
            "SELECT table_name, column_name FROM information_schema.columns " +
            "WHERE table_schema = 'public' AND is_identity = 'YES'", connection))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                identities.Add((reader.GetString(0), reader.GetString(1)));

        foreach (var (table, column) in identities)
            await ExecuteAsync(connection,
                $"SELECT setval(pg_get_serial_sequence('\"{table}\"', '{column}'), max(\"{column}\")) " +
                $"FROM \"{table}\" HAVING max(\"{column}\") IS NOT NULL");
        await ExecuteAsync(connection,
            "SELECT setval(pg_get_serial_sequence('\"Locations\"', 'RecordNumber'), max(\"RecordNumber\")) " +
            "FROM \"LocationReadModels\" HAVING max(\"RecordNumber\") IS NOT NULL");
    }

    /// <summary>
    /// Inserts a row into a table for each row of <paramref name="source"/> (a FROM clause with a column <c>g</c>, the
    /// row's number: <see cref="Series"/> or the generated names) that passes <paramref name="where"/>, with each column
    /// in <paramref name="values"/> set to its SQL expression of the source's columns. Every other column that is not nullable, has no default and is not an identity gets a neutral value for
    /// its type: the jurisdiction or the agency for <c>JurisdictionId</c> and <c>AgencyId</c>, a UUID from the row's
    /// table, column and number, the first name of an enumeration stored as text, an empty string, zero, false, or a fixed
    /// time. A column named in <paramref name="values"/> that the table does not have fails the load, so a renamed
    /// column cannot go unnoticed.
    /// </summary>
    private async Task InsertAsync(
        NpgsqlConnection connection, string table, string source, Dictionary<string, string> values, string? where = null)
    {
        var columns = new List<(string Name, string Type, bool Required)>();
        await using (var command = new NpgsqlCommand(
            "SELECT column_name, udt_name, is_nullable = 'NO' AND column_default IS NULL AND is_identity = 'NO' " +
            "FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @table ORDER BY ordinal_position",
            connection))
        {
            command.Parameters.AddWithValue("table", table);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                columns.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
        }

        var unknown = values.Keys.Except(columns.Select(c => c.Name)).ToList();
        if (columns.Count == 0 || unknown.Count > 0)
            throw new InvalidOperationException(
                $"The search volume fixture sets columns {table} does not have: {string.Join(", ", unknown)}.");

        var names = new List<string>();
        var expressions = new List<string>();
        foreach (var (name, type, required) in columns)
        {
            if (values.TryGetValue(name, out var value))
            {
                names.Add(name);
                expressions.Add(value);
            }
            else if (required)
            {
                names.Add(name);
                expressions.Add(Neutral(table, name, type));
            }
        }

        await ExecuteAsync(connection,
            $"INSERT INTO \"{table}\" ({string.Join(", ", names.Select(n => $"\"{n}\""))}) " +
            $"SELECT {string.Join(", ", expressions)} FROM {source}" +
            (where is null ? string.Empty : $" WHERE {where}"));
    }

    private string Neutral(string table, string column, string type)
    {
        if (column == "JurisdictionId")
            return $"'{Database.TenantId}'::uuid";
        if (column == "AgencyId")
            return $"'{Database.AgencyId}'::uuid";
        return type switch
        {
            "uuid" => $"md5('{table}.{column}:' || g)::uuid",
            "varchar" or "text" => $"'{EnumName(table, column) ?? string.Empty}'",
            "int2" or "int4" or "int8" or "numeric" or "float4" or "float8" => "0",
            "bool" => "false",
            "timestamptz" => "timestamptz '2026-01-02 15:00:00+00'",
            "timestamp" => "timestamp '2026-01-02 09:00:00'",
            "date" => "date '2026-01-02'",
            "bytea" => "'\\x01'::bytea",
            _ => throw new InvalidOperationException(
                $"The search volume fixture has no neutral value for {table}.{column} ({type}); set it in the table's values."),
        };
    }

    /// <summary>The first name of the enumeration a text column stores, from the model, or null when it stores none.</summary>
    private string? EnumName(string table, string column)
    {
        if (_model is null)
        {
            using var app = Database.CreateAppContext();
            _model = app.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        }

        var property = _model.FindTable(table, null)?.FindColumn(column)?.PropertyMappings.FirstOrDefault()?.Property;
        var type = property is null ? null : Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        return type is { IsEnum: true } ? Enum.GetNames(type)[0] : null;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Rows numbered 1 to <paramref name="count"/>, as the column <c>g</c>.</summary>
    private static string Series(int count) => $"generate_series(1, {count}) AS g";

    /// <summary>The generated names, one row a name: <c>g</c>, <c>last</c>, <c>first</c>, <c>middle</c>, <c>name_type</c>, <c>birth</c>.</summary>
    private const string NamesTable = "fixture_names";

    /// <summary>The row's id for a kind, as <see cref="IdOf"/> makes it.</summary>
    private static string Id(string kind) => $"md5('{kind}:' || g)::uuid";

    /// <summary>
    /// An invented name of six letters, consonant and vowel in turn, from the MD5 of <paramref name="seed"/>: varied
    /// enough that most are unique, as most surnames at an agency are.
    /// </summary>
    private static string Invented(string seed)
    {
        const string hex = "'0123456789abcdef'";
        var parts = Enumerable.Range(1, 6).Select(i =>
            $"translate(substr(md5({seed}), {i}, 1), {hex}, '{(i % 2 == 1 ? "bcdfghjklmnprstv" : "aeiouaeiouaeioua")}')");
        return $"initcap({string.Join(" || ", parts)})";
    }

    /// <summary>
    /// <paramref name="length"/> letters and digits (up to 32) from the MD5 of <paramref name="seed"/>, from the 33 a VIN may
    /// hold (no I, O or Q): as varied as a plate, VIN or serial, which hex digits alone are not.
    /// </summary>
    private static string Characters(string seed, int length)
    {
        const string alphabet = "ABCDEFGHJKLMNPRSTUVWXYZ0123456789";
        var parts = Enumerable.Range(0, length).Select(i =>
            $"substr('{alphabet}', get_byte(decode(md5({seed}) || md5('2' || {seed}), 'hex'), {i}) % {alphabet.Length} + 1, 1)");
        return $"({string.Join(" || ", parts)})";
    }

    /// <summary>A stand-in for a key's Soundex, of its shape (a letter and three digits), the same for the same key.</summary>
    private static string Soundex(string keyExpression) =>
        $"left({keyExpression}, 1) || lpad((('x' || substr(md5({keyExpression}), 1, 6))::bit(24)::int % 1000)::text, 3, '0')";

    private static string Array(IEnumerable<string> values) => string.Join(", ", values.Select(v => $"'{v}'"));
}

/// <summary>
/// The test classes that share one <see cref="SearchVolumeFixture"/>, so its database loads once a run (each class of
/// PRs 3a and 3b that reads it joins with <c>[Collection(SearchVolumeCollection.Name)]</c>). PR 2's tests only read it;
/// a later test that adds rows must leave the loaded ones, which the others count and plan on, as they are.
/// </summary>
[CollectionDefinition(Name)]
public sealed class SearchVolumeCollection : ICollectionFixture<SearchVolumeFixture>
{
    public const string Name = "Search volume";
}
