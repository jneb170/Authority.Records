using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The search's indexes at an agency's volume (roadmap 1.14, A2 and A3), on <see cref="SearchVolumeFixture"/>: for a
/// selective term of each kind the search reads, the planner, with its own settings, chooses the index this PR made for
/// it; and with sequential scans off, every index serves a predicate of the search's shape (D10), which on an empty
/// table the planner's estimates cannot show. The terms are taken from the fixture's rows, so each matches a few rows at
/// most. The city is not here: every city is shared by thousands of locations, and a word that matches a tenth of a
/// table is read faster without an index, so the search narrows by the term's other words (PR 3a's plans).
/// </summary>
[Collection(SearchVolumeCollection.Name)]
public sealed class PostgresSearchVolumeTests(SearchVolumeFixture fixture)
{
    [PostgresFact]
    public void The_fixture_holds_the_volume_and_the_rows_the_visibility_filters_read()
    {
        var database = fixture.Database;
        int Count(string sql) => int.Parse(database.Query(sql).Single()!);

        Assert.Equal(fixture.Names, Count("SELECT count(*) FROM \"NameReadModels\""));
        Assert.Equal(fixture.Names, Count("SELECT count(*) FROM \"Names\""));
        Assert.True(Count("SELECT count(*) FROM \"NameMatchKeyReadModels\"") > fixture.Names);
        foreach (var table in new[]
                 {
                     "IncidentReadModels", "ArrestReadModels", "CitationReadModels", "CaseReadModels", "LocationReadModels",
                     "VehicleReadModels", "VehiclePlates", "PropertyItemReadModels",
                 })
            Assert.Equal(fixture.Rows, Count($"SELECT count(*) FROM \"{table}\""));

        // The record-number counters are past the loaded rows, so a record added through the application gets a new
        // number. Read without moving them (another test of the collection may have added a record since).
        int Counter(string sequence) =>
            Count($"SELECT last_value FROM pg_sequences WHERE schemaname = 'public' AND sequencename = '{sequence}'");
        Assert.True(Counter("Names_RecordNumber_seq") >= 10_000 + fixture.Names);
        Assert.True(Counter("Arrests_RecordNumber_seq") >= 10_000 + fixture.Rows);
        Assert.True(Counter("Locations_RecordNumber_seq") >= 20_000 + fixture.Rows);

        var involved = Enumerable.Range(1, fixture.Names).Count(SearchVolumeFixture.IsInvolved);
        Assert.Equal(involved, Count("SELECT count(*) FROM \"NameInvolvements\""));
        Assert.Equal(involved, Count("SELECT count(*) FROM \"InvolvementReadModels\""));
        Assert.Equal(Enumerable.Range(1, fixture.Names).Count(SearchVolumeFixture.IsJuvenileOnly),
            Count("SELECT count(*) FROM \"JuvenileOnlyNameRecords\""));
        Assert.Equal(Enumerable.Range(1, fixture.Rows).Count(fixture.IsJuvenileArrest),
            Count($"SELECT count(*) FROM \"RestrictedRecords\" WHERE \"Restrictions\" = {(int)RecordRestrictions.Juvenile}"));
        Assert.Equal(Enumerable.Range(1, fixture.Rows).Count(SearchVolumeFixture.IsSensitiveIncident),
            Count($"SELECT count(*) FROM \"RestrictedRecords\" WHERE \"Restrictions\" = {(int)RecordRestrictions.Sensitive}"));

        // Each juvenile-only name is on its own juvenile arrest, and on no citation.
        Assert.Equal(0, Count(
            "SELECT count(*) FROM \"JuvenileOnlyNameRecords\" j " +
            "WHERE NOT EXISTS (SELECT 1 FROM \"ArrestReadModels\" a WHERE a.\"Id\" = j.\"RecordId\" AND a.\"NameId\" = j.\"NameId\" " +
            "AND a.\"AgencyId\" = j.\"AgencyId\") " +
            "OR NOT EXISTS (SELECT 1 FROM \"RestrictedRecords\" r WHERE r.\"RecordId\" = j.\"RecordId\") " +
            "OR EXISTS (SELECT 1 FROM \"CitationReadModels\" c WHERE c.\"DefendantNameId\" = j.\"NameId\")"));
        Assert.Equal(SearchVolumeFixture.IdOf("arrest", fixture.ArrestOf(101)).ToString(),
            database.Query($"SELECT \"RecordId\"::text FROM \"JuvenileOnlyNameRecords\" WHERE \"NameId\" = '{SearchVolumeFixture.IdOf("name", 101)}'").Single());
        Assert.Equal(Enumerable.Range(1, fixture.Names).Count(SearchVolumeFixture.HasPseudonym),
            Count("SELECT count(*) FROM \"VictimPseudonyms\" WHERE \"WithdrawnAtUtc\" IS NULL"));

        // Each pseudonym is on the involvement of its own name, on that involvement's incident.
        var g = 5;
        Assert.True(SearchVolumeFixture.HasPseudonym(g) && SearchVolumeFixture.IsInvolved(g));
        Assert.Equal(
            $"{SearchVolumeFixture.IdOf("name", g)},{SearchVolumeFixture.IdOf("incident", fixture.IncidentOfInvolvement(g))}",
            database.Query(
                $"SELECT p.\"NameId\"::text || ',' || p.\"OwnerId\"::text FROM \"VictimPseudonyms\" p " +
                $"JOIN \"NameInvolvements\" i ON i.\"Id\" = p.\"InvolvementId\" AND i.\"NameId\" = p.\"NameId\" " +
                $"WHERE p.\"Id\" = '{SearchVolumeFixture.IdOf("pseudonym", g)}'").Single());
    }

    [PostgresFact]
    public void Each_search_index_serves_its_predicate()
    {
        var database = fixture.Database;

        // Sequential scans off, so the planner takes an index wherever one can serve the predicate: this shows that each
        // can, including those on columns no selective term reaches (below).
        foreach (var (table, index, predicate) in PostgresSearchIndexTests.SearchIndexes)
        {
            var plan = PostgresSearchIndexTests.Explain(
                database.ConnectionString, table, predicate.Replace("{j}", database.TenantId.ToString()), seqScanOff: true);
            Assert.True(plan.Contains(index, StringComparison.Ordinal), $"{table} WHERE {predicate} is not served by {index}:\n{plan}");
        }
    }

    [PostgresFact]
    public void For_a_selective_term_the_planner_chooses_each_search_index_by_itself()
    {
        var database = fixture.Database;
        var j = database.TenantId;
        string Value(string sql) => database.Query(sql).Single()!;
        string Of(string table, string column, string kind, int g) =>
            Value($"SELECT \"{column}\" FROM \"{table}\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf(kind, g)}'");
        static string Middle(string value, int length) => value.Substring(1, length);

        // Name 4 has an invented surname and first name; location 4583 an invented street, 4587 a place name.
        var last = Of("NameReadModels", "LastOrBusinessName", "name", 4);
        var first = Of("NameReadModels", "FirstName", "name", 4);
        var lastKey = Value($"SELECT \"LastNameKey\" FROM \"NameMatchKeyReadModels\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf("key", 4)}'");
        var firstKey = Value($"SELECT \"FirstNameKey\" FROM \"NameMatchKeyReadModels\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf("key", 4)}'");
        var firstSoundex = Value($"SELECT \"FirstNameSoundex\" FROM \"NameMatchKeyReadModels\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf("key", 4)}'");
        var birth = Value($"SELECT \"DateOfBirth\"::date::text FROM \"NameMatchKeyReadModels\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf("key", 4583)}'");
        var street = Of("LocationReadModels", "StreetAddress", "location", 4583);
        var place = Of("LocationReadModels", "CommonPlaceName", "location", 4587);
        var zip = Of("LocationReadModels", "Zip", "location", 4583);
        var streetNumber = Of("LocationReadModels", "StreetNumber", "location", 4583);
        var plate = Value($"SELECT \"Number\" FROM \"VehiclePlates\" WHERE \"Id\" = '{SearchVolumeFixture.IdOf("plate", 4583)}'");
        var vin = Of("VehicleReadModels", "Vin", "vehicle", 4583);
        var serial = Of("PropertyItemReadModels", "SerialNumber", "property", 4583);
        // Name 13 has an invented middle name; vehicle and property 4580 an invented model and make.
        var middle = Of("NameReadModels", "MiddleName", "name", 13);
        var vehicleModel = Of("VehicleReadModels", "Model", "vehicle", 4580);
        var propertyMake = Of("PropertyItemReadModels", "Make", "property", 4580);
        var propertyModel = Of("PropertyItemReadModels", "Model", "property", 4580);

        (string Table, string Index, string Predicate)[] cases =
        [
            ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_LastNameKey", $"\"LastNameKey\" LIKE '{lastKey[..4]}%'"),
            ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_LastNameKey", $"\"LastNameKey\" LIKE '%{Middle(lastKey, 4)}%'"),
            ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_FirstNameKey", $"\"FirstNameKey\" LIKE '{firstKey[..5]}%'"),
            ("VehiclePlates", "IX_VehiclePlates_Number", $"\"Number\" LIKE '%{Middle(plate, 5)}%'"),
            ("VehicleReadModels", "IX_VehicleReadModels_Vin", $"\"Vin\" LIKE '%{vin[^6..]}'"),
            ("VehicleReadModels", "IX_VehicleReadModels_OwnerAppliedNumber", "\"OwnerAppliedNumber\" LIKE '%OAN4580%'"),
            ("PropertyItemReadModels", "IX_PropertyItemReadModels_SerialNumber", $"\"SerialNumber\" LIKE '%{Middle(serial, 6)}%'"),
            ("PropertyItemReadModels", "IX_PropertyItemReadModels_OwnerAppliedNumber", "\"OwnerAppliedNumber\" LIKE '%OAN4581%'"),
            ("NameReadModels", "IX_NameReadModels_LastOrBusinessName_LowerTrgm", $"lower(\"LastOrBusinessName\") LIKE '%{Middle(last, 4).ToLowerInvariant()}%'"),
            ("NameReadModels", "IX_NameReadModels_FirstName_LowerTrgm", $"lower(\"FirstName\") LIKE '{first.ToLowerInvariant()}%'"),
            ("NameReadModels", "IX_NameReadModels_MiddleName_LowerTrgm", $"lower(\"MiddleName\") LIKE '%{Middle(middle, 4).ToLowerInvariant()}%'"),
            ("VehicleReadModels", "IX_VehicleReadModels_Model_LowerTrgm", $"lower(\"Model\") LIKE '%{Middle(vehicleModel, 4).ToLowerInvariant()}%'"),
            ("PropertyItemReadModels", "IX_PropertyItemReadModels_Make_LowerTrgm", $"lower(\"Make\") LIKE '%{Middle(propertyMake, 4).ToLowerInvariant()}%'"),
            ("PropertyItemReadModels", "IX_PropertyItemReadModels_Model_LowerTrgm", $"lower(\"Model\") LIKE '%{Middle(propertyModel, 4).ToLowerInvariant()}%'"),
            ("LocationReadModels", "IX_LocationReadModels_StreetAddress_LowerTrgm", $"lower(\"StreetAddress\") LIKE '%{Middle(street, 4).ToLowerInvariant()}%'"),
            ("LocationReadModels", "IX_LocationReadModels_CommonPlaceName_LowerTrgm", $"lower(\"CommonPlaceName\") LIKE '%{Middle(place, 4).ToLowerInvariant()}%'"),
            ("IncidentReadModels", "IX_IncidentReadModels_IncidentNum_LowerTrgm", "lower(\"IncidentNum\") LIKE '%004583%'"),
            ("IncidentReadModels", "IX_IncidentReadModels_CFSNum_LowerTrgm", "lower(\"CFSNum\") LIKE '%cfs4583%'"),
            ("IncidentReadModels", "IX_IncidentReadModels_LocalNum_LowerTrgm", "lower(\"LocalNum\") LIKE '%l4583%'"),
            ("ArrestReadModels", "IX_ArrestReadModels_ArrestNum_LowerTrgm", "lower(\"ArrestNum\") LIKE '%ar-004583%'"),
            ("CitationReadModels", "IX_CitationReadModels_CitationNum_LowerTrgm", "lower(\"CitationNum\") LIKE '%ct0004583%'"),
            ("CaseReadModels", "IX_CaseReadModels_IncidentNum_LowerTrgm", "lower(\"IncidentNum\") LIKE '%004583%'"),
            ("IncidentReadModels", "IX_IncidentReadModels_JurisdictionId_RecordNumber", $"\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
            ("ArrestReadModels", "IX_ArrestReadModels_JurisdictionId_RecordNumber", $"\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
            ("CitationReadModels", "IX_CitationReadModels_JurisdictionId_RecordNumber", $"\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
            ("NameReadModels", "IX_NameReadModels_JurisdictionId_RecordNumber", $"\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 14583"),
            ("LocationReadModels", "IX_LocationReadModels_JurisdictionId_RecordNumber", $"\"JurisdictionId\" = '{j}' AND \"RecordNumber\" = 24583"),
            ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_JurisdictionId_DateOfBirth", $"\"JurisdictionId\" = '{j}' AND \"DateOfBirth\" = timestamp '{birth}'"),
            ("NameMatchKeyReadModels", "IX_NameMatchKeyReadModels_JurisdictionId_NameType_FirstNameSou~", $"\"JurisdictionId\" = '{j}' AND \"NameType\" = 'Person' AND \"FirstNameSoundex\" = '{firstSoundex}'"),
            ("LocationReadModels", "IX_LocationReadModels_Zip", $"\"Zip\" LIKE '{zip}%'"),
            ("LocationReadModels", "IX_LocationReadModels_StreetNumber", $"\"StreetNumber\" LIKE '{streetNumber}%'"),
        ];

        // Every index this PR adds is covered here, but the city's (see above).
        Assert.Equal(
            PostgresSearchIndexTests.SearchIndexes.Select(i => i.Index).Except(["IX_LocationReadModels_City_LowerTrgm"])
                .Order(StringComparer.Ordinal),
            cases.Select(c => c.Index).Distinct().Order(StringComparer.Ordinal));

        foreach (var (table, index, predicate) in cases)
        {
            var plan = PostgresSearchIndexTests.Explain(database.ConnectionString, table, predicate);
            Assert.True(plan.Contains(index, StringComparison.Ordinal),
                $"At volume the planner does not choose {index} for {table} WHERE {predicate}:\n{plan}");
            Assert.DoesNotContain("Seq Scan", plan, StringComparison.Ordinal);
        }
    }
}
