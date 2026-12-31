using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Evidence storage locations and the evidence defaults through the HTTP API (roadmap 1.11 PR 2) over the real host: reading
/// them with <c>evidence.read</c>, changing them and seeding the defaults with <c>evidence.manage</c>, another agency's not
/// found, and every route refused with the evidence module switched off. Each test uses an agency of its own, because the tests
/// of a class share one database.
/// </summary>
public sealed class EvidenceApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    // Enums travel as numbers.
    private const int Facility = 0;
    private const int Room = 1;
    private const int Vault = 2;
    private const int Shelf = 4;
    private const int Bin = 5;
    private const int Lot = 8;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<Guid> CreateAsync(ApiClient client, string code, string name, int kind, Guid? parentId = null,
        bool isTemporary = false, string? address = null, int sortOrder = 0)
    {
        var response = await client.PostAsync("/api/v1/evidence-locations", new { code, name, kind, isTemporary, address, sortOrder, parentId });
        var body = await JsonAsync(response, HttpStatusCode.Created);
        Assert.Null(response.Headers.Location); // the list is GET /api/v1/evidence-locations
        return body.GetProperty("id").GetGuid();
    }

    private static async Task<List<JsonElement>> LocationsAsync(ApiClient client, bool includeInactive = false)
        => (await JsonAsync(await client.GetAsync($"/api/v1/evidence-locations?includeInactive={includeInactive.ToString().ToLowerInvariant()}")))
            .EnumerateArray().ToList();

    private static JsonElement Find(IEnumerable<JsonElement> locations, Guid id) => locations.Single(l => l.GetProperty("id").GetGuid() == id);

    private static long VersionOf(IEnumerable<JsonElement> locations, Guid id) => Find(locations, id).GetProperty("version").GetInt64();

    /// <summary>A new agency on today's default roles, and a signed-in user of it in <paramref name="role"/>.</summary>
    private async Task<(Guid Agency, ApiClient Client)> NewAgencyAsync(string role = RoleNames.EvidenceTechnician)
    {
        var agency = Guid.NewGuid();
        var user = await host.CreateUserAsync(role, agency);
        return (agency, await host.SignedInAsync(user));
    }

    [Fact]
    public async Task The_evidence_technician_seeds_the_defaults_once_and_builds_moves_deactivates_and_reactivates_locations()
    {
        var (agency, tech) = await NewAgencyAsync();
        using var techScope = tech;

        var seeded = await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        Assert.Equal(9, seeded.GetProperty("locationsCreated").GetInt32());
        Assert.Equal(
            ["DigitalEvidenceCategory", "DigitalEvidenceSystem", "EvidenceCategory", "EvidenceCheckoutPurpose", "EvidenceDestructionMethod",
             "EvidenceExternalParty", "EvidencePackaging"],
            seeded.GetProperty("picklistsSeeded").EnumerateArray().Select(p => p.GetString()).Order(StringComparer.Ordinal));
        var again = await JsonAsync(await tech.PostAsync("/api/v1/evidence-defaults"));
        Assert.Equal(0, again.GetProperty("locationsCreated").GetInt32());
        Assert.Equal(0, again.GetProperty("picklistsSeeded").GetArrayLength());

        // The starter tree, parents before children, each level by its order.
        var starter = await LocationsAsync(tech);
        Assert.Equal(["MAIN", "MAIN-DROP", "MAIN-GEN", "MAIN-DRUG", "MAIN-GUN", "MAIN-CASH", "MAIN-FRIDGE", "MAIN-BULK", "LOT"],
            starter.Select(l => l.GetProperty("code").GetString()));
        var main = starter[0];
        Assert.Equal((Facility, 0, "LOC:MAIN"), (main.GetProperty("kind").GetInt32(), main.GetProperty("depth").GetInt32(),
            main.GetProperty("labelBarcode").GetString()));
        var drop = Find(starter, starter[1].GetProperty("id").GetGuid());
        Assert.True(drop.GetProperty("isTemporary").GetBoolean());
        Assert.Equal(1, drop.GetProperty("depth").GetInt32());
        var shelving = starter[2].GetProperty("id").GetGuid();
        var lot = starter[8].GetProperty("id").GetGuid();

        // A bin on the shelving: the code is stored upper-cased.
        var bin = await CreateAsync(tech, " main-gen-a1 ", "Bin A1", Bin, shelving);
        var withBin = await LocationsAsync(tech);
        Assert.Equal("MAIN-GEN-A1", Find(withBin, bin).GetProperty("code").GetString());
        Assert.Equal(2, Find(withBin, bin).GetProperty("depth").GetInt32());
        Assert.Equal(shelving, Find(withBin, bin).GetProperty("parentId").GetGuid());

        // Changed: every field but the parent.
        var version = VersionOf(withBin, bin);
        var changed = await JsonAsync(await tech.PutAsync($"/api/v1/evidence-locations/{bin}",
            new { code = "GEN-A1", name = "Bin A-1", kind = Bin, isTemporary = false, address = (string?)null, sortOrder = 3, expectedVersion = version }));
        Assert.True(changed.GetProperty("version").GetInt64() > version);
        var renamed = Find(await LocationsAsync(tech), bin);
        Assert.Equal(("GEN-A1", "Bin A-1", 3), (renamed.GetProperty("code").GetString(), renamed.GetProperty("name").GetString(),
            renamed.GetProperty("sortOrder").GetInt32()));

        // Moved to the lot, then to the top.
        var moved = await JsonAsync(await tech.PostAsync($"/api/v1/evidence-locations/{bin}/move",
            new { parentId = lot, expectedVersion = renamed.GetProperty("version").GetInt64() }));
        var underLot = Find(await LocationsAsync(tech), bin);
        Assert.Equal(lot, underLot.GetProperty("parentId").GetGuid());
        await JsonAsync(await tech.PostAsync($"/api/v1/evidence-locations/{bin}/move",
            new { parentId = (Guid?)null, expectedVersion = moved.GetProperty("version").GetInt64() }));
        var atTop = Find(await LocationsAsync(tech), bin);
        Assert.Equal((JsonValueKind.Null, 0), (atTop.GetProperty("parentId").ValueKind, atTop.GetProperty("depth").GetInt32()));

        Assert.Equal(HttpStatusCode.NoContent, (await tech.PostAsync($"/api/v1/evidence-locations/{bin}/deactivate")).StatusCode);
        Assert.DoesNotContain(await LocationsAsync(tech), l => l.GetProperty("id").GetGuid() == bin);
        Assert.False(Find(await LocationsAsync(tech, includeInactive: true), bin).GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await tech.PostAsync($"/api/v1/evidence-locations/{bin}/reactivate")).StatusCode);
        Assert.True(Find(await LocationsAsync(tech), bin).GetProperty("isActive").GetBoolean());

        // Officers read the locations (their own evidence scope reaches no further than the items); another agency sees none.
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officerClient = await host.SignedInAsync(officer);
        Assert.Equal(10, (await LocationsAsync(officerClient)).Count);
        var outsider = await host.CreateUserAsync(RoleNames.EvidenceTechnician, Guid.NewGuid());
        using var outsiderClient = await host.SignedInAsync(outsider);
        Assert.Empty(await LocationsAsync(outsiderClient, includeInactive: true));
    }

    [Fact]
    public async Task Refused_changes_are_422_with_the_domains_code_and_a_missing_or_malformed_field_is_400()
    {
        var (_, tech) = await NewAgencyAsync();
        using var techScope = tech;
        var facility = await CreateAsync(tech, "HQ", "Headquarters", Facility, address: "1 Main St");
        var room = await CreateAsync(tech, "HQ-1", "Room 1", Room, facility);

        // A code names one location for ever, in any letter case.
        var taken = await Problem.ReadAsync(await tech.PostAsync("/api/v1/evidence-locations", new { code = "hq-1", name = "Other", kind = Room }),
            (HttpStatusCode)422);
        Assert.Equal("evidence-location.code-taken", Problem.Code(taken));

        var address = await Problem.ReadAsync(await tech.PostAsync("/api/v1/evidence-locations",
            new { code = "HQ-2", name = "Room 2", kind = Room, address = "2 Main St", parentId = facility }), (HttpStatusCode)422);
        Assert.Equal("evidence-location.address", Problem.Code(address));

        // At most six levels.
        var parent = room;
        foreach (var level in new[] { "HQ-1-A", "HQ-1-A-1", "HQ-1-A-1-B", "HQ-1-A-1-B-2" })
            parent = await CreateAsync(tech, level, level, Shelf, parent);
        var deep = await Problem.ReadAsync(await tech.PostAsync("/api/v1/evidence-locations",
            new { code = "TOO-DEEP", name = "Too deep", kind = Bin, parentId = parent }), (HttpStatusCode)422);
        Assert.Equal("evidence-location.depth", Problem.Code(deep));

        var locations = await LocationsAsync(tech);
        var cycle = await Problem.ReadAsync(await tech.PostAsync($"/api/v1/evidence-locations/{facility}/move",
            new { parentId = room, expectedVersion = VersionOf(locations, facility) }), (HttpStatusCode)422);
        Assert.Equal("evidence-location.cycle", Problem.Code(cycle));

        var children = await Problem.ReadAsync(await tech.PostAsync($"/api/v1/evidence-locations/{facility}/deactivate"), (HttpStatusCode)422);
        Assert.Equal("evidence-location.active-children", Problem.Code(children));

        var stale = await Problem.ReadAsync(await tech.PutAsync($"/api/v1/evidence-locations/{room}",
            new { code = "HQ-1", name = "Room one", kind = Room, isTemporary = false, sortOrder = 0, expectedVersion = VersionOf(locations, room) + 5 }),
            (HttpStatusCode)422);
        Assert.Equal("refused", Problem.Code(stale));

        // A save replaces every field, so a body that leaves out the temporary flag never clears a drop locker's.
        var partial = await Problem.ReadAsync(await tech.PutAsync($"/api/v1/evidence-locations/{room}",
            new { code = "HQ-1", name = "Room one", kind = Room, expectedVersion = VersionOf(locations, room) }), HttpStatusCode.BadRequest);
        Assert.True(partial.GetProperty("errors").TryGetProperty("isTemporary", out _), partial.GetRawText());

        // The kind is never assumed, and a code is letters, digits and dashes.
        var noKind = await Problem.ReadAsync(await tech.PostAsync("/api/v1/evidence-locations", new { code = "X1", name = "X" }), HttpStatusCode.BadRequest);
        Assert.True(noKind.GetProperty("errors").TryGetProperty("kind", out _), noKind.GetRawText());
        var badCode = await Problem.ReadAsync(await tech.PostAsync("/api/v1/evidence-locations", new { code = "LOC:1", name = "X", kind = Vault }),
            HttpStatusCode.BadRequest);
        Assert.True(badCode.GetProperty("errors").TryGetProperty("Code", out _), badCode.GetRawText());
    }

    [Fact]
    public async Task Another_agencys_location_is_not_found()
    {
        var (_, theirTech) = await NewAgencyAsync();
        using var theirScope = theirTech;
        var theirs = await CreateAsync(theirTech, "THEIRS", "Their vault", Vault);
        var (_, tech) = await NewAgencyAsync();
        using var techScope = tech;
        var random = Guid.NewGuid();

        foreach (var response in new[]
                 {
                     await tech.PostAsync("/api/v1/evidence-locations", new { code = "MINE", name = "Mine", kind = Shelf, parentId = theirs }),
                     await tech.PutAsync($"/api/v1/evidence-locations/{theirs}", new { code = "MINE", name = "Mine", kind = Vault, isTemporary = false, sortOrder = 0, expectedVersion = 1 }),
                     await tech.PostAsync($"/api/v1/evidence-locations/{theirs}/move", new { parentId = (Guid?)null, expectedVersion = 1 }),
                     await tech.PostAsync($"/api/v1/evidence-locations/{theirs}/deactivate"),
                     await tech.PostAsync($"/api/v1/evidence-locations/{theirs}/reactivate"),
                     await tech.PostAsync($"/api/v1/evidence-locations/{random}/deactivate"),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain("Their vault", problem.ToString());
        }
        Assert.True(Find(await LocationsAsync(theirTech), theirs).GetProperty("isActive").GetBoolean());
    }

    [Theory]
    [InlineData(RoleNames.Officer, true)]
    [InlineData(RoleNames.Investigator, true)]
    [InlineData(RoleNames.Supervisor, true)]
    [InlineData(RoleNames.Records, true)]
    [InlineData(RoleNames.Command, true)]
    [InlineData(RoleNames.Auditor, true)]
    [InlineData(RoleNames.InternalAffairs, false)]
    [InlineData(RoleNames.Dispatcher, false)]
    [InlineData(RoleNames.Analyst, false)]
    public async Task A_role_without_evidence_manage_gets_403_and_reads_only_with_evidence_read(string role, bool reads)
    {
        var (agency, tech) = await NewAgencyAsync();
        using var techScope = tech;
        var vault = await CreateAsync(tech, "V1", "Vault 1", Vault);
        var user = await host.CreateUserAsync(role, agency);
        using var client = await host.SignedInAsync(user);

        foreach (var response in new[]
                 {
                     await client.PostAsync("/api/v1/evidence-locations", new { code = "V2", name = "Vault 2", kind = Vault }),
                     await client.PutAsync($"/api/v1/evidence-locations/{vault}", new { code = "V1", name = "Mine", kind = Vault, isTemporary = false, sortOrder = 0, expectedVersion = 1 }),
                     await client.PostAsync($"/api/v1/evidence-locations/{vault}/move", new { parentId = (Guid?)null, expectedVersion = 1 }),
                     await client.PostAsync($"/api/v1/evidence-locations/{vault}/deactivate"),
                     await client.PostAsync($"/api/v1/evidence-locations/{vault}/reactivate"),
                     await client.PostAsync("/api/v1/evidence-defaults"),
                 })
        {
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Forbidden)));
        }

        var list = await client.GetAsync("/api/v1/evidence-locations");
        if (reads)
            Assert.Single((await JsonAsync(list)).EnumerateArray());
        else
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(list, HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task The_agency_administrator_manages_the_locations()
    {
        var (_, admin) = await NewAgencyAsync(RoleNames.Admin);
        using var adminScope = admin;
        var vault = await CreateAsync(admin, "V1", "Vault 1", Vault);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/evidence-locations/{vault}/deactivate")).StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_gets_401()
    {
        using var client = host.NewClient();
        var id = Guid.NewGuid();
        foreach (var response in new[]
                 {
                     await client.GetAsync("/api/v1/evidence-locations"),
                     await client.PostAsync("/api/v1/evidence-locations", new { code = "V1", name = "Vault", kind = Vault }),
                     await client.PutAsync($"/api/v1/evidence-locations/{id}", new { code = "V1", name = "Vault", kind = Vault, isTemporary = false, sortOrder = 0, expectedVersion = 1 }),
                     await client.PostAsync($"/api/v1/evidence-locations/{id}/move", new { parentId = (Guid?)null, expectedVersion = 1 }),
                     await client.PostAsync($"/api/v1/evidence-locations/{id}/deactivate"),
                     await client.PostAsync($"/api/v1/evidence-locations/{id}/reactivate"),
                     await client.PostAsync("/api/v1/evidence-defaults"),
                 })
        {
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.Unauthorized)));
        }
    }

    [Fact]
    public async Task A_change_without_the_antiforgery_token_is_refused()
    {
        var (_, tech) = await NewAgencyAsync();
        using var techScope = tech;
        var response = await tech.SendAsync(HttpMethod.Post, "/api/v1/evidence-locations",
            new { code = "V1", name = "Vault", kind = Vault }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.BadRequest)));
        Assert.Empty(await LocationsAsync(tech));
    }

    [Fact]
    public async Task With_the_evidence_module_switched_off_every_route_is_refused_and_the_locations_are_kept()
    {
        var (agency, tech) = await NewAgencyAsync();
        using var techScope = tech;
        var vault = await CreateAsync(tech, "V1", "Vault 1", Vault);
        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var adminClient = await host.SignedInAsync(admin);

        var off = await adminClient.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        var version = (await off.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("version").GetInt64();
        try
        {
            foreach (var response in new[]
                     {
                         await tech.GetAsync("/api/v1/evidence-locations"),
                         await tech.PostAsync("/api/v1/evidence-locations", new { code = "V2", name = "Vault 2", kind = Vault }),
                         await tech.PutAsync($"/api/v1/evidence-locations/{vault}", new { code = "V1", name = "Mine", kind = Vault, isTemporary = false, sortOrder = 0, expectedVersion = 1 }),
                         await tech.PostAsync($"/api/v1/evidence-locations/{vault}/move", new { parentId = (Guid?)null, expectedVersion = 1 }),
                         await tech.PostAsync($"/api/v1/evidence-locations/{vault}/deactivate"),
                         await tech.PostAsync($"/api/v1/evidence-locations/{vault}/reactivate"),
                         await tech.PostAsync("/api/v1/evidence-defaults"),
                     })
            {
                var refused = await Problem.ReadAsync(response, HttpStatusCode.Forbidden);
                Assert.Equal("module-switched-off", Problem.Code(refused));
                Assert.Equal(ModuleCatalog.Evidence, refused.GetProperty("module").GetString());
            }
        }
        finally
        {
            Assert.Equal(HttpStatusCode.OK,
                (await adminClient.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = true, expectedVersion = version, confirmRestrictedAccess = true })).StatusCode);
        }

        // Switched back on, the location is there as it was.
        Assert.True(Find(await LocationsAsync(tech), vault).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Each_change_writes_a_change_row_naming_the_code_and_never_the_address()
    {
        var (_, tech) = await NewAgencyAsync();
        using var techScope = tech;
        var facility = await CreateAsync(tech, "ANNEX", "Annex", Facility, address: "77 Unusual Annex Road");
        var locations = await LocationsAsync(tech);
        await JsonAsync(await tech.PutAsync($"/api/v1/evidence-locations/{facility}",
            new { code = "ANNEX-N", name = "North annex", kind = Facility, isTemporary = false, sortOrder = 0, address = "78 Unusual Annex Road",
                expectedVersion = VersionOf(locations, facility) }));

        Assert.Equal(0, await host.AuditRowsSayingAsync("Unusual Annex Road"));
        // It is among the change's old and new values, for who may see the locations.
        Assert.Equal(1, await host.AuditRowsContainingAsync("\"Old\":\"77 Unusual Annex Road\",\"New\":\"78 Unusual Annex Road\""));
        Assert.True(await host.AuditRowsContainingAsync("Evidence location ANNEX (Facility) created.") >= 1);
        Assert.True(await host.AuditRowsContainingAsync("Evidence location ANNEX-N (Facility) updated (code, name, address), was ANNEX.") >= 1);
    }
}
