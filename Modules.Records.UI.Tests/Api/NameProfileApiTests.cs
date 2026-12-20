using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 12a (slice E): a name's profile over HTTP. Each kind of detail is added, corrected and removed through
/// its own routes, the dated description is recorded, and the proposed updates are listed (their SSN masked) and
/// resolved, all under the commands' own rules.
/// </summary>
public sealed class NameProfileApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task EachKindOfDetail_IsAddedCorrectedAndRemoved_AndTheProfileReadsIt()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var path = $"/api/v1/names/{nameId}";
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/lock")).StatusCode);
        var passport = await host.AddPicklistItemAsync(agency, PicklistTypes.NameIdentifierType, "PPN", "Passport");
        var home = await CreateLocationAsync(officer);
        var work = await CreateLocationAsync(officer);
        var business = await CreateBusinessAsync(officer);

        // Each kind: what an add sends, what a correction sends, and the profile's list with the field that shows it.
        // A scar, mark or tattoo and an employer may be there twice, as on the page; the rest are not added again.
        string[] addedOnce = ["aliases", "dates-of-birth", "identifiers", "addresses", "emails"];
        var kinds = new (string Route, string List, object Add, object Correct, Func<JsonElement, string?> Shown, string Added, string Corrected)[]
        {
            ("aliases", "aliases", new { lastOrBusinessName = "Smythe", firstName = "Al" }, new { lastOrBusinessName = "Smith", firstName = "Al" },
                i => i.GetProperty("lastOrBusinessName").GetString(), "Smythe", "Smith"),
            ("dates-of-birth", "additionalDatesOfBirth", new { dateOfBirth = "1980-02-03" }, new { dateOfBirth = "1980-03-02" },
                i => i.GetProperty("dateOfBirth").GetDateTime().ToString("yyyy-MM-dd"), "1980-02-03", "1980-03-02"),
            ("identifiers", "identifiers", new { identifierTypeId = passport, value = "P1234567" }, new { identifierTypeId = passport, value = "P7654321" },
                i => i.GetProperty("value").GetString(), "P1234567", "P7654321"),
            ("scars-marks-tattoos", "scarsMarksTattoos", new { description = "Scar, left forearm" }, new { description = "Scar, right forearm" },
                i => i.GetProperty("description").GetString(), "Scar, left forearm", "Scar, right forearm"),
            ("addresses", "addresses", new { locationId = home, fromDate = "2020-01-01" }, new { locationId = work, fromDate = "2020-01-01" },
                i => i.GetProperty("locationId").GetGuid().ToString(), home.ToString(), work.ToString()),
            ("emails", "emails", new { address = "ada@example.org" }, new { address = "ada.o@example.org" },
                i => i.GetProperty("address").GetString(), "ada@example.org", "ada.o@example.org"),
            ("employers", "employers", new { employerName = "Acme Freight", occupation = "Driver" },
                new { employerName = "Acme Freight", employerNameId = business, occupation = "Dispatcher" },
                i => i.GetProperty("occupation").GetString(), "Driver", "Dispatcher"),
        };

        foreach (var kind in kinds)
        {
            var added = await JsonAsync(await officer.PostAsync($"{path}/{kind.Route}", kind.Add));
            var itemId = added.GetProperty("itemId").GetGuid();
            Assert.Equal(kind.Added, kind.Shown(Single(added.GetProperty("profile"), kind.List, itemId)));

            // The same detail again is not added twice: its id comes back.
            if (addedOnce.Contains(kind.Route))
                Assert.Equal(itemId, (await JsonAsync(await officer.PostAsync($"{path}/{kind.Route}", kind.Add))).GetProperty("itemId").GetGuid());

            var corrected = await JsonAsync(await officer.PutAsync($"{path}/{kind.Route}/{itemId}", kind.Correct));
            Assert.Equal(itemId, corrected.GetProperty("itemId").GetGuid());
            Assert.Equal(kind.Corrected, kind.Shown(Single(corrected.GetProperty("profile"), kind.List, itemId)));

            Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/{kind.Route}/{itemId}")).StatusCode);
            var profile = await JsonAsync(await officer.GetAsync($"{path}/profile"));
            Assert.DoesNotContain(profile.GetProperty(kind.List).EnumerateArray(), i => i.GetProperty("id").GetGuid() == itemId);

            // A removed detail is not corrected again, and the route says so as for any detail not on the name.
            await Problem.ReadAsync(await officer.PutAsync($"{path}/{kind.Route}/{itemId}", kind.Correct), HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task ADetailOrNameNotThere_IsA404_AndAnotherNamesDetailIsNotThisNames()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var otherId = await CreatePersonAsync(officer);
        var others = (await JsonAsync(await officer.PostAsync($"/api/v1/names/{otherId}/aliases", new { lastOrBusinessName = "Other" })))
            .GetProperty("itemId").GetGuid();

        await Problem.ReadAsync(await officer.PutAsync($"/api/v1/names/{nameId}/aliases/{others}", new { lastOrBusinessName = "Mine" }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.DeleteAsync($"/api/v1/names/{nameId}/aliases/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.GetAsync($"/api/v1/names/{Guid.NewGuid()}/profile"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{Guid.NewGuid()}/emails", new { address = "x@example.org" }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.GetAsync($"/api/v1/names/{Guid.NewGuid()}/proposed-updates"), HttpStatusCode.NotFound);

        // The other name's alias is still there.
        Assert.Contains((await JsonAsync(await officer.GetAsync($"/api/v1/names/{otherId}/profile"))).GetProperty("aliases").EnumerateArray(),
            a => a.GetProperty("id").GetGuid() == others);
    }

    [Fact]
    public async Task ANameAnotherUserIsEditing_RefusesADetail_WithTheLockConflict()
    {
        var agency = Guid.NewGuid();
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var other = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var otherClient = await host.SignedInAsync(other);
        var nameId = await CreatePersonAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);

        var refused = await Problem.ReadAsync(await otherClient.PostAsync($"/api/v1/names/{nameId}/aliases", new { lastOrBusinessName = "Locked" }),
            HttpStatusCode.Conflict);
        Assert.StartsWith("record.lock", Problem.Code(refused));
        Assert.Equal(JsonValueKind.Object, refused.GetProperty("lockedBy").ValueKind);
        await Problem.ReadAsync(await otherClient.PutAsync($"/api/v1/names/{nameId}/descriptors", new { effectiveDate = "2026-01-01", heightInches = 70 }),
            HttpStatusCode.Conflict);

        // Its holder adds it, and once the lock is released anyone may.
        await JsonAsync(await holder.PostAsync($"/api/v1/names/{nameId}/aliases", new { lastOrBusinessName = "Locked" }));
        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        await JsonAsync(await otherClient.PostAsync($"/api/v1/names/{nameId}/aliases", new { lastOrBusinessName = "Unlocked" }));
    }

    [Fact]
    public async Task AnSsnIsRefusedAsAnIdentifier_AndAnIdentifierNeverPrints()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var passport = await host.AddPicklistItemAsync(agency, PicklistTypes.NameIdentifierType, "PPN", "Passport");
        var ssnType = await host.AddPicklistItemAsync(agency, PicklistTypes.NameIdentifierType, "SOC", "Social Security Number");

        var shaped = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{nameId}/identifiers",
            new { identifierTypeId = passport, value = "123-45-6789" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(shaped));
        Assert.DoesNotContain("123-45-6789", shaped.GetRawText());
        var typed = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{nameId}/identifiers",
            new { identifierTypeId = ssnType, value = "987654321" }), HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain("987654321", typed.GetRawText());
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/names/{nameId}/profile"))).GetProperty("identifiers").EnumerateArray());

        Assert.DoesNotContain("P1234567", new Modules.Records.UI.Api.NameIdentifierRequest(passport, "P1234567").ToString());
        Assert.DoesNotContain("x@example.org", new Modules.Records.UI.Api.NameEmailRequest("x@example.org").ToString());
    }

    [Fact]
    public async Task TheDescription_IsRecordedAsOfADate_AndAnUnchangedOneRecordsNothing()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var nameId = await CreatePersonAsync(officer);
        var path = $"/api/v1/names/{nameId}/descriptors";

        var first = await JsonAsync(await officer.PutAsync(path, new { effectiveDate = "2026-01-10", heightInches = 70, weightLbs = 180 }));
        var entryId = first.GetProperty("entryId").GetGuid();
        var current = Assert.Single(first.GetProperty("profile").GetProperty("descriptorHistory").EnumerateArray(),
            e => e.GetProperty("id").GetGuid() == entryId);
        Assert.True(current.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(70, current.GetProperty("heightInches").GetInt32());

        var again = await JsonAsync(await officer.PutAsync(path, new { effectiveDate = "2026-01-10", heightInches = 70, weightLbs = 180 }));
        Assert.Equal(JsonValueKind.Null, again.GetProperty("entryId").ValueKind);

        var nothing = await Problem.ReadAsync(await officer.PutAsync(path, new { effectiveDate = "2026-01-10" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(nothing));
        await Problem.ReadAsync(await officer.PutAsync(path, new { effectiveDate = "2999-01-01", heightInches = 71 }), HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// 1.25 PR 12a, roadmap 1.3's rule (as PR 8 holds it for arrests): a newly chosen address location needs
    /// <c>location.read</c>, and a newly chosen employer business <c>name.read</c>. One already on the detail stays.
    /// A location the request names that is not there is a 422, since the name the route names is.
    /// </summary>
    [Fact]
    public async Task ChoosingALocationOrABusiness_NeedsItsReadPermission()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Records;
        // Before anyone in the agency signs in, so the role's permissions are read fresh. name.write is held only with
        // name.read (D34, roadmap 1.3 PR 6); the role reads no location.
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead, Permissions.NameRead, Permissions.NameWrite]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        var home = await CreateLocationAsync(officer);
        var work = await CreateLocationAsync(officer);
        var business = await CreateBusinessAsync(officer);
        var address = (await JsonAsync(await officer.PostAsync($"/api/v1/names/{nameId}/addresses", new { locationId = home }))).GetProperty("itemId").GetGuid();
        var employer = (await JsonAsync(await officer.PostAsync($"/api/v1/names/{nameId}/employers",
            new { employerName = "Acme", employerNameId = business }))).GetProperty("itemId").GetGuid();

        using var writer = await host.SignedInAsync(await host.CreateUserAsync(role, agency));

        foreach (var (response, says) in new[]
                 {
                     (await writer.PostAsync($"/api/v1/names/{nameId}/addresses", new { locationId = work }), "Location record not found."),
                     (await writer.PutAsync($"/api/v1/names/{nameId}/addresses/{address}", new { locationId = work }), "Location record not found."),
                     (await writer.PostAsync($"/api/v1/names/{nameId}/employers", new { employerName = "Other", employerNameId = Guid.NewGuid() }),
                         "The employer must be a business in the name index."),
                 })
        {
            var refused = await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("refused", Problem.Code(refused));
            Assert.Contains(says, refused.GetProperty("detail").GetString());
        }
        // An item that is not on the name is that, whatever the caller may read.
        await Problem.ReadAsync(await writer.PutAsync($"/api/v1/names/{nameId}/addresses/{Guid.NewGuid()}", new { locationId = work }),
            HttpStatusCode.NotFound);
        // A location or business the name already has is not a new link: the writer adds it again under another type.
        await JsonAsync(await writer.PostAsync($"/api/v1/names/{nameId}/employers", new { employerName = "Acme again", employerNameId = business }));

        // The ones already chosen stay: the writer corrects the dates and the occupation around them.
        Assert.Equal(HttpStatusCode.OK, (await writer.PutAsync($"/api/v1/names/{nameId}/addresses/{address}",
            new { locationId = home, fromDate = "2021-05-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await writer.PutAsync($"/api/v1/names/{nameId}/employers/{employer}",
            new { employerName = "Acme", employerNameId = business, occupation = "Clerk" })).StatusCode);

        // A location that is not there is the body's, not the route's: 422.
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{nameId}/addresses", new { locationId = Guid.NewGuid() }), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task TheProfileRoutes_NeedTheNamesPermissions_AndTheAntiforgeryToken()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead, Permissions.NameRead]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreatePersonAsync(officer);
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(role, agency));

        await JsonAsync(await reader.GetAsync($"/api/v1/names/{nameId}/profile"));
        await JsonAsync(await reader.GetAsync($"/api/v1/names/{nameId}/proposed-updates"));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/v1/names/{nameId}/aliases", new { lastOrBusinessName = "No" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsync($"/api/v1/names/{nameId}/descriptors",
            new { effectiveDate = "2026-01-01", heightInches = 70 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/v1/name-proposed-updates/{Guid.NewGuid()}/resolve", new { applied = false })).StatusCode);

        officer.AntiforgeryToken = null;
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/names/{nameId}/emails", new { address = "a@example.org" }), HttpStatusCode.BadRequest)));
    }

    /// <summary>
    /// Proposed updates: listed with the SSN masked, as every name answer carries the name's own (issue #121). The save
    /// that applies one takes the proposal's number when sent its masked value and its id, and the proposal is then
    /// marked applied, only by the user holding the name's lock. Dismissing one needs no lock.
    /// </summary>
    [Fact]
    public async Task AProposedUpdate_IsListedMasked_AppliedUnderTheLock_OrDismissed()
    {
        var jurisdiction = Guid.NewGuid();
        await host.EnableNameAutoLinkingAsync(jurisdiction);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: jurisdiction));
        var last = $"Proposed{Guid.NewGuid():N}"[..16];
        var created = await JsonAsync(await officer.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI4412" }),
            HttpStatusCode.Created);
        var nameId = created.GetProperty("name").GetProperty("id").GetGuid();
        // The same person again, with more: automatic linking ends on the record and leaves the rest as proposals.
        await JsonAsync(await officer.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI4412", socialSecurityNumber = "321-54-9876",
        }));
        await JsonAsync(await officer.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI4412", heightInches = 70 }));

        var listed = await officer.GetAsync($"/api/v1/names/{nameId}/proposed-updates");
        var text = await listed.Content.ReadAsStringAsync();
        Assert.DoesNotContain("321-54-9876", text);
        Assert.DoesNotContain("321549876", text);
        var proposals = JsonDocument.Parse(text).RootElement.EnumerateArray().ToList();
        var withSsn = Assert.Single(proposals, p => p.GetProperty("values").GetProperty("socialSecurityNumber").GetString() is not null);
        Assert.Equal("***-**-9876", withSsn.GetProperty("values").GetProperty("socialSecurityNumber").GetString());
        var other = Assert.Single(proposals, p => p.GetProperty("id").GetGuid() != withSsn.GetProperty("id").GetGuid());

        // Marking it applied needs the lock, since its details are saved through the name's own save.
        var resolve = $"/api/v1/name-proposed-updates/{withSsn.GetProperty("id").GetGuid()}/resolve";
        await Problem.ReadAsync(await officer.PostAsync(resolve, new { applied = true }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        await JsonAsync(await officer.SaveAsync($"/api/v1/names/{nameId}", new
        {
            nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI4412",
            socialSecurityNumber = "***-**-9876", socialSecurityNumberProposalId = withSsn.GetProperty("id").GetGuid(),
        }));
        Assert.Equal("321-54-9876", await host.StoredNameSsnAsync(nameId));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync(resolve, new { applied = true })).StatusCode);

        // The other is dismissed, with no lock needed; neither waits any longer.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await officer.PostAsync($"/api/v1/name-proposed-updates/{other.GetProperty("id").GetGuid()}/resolve", new { applied = false })).StatusCode);
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/names/{nameId}/proposed-updates"))).EnumerateArray());
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/name-proposed-updates/{Guid.NewGuid()}/resolve", new { applied = false }),
            HttpStatusCode.NotFound);
    }

    /// <summary>
    /// The access review of PR 12a: with a proposal id, the save takes that proposal's SSN or refuses on the field, never
    /// falling back to the stored number. A proposal whose last four digits are the stored number's is still taken; another
    /// name's proposal, a mask that is not the proposal's, and a role that may not read the name are refused.
    /// </summary>
    [Fact]
    public async Task AProposalId_TakesThatProposalsNumber_OrIsRefused()
    {
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        const string role = RoleNames.Records;
        await host.EnableNameAutoLinkingAsync(jurisdiction);
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead, Permissions.NameWrite]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency, jurisdictionId: jurisdiction));
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(role, agency, jurisdictionId: jurisdiction));

        // The stored number and the proposal's share their last four digits, so their masks are the same.
        var (nameId, last, proposalId) = await NameWithProposedSsnAsync(officer, storedSsn: "123-45-9876", proposedSsn: "124-45-9876");
        var (otherId, _, othersProposal) = await NameWithProposedSsnAsync(officer, storedSsn: null, proposedSsn: "555-66-9876");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/names/{nameId}/lock")).StatusCode);
        object Save(Guid proposal, string ssn) => new
        {
            nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = $"F{last}",
            socialSecurityNumber = ssn, socialSecurityNumberProposalId = proposal,
        };

        foreach (var (client, body) in new (ApiClient, object)[]
                 {
                     (officer, Save(othersProposal, "***-**-9876")),   // another name's proposal
                     (officer, Save(proposalId, "***-**-0000")),       // not this proposal's mask
                     (officer, Save(Guid.NewGuid(), "***-**-9876")),   // no such proposal
                     (writer, Save(proposalId, "***-**-9876")),        // may not read the name's proposals
                 })
        {
            var refused = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/names/{nameId}", body), HttpStatusCode.BadRequest);
            Assert.True(refused.GetProperty("errors").TryGetProperty("SocialSecurityNumber", out _), refused.GetRawText());
            Assert.Equal("123-45-9876", await host.StoredNameSsnAsync(nameId));
        }

        await JsonAsync(await officer.SaveAsync($"/api/v1/names/{nameId}", Save(proposalId, "***-**-9876")));
        Assert.Equal("124-45-9876", await host.StoredNameSsnAsync(nameId));
        Assert.Null(await host.StoredNameSsnAsync(otherId));

        // A resolve says what happened to the update: an empty body dismisses nothing.
        var resolve = $"/api/v1/name-proposed-updates/{proposalId}/resolve";
        var silent = await Problem.ReadAsync(await officer.PostAsync(resolve, new { }), HttpStatusCode.BadRequest);
        Assert.True(silent.GetProperty("errors").TryGetProperty("Applied", out _), silent.GetRawText());
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync(resolve, new { applied = true })).StatusCode);

        // Once resolved, the proposal no longer waits: its number is not taken again.
        await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/names/{nameId}", Save(proposalId, "***-**-9876")), HttpStatusCode.BadRequest);

        // Another jurisdiction's user finds no such proposal.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        await Problem.ReadAsync(await elsewhere.PostAsync($"/api/v1/name-proposed-updates/{othersProposal}/resolve", new { applied = false }),
            HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A state identification number is matched as a create matches it: one another name holds is a 409 with that
    /// name, and goes through once the candidate is reviewed (with a reason when the agency asks for one).
    /// </summary>
    [Fact]
    public async Task AStateIdAnotherNameHolds_IsAPossibleDuplicate_UntilReviewed()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var sid = await host.AddPicklistItemAsync(agency, PicklistTypes.NameIdentifierType, "SID", "State identification number");
        var holder = await CreatePersonAsync(officer);
        var other = await CreatePersonAsync(officer);
        var number = $"{Random.Shared.Next(10_000_000, 99_999_999)}";
        await JsonAsync(await officer.PostAsync($"/api/v1/names/{holder}/identifiers", new { identifierTypeId = sid, value = number }));

        var duplicate = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{other}/identifiers",
            new { identifierTypeId = sid, value = number }), HttpStatusCode.Conflict);
        Assert.Equal("name.possible-duplicate", Problem.Code(duplicate));
        Assert.Contains(duplicate.GetProperty("matches").EnumerateArray(), m => m.GetProperty("candidate").GetProperty("nameId").GetGuid() == holder);
        Assert.DoesNotContain(number, duplicate.GetProperty("detail").GetString());

        var reviewed = await officer.PostAsync($"/api/v1/names/{other}/identifiers", new
        {
            identifierTypeId = sid, value = number, reviewedMatchNameIds = new[] { holder },
            notDuplicateReason = duplicate.GetProperty("reasonRequired").GetBoolean() ? "Twins, checked against the booking photos" : null,
        });
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
    }

    /// <summary>The names list's licence filter, in the POST search body only (the Names (web) list's identifier search).</summary>
    [Fact]
    public async Task TheNamesSearchBody_FindsANameByItsLicence()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var licence = $"TX{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var created = await JsonAsync(await officer.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = $"Lic{Guid.NewGuid():N}"[..12], firstName = "Al", driversLicenseNumber = licence,
        }), HttpStatusCode.Created);
        var nameId = created.GetProperty("name").GetProperty("id").GetGuid();

        var found = await JsonAsync(await officer.PostAsync("/api/v1/names/search", new { driversLicenseNumber = licence }));
        Assert.Equal(nameId, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // The GET still takes no licence: sent in the query string, it narrows nothing, so another name without it is listed.
        var otherLast = $"Oth{Guid.NewGuid():N}"[..12];
        var otherId = (await JsonAsync(await officer.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = otherLast }),
            HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var listed = await JsonAsync(await officer.GetAsync($"/api/v1/names?nameContains={otherLast}&driversLicenseNumber={licence}"));
        Assert.Equal(otherId, Assert.Single(listed.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.DoesNotContain(licence, new Modules.Records.UI.Api.NameSearchRequest(DriversLicenseNumber: licence).ToString());
    }

    /// <summary>
    /// Roadmap 1.13 PR 3a (D6): an alias's dates. A body carrying either date (even as null) replaces both; a body carrying
    /// neither, as the classic panel and older clients send, keeps the stored ones.
    /// </summary>
    [Fact]
    public async Task AnAliasesDates_AreKeptByABodyWithNeither_AndReplacedByOneWithEither()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var nameId = await CreateBusinessAsync(officer);
        var trade = await host.AddPicklistItemAsync(agency, PicklistTypes.AliasType, AliasTypes.TradeName, "Trade name (DBA)");
        var path = $"/api/v1/names/{nameId}/aliases";

        var added = await JsonAsync(await officer.PostAsync(path,
            new { aliasTypeId = trade, lastOrBusinessName = "Main St Pharmacy", fromDate = "2012-04-01", toDate = "2019-12-31" }));
        var itemId = added.GetProperty("itemId").GetGuid();
        static (string?, string?, string?) Shown(JsonElement profile, Guid itemId)
        {
            var alias = Single(profile, "aliases", itemId);
            static string? Date(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetDateTime().ToString("yyyy-MM-dd");
            return (alias.GetProperty("aliasTypeCode").GetString(), Date(alias.GetProperty("fromDate")), Date(alias.GetProperty("toDate")));
        }
        Assert.Equal((AliasTypes.TradeName, "2012-04-01", "2019-12-31"), Shown(added.GetProperty("profile"), itemId));

        var kept = await JsonAsync(await officer.PutAsync($"{path}/{itemId}", new { aliasTypeId = trade, lastOrBusinessName = "Main Street Pharmacy" }));
        Assert.Equal((AliasTypes.TradeName, "2012-04-01", "2019-12-31"), Shown(kept.GetProperty("profile"), itemId));

        // Added again with other dates (none, sent as such, included): refused, never answered with them dropped.
        var again = await Problem.ReadAsync(await officer.PostAsync(path,
            new { aliasTypeId = trade, lastOrBusinessName = "Main Street Pharmacy", toDate = (string?)null }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name.profile.duplicate", Problem.Code(again));
        Assert.Equal(itemId, (await JsonAsync(await officer.PostAsync(path,
            new { aliasTypeId = trade, lastOrBusinessName = "Main Street Pharmacy" }))).GetProperty("itemId").GetGuid());

        var replaced = await JsonAsync(await officer.PutAsync($"{path}/{itemId}",
            new { aliasTypeId = trade, lastOrBusinessName = "Main Street Pharmacy", toDate = (string?)null }));
        Assert.Equal((AliasTypes.TradeName, null, null), Shown(replaced.GetProperty("profile"), itemId));

        var backwards = await Problem.ReadAsync(await officer.PutAsync($"{path}/{itemId}",
            new { lastOrBusinessName = "Main Street Pharmacy", fromDate = "2020-01-01", toDate = "2019-01-01" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(backwards));
        Assert.True(backwards.GetProperty("errors").TryGetProperty("ToDate", out _), backwards.GetRawText());
    }

    /// <summary>Roadmap 1.13 PR 3a (D8): an identifier type must fit the kind of name, refused with its own code.</summary>
    [Fact]
    public async Task AnIdentifierType_ThatDoesNotFitTheName_Is422WithItsCode()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var person = await CreatePersonAsync(officer);
        var business = await CreateBusinessAsync(officer);
        var fein = await host.AddPicklistItemAsync(agency, PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein, "Federal employer identification number");
        var sid = await host.AddPicklistItemAsync(agency, PicklistTypes.NameIdentifierType, "SID", "State identification number");

        var onPerson = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{person}/identifiers",
            new { identifierTypeId = fein, value = "12-3456789", issuingAuthority = "IRS" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name.identifier.organization-type", Problem.Code(onPerson));
        var onBusiness = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/names/{business}/identifiers",
            new { identifierTypeId = sid, value = "TX12345678", issuingAuthority = "TX" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name.identifier.person-type", Problem.Code(onBusiness));
        Assert.DoesNotContain("12-3456789", onPerson.GetRawText());

        var saved = await JsonAsync(await officer.PostAsync($"/api/v1/names/{business}/identifiers",
            new { identifierTypeId = fein, value = "12-3456789", issuingAuthority = "IRS" }));
        Assert.Equal(OrganizationIdentifierTypes.Fein,
            Single(saved.GetProperty("profile"), "identifiers", saved.GetProperty("itemId").GetGuid()).GetProperty("identifierTypeCode").GetString());
    }

    /// <summary>A name with a proposed SSN waiting on it: created, then created again with the same FBI number, which the
    /// agency's automatic linking ends on the first, leaving the different SSN as a proposal.</summary>
    private async Task<(Guid NameId, string Last, Guid ProposalId)> NameWithProposedSsnAsync(ApiClient client, string? storedSsn, string proposedSsn)
    {
        var last = $"Prop{Guid.NewGuid():N}"[..14];
        var created = await JsonAsync(await client.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = $"F{last}", socialSecurityNumber = storedSsn,
        }), HttpStatusCode.Created);
        var nameId = created.GetProperty("name").GetProperty("id").GetGuid();
        var linked = await JsonAsync(await client.PostAsync("/api/v1/names", new
        {
            nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = $"F{last}", socialSecurityNumber = proposedSsn,
        }));
        Assert.True(linked.GetProperty("linkedToExisting").GetBoolean(), linked.GetRawText());
        var proposal = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/names/{nameId}/proposed-updates"))).EnumerateArray());
        return (nameId, last, proposal.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task TheOpenApiDocument_DescribesTheProfileRoutes()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        foreach (var route in new[] { "aliases", "dates-of-birth", "identifiers", "scars-marks-tattoos", "addresses", "emails", "employers" })
        {
            Assert.True(paths.GetProperty($"/api/v1/names/{{id}}/{route}").TryGetProperty("post", out _), route);
            var item = paths.GetProperty($"/api/v1/names/{{id}}/{route}/{{itemId}}");
            Assert.True(item.TryGetProperty("put", out _) && item.TryGetProperty("delete", out _), route);
        }
        Assert.True(paths.TryGetProperty("/api/v1/names/{id}/profile", out _));
        Assert.True(paths.TryGetProperty("/api/v1/names/{id}/descriptors", out _));
        Assert.True(paths.TryGetProperty("/api/v1/names/{id}/proposed-updates", out _));
        Assert.True(paths.TryGetProperty("/api/v1/name-proposed-updates/{proposalId}/resolve", out _));
    }

    private static JsonElement Single(JsonElement profile, string list, Guid itemId) =>
        Assert.Single(profile.GetProperty(list).EnumerateArray(), i => i.GetProperty("id").GetGuid() == itemId);

    private static async Task<Guid> CreateBusinessAsync(ApiClient client)
    {
        var created = await JsonAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Business", lastOrBusinessName = $"Acme {Guid.NewGuid():N}"[..20] }), HttpStatusCode.Created);
        return created.GetProperty("name").GetProperty("id").GetGuid();
    }
}
