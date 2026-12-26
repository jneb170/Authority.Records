using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Authority.Records.Testing;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The Master Name Index through the HTTP API (roadmap 1.25), end to end over the real host: create, lock, edit, read
/// back, release and list; the duplicate check's 409; and the refusals the Names pages get from the same requests.
/// </summary>
public sealed class NameApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Officer_CreatesLocksEditsReadsBackReleasesAndLists()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Okafor");

        var created = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ada", dateOfBirth = "1988-04-12", heightInches = 66 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(body.GetProperty("linkedToExisting").GetBoolean());
        Assert.Empty(body.GetProperty("detailsProposed").EnumerateArray());
        var name = body.GetProperty("name");
        var id = name.GetProperty("id").GetGuid();
        Assert.Equal(body.GetProperty("recordNumber").GetInt64(), name.GetProperty("recordNumber").GetInt64());
        Assert.Equal($"/api/v1/names/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal(last, name.GetProperty("lastOrBusinessName").GetString());
        Assert.Equal(new DateTime(1988, 4, 12), name.GetProperty("dateOfBirth").GetDateTime());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/names/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/names/{id}/lock/renew")).StatusCode);

        var saved = await client.SaveAsync($"/api/v1/names/{id}", new
        {
            nameType = "Person",
            lastOrBusinessName = last,
            firstName = "Adaeze",
            middleName = "N",
            dateOfBirth = "1988-04-12T00:00:00", // the shape a read returns, sent back unchanged
            heightInches = 67,
            primaryPhone = "972-555-0142",
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var readResponse = await client.GetAsync($"/api/v1/names/{id}");
        Assert.True(readResponse.Headers.CacheControl?.NoStore, "Record responses must not be cached.");
        var read = await readResponse.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Adaeze", read.GetProperty("firstName").GetString());
        Assert.Equal("N", read.GetProperty("middleName").GetString());
        Assert.Equal(67, read.GetProperty("heightInches").GetInt32());
        Assert.Equal(new DateTime(1988, 4, 12), read.GetProperty("dateOfBirth").GetDateTime());
        Assert.True(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(officer.UserId, read.GetProperty("lockedByUserId").GetGuid());
        Assert.Equal(officer.UserId, read.GetProperty("modifiedBy").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/names/{id}/lock")).StatusCode);
        var released = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.False(released.GetProperty("isLocked").GetBoolean());

        // Listed and filtered by the query the Names list uses.
        var page = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}&dateOfBirthFrom=1988-04-12&dateOfBirthTo=1988-04-12"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(id, Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var none = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}&dateOfBirthFrom=1988-04-13"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(0, none.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task DateOfBirth_IsTheCalendarDateSent_WhateverZoneFollowsIt()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var created = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = Unique("Zone"), firstName = "Kai", dateOfBirth = "1990-05-01T00:00:00+05:00" });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var name = (await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("name");
        Assert.Equal(new DateTime(1990, 5, 1), name.GetProperty("dateOfBirth").GetDateTime());

        foreach (var bad in new[] { "May 1st", "1990-05-01Tlater" })
        {
            var notADate = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = Unique("Zone"), dateOfBirth = bad });
            Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(notADate, HttpStatusCode.BadRequest)));
        }
    }

    [Fact]
    public async Task Create_ThatMatchesAnExistingPerson_Is409WithTheCandidates_ThenCreatesOnceReviewed()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Delacroix");
        var existing = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Marie", dateOfBirth = "1979-09-30" });

        var person = new { nameType = "Person", lastOrBusinessName = last, firstName = "Marie", dateOfBirth = "1979-09-30" };
        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/names", person), HttpStatusCode.Conflict);

        Assert.Equal("name.possible-duplicate", Problem.Code(problem));
        Assert.False(problem.GetProperty("blocked").GetBoolean());
        var match = Assert.Single(problem.GetProperty("matches").EnumerateArray());
        Assert.Equal(existing, match.GetProperty("candidate").GetProperty("nameId").GetGuid());
        Assert.NotEmpty(match.GetProperty("candidate").GetProperty("evidence").EnumerateArray());
        Assert.Contains("may be the same person", problem.GetProperty("detail").GetString());

        // The same request with the candidate reviewed creates the name (a strong match needs no reason by default).
        var reviewed = await client.PostAsync("/api/v1/names", new
        {
            person.nameType, person.lastOrBusinessName, person.firstName, person.dateOfBirth,
            reviewedMatchNameIds = new[] { existing },
        });
        Assert.Equal(HttpStatusCode.Created, reviewed.StatusCode);
        var page = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task DuplicateProblem_NeverEchoesTheSsn_AndAsksForAReason()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        const string ssn = "412-55-7391";
        var existing = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Varga"), firstName = "Lena", socialSecurityNumber = ssn });

        var response = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = Unique("Other"), firstName = "Tom", socialSecurityNumber = ssn });

        var problem = await Problem.ReadAsync(response, HttpStatusCode.Conflict);
        Assert.Equal("name.possible-duplicate", Problem.Code(problem));
        Assert.True(problem.GetProperty("reasonRequired").GetBoolean());
        Assert.Contains(problem.GetProperty("matches").EnumerateArray(), m => m.GetProperty("candidate").GetProperty("nameId").GetGuid() == existing);
        var text = problem.GetRawText();
        Assert.DoesNotContain("412-55-7391", text);
        Assert.DoesNotContain("412557391", text);
    }

    [Fact]
    public async Task Ssn_IsMaskedInEveryResponse_AndTheMaskSentBackKeepsTheStoredNumber()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Masked");
        const string ssn = "512-44-7391";

        var created = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ivy", socialSecurityNumber = ssn });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain("512-44-7391", createdText);
        var id = JsonDocument.Parse(createdText).RootElement.GetProperty("name").GetProperty("id").GetGuid();

        var read = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("***-**-7391", read.GetProperty("socialSecurityNumber").GetString());
        var listed = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}")).Content.ReadAsStringAsync();
        Assert.Contains("***-**-7391", listed);
        Assert.DoesNotContain("512-44-7391", listed);

        // The masked value sent back keeps the number; a mask that is not this name's is refused as not an SSN.
        var saved = await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ivy", socialSecurityNumber = "***-**-7391" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedText = await saved.Content.ReadAsStringAsync();
        Assert.Contains("***-**-7391", savedText);
        Assert.DoesNotContain("512-44-7391", savedText);
        var wrongMask = await Problem.ReadAsync(
            await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ivy", socialSecurityNumber = "***-**-0000" }),
            HttpStatusCode.BadRequest);
        Assert.True(wrongMask.GetProperty("errors").TryGetProperty("SocialSecurityNumber", out _), wrongMask.GetRawText());

        // The stored number is still the one created: the same SSN on a new name still finds it.
        var matches = await client.PostAsync("/api/v1/names/matches", new { nameType = "Person", lastOrBusinessName = Unique("Other"), firstName = "Ann", socialSecurityNumber = ssn });
        Assert.Contains((await matches.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray(), m => m.GetProperty("nameId").GetGuid() == id);
    }

    [Fact]
    public async Task Save_WithAnAddressThatIsNotALocationInTheJurisdiction_IsAFieldError()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var outsider = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        using var client = await host.SignedInAsync(officer);
        using var outside = await host.SignedInAsync(outsider);
        var theirLocation = await CreateLocationAsync(outside, "Elsewhere St");
        var last = Unique("Address");
        var id = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Rae" });

        foreach (var (field, body) in new (string, object)[]
                 {
                     ("PrimaryLocationId", new { nameType = "Person", lastOrBusinessName = last, firstName = "Rae", primaryLocationId = Guid.NewGuid() }),
                     ("SecondaryLocationId", new { nameType = "Person", lastOrBusinessName = last, firstName = "Rae", secondaryLocationId = theirLocation }),
                 })
        {
            var problem = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{id}", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
        }

        var unchanged = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("primaryLocationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, unchanged.GetProperty("secondaryLocationId").ValueKind);
    }

    [Fact]
    public async Task Save_KeepsAnAddressTheNameAlreadyHas_EvenIfItWasDeletedSince()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var home = await CreateLocationAsync(client, Unique("Home St"));
        var work = await CreateLocationAsync(client, Unique("Work St"));
        var last = Unique("Kept");
        var id = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Bo" });
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Bo", primaryLocationId = home, secondaryLocationId = work })).StatusCode);
        await host.SoftDeleteLocationAsync(home);

        // Swapped, and with the deleted one still held: neither is newly chosen, so the save goes through.
        var saved = await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Bo", primaryLocationId = work, secondaryLocationId = home });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var read = await saved.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(work, read.GetProperty("primaryLocationId").GetGuid());
        Assert.Equal(home, read.GetProperty("secondaryLocationId").GetGuid());

        // A deleted location cannot be newly chosen.
        var other = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Other"), firstName = "Cy" });
        var refused = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{other}", new { nameType = "Person", lastOrBusinessName = "Other", firstName = "Cy", primaryLocationId = home }), HttpStatusCode.BadRequest);
        Assert.True(refused.GetProperty("errors").TryGetProperty("PrimaryLocationId", out _), refused.GetRawText());
    }

    [Fact]
    public async Task Save_ThatMakesTheNameMatchAnother_Is409_ThenSavesOnceReviewed()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Okonkwo");
        var existing = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Chidi", dateOfBirth = "1985-06-07" });
        var id = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Placeholder"), firstName = "Chidi" });
        var edit = new { nameType = "Person", lastOrBusinessName = last, firstName = "Chidi", dateOfBirth = "1985-06-07" };

        var problem = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{id}", edit), HttpStatusCode.Conflict);

        Assert.Equal("name.possible-duplicate", Problem.Code(problem));
        Assert.Contains(problem.GetProperty("matches").EnumerateArray(), m => m.GetProperty("candidate").GetProperty("nameId").GetGuid() == existing);
        var unchanged = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.NotEqual(last, unchanged.GetProperty("lastOrBusinessName").GetString());

        var saved = await client.SaveAsync($"/api/v1/names/{id}", new { edit.nameType, edit.lastOrBusinessName, edit.firstName, edit.dateOfBirth, reviewedMatchNameIds = new[] { existing } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(last, (await saved.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("lastOrBusinessName").GetString());
    }

    [Fact]
    public async Task Create_ThatAutomaticLinkingEndsOnAnExistingName_Is200_AndCreatesNothing()
    {
        var jurisdiction = Guid.NewGuid();
        await host.EnableNameAutoLinkingAsync(jurisdiction);
        var officer = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: jurisdiction);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Linked");
        var existing = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI7781" });

        var response = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI7781", heightInches = 70 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.True(body.GetProperty("linkedToExisting").GetBoolean());
        Assert.Equal(existing, body.GetProperty("name").GetProperty("id").GetGuid());
        Assert.Contains(body.GetProperty("detailsProposed").EnumerateArray(), d => d.GetString() == "Height");
        var page = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task NameType_MustBePersonOrBusiness()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var id = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Typed"), firstName = "Al" });

        foreach (var response in new[]
                 {
                     await client.PostAsync("/api/v1/names", new { nameType = "Robot", lastOrBusinessName = Unique("Typed") }),
                     await client.PostAsync("/api/v1/names", new { lastOrBusinessName = Unique("Typed") }),
                     await client.PostAsync("/api/v1/names", new { nameType = "person", lastOrBusinessName = Unique("Typed") }),
                     await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Robot", lastOrBusinessName = "Typed" }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal("Name type must be Person or Business.", problem.GetProperty("errors").GetProperty("NameType")[0].GetString());
        }
    }

    [Fact]
    public async Task Business_CannotHoldAPersonsDetails()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Person");
        var id = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Di", socialSecurityNumber = "512-66-7391" });

        var create = await Problem.ReadAsync(
            await client.PostAsync("/api/v1/names", new { nameType = "Business", lastOrBusinessName = Unique("Acme"), firstName = "Di", dateOfBirth = "1990-01-01", socialSecurityNumber = "512-66-7392", isCitizen = true, heightInches = 60 }),
            HttpStatusCode.BadRequest);
        var errors = create.GetProperty("errors");
        foreach (var field in new[] { "FirstName", "DateOfBirth", "SocialSecurityNumber", "IsCitizen", "HeightInches" })
            Assert.True(errors.TryGetProperty(field, out _), $"{field}: {create.GetRawText()}");

        // A person turned into a business must drop the SSN too: sending its mask back is refused, not kept.
        var save = await Problem.ReadAsync(
            await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Business", lastOrBusinessName = last, socialSecurityNumber = "***-**-7391" }),
            HttpStatusCode.BadRequest);
        Assert.True(save.GetProperty("errors").TryGetProperty("SocialSecurityNumber", out _), save.GetRawText());
        Assert.DoesNotContain("512-66-7391", save.GetRawText());

        var business = await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Business", lastOrBusinessName = last, primaryPhone = "972-555-0100" });
        Assert.Equal(HttpStatusCode.OK, business.StatusCode);
        var read = await business.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Business", read.GetProperty("nameType").GetString());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("socialSecurityNumber").ValueKind);
    }

    [Fact]
    public async Task Create_WithValuesLongerThanTheirColumns_OrDeathBeforeBirth_Is400()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/names", new
        {
            nameType = "Person",
            lastOrBusinessName = Unique("Long"),
            fbiNumber = new string('F', 21),
            placeOfBirth = new string('p', 101),
            localNumber = new string('L', 21),
            dateOfBirth = "1990-01-01",
            deceasedDate = "1989-12-31",
        }), HttpStatusCode.BadRequest);

        var errors = problem.GetProperty("errors");
        foreach (var field in new[] { "FbiNumber", "PlaceOfBirth", "LocalNumber", "DeceasedDate" })
            Assert.True(errors.TryGetProperty(field, out _), $"{field}: {problem.GetRawText()}");
    }

    [Fact]
    public async Task RoleThatHoldsWriteWithoutRead_HoldsNeither_AndItsWritesAre403()
    {
        // D34 (roadmap 1.3 PR 6): name.write is held only with name.read.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead).ToArray());
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = Unique("WriteOnly"), firstName = "Wy" })).StatusCode);
    }

    [Fact]
    public async Task DemoVisitor_CreateQuota_CountsNames()
    {
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, enrolMfa: false, demoVisitor: true);
        using var client = await host.SignedInAsync(visitor);

        for (var i = 0; i < ApiTestHost.DemoCreatesPerWindow; i++)
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/names", new { nameType = "Business", lastOrBusinessName = Unique("Quota") })).StatusCode);

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/names", new { nameType = "Business", lastOrBusinessName = Unique("Quota") }), HttpStatusCode.TooManyRequests);
        Assert.Equal("demo-limit", Problem.Code(problem));
    }

    [Fact]
    public async Task Create_WithTheSameIdentifierAndName_IsBlocked()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Brandt");
        var fbi = $"FB{Random.Shared.Next(100000, 999999)}";
        var existing = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Otto", dateOfBirth = "1970-01-15", fbiNumber = fbi });

        var person = new { nameType = "Person", lastOrBusinessName = last, firstName = "Otto", dateOfBirth = "1970-01-15", fbiNumber = fbi, reviewedMatchNameIds = new[] { existing }, notDuplicateReason = "Different person" };
        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/names", person), HttpStatusCode.Conflict);

        Assert.Equal("name.duplicate-blocked", Problem.Code(problem));
        Assert.True(problem.GetProperty("blocked").GetBoolean());
        Assert.DoesNotContain(fbi, problem.GetRawText());
    }

    [Fact]
    public async Task FindMatches_ListsTheCandidates_WithoutCreatingAnything()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var last = Unique("Nakamura");
        var existing = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = last, firstName = "Yui", dateOfBirth = "2001-02-03" });

        var response = await client.PostAsync("/api/v1/names/matches", new { nameType = "Person", lastOrBusinessName = last, firstName = "Yui", dateOfBirth = "2001-02-03" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var matches = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(existing, matches.EnumerateArray().First().GetProperty("nameId").GetGuid());
        var page = await (await client.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());

        var invalid = await Problem.ReadAsync(await client.PostAsync("/api/v1/names/matches", new { nameType = "Robot", lastOrBusinessName = last }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        Assert.True(invalid.GetProperty("errors").TryGetProperty("NameType", out _), invalid.GetRawText());

        var withoutToken = await client.SendAsync(HttpMethod.Post, "/api/v1/names/matches", new { nameType = "Person", lastOrBusinessName = last }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(withoutToken, HttpStatusCode.BadRequest)));
    }

    [Fact]
    public async Task Create_WithInvalidFields_Returns400WithTheValidatorsFieldErrors()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var response = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = "", socialSecurityNumber = "000-12-3456" });

        var problem = await Problem.ReadAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("LastOrBusinessName", out _), problem.GetRawText());
        Assert.True(errors.TryGetProperty("SocialSecurityNumber", out _), problem.GetRawText());
        Assert.DoesNotContain("000-12-3456", problem.GetRawText());
    }

    [Fact]
    public async Task Names_AreSharedAcrossTheJurisdictionsAgencies_ButNotWithAnotherJurisdiction()
    {
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        var officerB = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB); // same jurisdiction
        var outsider = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        using var clientA = await host.SignedInAsync(officerA);
        var last = Unique("Shared");
        var id = await CreateNameAsync(clientA, new { nameType = "Person", lastOrBusinessName = last, firstName = "Sam" });

        using var clientB = await host.SignedInAsync(officerB);
        Assert.Equal(HttpStatusCode.OK, (await clientB.GetAsync($"/api/v1/names/{id}")).StatusCode);

        using var outside = await host.SignedInAsync(outsider);
        foreach (var response in new[]
                 {
                     await outside.GetAsync($"/api/v1/names/{id}"),
                     await outside.PostAsync($"/api/v1/names/{id}/lock"),
                     await outside.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = "Stolen" }),
                     // With a masked SSN too: still the 404, not the SSN rule's 400.
                     await outside.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = "Stolen", socialSecurityNumber = "***-**-7391" }),
                 })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.Equal("No name with that id exists in your jurisdiction.", problem.GetProperty("detail").GetString());
            Assert.DoesNotContain(last, problem.GetRawText());
        }

        var theirs = await (await outside.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(0, theirs.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task WhileAnotherUserHoldsTheLock_AcquireAndSaveReturn409NamingTheHolder()
    {
        var holder = await host.CreateUserAsync(RoleNames.Officer);
        var other = await host.CreateUserAsync(RoleNames.Officer);
        using var holderClient = await host.SignedInAsync(holder);
        var last = Unique("Locked");
        var id = await CreateNameAsync(holderClient, new { nameType = "Person", lastOrBusinessName = last, firstName = "Lou" });
        Assert.Equal(HttpStatusCode.NoContent, (await holderClient.PostAsync($"/api/v1/names/{id}/lock")).StatusCode);
        using var client = await host.SignedInAsync(other);

        var acquire = await Problem.ReadAsync(await client.PostAsync($"/api/v1/names/{id}/lock"), HttpStatusCode.Conflict);
        var save = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Taken" }), HttpStatusCode.Conflict);

        Assert.Equal("record.locked", Problem.Code(acquire));
        Assert.Equal("record.lock.ownership", Problem.Code(save));
        foreach (var problem in new[] { acquire, save })
        {
            Assert.Equal(holder.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
            Assert.Contains($"is editing this name", problem.GetProperty("detail").GetString());
        }

        var unchanged = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Lou", unchanged.GetProperty("firstName").GetString());
    }

    [Fact]
    public async Task ReadOnlyRole_MayListAndRead_ButNotCreate()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        var analyst = await host.CreateUserAsync(RoleNames.Analyst);
        using var officerClient = await host.SignedInAsync(officer);
        var id = await CreateNameAsync(officerClient, new { nameType = "Business", lastOrBusinessName = Unique("Acme Pawn") });
        using var client = await host.SignedInAsync(analyst);

        var create = await Problem.ReadAsync(await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = Unique("Nope") }), HttpStatusCode.Forbidden);
        var lockIt = await Problem.ReadAsync(await client.PostAsync($"/api/v1/names/{id}/lock"), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(create));
        Assert.Equal("forbidden", Problem.Code(lockIt));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/names/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/names")).StatusCode);
    }

    /// <summary>
    /// The newest report naming the person (roadmap 4.13): needs records.read as well as name.read, and a type the role does not read is
    /// named as withheld. Which reports count is <c>LastReportTests</c>' (Infrastructure.IntegrationTests).
    /// </summary>
    [Fact]
    public async Task TheLastReport_IsTheNewestTheReaderMayOpen_AndNeedsTheReportsPermission()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateNameAsync(officer, new { nameType = "Person", lastOrBusinessName = Unique("Last"), firstName = "Rhea" });
        var path = $"/api/v1/names/{id}/last-report";

        var none = await ApiRecords.JsonAsync(await officer.GetAsync(path));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("lastReport").ValueKind);
        Assert.Empty(none.GetProperty("withheldReportTypes").EnumerateArray());

        var arrest = await ApiRecords.CreateArrestAsync(officer, id);
        var response = await officer.GetAsync(path);
        Assert.True(response.Headers.CacheControl?.NoStore, "Record responses must not be cached.");
        var last = (await ApiRecords.JsonAsync(response)).GetProperty("lastReport");
        Assert.Equal(("Arrest", arrest, "2026-11-20", false),
            (last.GetProperty("reportType").GetString(), last.GetProperty("reportId").GetGuid(), last.GetProperty("date").GetString(), last.GetProperty("isVoided").GetBoolean()));

        // Another agency reads the same name, and is told nothing of this agency's report, only which type its own role leaves out.
        var other = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(other, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.CitationRead).ToArray());
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, other));
        var seen = await ApiRecords.JsonAsync(await elsewhere.GetAsync(path));
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("lastReport").ValueKind);
        Assert.Equal(["Citation"], seen.GetProperty("withheldReportTypes").EnumerateArray().Select(t => t.GetString()));

        var noReports = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(noReports, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not Permissions.RecordsRead).ToArray());
        using var refused = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, noReports));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await refused.GetAsync(path), HttpStatusCode.Forbidden)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.GetAsync($"/api/v1/names/{Guid.NewGuid()}/last-report"), HttpStatusCode.NotFound)));
    }

    [Theory]
    [InlineData("pageSize=201", "PageSize")]
    [InlineData("page=0", "PageNumber")]
    [InlineData("sort=ssn", "SortField")]
    public async Task List_WithAnInvalidPageOrSort_Is400ValidationProblem(string query, string field)
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var problem = await Problem.ReadAsync(await client.GetAsync($"/api/v1/names?{query}"), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheNameAndLocationRoutes()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var document = await (await client.GetAsync("/api/v1/openapi.json")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var paths = document.GetProperty("paths");

        foreach (var path in new[] { "/api/v1/names", "/api/v1/names/{id}", "/api/v1/names/{id}/lock", "/api/v1/names/matches",
                                     "/api/v1/locations", "/api/v1/locations/{id}", "/api/v1/locations/{id}/lock/renew" })
            Assert.True(paths.TryGetProperty(path, out _), $"{path} is missing from the OpenAPI document.");

        // The calendar dates in the request bodies are described as dates, not as "anything".
        var schemas = document.GetProperty("components").GetProperty("schemas");
        foreach (var request in new[] { "CreateNameRequest", "UpdateNameRequest", "FindNameMatchesRequest" })
        {
            var dateOfBirth = schemas.GetProperty(request).GetProperty("properties").GetProperty("dateOfBirth");
            Assert.Equal("date", dateOfBirth.GetProperty("format").GetString());
            Assert.Contains("string", dateOfBirth.GetProperty("type").GetRawText());
        }
    }

    /// <summary>
    /// Roadmap 1.13 PR 3a (D6): an organization renamed with <c>keepPriorNameUntil</c> keeps its earlier name as a prior name
    /// ending that day; a person is refused the field.
    /// </summary>
    [Fact]
    public async Task Renaming_AnOrganization_WithKeepPriorNameUntil_KeepsTheEarlierName()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await host.AddPicklistItemAsync(agency, Modules.Records.Domain.Common.PicklistTypes.AliasType,
            Modules.Records.Domain.Common.AliasTypes.PriorName, "Maiden or Prior Name");
        var last = Unique("Bank");
        var id = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = last });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/names/{id}/lock")).StatusCode);

        var saved = await client.SaveAsync($"/api/v1/names/{id}",
            new { nameType = "Business", lastOrBusinessName = $"{last} & Trust", keepPriorNameUntil = "2024-06-30" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var profile = await (await client.GetAsync($"/api/v1/names/{id}/profile")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var alias = Assert.Single(profile.GetProperty("aliases").EnumerateArray());
        Assert.Equal((last, "PriorName", new DateTime(2024, 6, 30)),
            (alias.GetProperty("lastOrBusinessName").GetString(), alias.GetProperty("aliasTypeCode").GetString(), alias.GetProperty("toDate").GetDateTime()));

        var personId = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Okafor"), firstName = "Ada" });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/names/{personId}/lock")).StatusCode);
        var person = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{personId}",
            new { nameType = "Person", lastOrBusinessName = Unique("Okafor"), firstName = "Ada", keepPriorNameUntil = "2024-06-30" }), HttpStatusCode.BadRequest);
        Assert.True(person.GetProperty("errors").TryGetProperty("KeepPriorNameUntil", out _), person.GetRawText());
    }

    /// <summary>
    /// Roadmap 1.13 PR 3a (D8, A5): the Names search finds an organization by its identifier in the POST body only, exact on
    /// the value written any way; the GET list takes none, and a value in the shape of a Social Security number is refused.
    /// </summary>
    [Fact]
    public async Task TheNamesSearchBody_FindsAnOrganizationByItsIdentifier_AndTheListNeverTakesOne()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var fein = await host.AddPicklistItemAsync(agency, Modules.Records.Domain.Common.PicklistTypes.NameIdentifierType,
            Modules.Records.Domain.Common.OrganizationIdentifierTypes.Fein, "Federal employer identification number");
        // Only this test of the class gives a name an organization identifier, so a fixed value finds only its name.
        const string digits = "741852963", written = "74-1852963";
        var id = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = Unique("Pharmacy") });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/names/{id}/identifiers",
            new { identifierTypeId = fein, value = written, issuingAuthority = "IRS" })).StatusCode);

        var found = await (await client.PostAsync("/api/v1/names/search", new { identifierValue = digits }))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(id, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // The GET takes no identifier: sent in the query string, it narrows nothing.
        var otherLast = Unique("Other");
        var otherId = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = otherLast });
        var listed = await (await client.GetAsync($"/api/v1/names?nameContains={otherLast}&identifierValue={digits}"))
            .Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(otherId, Assert.Single(listed.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.DoesNotContain(digits, new Modules.Records.UI.Api.NameSearchRequest(IdentifierValue: digits).ToString());

        var ssn = await Problem.ReadAsync(await client.PostAsync("/api/v1/names/search", new { identifierValue = "123-45-6789" }),
            HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(ssn));
        Assert.True(ssn.GetProperty("errors").TryGetProperty("IdentifierValue", out _), ssn.GetRawText());
        Assert.DoesNotContain("123-45-6789", ssn.GetRawText());
    }

    [Fact]
    public async Task AnOrganization_IsMatchedOnItsPremisesAndIdentifiers_OnCreate_AndWhenAnAddressGivesThePremises()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var fein = await host.AddPicklistItemAsync(agency, Modules.Records.Domain.Common.PicklistTypes.NameIdentifierType,
            Modules.Records.Domain.Common.OrganizationIdentifierTypes.Fein, "Federal employer identification number");
        var premisesType = await host.AddPicklistItemAsync(agency, Modules.Records.Domain.Common.PicklistTypes.NameAddressType,
            Modules.Records.Domain.Common.NameAddressTypes.Premises, "Premises (where it operates)");
        var store = await CreateLocationAsync(client, $"{Unique("Preston")} Rd");
        var name = Unique("Walgreens");
        const string number = "852963741"; // another value than the identifier search test's, so neither finds the other's names
        var identifiers = new[] { new { identifierTypeId = fein, value = "85-2963741", issuingAuthority = "IRS" } };
        var existing = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = name, premisesLocationId = store, identifiers });

        // The same name at the same premises: a 409 that lists the store and never echoes the number.
        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Business", lastOrBusinessName = name + " Co.", premisesLocationId = store, identifiers }), HttpStatusCode.Conflict);
        Assert.Equal("name.possible-duplicate", Problem.Code(problem));
        var match = Assert.Single(problem.GetProperty("matches").EnumerateArray());
        Assert.Equal(existing, match.GetProperty("candidate").GetProperty("nameId").GetGuid());
        Assert.Contains(match.GetProperty("candidate").GetProperty("evidence").EnumerateArray(), e => e.GetProperty("code").GetString() == "ORG_NAME_PREMISES");
        IdentifierLeakAssert.NotInJson(problem.GetRawText(), number, "85-2963741");

        // Another name with the same number, elsewhere: a chain's place, created at once; its identifier is saved.
        var other = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = Unique("Duane Reade"), identifiers });
        var profile = await (await client.GetAsync($"/api/v1/names/{other}/profile")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Single(profile.GetProperty("identifiers").EnumerateArray());

        // Its premises given later at the store: the same number there is strong, a 409, then saved once reviewed.
        var address = new { locationId = store, addressTypeId = premisesType };
        var onEdit = await Problem.ReadAsync(await client.PostAsync($"/api/v1/names/{other}/addresses", address), HttpStatusCode.Conflict);
        Assert.Equal("name.possible-duplicate", Problem.Code(onEdit));
        Assert.Contains(Assert.Single(onEdit.GetProperty("matches").EnumerateArray()).GetProperty("candidate").GetProperty("evidence").EnumerateArray(),
            e => e.GetProperty("code").GetString() == "ORG_ID_PREMISES");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/names/{other}/addresses",
            new { address.locationId, address.addressTypeId, reviewedMatchNameIds = new[] { existing } })).StatusCode);

        // Search before create takes the identifiers in its body; a person sent with them is a 400.
        var matches = await (await client.PostAsync("/api/v1/names/matches",
            new { nameType = "Business", lastOrBusinessName = Unique("Unrelated"), identifiers })).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(new[] { existing, other }.Order(), matches.EnumerateArray().Select(m => m.GetProperty("nameId").GetGuid()).Order());
        var onPerson = await Problem.ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = Unique("Reyes"), identifiers }), HttpStatusCode.BadRequest);
        Assert.True(onPerson.GetProperty("errors").TryGetProperty("Identifiers", out _), onPerson.GetRawText());
    }

    [Fact]
    public async Task AnOrganizationsEditRoutes_Are409_WhenTheyGiveItTheSamePremisesOrNumber_AndANullIdentifierIs400()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var fein = await host.AddPicklistItemAsync(agency, Modules.Records.Domain.Common.PicklistTypes.NameIdentifierType,
            Modules.Records.Domain.Common.OrganizationIdentifierTypes.Fein, "Federal employer identification number");
        var premisesType = await host.AddPicklistItemAsync(agency, Modules.Records.Domain.Common.PicklistTypes.NameAddressType,
            Modules.Records.Domain.Common.NameAddressTypes.Premises, "Premises (where it operates)");
        var store = await CreateLocationAsync(client, $"{Unique("Legacy")} Dr");
        var elsewhere = await CreateLocationAsync(client, $"{Unique("Coit")} Rd");
        var name = Unique("Kroger");
        // A value no other test of the class gives a name, so only this test's names hold it.
        var identifiers = new[] { new { identifierTypeId = fein, value = "96-3741852", issuingAuthority = "IRS" } };
        var existing = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = name, premisesLocationId = store, identifiers });

        static void IsDuplicate(JsonElement problem, Guid existing, string code)
        {
            Assert.Equal("name.possible-duplicate", Problem.Code(problem));
            var match = Assert.Single(problem.GetProperty("matches").EnumerateArray(),
                m => m.GetProperty("candidate").GetProperty("nameId").GetGuid() == existing);
            Assert.Contains(match.GetProperty("candidate").GetProperty("evidence").EnumerateArray(), e => e.GetProperty("code").GetString() == code);
        }

        // PUT /names/{id}: the same name moved to the store.
        var moved = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = name, premisesLocationId = elsewhere });
        var move = new { nameType = "Business", lastOrBusinessName = name, primaryLocationId = store };
        IsDuplicate(await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{moved}", move), HttpStatusCode.Conflict), existing, "ORG_NAME_PREMISES");
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync($"/api/v1/names/{moved}",
            new { move.nameType, move.lastOrBusinessName, move.primaryLocationId, reviewedMatchNameIds = new[] { existing } })).StatusCode);

        // POST and PUT /names/{id}/identifiers: another name at the store given the same number, added or corrected to it.
        var neighbour = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = Unique("Pharmacy"), premisesLocationId = store });
        IsDuplicate(await Problem.ReadAsync(await client.PostAsync($"/api/v1/names/{neighbour}/identifiers",
            new { identifierTypeId = fein, value = "963741852" }), HttpStatusCode.Conflict), existing, "ORG_ID_PREMISES");
        var other = await JsonOkAsync(await client.PostAsync($"/api/v1/names/{neighbour}/identifiers", new { identifierTypeId = fein, value = "11-1111111" }));
        IsDuplicate(await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{neighbour}/identifiers/{other.GetProperty("itemId").GetGuid()}",
            new { identifierTypeId = fein, value = "963741852" }), HttpStatusCode.Conflict), existing, "ORG_ID_PREMISES");

        // PUT /names/{id}/addresses: an address of no type corrected to the premises type.
        var sameName = await CreateNameAsync(client, new { nameType = "Business", lastOrBusinessName = name });
        var row = await JsonOkAsync(await client.PostAsync($"/api/v1/names/{sameName}/addresses", new { locationId = store }));
        IsDuplicate(await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{sameName}/addresses/{row.GetProperty("itemId").GetGuid()}",
            new { locationId = store, addressTypeId = premisesType }), HttpStatusCode.Conflict), existing, "ORG_NAME_PREMISES");

        // An identifier list holding a null is a 400 on the field, never a server error.
        foreach (var route in new[] { "/api/v1/names", "/api/v1/names/matches" })
        {
            var refused = await Problem.ReadAsync(await client.PostAsync(route,
                new { nameType = "Business", lastOrBusinessName = Unique("Null"), identifiers = new object?[] { null } }), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(refused));
            Assert.Contains(refused.GetProperty("errors").EnumerateObject(), e => e.Name.StartsWith("Identifiers", StringComparison.Ordinal));
        }
    }

    private static async Task<JsonElement> JsonOkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
    }

    private static string Unique(string last) => $"{last}-{Guid.NewGuid():N}"[..(last.Length + 9)];

    private static async Task<Guid> CreateLocationAsync(ApiClient client, string street)
    {
        var response = await client.PostAsync("/api/v1/locations", new { streetAddress = street, city = "Plano" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateNameAsync(ApiClient client, object body)
    {
        var response = await client.PostAsync("/api/v1/names", body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).GetProperty("name").GetProperty("id").GetGuid();
    }
}
