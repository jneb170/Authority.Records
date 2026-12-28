using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Violations;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Citations to page parity (roadmap 1.25, after slice C): what the citation page does that the API lacked, so the React
/// screens need no route of their own. The state's citation profile and the violation boxes are read, a create carries
/// the defendant, place, court and charges, "Copy current Name" and a date-only citation are saved, an issued citation
/// that fails the legal minimum says so, and the list finds a citation by its number.
/// </summary>
public sealed class CitationParityApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task TheStatesCitationProfile_AndTheViolationBoxes_AreRead()
    {
        using var texas = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");
        using var oklahomaOfficer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, oklahoma));

        // From the state profile, so a client never tests for "TX".
        var texasSettings = await JsonAsync(await texas.GetAsync("/api/v1/agency/settings"));
        Assert.True(texasSettings.GetProperty("hasStateCitationForm").GetBoolean());
        Assert.True(texasSettings.GetProperty("citationMinimumWaivedOnEarlierHearingDemand").GetBoolean());
        var oklahomaSettings = await JsonAsync(await oklahomaOfficer.GetAsync("/api/v1/agency/settings"));
        Assert.False(oklahomaSettings.GetProperty("hasStateCitationForm").GetBoolean());
        Assert.False(oklahomaSettings.GetProperty("citationMinimumWaivedOnEarlierHearingDemand").GetBoolean());

        // The boxes in the entry form's order, by name, with their sections; the same for every agency.
        var flags = await JsonAsync(await texas.GetAsync("/api/v1/citations/violation-flags"));
        Assert.Equal(ViolationFlagCatalog.Definitions.Select(d => d.Key.ToString()), flags.EnumerateArray().Select(f => f.GetProperty("key").GetString()));
        Assert.Equal(("Offense", "Offense"), (flags[0].GetProperty("section").GetString(), flags[0].GetProperty("sectionTitle").GetString()));
        Assert.Contains(flags.EnumerateArray(), f =>
            f.GetProperty("section").GetString() == "Collision" && f.GetProperty("sectionTitle").GetString() == "Type of collision");
        Assert.Equal(flags.GetArrayLength(), (await JsonAsync(await oklahomaOfficer.GetAsync("/api/v1/citations/violation-flags"))).GetArrayLength());

        // A role that cannot read citations is not given them.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationRead).ToArray());
        using var blind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await blind.GetAsync("/api/v1/citations/violation-flags"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task ACreate_TakesTheDefendantPlaceCourtAndCharges_CheckedAsTheSaveChecksThem_BeforeANumberIsTaken()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.NameRead).ToArray());
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Records,
            RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.LocationRead).Append(Permissions.CitationWrite).Distinct().ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var namesBlind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var locationsBlind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var lastName = $"Parity{Guid.NewGuid():N}"[..14];
        var defendant = await CreatePersonAsync(officer, lastName);
        var location = await CreateLocationAsync(officer);
        var court = await host.AddPicklistItemAsync(agency, PicklistTypes.Court, $"MC{Guid.NewGuid():N}"[..8], "Municipal Court");
        var speeding = await host.AddCitationChargeAsync(agency, "TRC", "545.351", "Speeding");
        var first = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{await CreateCitationAsync(officer)}"));

        Dictionary<string, object?> Body(params (string Key, object? Value)[] changes)
        {
            var body = new Dictionary<string, object?>
            {
                ["description"] = "Speeding", ["issueDate"] = "2026-11-20T14:30:00",
                ["defendantNameId"] = defendant, ["locationId"] = location, ["courtId"] = court, ["chargeIds"] = new[] { speeding },
            };
            foreach (var (key, value) in changes)
                body[key] = value;
            return body;
        }

        // Each is refused as the save refuses it, and none of the refusals takes a number.
        var notForCitations = await host.AddChargeAsync(agency);
        var ended = await host.AddCitationChargeAsync(agency, "TRC", "545.352", "Ended before the citation");
        await host.SetChargeEffectivePeriodAsync(ended, new DateOnly(2020, 1, 1), new DateOnly(2026, 11, 1));
        var otherAgencysCourt = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.Court, $"OC{Guid.NewGuid():N}"[..8], "Other court");
        var otherAgencysCharge = await host.AddCitationChargeAsync(ApiTestHost.AgencyB, "TRC", "545.353", "Another agency's charge");
        string? Detail(JsonElement problem) => problem.GetProperty("detail").GetString();
        // A name the role cannot read is refused as an unknown one is, so nothing is said about the record.
        Assert.Equal("Linked name not found.", (await Problem.ReadAsync(await namesBlind.PostAsync("/api/v1/citations", Body()), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString());
        Assert.Equal("Linked name not found.", (await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations", Body(("defendantNameId", Guid.NewGuid()))),
            HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());
        // A place the role cannot read is refused as an unknown one is; another agency's court or charge is not offered.
        Assert.Equal("Linked location not found.", Detail(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/citations", Body(("locationId", Guid.NewGuid()))), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("Linked location not found.", Detail(await Problem.ReadAsync(
            await locationsBlind.PostAsync("/api/v1/citations", Body(("defendantNameId", null))), HttpStatusCode.UnprocessableEntity)));
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations", Body(("courtId", otherAgencysCourt))), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("One or more charges were not found.", Detail(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/citations", Body(("chargeIds", new[] { otherAgencysCharge }))), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("This charge is not eligible for citation use.", Detail(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/citations", Body(("chargeIds", new[] { notForCitations }))), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("charge.not-in-effect", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync("/api/v1/citations", Body(("chargeIds", new[] { ended }))), HttpStatusCode.UnprocessableEntity)));
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations", Body(("courtId", Guid.Empty))), HttpStatusCode.BadRequest);

        var created = await JsonAsync(await officer.PostAsync("/api/v1/citations", Body()), HttpStatusCode.Created);
        Assert.Equal(Sequence(first) + 1, Sequence(created));
        Assert.Equal((defendant, location, court), (created.GetProperty("defendantNameId").GetGuid(), created.GetProperty("locationId").GetGuid(), created.GetProperty("courtId").GetGuid()));
        Assert.Equal(lastName, created.GetProperty("atTimeOfName").GetProperty("lastOrBusinessName").GetString());
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(speeding, Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/charges"))).EnumerateArray())
            .GetProperty("chargeId").GetGuid());

        // A charge in effect on an earlier date is taken on that date.
        var earlier = await JsonAsync(await officer.PostAsync("/api/v1/citations",
            Body(("issueDate", "2026-10-20T14:30:00"), ("chargeIds", new[] { ended }))), HttpStatusCode.Created);
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{earlier.GetProperty("id").GetGuid()}/charges"))).EnumerateArray());

        static int Sequence(JsonElement citation) =>
            int.Parse(System.Text.RegularExpressions.Regex.Match(citation.GetProperty("citationNum").GetString()!, @"(\d+)$").Value);
    }

    [Fact]
    public async Task CopyCurrentName_RefreshesTheDefendantFromTheSameName()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.NameRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var namesBlind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var lastName = $"Refresh{Guid.NewGuid():N}";
        var nameId = await CreatePersonAsync(officer, lastName);
        var id = (await JsonAsync(await officer.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", defendantNameId = nameId }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/names/{nameId}", new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Patricia" }));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/names/{nameId}/lock")).StatusCode);

        var kept = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00" }));
        Assert.Equal("Pat", kept.GetProperty("atTimeOfName").GetProperty("firstName").GetString());

        // Copying the name afresh reads it, so a role that cannot read names is refused, as for an unknown name.
        Assert.Equal("Linked name not found.", (await Problem.ReadAsync(await namesBlind.SaveAsync($"/api/v1/citations/{id}",
            new { defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00", refreshAtTimeOfName = true }),
            HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());

        var refreshed = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00", refreshAtTimeOfName = true }));
        Assert.Equal("Patricia", refreshed.GetProperty("atTimeOfName").GetProperty("firstName").GetString());

        // Copying again from a name unchanged since changes nothing, so the version stays.
        var again = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00", refreshAtTimeOfName = true }));
        Assert.Equal(refreshed.GetProperty("version").GetGuid(), again.GetProperty("version").GetGuid());

        // Not with the snapshot as well, and not without a name to copy from.
        var both = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new
        {
            defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00", refreshAtTimeOfName = true,
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = lastName },
        }), HttpStatusCode.BadRequest);
        Assert.True(both.GetProperty("errors").TryGetProperty("RefreshAtTimeOfName", out _));
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{await CreateCitationAsync(officer)}",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", refreshAtTimeOfName = true }), HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// A role without name.read is not told the name index's name or record number (roadmap 1.3, D41), as an arrest does not tell it
    /// (<c>ArrestApiTests.ARoleThatCannotReadNames_IsShownAndSearchesTheArrestsOwnRecordOfThePerson</c>): the citation names the defendant
    /// in its own words, its record of them, and gives no record number of the index, the officer's included. A reader of names gets the index's.
    /// </summary>
    [Fact]
    public async Task ARoleThatCannotReadNames_IsShownTheCitationsOwnRecordOfTheDefendant()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.NameRead).ToArray());
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var tag = Guid.NewGuid().ToString("N")[..12];
        var nameId = await CreatePersonAsync(supervisor, $"Index{tag}");
        var officerNameId = await CreatePersonAsync(supervisor, $"Diaz{tag}");
        var id = await CreateCitationAsync(supervisor);
        var officerNumber = (await JsonAsync(await supervisor.GetAsync($"/api/v1/names/{officerNameId}"))).GetProperty("recordNumber").GetInt64();
        await JsonAsync(await supervisor.SaveAsync($"/api/v1/citations/{id}", new
        {
            defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = $"Recorded{tag}", firstName = "Pat" },
            officerProfile = new { sourceNameId = officerNameId, sourceNameRecordNumber = officerNumber, officerName = "Ofc. Diaz" },
        }));

        var listed = (await JsonAsync(await officer.GetAsync("/api/v1/citations?pageSize=200"))).GetProperty("items").EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == id);
        foreach (var citation in new[] { await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}")), listed })
        {
            Assert.Equal(nameId, citation.GetProperty("defendantNameId").GetGuid());
            Assert.Equal($"Recorded{tag}, Pat", citation.GetProperty("defendantName").GetString());
            Assert.Equal(JsonValueKind.Null, citation.GetProperty("defendantNameRecordNumber").ValueKind);
            Assert.Equal(JsonValueKind.Null, citation.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);
            Assert.Equal(JsonValueKind.Null, citation.GetProperty("officerProfile").GetProperty("sourceNameRecordNumber").ValueKind);
        }

        var full = await JsonAsync(await supervisor.GetAsync($"/api/v1/citations/{id}"));
        Assert.Equal($"Index{tag}, Pat", full.GetProperty("defendantName").GetString());
        Assert.Equal(JsonValueKind.Number, full.GetProperty("defendantNameRecordNumber").ValueKind);
        Assert.Equal(JsonValueKind.Number, full.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);
        Assert.Equal(officerNumber, full.GetProperty("officerProfile").GetProperty("sourceNameRecordNumber").GetInt64());

        // What the officer's screen was shown, sent back, keeps the numbers it was not shown and changes nothing; that the
        // officer's name record has since been deleted refuses nothing.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/names/{officerNameId}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/names/{officerNameId}")).StatusCode);
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new
        {
            defendantNameId = nameId, description = "Speeding", issueDate = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = $"Recorded{tag}", firstName = "Pat" },
            officerProfile = new { sourceNameId = officerNameId, sourceNameRecordNumber = (long?)null, officerName = "Ofc. Diaz" },
        }));
        Assert.Equal($"Recorded{tag}, Pat", saved.GetProperty("defendantName").GetString());
        Assert.Equal(full.GetProperty("version").GetGuid(), saved.GetProperty("version").GetGuid());
        var after = await JsonAsync(await supervisor.GetAsync($"/api/v1/citations/{id}"));
        Assert.Equal(officerNumber, after.GetProperty("officerProfile").GetProperty("sourceNameRecordNumber").GetInt64());
        Assert.Equal(JsonValueKind.Number, after.GetProperty("atTimeOfName").GetProperty("sourceNameRecordNumber").ValueKind);
    }

    [Fact]
    public async Task RemovingTheDefendant_KeepsTheDetailsRecorded_ButNoLongerNamesTheirRecord()
    {
        // As the classic page's Clear Name and the React "Remove the defendant" (classic retirement B6): a role that
        // cannot read names may remove one, as it reads nothing.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.NameRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var namesBlind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var lastName = $"Removed{Guid.NewGuid():N}";
        var nameId = await CreatePersonAsync(officer, lastName);
        var created = await JsonAsync(await officer.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", defendantNameId = nameId }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(nameId, created.GetProperty("atTimeOfName").GetProperty("sourceNameId").GetGuid());

        var removed = await JsonAsync(await namesBlind.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00" }));
        Assert.Equal(JsonValueKind.Null, removed.GetProperty("defendantNameId").ValueKind);
        var snapshot = removed.GetProperty("atTimeOfName");
        Assert.Equal(lastName, snapshot.GetProperty("lastOrBusinessName").GetString());
        Assert.Equal("Pat", snapshot.GetProperty("firstName").GetString());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("sourceNameId").ValueKind);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("sourceNameRecordNumber").ValueKind);
        Assert.NotEqual(created.GetProperty("version").GetGuid(), removed.GetProperty("version").GetGuid());

        // Saved again with no defendant, nothing changes.
        var again = await JsonAsync(await namesBlind.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00" }));
        Assert.Equal(removed.GetProperty("version").GetGuid(), again.GetProperty("version").GetGuid());
    }

    [Fact]
    public async Task ADateOnlyCitation_StaysDateOnly_WhenItsDateIsCorrected_AndATimeEnteredMakesItKnown()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        var id = (await JsonAsync(await officer.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = "2026-11-20T00:00:00", issueTimeUnknown = true }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // Only the date is checked when the time is unknown, as on create (the review): a later time today, and a time
        // in the repeated hour with no choice, are dropped, not refused.
        var chicago = TimeZoneInfo.FindSystemTimeZoneById(ConfigurationKeys.DefaultTimeZoneId);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, chicago).Date;
        var laterToday = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = today.AddHours(23).AddMinutes(59).ToString("yyyy-MM-dd'T'HH:mm:ss"), issueTimeUnknown = true }));
        Assert.StartsWith(today.ToString("yyyy-MM-dd") + "T00:00:00", laterToday.GetProperty("issueDate").GetString());
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-01T01:30:00", issueTimeUnknown = true }));

        var corrected = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-19T00:00:00", issueTimeUnknown = true }));
        Assert.True(corrected.GetProperty("issuedAtTimeUnknown").GetBoolean());
        Assert.StartsWith("2026-11-19T00:00:00", corrected.GetProperty("issueDate").GetString());

        // A time sent with issueTimeUnknown is dropped: the citation is the date alone.
        var dropped = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-19T09:15:00", issueTimeUnknown = true }));
        Assert.True(dropped.GetProperty("issuedAtTimeUnknown").GetBoolean());
        Assert.StartsWith("2026-11-19T00:00:00", dropped.GetProperty("issueDate").GetString());

        // A midnight the officer says is known is known.
        var known = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-19T00:00:00", issueTimeUnknown = false }));
        Assert.False(known.GetProperty("issuedAtTimeUnknown").GetBoolean());
    }

    [Fact]
    public async Task TheList_FindsACitationByItsNumber_TheExactNumberFirst()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var stem = $"Q{Random.Shared.Next(10000, 99999)}";
        var exact = await CreateNumberedAsync(stem);
        // Eleven newer citations whose numbers only start with it, and one that does not contain it at all.
        for (var i = 0; i < 11; i++)
            await CreateNumberedAsync($"{stem}-{i:00}");
        var unrelated = $"Z{Guid.NewGuid():N}"[..10];
        await CreateNumberedAsync(unrelated);

        var page = await JsonAsync(await officer.PostAsync("/api/v1/citations/search", new { citationNumber = stem.ToLowerInvariant(), pageSize = 10 }));
        Assert.Equal(12, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(exact, page.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.All(page.GetProperty("items").EnumerateArray(), c => Assert.StartsWith(stem, c.GetProperty("citationNum").GetString()));

        // The list's export is the list that was shown: the number search reaches it.
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var export = await records.PostAsync("/api/v1/citations/export", new { citationNumber = stem });
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var csv = await export.Content.ReadAsStringAsync();
        Assert.Contains(stem + "-00", csv);
        Assert.DoesNotContain(unrelated, csv);

        // Typed text stays out of the URL: the search is a POST with the antiforgery token.
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await officer.SendAsync(HttpMethod.Post, "/api/v1/citations/search", new { citationNumber = stem }, withToken: false), HttpStatusCode.BadRequest)));

        async Task<Guid> CreateNumberedAsync(string number) =>
            (await JsonAsync(await officer.PostAsync("/api/v1/citations",
                new { description = "Speeding", issueDate = "2026-11-20T14:30:00", citationNum = number }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }
}
