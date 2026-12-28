using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Citations through the HTTP API (roadmap 1.25 slice C): the routes send the requests the citation pages send, so the
/// lock, the issue rule, the agency's settings and the permissions are the server's. A citation is a legal document:
/// issuing is refused, with what blocks it, until it carries every element the law and the agency require. Times are
/// the time on the clock in a named zone (#134 step 4); the defendant snapshot's SSN never leaves the server in full.
/// </summary>
public sealed class CitationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    /// <summary>The agency choices a complete citation names: a court, a violation source and a place.</summary>
    private sealed record Choices(Guid Court, Guid Source, Guid Location, long LocationNumber);

    private async Task<Choices> ChoicesAsync(ApiClient client, Guid agency)
    {
        var court = await host.AddPicklistItemAsync(agency, PicklistTypes.Court, $"MC{Guid.NewGuid():N}"[..8], "Municipal Court");
        var source = await host.AddPicklistItemAsync(agency, PicklistTypes.ViolationSourceType, $"ST{Guid.NewGuid():N}"[..8], "State Statute");
        var location = await CreateLocationAsync(client);
        var number = (await JsonAsync(await client.GetAsync($"/api/v1/locations/{location}"))).GetProperty("recordNumber").GetInt64();
        return new Choices(court, source, location, number);
    }

    /// <summary>A save that gives the citation every element the law and the agency's default settings require.</summary>
    private static Dictionary<string, object?> Complete(Choices c, string citationNum, Guid? nameId = null, object? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["defendantNameId"] = nameId,
            ["description"] = "Speeding, 45 in a 30",
            ["issueDate"] = "2026-11-20T14:30:00",
            ["courtId"] = c.Court,
            ["citationNum"] = citationNum,
            ["locationId"] = c.Location,
            ["atTimeOfName"] = new
            {
                nameType = "Person", lastOrBusinessName = "Okafor", firstName = "Ada",
                primaryAddress = new { locationId = c.Location, locationRecordNumber = c.LocationNumber, address = "1 Main St, Plano" },
            },
            ["officerProfile"] = new { sourceNameId = (Guid?)null, sourceNameRecordNumber = (long?)null, officerName = "Ofc. Diaz", badgeOrIdentifier = "4471" },
            ["offenseDetails"] = new
            {
                violationSourceTypeId = c.Source, violationSection = "TRC 545.351",
                courtAppearanceDateTime = "2026-12-15T09:00:00", courtAppearanceLocationId = c.Location,
            },
        };
        if (extra is not null)
            foreach (var property in JsonSerializer.SerializeToElement(extra, ApiClient.Json).EnumerateObject())
                body[property.Name] = property.Value;
        return body;
    }

    [Fact]
    public async Task ACitation_IsCreatedEditedUnderItsLock_AndIssued()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var choices = await ChoicesAsync(officer, agency);
        var incidentId = await CreateIncidentAsync(officer);
        var incidentNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}"))).GetProperty("recordNumber").GetInt64();

        var created = await officer.PostAsync("/api/v1/citations", new
        {
            description = "Speeding",
            issueDate = "2026-11-20T14:30:00",
            entryTimeZoneId = "America/Chicago",
            incidentRecordNumbers = new[] { incidentNumber },
        });
        var citation = await JsonAsync(created, HttpStatusCode.Created);
        var id = citation.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/citations/{id}", created.Headers.Location?.OriginalString);
        Assert.False(citation.GetProperty("isIssued").GetBoolean());
        Assert.Equal("2026-11-20T14:30:00", citation.GetProperty("issueDate").GetString());
        Assert.Equal("CST", citation.GetProperty("issuedAtZone").GetString());
        var citationNum = citation.GetProperty("citationNum").GetString();
        Assert.False(string.IsNullOrWhiteSpace(citationNum)); // the agency's format gave one

        var recordNumber = citation.GetProperty("recordNumber").GetInt64();
        Assert.Equal(id, (await JsonAsync(await officer.GetAsync($"/api/v1/citations/by-number/{recordNumber}"))).GetProperty("id").GetGuid());

        // Both ends of the incident link.
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/incidents"))).EnumerateArray(),
            link => link.GetProperty("incidentId").GetGuid() == incidentId);
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}/citations"))).EnumerateArray(),
            c => c.GetProperty("id").GetGuid() == id);

        // Not ready yet: issue-check says what is missing.
        var check = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/issue-check"));
        Assert.Contains(check.GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "Court");

        // The save fills it in, links another incident and ticks a violation box, by name.
        var second = await CreateIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum!, extra: new
        {
            incidentIdsToAdd = new[] { second },
            violationFlags = new[] { "UnreasonableForConditions" },
            entryTimeZoneId = "America/Chicago",
        })));
        Assert.Equal(choices.Court, saved.GetProperty("courtId").GetGuid());
        Assert.Equal("2026-12-15T09:00:00", saved.GetProperty("offenseDetails").GetProperty("courtAppearanceDateTime").GetString());
        Assert.Equal("UnreasonableForConditions", saved.GetProperty("violationFlags")[0].GetProperty("key").GetString());
        Assert.Equal("Manual", saved.GetProperty("violationFlags")[0].GetProperty("source").GetString());
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/incidents"))).EnumerateArray(),
            link => link.GetProperty("incidentId").GetGuid() == second);

        check = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/issue-check"));
        Assert.Empty(check.GetProperty("problems").EnumerateArray());
        Assert.Empty(check.GetProperty("warnings").EnumerateArray());

        var issued = await JsonAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"));
        Assert.True(issued.GetProperty("isIssued").GetBoolean());
        Assert.NotEqual(saved.GetProperty("version").GetGuid(), issued.GetProperty("version").GetGuid());

        // An issued citation cannot be issued again.
        Assert.Equal("citation.issue.already_issued", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/citations/{id}/issue"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        // Issued, it is the charging document the defendant holds: it is corrected only under the editor's own lock,
        // though no one holds it now.
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(await colleague.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum!, extra: new { description = "Changed without the lock", correctionReason = "Typo" })), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await colleague.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        await JsonAsync(await colleague.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum!, extra: new { description = "Corrected", correctionReason = "Typo" })));
        Assert.Equal(HttpStatusCode.NoContent, (await colleague.DeleteAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        // The list filters on issued.
        var page = await JsonAsync(await officer.GetAsync("/api/v1/citations?isIssued=true&pageSize=200"));
        Assert.Contains(page.GetProperty("items").EnumerateArray(), c => c.GetProperty("id").GetGuid() == id);
        page = await JsonAsync(await officer.GetAsync("/api/v1/citations?isIssued=false&pageSize=200"));
        Assert.DoesNotContain(page.GetProperty("items").EnumerateArray(), c => c.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task IssuingAnIncompleteCitation_IsRefused_WithWhatBlocksIt()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateCitationAsync(officer);

        // Issuing cannot be undone, so it needs the caller's own lock, as on the page (Issue is offered only in Modify).
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/citations/{id}/issue"), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("citation.issue.incomplete", Problem.Code(refused));
        var codes = refused.GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("code").GetString()).ToList();
        foreach (var code in new[] { "DefendantName", "DefendantAddress", "OffenseLocation", "OfficerIdentifier", "Court", "CourtAddress", "AppearanceDateTime" })
            Assert.Contains(code, codes);
        // The officer's name came from the account of the user who created it (post-MVP item 1, PR 2); their badge, which
        // they have none of, is still wanted.
        Assert.DoesNotContain("Officer", codes);
        Assert.All(refused.GetProperty("problems").EnumerateArray(), p => Assert.False(string.IsNullOrWhiteSpace(p.GetProperty("message").GetString())));

        // Issue-check lists the same, and the citation stays unissued.
        var check = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/issue-check"));
        Assert.Equal(codes, check.GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("code").GetString()).ToList());
        Assert.False((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("isIssued").GetBoolean());
    }

    [Fact]
    public async Task TheTimes_AreTheTimeOnTheClock_AndAnOffsetIsRefused()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        foreach (var instant in new[] { "2026-11-20T14:30:00-06:00", "2026-11-20T20:30:00Z", "2026-11-20 14:30:00" })
            Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
                await officer.PostAsync("/api/v1/citations", new { description = "Speeding", issueDate = instant }), HttpStatusCode.BadRequest)));

        var future = await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss") }), HttpStatusCode.BadRequest);
        Assert.True(future.GetProperty("errors").TryGetProperty("IssueDate", out _), future.GetRawText());

        // 01:30 on 1 Nov 2026 happened twice in Chicago: the client says which.
        var twice = await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = "2026-11-01T01:30:00", entryTimeZoneId = "America/Chicago" }), HttpStatusCode.BadRequest);
        Assert.True(twice.GetProperty("errors").TryGetProperty("IssueDate", out _), twice.GetRawText());
        var daylight = await JsonAsync(await officer.PostAsync("/api/v1/citations", new
        {
            description = "Speeding", issueDate = "2026-11-01T01:30:00", entryTimeZoneId = "America/Chicago", issueDateChoice = (int)AmbiguousTimeChoice.Daylight,
        }), HttpStatusCode.Created);
        Assert.Equal("CDT", daylight.GetProperty("issuedAtZone").GetString());

        // A date alone, with the time of day unknown.
        var dateOnly = await JsonAsync(await officer.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = "2026-11-19", issueTimeUnknown = true }), HttpStatusCode.Created);
        Assert.True(dateOnly.GetProperty("issuedAtTimeUnknown").GetBoolean());

        // The court appearance is a time on the clock too.
        var id = dateOnly.GetProperty("id").GetGuid();
        var citationNum = dateOnly.GetProperty("citationNum").GetString();
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new
        {
            description = "Speeding", issueDate = "2026-11-19T00:00:00", citationNum,
            offenseDetails = new { courtAppearanceDateTime = "2026-12-15T09:00:00Z" },
        }), HttpStatusCode.BadRequest)));
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new
        {
            description = "Speeding", issueDate = dateOnly.GetProperty("issueDate").GetString(), citationNum,
            offenseDetails = new { courtAppearanceDateTime = "2026-12-15T09:00:00", affidavitSignedDate = "2026-11-19" },
        }));
        Assert.Equal("2026-12-15T09:00:00", saved.GetProperty("offenseDetails").GetProperty("courtAppearanceDateTime").GetString());
        Assert.Equal("2026-11-19T00:00:00", saved.GetProperty("offenseDetails").GetProperty("affidavitSignedDate").GetString());
        Assert.True(saved.GetProperty("issuedAtTimeUnknown").GetBoolean());
    }

    [Fact]
    public async Task TheDefendantsEthnicity_SavesBesideTheRace_AndIsHeldToTheAgencysList()
    {
        // citation-race-or-ethnicity.md, decision 1: the snapshot contract carries an ethnicity, an item of the Ethnicity list.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var ethnicity = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.Ethnicity, $"E{Guid.NewGuid():N}"[..6], "Hispanic or Latino");
        var theirs = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.Ethnicity, $"E{Guid.NewGuid():N}"[..6], "Their ethnicity");
        var nameId = await CreatePersonAsync(officer);
        var id = await CreateCitationAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        object Save(Guid? ethnicityId) => new
        {
            defendantNameId = nameId,
            description = "Speeding",
            issueDate = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", firstName = "Ada", ethnicityId },
        };

        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(ethnicity)));
        Assert.Equal(ethnicity, saved.GetProperty("atTimeOfName").GetProperty("ethnicityId").GetGuid());
        Assert.Equal(ethnicity, (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}")))
            .GetProperty("atTimeOfName").GetProperty("ethnicityId").GetGuid());

        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(theirs)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ethnicity, (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}")))
            .GetProperty("atTimeOfName").GetProperty("ethnicityId").GetGuid());
    }

    [Fact]
    public async Task TheDefendantSnapshotsSsn_IsMasked_AndItsMaskKeepsTheStoredNumber()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var incidentId = await CreateIncidentAsync(officer);
        var incidentNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}"))).GetProperty("recordNumber").GetInt64();
        var id = await CreateCitationAsync(officer, incidentRecordNumbers: [incidentNumber]);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        object Save(string? ssn, Guid? defendant = null) => new
        {
            defendantNameId = defendant ?? nameId,
            description = "Speeding",
            issueDate = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", firstName = "Ada", dateOfBirth = "1988-04-12", socialSecurityNumber = ssn },
        };

        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save("512-66-7393")));
        Assert.Equal("***-**-7393", saved.GetProperty("atTimeOfName").GetProperty("socialSecurityNumber").GetString());
        Assert.Equal("1988-04-12T00:00:00", saved.GetProperty("atTimeOfName").GetProperty("dateOfBirth").GetString());

        // Every answer that carries the citation masks it: a read, by number, the incident's citations, the list.
        foreach (var body in new[]
        {
            await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}")),
            await JsonAsync(await officer.GetAsync($"/api/v1/citations/by-number/{saved.GetProperty("recordNumber").GetInt64()}")),
            await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}/citations")),
            await JsonAsync(await officer.GetAsync("/api/v1/citations?pageSize=200")),
        })
            Assert.DoesNotContain("512-66-7393", body.GetRawText());

        // The mask sent back keeps the stored number; a mask of another number is refused, never stored.
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save("***-**-7393")));
        Assert.Equal("512-66-7393", await host.StoredCitationSnapshotSsnAsync(id));
        var wrongMask = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save("***-**-0000")), HttpStatusCode.BadRequest);
        Assert.True(wrongMask.GetProperty("errors").TryGetProperty("AtTimeOfName.SocialSecurityNumber", out _), wrongMask.GetRawText());
        Assert.Equal("512-66-7393", await host.StoredCitationSnapshotSsnAsync(id));

        // The mask stands for the defendant it was read with: sent with another person, it keeps nothing.
        var switched = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Save("***-**-7393", await CreatePersonAsync(officer))), HttpStatusCode.BadRequest);
        Assert.True(switched.GetProperty("errors").TryGetProperty("AtTimeOfName.SocialSecurityNumber", out _), switched.GetRawText());
        Assert.Equal("512-66-7393", await host.StoredCitationSnapshotSsnAsync(id));

        // The issue (a change answered with the record) masks it too.
        var issue = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"), HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain("512-66-7393", issue.GetRawText());
    }

    [Fact]
    public async Task AReadersMaskKeepsTheStoredNumber_AndARoleWithoutCitationReadHoldsNoCitationWrite()
    {
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var created = await JsonAsync(await writer.PostAsync("/api/v1/citations", new { description = "Speeding", issueDate = "2026-11-20T14:30:00" }),
            HttpStatusCode.Created);
        var id = await host.CitationIdAsync(created.GetProperty("recordNumber").GetInt64());

        object Save(string ssn) => new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00",
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", socialSecurityNumber = ssn },
        };
        Assert.True((await writer.SaveAsync($"/api/v1/citations/{id}", Save("512-66-7393"))).IsSuccessStatusCode);
        // A reader is shown the mask, and sending it back keeps what is stored.
        Assert.True((await writer.SaveAsync($"/api/v1/citations/{id}", Save("***-**-7393"))).IsSuccessStatusCode);
        Assert.Equal("512-66-7393", await host.StoredCitationSnapshotSsnAsync(id));

        // D34 (roadmap 1.3 PR 6): a role stored with citation.write but not citation.read holds neither.
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationRead).ToArray());
        using var withoutRead = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await withoutRead.PostAsync("/api/v1/citations", new { description = "Speeding", issueDate = "2026-11-20T14:30:00" }), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await withoutRead.GetAsync($"/api/v1/citations/{id}"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task TheSnapshotAndThePickerFields_AreCheckedAsThePageLimitsThem()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var choices = await ChoicesAsync(officer, agency);
        var id = await CreateCitationAsync(officer);
        var citationNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        object Save(object fields) => Complete(choices, citationNum, extra: fields);

        // The name's rules and the columns' widths: 400 with the field.
        foreach (var (fields, field) in new (object, string)[]
        {
            (new { atTimeOfName = new { nameType = "Robot", lastOrBusinessName = "Okafor" } }, "AtTimeOfName.NameType"),
            (new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", heightInches = -5 } }, "AtTimeOfName.HeightInches"),
            (new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = new string('a', 251) } }, "AtTimeOfName.LastOrBusinessName"),
            (new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", dateOfBirth = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd") } }, "AtTimeOfName.DateOfBirth"),
            (new { citationNum = new string('9', 51) }, "CitationNum"),
            (new { violationFlags = new[] { "NotAFlag" } }, ""),
        })
        {
            var problem = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(fields)), HttpStatusCode.BadRequest);
            if (field.Length > 0)
                Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
        }

        // What the pickers offer: the agency's active choices and the jurisdiction's records. 422, nothing saved.
        var otherAgencysCourt = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.Court, "OC", "Other court");
        foreach (var fields in new object[]
        {
            new { courtId = otherAgencysCourt },
            new { locationId = Guid.NewGuid() },
            new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", sexId = Guid.NewGuid() } },
            new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor", primaryAddress = new { locationId = Guid.NewGuid(), address = "1 Main St" } } },
            new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor",
                primaryAddress = new { locationId = choices.Location, locationRecordNumber = choices.LocationNumber + 1, address = "1 Main St" } } },
            new { vehicle = new { plateNumber = "ABC123", plateStateId = Guid.NewGuid() } },
            new { offenseDetails = new { violationSourceTypeId = Guid.NewGuid() } },
            new { offenseDetails = new { speedBandId = Guid.NewGuid() } },
            new { offenseDetails = new { courtAppearanceLocationId = Guid.NewGuid() } },
            new { officerProfile = new { sourceNameId = Guid.NewGuid(), sourceNameRecordNumber = (long?)null, officerName = "Ofc. Diaz" } },
        })
            await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(fields)), HttpStatusCode.UnprocessableEntity);
        Assert.Null((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("courtId").GetString());

        // The real choices save.
        var officerName = await CreatePersonAsync(officer);
        var officerNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/names/{officerName}"))).GetProperty("recordNumber").GetInt64();
        var plateState = await host.AddPicklistItemAsync(agency, PicklistTypes.State, "TX", "Texas");
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(new
        {
            vehicle = new { plateNumber = "ABC123", plateStateId = plateState, make = "Ford" },
            officerProfile = new { sourceNameId = officerName, sourceNameRecordNumber = officerNumber, officerName = "Ofc. Diaz" },
        })));
        Assert.Equal(plateState, saved.GetProperty("vehicle").GetProperty("plateStateId").GetGuid());
        Assert.Equal(officerName, saved.GetProperty("officerProfile").GetProperty("sourceNameId").GetGuid());

        // A block left out is cleared, as on the page.
        var cleared = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum)));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("vehicle").ValueKind);
    }

    /// <summary>
    /// Usability item 7, "warn, don't block, on drafts": where the agency requires a court, a pending citation is saved
    /// without one (the issue check lists it), and only an issued citation's save needs one. Issuing needs a court
    /// whatever the setting (the legal minimum, held by the issue tests).
    /// </summary>
    [Fact]
    public async Task TheCourt_TheAgencyRequires_IsNotAskedForOnAPendingCitationsSave_OnlyAtIssueAndAfter()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var choices = await ChoicesAsync(officer, agency);
        var id = await CreateCitationAsync(officer);
        var citationNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString()!;
        Dictionary<string, object?> Save(Guid? courtId, object? extra = null)
        {
            var body = Complete(choices, citationNum, extra: extra);
            body["courtId"] = courtId;
            return body;
        }

        await host.SetPicklistRequiredAsync(agency, PicklistTypes.Court);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        // Pending: saved without the court, and the issue check lists it.
        var pending = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(null)));
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("courtId").ValueKind);
        var check = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/issue-check"));
        Assert.Contains(check.GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "Court");

        // Issuing asks for it.
        var refused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("citation.issue.incomplete", Problem.Code(refused));
        Assert.Contains(refused.GetProperty("problems").EnumerateArray(), p => p.GetProperty("code").GetString() == "Court");
        Assert.False((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("isIssued").GetBoolean());

        Assert.Equal(choices.Court, (await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(choices.Court)))).GetProperty("courtId").GetGuid());
        Assert.True((await JsonAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"))).GetProperty("isIssued").GetBoolean());

        // Issued: a correction can no longer clear the court.
        var missing = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Save(null, new { correctionReason = "Court cleared" })), HttpStatusCode.BadRequest);
        Assert.Equal("Court is required.", missing.GetProperty("errors").GetProperty("CourtId")[0].GetString());
        Assert.Equal(choices.Court, (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("courtId").GetGuid());
    }

    [Fact]
    public async Task TheTexasDetailsAndNotices_AreTexas_AndAnotherStatesAgencyNeverGetsThem()
    {
        var texas = Guid.NewGuid();
        using var texasOfficer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, texas));
        var texasCitation = await CreateCitationAsync(texasOfficer);
        var kept = await JsonAsync(await texasOfficer.SaveAsync($"/api/v1/citations/{texasCitation}", new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", texasDetails = new { docketNumber = "D-1", pageNumber = "4" },
        }));
        Assert.Equal("D-1", kept.GetProperty("texasDetails").GetProperty("docketNumber").GetString());
        var texasNotices = await JsonAsync(await texasOfficer.GetAsync("/api/v1/citations/print-notices"));
        Assert.False(string.IsNullOrWhiteSpace(texasNotices.GetProperty("fineAlternatives").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(texasNotices.GetProperty("firearmAdmonishment").GetString()));

        var oklahoma = Guid.NewGuid();
        await host.SetAgencySettingAsync(oklahoma, ConfigurationKeys.AgencyState, "OK");
        using var oklahomaOfficer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, oklahoma));
        var id = await CreateCitationAsync(oklahomaOfficer);
        var saved = await JsonAsync(await oklahomaOfficer.SaveAsync($"/api/v1/citations/{id}", new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", texasDetails = new { docketNumber = "D-2", pageNumber = "5" },
            offenseDetails = new { defendantDemandedEarlierHearing = true },
        }));
        Assert.Null(await host.StoredCitationDocketNumberAsync(id));
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("texasDetails").ValueKind);
        Assert.False(saved.GetProperty("offenseDetails").GetProperty("defendantDemandedEarlierHearing").GetBoolean());

        var notices = await JsonAsync(await oklahomaOfficer.GetAsync("/api/v1/citations/print-notices"));
        Assert.Equal(JsonValueKind.Null, notices.GetProperty("fineAlternatives").ValueKind);
        Assert.Equal(JsonValueKind.Null, notices.GetProperty("firearmAdmonishment").ValueKind);
    }

    [Fact]
    public async Task TheChargesAndTheirStatute_AreRead_AndAChargeNotForCitationsIsRefused()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCitationAsync(officer);
        object Save(params Guid[] chargeIdsToAdd) => new { description = "Speeding", issueDate = "2026-11-20T14:30:00", chargeIdsToAdd };

        Assert.Equal(HttpStatusCode.NoContent, (await officer.GetAsync($"/api/v1/citations/{id}/charge-statute")).StatusCode);

        var notForCitations = await host.AddChargeAsync(agency);
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(notForCitations)), HttpStatusCode.UnprocessableEntity);

        var speeding = await host.AddCitationChargeAsync(agency, "TRC", "545.351", "Speeding");
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(speeding)));
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/charges"))).EnumerateArray(),
            c => c.GetProperty("chargeId").GetGuid() == speeding);
        var statute = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/charge-statute"));
        Assert.Contains("545.351", statute.GetProperty("text").GetString());

        // A new link is to a charge in effect on the citation's date, as on an arrest; one already linked stays linked.
        var ended = await host.AddCitationChargeAsync(agency, "TRC", "545.352", "Ended before the citation");
        await host.SetChargeEffectivePeriodAsync(ended, new DateOnly(2020, 1, 1), new DateOnly(2026, 11, 1));
        var notInEffect = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(ended)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("charge.not-in-effect", Problem.Code(notInEffect));
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/charges"))).EnumerateArray());
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-10-20T14:30:00", chargeIdsToAdd = new[] { ended } }));
        Assert.Equal(2, (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/charges"))).GetArrayLength());
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(ended)));
    }

    [Fact]
    public async Task AnotherUsersLock_StopsTheSave_TheIssue_AndTheDelete()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateCitationAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);

        var save = await Problem.ReadAsync(await supervisor.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Changed", issueDate = "2026-11-20T14:30:00" }), HttpStatusCode.Conflict);
        Assert.Equal(holderAccount.UserId, save.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(save.GetProperty("canTakeOver").GetBoolean());

        foreach (var refused in new[]
        {
            await supervisor.PostAsync($"/api/v1/citations/{id}/issue"),
            await supervisor.DeleteAsync($"/api/v1/citations/{id}"),
        })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            Assert.StartsWith("record.lock", Problem.Code(problem));
            Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        }
        Assert.Equal("Speeding", (await JsonAsync(await holder.GetAsync($"/api/v1/citations/{id}"))).GetProperty("description").GetString());

        // A takeover, with the reason; the former holder's next save is told who and why.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/citations/{id}/lock/take-over",
            new { reason = "Officer off shift" })).StatusCode);
        var lost = await Problem.ReadAsync(await holder.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Mine", issueDate = "2026-11-20T14:30:00" }), HttpStatusCode.Conflict);
        Assert.Equal("Officer off shift", lost.GetProperty("takenOver").GetProperty("reason").GetString());

        // The new holder deletes it.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/citations/{id}")).StatusCode);
    }

    [Fact]
    public async Task AStaleSave_IsRefused_AndOnlyAChangeMovesTheVersion()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateCitationAsync(officer);
        var read = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"));
        var version = read.GetProperty("version").GetGuid();
        Assert.NotEqual(Guid.Empty, version);
        var citationNum = read.GetProperty("citationNum").GetString();

        // Lock steps are not changes.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock/renew")).StatusCode);
        Assert.Equal(version, (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("version").GetGuid());

        // The officer the create filled in from the account (post-MVP item 1, PR 2): a save replaces it, so it goes back as read.
        var officerProfile = read.GetProperty("officerProfile");
        object Save(Guid? expectedVersion, object? vehicle = null) => new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", citationNum, expectedVersion, vehicle, officerProfile,
        };

        // A save that changes nothing keeps the version; one that changes only the vehicle moves it.
        Assert.Equal(version, (await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(version)))).GetProperty("version").GetGuid());
        var moved = (await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(version, new { plateNumber = "ABC123" }))))
            .GetProperty("version").GetGuid();
        Assert.NotEqual(version, moved);
        Assert.Equal(moved, (await JsonAsync(await officer.GetAsync("/api/v1/citations?pageSize=200"))).GetProperty("items").EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == id).GetProperty("version").GetGuid());

        // Each thing the save keeps beside the citation moves it too: a flag, an incident link.
        var withFlag = (await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", citationNum, expectedVersion = moved,
            vehicle = new { plateNumber = "ABC123" }, violationFlags = new[] { "NoSignal" },
        }))).GetProperty("version").GetGuid();
        Assert.NotEqual(moved, withFlag);
        var incidentId = await CreateIncidentAsync(officer);
        var withLink = (await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", citationNum, expectedVersion = withFlag,
            vehicle = new { plateNumber = "ABC123" }, incidentIdsToAdd = new[] { incidentId },
        }))).GetProperty("version").GetGuid();
        Assert.NotEqual(withFlag, withLink);

        // The old version again is stale: refused, nothing changed.
        var stale = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Save(version)), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));
        Assert.Equal("ABC123", (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("vehicle").GetProperty("plateNumber").GetString());

        // Without a version the save is refused (1.25 cleanup B), naming the field.
        var missing = await Problem.ReadAsync(await officer.PutAsync($"/api/v1/citations/{id}", Save(null)), HttpStatusCode.BadRequest);
        Assert.True(missing.GetProperty("errors").TryGetProperty("ExpectedVersion", out _));
    }

    [Fact]
    public async Task ADeletedCitation_IsGoneFromEveryRouteButRestore()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateCitationAsync(supervisor);
        var recordNumber = (await JsonAsync(await supervisor.GetAsync($"/api/v1/citations/{id}"))).GetProperty("recordNumber").GetInt64();

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/citations/{id}")).StatusCode);
        foreach (var route in new[]
        {
            $"/api/v1/citations/{id}", $"/api/v1/citations/{id}/charges", $"/api/v1/citations/{id}/incidents",
            $"/api/v1/citations/{id}/narratives", $"/api/v1/citations/{id}/issue-check", $"/api/v1/citations/{id}/charge-statute",
        })
            Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.PostAsync($"/api/v1/citations/{id}/issue")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync($"/api/v1/citations/by-number/{recordNumber}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.SaveAsync($"/api/v1/citations/{id}",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00" })).StatusCode);
        Assert.Equal("citation.narrative.deleted", Problem.Code(await Problem.ReadAsync(await supervisor.PostAsync(
            $"/api/v1/citations/{id}/narratives", new { title = "Late", content = "After the delete." }), HttpStatusCode.UnprocessableEntity)));

        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/citations/{id}/restore"));
        Assert.Equal(id, restored.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ACitationsNarratives_AreAddedAndListed()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateCitationAsync(officer);

        var created = await officer.PostAsync($"/api/v1/citations/{id}/narratives", new { title = "Stop", content = "Clocked at 45 in a 30." });
        var narrative = await JsonAsync(created, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/narratives/{narrative.GetProperty("id").GetGuid()}", created.Headers.Location?.OriginalString);
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/narratives"))).EnumerateArray());
    }

    [Fact]
    public async Task AnotherAgencysCitation_IsNotFound_WithNothingOfItInTheAnswer()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var id = await CreateCitationAsync(officer);
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("recordNumber").GetInt64();
        var save = new { description = "x", issueDate = "2026-11-20T14:30:00" };

        foreach (var response in new[]
        {
            await otherAgency.GetAsync($"/api/v1/citations/{id}"),
            await otherAgency.GetAsync($"/api/v1/citations/by-number/{recordNumber}"),
            await otherAgency.GetAsync($"/api/v1/citations/{id}/charges"),
            await otherAgency.GetAsync($"/api/v1/citations/{id}/incidents"),
            await otherAgency.GetAsync($"/api/v1/citations/{id}/narratives"),
            await otherAgency.GetAsync($"/api/v1/citations/{id}/issue-check"),
            await otherAgency.GetAsync($"/api/v1/citations/{id}/charge-statute"),
            await otherAgency.SaveAsync($"/api/v1/citations/{id}", save),
            await otherAgency.PostAsync($"/api/v1/citations/{id}/lock"),
            await otherAgency.PostAsync($"/api/v1/citations/{id}/lock/renew"),
            await otherAgency.DeleteAsync($"/api/v1/citations/{id}/lock"),
            await otherAgency.PostAsync($"/api/v1/citations/{id}/lock/take-over", new { reason = "Records review" }),
            await otherAgency.PostAsync($"/api/v1/citations/{id}/issue"),
            await otherAgency.DeleteAsync($"/api/v1/citations/{id}"),
            await otherAgency.PostAsync($"/api/v1/citations/{id}/restore"),
            await otherAgency.PostAsync($"/api/v1/citations/{id}/narratives", new { title = "x", content = "y" }),
        })
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {(int)response.StatusCode}: {text}");
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(recordNumber.ToString(), Problem.WithoutTrace(text));
        }

        Assert.DoesNotContain(id.ToString(), await (await otherAgency.GetAsync("/api/v1/citations?pageSize=200")).Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);

        // Another agency's incident is not linked, by id or by record number, and its citations are not listed.
        var theirIncident = await CreateIncidentAsync(otherAgency);
        var theirNumber = (await JsonAsync(await otherAgency.GetAsync($"/api/v1/incidents/{theirIncident}"))).GetProperty("recordNumber").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/incidents/{theirIncident}/citations")).StatusCode);
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            new { description = "x", issueDate = "2026-11-20T14:30:00", incidentIdsToAdd = new[] { theirIncident } }), HttpStatusCode.UnprocessableEntity);
        var linkedByNumber = await CreateCitationAsync(officer, incidentRecordNumbers: [theirNumber]);
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{linkedByNumber}/incidents"))).EnumerateArray());
    }

    [Fact]
    public async Task ARoleWithoutTheCitationPermissions_IsRefused()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not (Permissions.CitationWrite or Permissions.CitationRead)).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await limited.PostAsync("/api/v1/citations",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00" }), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await limited.GetAsync("/api/v1/citations"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await limited.GetAsync("/api/v1/citations/print-notices"), HttpStatusCode.Forbidden)));

        // An officer may not delete a citation by default (Admin and Supervisor may).
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateCitationAsync(officer);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.DeleteAsync($"/api/v1/citations/{id}"), HttpStatusCode.Forbidden)));
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/citations/{id}")).StatusCode);
    }

    [Fact]
    public async Task TheList_FiltersByDateIssuedAndCorrection_AndRefusesAnUnknownSort()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var choices = await ChoicesAsync(officer, agency);
        var marker = $"List{Guid.NewGuid():N}"[..20];
        async Task<Guid> CreateAsync(string issueDate) => (await JsonAsync(await officer.PostAsync("/api/v1/citations",
            new { description = marker, issueDate }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var early = await CreateAsync("2026-10-02T09:00:00");
        var late = await CreateAsync("2026-11-20T14:30:00");

        // Issued complete, then the defendant's address removed: issued, and needs correction.
        var lateNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{late}"))).GetProperty("citationNum").GetString()!;
        var complete = Complete(choices, lateNum, extra: new { description = marker });
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{late}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{late}", complete));
        await JsonAsync(await officer.PostAsync($"/api/v1/citations/{late}/issue"));
        complete["atTimeOfName"] = new { nameType = "Person", lastOrBusinessName = "Okafor", firstName = "Ada" };
        complete["correctionReason"] = "Address withdrawn";
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{late}", complete));

        // Typed search text travels in the body of a POST, never in a URL.
        async Task<List<Guid>> SearchAsync(object filters)
        {
            var body = JsonSerializer.SerializeToElement(filters, ApiClient.Json).EnumerateObject()
                .ToDictionary(p => p.Name, p => (object?)p.Value);
            body["descriptionContains"] = marker;
            return (await JsonAsync(await officer.PostAsync("/api/v1/citations/search", body)))
                .GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
        }

        Assert.Equal([early], await SearchAsync(new { issuedTo = "2026-10-31" }));
        Assert.Equal([late], await SearchAsync(new { issuedFrom = "2026-11-01" }));
        Assert.Equal([late], await SearchAsync(new { needsCorrection = true }));
        Assert.Equal([early, late], await SearchAsync(new { sort = "issuedate", descending = false }));
        Assert.Equal([late, early], await SearchAsync(new { sort = "issuedate", descending = true }));
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations/search", new { sort = "shoe-size" }), HttpStatusCode.BadRequest);

        // The GET list takes only the filters that carry no typed text; the description is not one of them.
        var listed = (await JsonAsync(await officer.GetAsync("/api/v1/citations?issuedTo=2026-10-31&pageSize=200")))
            .GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(early, listed);
        Assert.DoesNotContain(late, listed);
        await Problem.ReadAsync(await officer.GetAsync("/api/v1/citations?sort=shoe-size"), HttpStatusCode.BadRequest);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await officer.SendAsync(HttpMethod.Post, "/api/v1/citations/search",
            new { descriptionContains = marker }, withToken: false), HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task ASnapshotCopiedFromTheName_KeepsTheNamesValues_AndARecordNumberTravelsWithItsRecord()
    {
        // Names are shared by the jurisdiction's agencies; picklist items are each agency's. The page's "Copy current
        // Name" fills the snapshot with the name's own values, which the save keeps, as it does when it copies them.
        var theirSex = await host.AddPicklistItemAsync(ApiTestHost.AgencyB, PicklistTypes.Sex, $"X{Guid.NewGuid():N}"[..6], "Their sex value");
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var named = await JsonAsync(await otherAgency.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = $"Shared{Guid.NewGuid():N}", firstName = "Ira", sexId = theirSex,
        }), HttpStatusCode.Created);
        var nameId = named.GetProperty("name").GetProperty("id").GetGuid();

        var agency = Guid.NewGuid();

        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var choices = await ChoicesAsync(officer, agency);
        var id = await CreateCitationAsync(officer);
        var citationNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString()!;

        var copied = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum, nameId, new
        {
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Shared", firstName = "Ira", sexId = theirSex },
        })));
        Assert.Equal(theirSex, copied.GetProperty("atTimeOfName").GetProperty("sexId").GetGuid());

        // On another citation, without the name, that value is not one this agency offers.
        var other = await CreateCitationAsync(officer);
        var otherNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{other}"))).GetProperty("citationNum").GetString()!;
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{other}", Complete(choices, otherNum, extra: new
        {
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Shared", sexId = theirSex },
        })), HttpStatusCode.UnprocessableEntity);

        // A record number goes with its record: the same location with another number, or a number with no record, is refused.
        foreach (var fields in new object[]
        {
            new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor",
                primaryAddress = new { locationId = choices.Location, locationRecordNumber = choices.LocationNumber + 1, address = "1 Main St" } } },
            new { atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Okafor",
                primaryAddress = new { locationId = (Guid?)null, locationRecordNumber = choices.LocationNumber, address = "1 Main St" } } },
            new { officerProfile = new { sourceNameId = (Guid?)null, sourceNameRecordNumber = 12345L, officerName = "Ofc. Diaz" } },
        })
            await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum, extra: fields)),
                HttpStatusCode.UnprocessableEntity);

        // Violation flags travel by name only: a number is refused, not read as whichever flag holds it today.
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { violationFlags = new[] { 0 } })), HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task ALink_NeedsTheLinkedRecordsReadPermission_AndAChargeOfTheAgencysOwnCatalogue()
    {
        // Roadmap 1.3: a write that links another record needs that record's read permission. The page's name and
        // location pickers ask for it; the API takes an id, so the save checks it.
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not (Permissions.NameRead or Permissions.LocationRead)).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(colleague);
        var locationId = await CreateLocationAsync(colleague);
        var id = await CreateCitationAsync(limited);
        object Save(object fields) => JsonSerializer.SerializeToElement(fields, ApiClient.Json);

        foreach (var fields in new object[]
        {
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", defendantNameId = nameId },
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", locationId },
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00",
                officerProfile = new { sourceNameId = nameId, sourceNameRecordNumber = (long?)null, officerName = "Ofc. Diaz" } },
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", offenseDetails = new { courtAppearanceLocationId = locationId } },
        })
        {
            var refused = await Problem.ReadAsync(await limited.SaveAsync($"/api/v1/citations/{id}", Save(fields)), HttpStatusCode.UnprocessableEntity);
            Assert.DoesNotContain("Okafor", refused.GetRawText());
        }
        var stored = await JsonAsync(await limited.GetAsync($"/api/v1/citations/{id}"));
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("defendantNameId").ValueKind);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("atTimeOfName").ValueKind);

        // A role that may read names but not locations may still copy a name's own address with it, as the save copies it
        // when no snapshot is sent.
        var namesOnly = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(namesOnly, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.LocationRead).ToArray());
        using var namesReader = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, namesOnly));
        var homeNumber = (await JsonAsync(await colleague.GetAsync($"/api/v1/locations/{locationId}"))).GetProperty("recordNumber").GetInt64();
        var housedId = await CreatePersonAsync(colleague, $"Housed{Guid.NewGuid():N}");
        await host.SetNamePrimaryLocationAsync(housedId, locationId);
        var own = await CreateCitationAsync(namesReader);
        var copied = await JsonAsync(await namesReader.SaveAsync($"/api/v1/citations/{own}", Save(new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", defendantNameId = housedId,
            atTimeOfName = new { nameType = "Person", lastOrBusinessName = "Housed", primaryAddress = new { locationId, locationRecordNumber = homeNumber, address = "Home" } },
        })));
        Assert.Equal(locationId, copied.GetProperty("atTimeOfName").GetProperty("primaryAddress").GetProperty("locationId").GetGuid());
        await Problem.ReadAsync(await namesReader.SaveAsync($"/api/v1/citations/{own}", Save(new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", defendantNameId = housedId, locationId,
        })), HttpStatusCode.UnprocessableEntity);

        // Another agency's charge is not offered by the page's charge search, so it is not linked.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var citation = await CreateCitationAsync(officer);
        var theirCharge = await host.AddCitationChargeAsync(ApiTestHost.AgencyB, "TRC", "545.351", "Their speeding");
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{citation}",
            new { description = "Speeding", issueDate = "2026-11-20T14:30:00", chargeIdsToAdd = new[] { theirCharge } }), HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{citation}/charges"))).EnumerateArray());
    }

    [Fact]
    public async Task TheLinkedIncidents_AreWithheld_FromARoleThatCannotReadIncidents()
    {
        // Roadmap 1.3: an empty list would say the citation is linked to no incident. It is refused instead (#284).
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateCitationAsync(limited);

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await limited.GetAsync($"/api/v1/citations/{id}/incidents"), HttpStatusCode.Forbidden)));
        Assert.Equal(HttpStatusCode.OK, (await limited.GetAsync($"/api/v1/citations/{id}")).StatusCode);
    }

    [Fact]
    public async Task CorrectingAnIssuedCitation_NeedsAReasonByDefault_AndEachCorrectionIsListedWithWhoAndWhy()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(officerAccount);
        var choices = await ChoicesAsync(officer, agency);
        var id = await CreateCitationAsync(officer);
        var citationNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString()!;
        Assert.True((await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"))).GetProperty("citationCorrectionReasonRequired").GetBoolean());

        // Not yet issued: edited, not corrected, so no reason is asked for and none is listed.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum)));
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/corrections"))).EnumerateArray());
        await JsonAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"));

        // Issued: a change without a reason is refused on the field, and nothing is saved.
        var refused = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { description = "Speeding, 50 in a 30", correctionReason = "   " })), HttpStatusCode.BadRequest);
        Assert.Equal("Say why you are correcting this issued citation.", refused.GetProperty("errors").GetProperty("CorrectionReason")[0].GetString());
        Assert.Equal("Speeding, 45 in a 30", (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { correctionReason = new string('r', 501) }))).StatusCode);

        // With one, it is saved and kept in the history, as typed and trimmed.
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { description = "Speeding, 50 in a 30", correctionReason = "  Speed misread  " })));
        var first = Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/corrections"))).EnumerateArray());
        Assert.Equal("Speed misread", first.GetProperty("reason").GetString());
        Assert.Equal(officerAccount.UserId, first.GetProperty("userId").GetGuid());
        Assert.Equal(officerAccount.DisplayName, first.GetProperty("userName").GetString());

        // A save that changes nothing is no correction, reason or not.
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { description = "Speeding, 50 in a 30", correctionReason = "Again" })));
        Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/corrections"))).EnumerateArray());

        // The agency may let a correction go without a reason: it is still listed, newest first, with who and when.
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.CitationCorrectionReason, CitationCorrectionReasonModes.Optional);
        Assert.False((await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"))).GetProperty("citationCorrectionReasonRequired").GetBoolean());
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { description = "Speeding, 55 in a 30" })));
        var corrections = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/corrections"))).EnumerateArray().ToList();
        Assert.Equal(2, corrections.Count);
        Assert.Equal(JsonValueKind.Null, corrections[0].GetProperty("reason").ValueKind);
        Assert.Equal("Speed misread", corrections[1].GetProperty("reason").GetString());

        // Another agency's citation, and one that does not exist, are not found, history and all.
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/citations/{id}/corrections")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/citations/{Guid.NewGuid()}/corrections")).StatusCode);
    }

    [Fact]
    public async Task OnceIssued_TheFormerHolderIsToldWhoTookTheLock_AndTheNumberCannotBeBlanked()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var choices = await ChoicesAsync(officer, agency);
        var id = await CreateCitationAsync(officer);
        var citationNum = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", Complete(choices, citationNum)));
        await JsonAsync(await officer.PostAsync($"/api/v1/citations/{id}/issue"));

        // Taken over with a reason: the former holder's next save of the issued citation says who took it and why (#127).
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/citations/{id}/lock/take-over",
            new { reason = "Court date correction" })).StatusCode);
        var lost = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}",
            Complete(choices, citationNum, extra: new { correctionReason = "Court date" })), HttpStatusCode.Conflict);
        Assert.StartsWith("record.lock", Problem.Code(lost));
        Assert.Equal("Court date correction", lost.GetProperty("takenOver").GetProperty("reason").GetString());

        // The number identifies the charging document the defendant holds: a save that leaves it out is refused.
        var complete = Complete(choices, citationNum, extra: new { correctionReason = "Court date" });
        complete.Remove("citationNum");
        var blank = await Problem.ReadAsync(await supervisor.SaveAsync($"/api/v1/citations/{id}", complete), HttpStatusCode.BadRequest);
        Assert.Equal("An issued citation keeps its citation number.", blank.GetProperty("errors").GetProperty("CitationNum")[0].GetString());
        Assert.Equal(citationNum, (await JsonAsync(await supervisor.GetAsync($"/api/v1/citations/{id}"))).GetProperty("citationNum").GetString());

        // Only a draft that was not issued is deleted (the owner's rule, as for incidents), whoever holds the lock.
        Assert.Equal("citation.delete.not-draft", Problem.Code(await Problem.ReadAsync(
            await supervisor.DeleteAsync($"/api/v1/citations/{id}"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync($"/api/v1/citations/{id}")).StatusCode);

        // One deleted before the rule can still be brought back.
        await host.SoftDeleteCitationRowAsync(id);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync($"/api/v1/citations/{id}")).StatusCode);
        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/citations/{id}/restore"));
        Assert.True(restored.GetProperty("isIssued").GetBoolean());
    }

    [Fact]
    public async Task ACitation_IsNotLinkedToOrUnlinkedFromAVoidedOrArchivedIncident()
    {
        // The conductor's ruling (1.25 PR 8's IncidentLinkRules), on the citation's paths as on the arrest's. An agency
        // of its own, so its citation numbers count only this test's citations; it opens reports without review.
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        async Task<Guid> OpenedAsync()
        {
            var id = await CreateCompleteIncidentAsync(officer);
            await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"));
            return id;
        }
        var linkedThenVoided = await OpenedAsync();
        var voided = await OpenedAsync();
        var archived = await OpenedAsync();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{voided}/void", new { reason = "Duplicate report" }));
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{archived}/close"));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{archived}/archive"));
        var numbers = new Dictionary<Guid, long>();
        foreach (var incident in new[] { linkedThenVoided, voided, archived })
            numbers[incident] = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incident}"))).GetProperty("recordNumber").GetInt64();
        void Names(JsonElement problem, string code, Guid incidentId)
        {
            Assert.Equal(code, Problem.Code(problem));
            Assert.Equal(incidentId, problem.GetProperty("incidentId").GetGuid());
            Assert.Equal(numbers[incidentId], problem.GetProperty("incidentRecordNumber").GetInt64());
        }

        var id = await CreateCitationAsync(officer, incidentRecordNumbers: [numbers[linkedThenVoided]]);
        var first = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}"));
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{linkedThenVoided}/void", new { reason = "Opened for the wrong call" }));

        // The save: no link added to a voided or archived incident, and the one to the now-voided incident not removed.
        var save = new { description = "Speeding", issueDate = "2026-11-20T14:30:00" };
        async Task RefusedAsync(object extra, string code, Guid incidentId)
        {
            var body = JsonSerializer.SerializeToElement(save, ApiClient.Json).EnumerateObject()
                .Concat(JsonSerializer.SerializeToElement(extra, ApiClient.Json).EnumerateObject())
                .ToDictionary(p => p.Name, p => (object)p.Value);
            Names(await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/citations/{id}", body), HttpStatusCode.UnprocessableEntity), code, incidentId);
        }
        await RefusedAsync(new { incidentIdsToAdd = new[] { voided } }, "incident.link.voided", voided);
        await RefusedAsync(new { incidentIdsToAdd = new[] { archived } }, "incident.link.archived", archived);
        await RefusedAsync(new { incidentIdsToRemove = new[] { linkedThenVoided } }, "incident.link.voided", linkedThenVoided);

        // The link it already has stays, and the rest of the citation saves.
        var saved = await JsonAsync(await officer.SaveAsync($"/api/v1/citations/{id}", new { description = "Speeding, corrected", issueDate = "2026-11-20T14:30:00" }));
        Assert.Equal("Speeding, corrected", saved.GetProperty("description").GetString());
        Assert.Equal(linkedThenVoided, Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/citations/{id}/incidents"))).EnumerateArray())
            .GetProperty("incidentId").GetGuid());

        // On create, by record number, refused before the citation number is taken: the next citation has the number
        // after this test's first.
        foreach (var (incident, code) in new[] { (voided, "incident.link.voided"), (archived, "incident.link.archived") })
            Names(await Problem.ReadAsync(await officer.PostAsync("/api/v1/citations", new
            {
                description = "Speeding", issueDate = "2026-11-20T14:30:00", incidentRecordNumbers = new[] { numbers[incident] },
            }), HttpStatusCode.UnprocessableEntity), code, incident);
        var next = await JsonAsync(await officer.GetAsync($"/api/v1/citations/{await CreateCitationAsync(officer)}"));
        Assert.Equal(Sequence(first) + 1, Sequence(next));

        static int Sequence(JsonElement citation) =>
            int.Parse(System.Text.RegularExpressions.Regex.Match(citation.GetProperty("citationNum").GetString()!, @"(\d+)$").Value);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheCitationRoutes_TheTimeOnTheClock_AndTheFlagsByName()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");

        foreach (var path in new[]
        {
            "/api/v1/citations", "/api/v1/citations/search", "/api/v1/citations/{id}", "/api/v1/citations/by-number/{recordNumber}", "/api/v1/citations/{id}/restore",
            "/api/v1/citations/{id}/issue", "/api/v1/citations/{id}/issue-check", "/api/v1/citations/{id}/charge-statute",
            "/api/v1/citations/print-notices", "/api/v1/citations/{id}/lock", "/api/v1/citations/{id}/lock/renew",
            "/api/v1/citations/{id}/lock/take-over", "/api/v1/citations/{id}/charges", "/api/v1/citations/{id}/incidents",
            "/api/v1/citations/{id}/narratives", "/api/v1/incidents/{id}/citations",
        })
            Assert.True(paths.TryGetProperty(path, out _), path);

        var schemas = document.GetProperty("components").GetProperty("schemas");
        foreach (var (schema, property) in new[]
        {
            ("CreateCitationRequest", "issueDate"), ("UpdateCitationRequest", "issueDate"),
            ("CitationOffenseDetailsRequest", "courtAppearanceDateTime"), ("CitationDto", "issueDate"),
        })
        {
            var field = schemas.GetProperty(schema).GetProperty("properties").GetProperty(property);
            Assert.False(field.TryGetProperty("format", out _), $"{schema}.{property}: {field.GetRawText()}");
            Assert.True(field.TryGetProperty("pattern", out _), $"{schema}.{property}: {field.GetRawText()}");
        }

        Assert.Contains(schemas.GetProperty("ViolationFlagKey").GetProperty("enum").EnumerateArray(),
            value => value.GetString() == "UnreasonableForConditions");
    }
}
