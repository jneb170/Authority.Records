using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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

        var saved = await client.PutAsync($"/api/v1/names/{id}", new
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
        var saved = await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ivy", socialSecurityNumber = "***-**-7391" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedText = await saved.Content.ReadAsStringAsync();
        Assert.Contains("***-**-7391", savedText);
        Assert.DoesNotContain("512-44-7391", savedText);
        var wrongMask = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ivy", socialSecurityNumber = "***-**-0000" }),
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
            var problem = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{id}", body), HttpStatusCode.BadRequest);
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
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Bo", primaryLocationId = home, secondaryLocationId = work })).StatusCode);
        await host.SoftDeleteLocationAsync(home);

        // Swapped, and with the deleted one still held: neither is newly chosen, so the save goes through.
        var saved = await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Bo", primaryLocationId = work, secondaryLocationId = home });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var read = await saved.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(work, read.GetProperty("primaryLocationId").GetGuid());
        Assert.Equal(home, read.GetProperty("secondaryLocationId").GetGuid());

        // A deleted location cannot be newly chosen.
        var other = await CreateNameAsync(client, new { nameType = "Person", lastOrBusinessName = Unique("Other"), firstName = "Cy" });
        var refused = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{other}", new { nameType = "Person", lastOrBusinessName = "Other", firstName = "Cy", primaryLocationId = home }), HttpStatusCode.BadRequest);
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

        var problem = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{id}", edit), HttpStatusCode.Conflict);

        Assert.Equal("name.possible-duplicate", Problem.Code(problem));
        Assert.Contains(problem.GetProperty("matches").EnumerateArray(), m => m.GetProperty("candidate").GetProperty("nameId").GetGuid() == existing);
        var unchanged = await (await client.GetAsync($"/api/v1/names/{id}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.NotEqual(last, unchanged.GetProperty("lastOrBusinessName").GetString());

        var saved = await client.PutAsync($"/api/v1/names/{id}", new { edit.nameType, edit.lastOrBusinessName, edit.firstName, edit.dateOfBirth, reviewedMatchNameIds = new[] { existing } });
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
                     await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Robot", lastOrBusinessName = "Typed" }),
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
            await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Business", lastOrBusinessName = last, socialSecurityNumber = "***-**-7391" }),
            HttpStatusCode.BadRequest);
        Assert.True(save.GetProperty("errors").TryGetProperty("SocialSecurityNumber", out _), save.GetRawText());
        Assert.DoesNotContain("512-66-7391", save.GetRawText());

        var business = await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Business", lastOrBusinessName = last, primaryPhone = "972-555-0100" });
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
    public async Task RoleThatMayWriteButNotRead_StillGetsSuccessForItsWrites_NotA403()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead).ToArray());
        var writer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(writer);
        var last = Unique("WriteOnly");

        var created = await client.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = last, firstName = "Wy" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Null(created.Headers.Location);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("name").ValueKind);
        Assert.True(body.GetProperty("recordNumber").GetInt64() > 0);

        // The id comes from someone who may read; the write-only role saves it and gets 204.
        var reader = await host.CreateUserAsync(RoleNames.Officer);
        using var readerClient = await host.SignedInAsync(reader);
        var page = await (await readerClient.GetAsync($"/api/v1/names?nameContains={Uri.EscapeDataString(last)}")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        var id = Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Wyn" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/names/{id}")).StatusCode);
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
                     await outside.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = "Stolen" }),
                     // With a masked SSN too: still the 404, not the SSN rule's 400.
                     await outside.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = "Stolen", socialSecurityNumber = "***-**-7391" }),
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
        var save = await Problem.ReadAsync(await client.PutAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = last, firstName = "Taken" }), HttpStatusCode.Conflict);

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
