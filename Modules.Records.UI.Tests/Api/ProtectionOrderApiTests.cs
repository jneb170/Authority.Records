using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.ProtectionOrders;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Protection orders through the HTTP API (roadmap 1.18, PR 4), end to end over the real host: entry, correction under
/// the lock and the version, the confidential details apart, the history, the name section, and who can see and do what
/// across agencies.
/// </summary>
public sealed class ProtectionOrderApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string HiddenPhone = "555-0199";
    private const string HiddenStreet = "14 Quiet Lane";

    [Fact]
    public async Task RecordsClerk_EntersLocksCorrectsReadsBackReleasesListsAndFindsItOnTheName()
    {
        var clerk = await host.CreateUserAsync(RoleNames.Records);
        using var client = await host.SignedInAsync(clerk);
        var (restrained, victim) = await PartiesAsync();
        var caseNumber = Unique("MAG");

        var created = await client.PostAsync("/api/v1/protection-orders", await CreateBodyAsync(client, restrained, victim, caseNumber));
        var result = await JsonAsync(created, HttpStatusCode.Created);
        var id = result.GetProperty("id").GetGuid();
        var recordNumber = result.GetProperty("recordNumber").GetInt64();
        Assert.Equal(JsonValueKind.Array, result.GetProperty("advisories").ValueKind);
        Assert.Equal($"/api/v1/protection-orders/{id}", created.Headers.Location?.OriginalString);

        var read = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.Equal(caseNumber, read.GetProperty("courtCaseNumber").GetString());
        Assert.Equal("Magistrate", read.GetProperty("receivedFrom").GetString());
        Assert.Equal("Date", read.GetProperty("expiryKind").GetString());
        Assert.Equal("NoServiceRecorded", read.GetProperty("serviceState").GetString());
        Assert.True(read.GetProperty("inForce").GetBoolean());
        var version = read.GetProperty("version").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/protection-orders/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/protection-orders/{id}/lock/renew")).StatusCode);

        var corrected = await CreateBodyAsync(client, restrained, victim, caseNumber, judge: "Hon. A. Reyes", partyIds: PartyIds(read));
        var saved = await JsonAsync(await client.PutAsync($"/api/v1/protection-orders/{id}", new { details = corrected.Details, expectedVersion = version }));
        Assert.Equal("Hon. A. Reyes", saved.GetProperty("judgeName").GetString());
        Assert.NotEqual(version, saved.GetProperty("version").GetGuid());
        Assert.True(saved.GetProperty("isLocked").GetBoolean());
        Assert.Equal(clerk.UserId, saved.GetProperty("lockedByUserId").GetGuid());

        // A save over the version the edit began with, once another save has moved it, is refused.
        var stale = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/protection-orders/{id}", new { details = corrected.Details, expectedVersion = version }), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));

        var lockState = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders/{id}/lock"));
        Assert.True(lockState.GetProperty("isLocked").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/protection-orders/{id}/lock")).StatusCode);

        var byNumber = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders/by-number/{recordNumber}"));
        Assert.Equal(id, byNumber.GetProperty("id").GetGuid());
        Assert.False(byNumber.GetProperty("isLocked").GetBoolean());

        var page = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders?search={Uri.EscapeDataString(caseNumber.ToLowerInvariant())}&status=InForce&status=Expired"));
        var row = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(id, row.GetProperty("id").GetGuid());
        Assert.Equal(restrained, row.GetProperty("restrainedPerson").GetProperty("nameId").GetGuid());
        Assert.Empty((await JsonAsync(await client.GetAsync(
            $"/api/v1/protection-orders?search={Uri.EscapeDataString(caseNumber)}&status=Terminated"))).GetProperty("items").EnumerateArray());

        var onName = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/names/{restrained}/protection-orders"))).EnumerateArray());
        Assert.Equal(id, onName.GetProperty("id").GetGuid());
        Assert.Equal("Restrained", onName.GetProperty("role").GetString());
    }

    [Fact]
    public async Task InvalidFields_Return400WithTheValidatorsFieldNames()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();
        var body = await CreateBodyAsync(client, restrained, victim, Unique("MAG"), courtName: "");

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/protection-orders", body), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty("Details.IssuingCourtName", out _), problem.GetRawText());

        // Lists sent as null are a 400 on their field, not a fault.
        var nullLists = await Problem.ReadAsync(await client.PostAsync("/api/v1/protection-orders", new
        {
            details = new { typeId = Guid.NewGuid(), issuingCourtName = "Court", issuedOn = Today(), receivedOn = Today(), parties = (object?)null, conditions = (object?)null, places = (object?)null },
            expiry = new { kind = "NotStated" },
        }), HttpStatusCode.BadRequest);
        foreach (var field in new[] { "Details.Parties", "Details.Conditions", "Details.Places" })
            Assert.True(nullLists.GetProperty("errors").TryGetProperty(field, out _), field + ": " + nullLists.GetRawText());

        // A history entry's body is keyed as the command takes it.
        var id = await CreateOrderAsync(client, restrained, victim);
        var noEntry = await Problem.ReadAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/service", new { }), HttpStatusCode.BadRequest);
        Assert.True(noEntry.GetProperty("errors").TryGetProperty("Entry", out _), noEntry.GetRawText());
        var noReason = await Problem.ReadAsync(
            await client.SendAsync(HttpMethod.Delete, $"/api/v1/protection-orders/{id}", new { reason = "" }), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(noReason)); // delete is supervisory: the clerk may not, whatever the reason
    }

    [Fact]
    public async Task AnOfficer_ReadsAndServes_ButMayNotEnterCorrectOrSeeTheConfidentialDetails()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(clerk, restrained, victim);

        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/protection-orders/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/protection-orders/options")).StatusCode);

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/protection-orders", await CreateBodyAsync(client, restrained, victim, Unique("MAG"))), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.GetAsync($"/api/v1/protection-orders/{id}/confidential"), HttpStatusCode.Forbidden)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/protection-orders/{id}/modifications", new
            {
                modification = new { modifiedOn = Today(), receivedOn = Today(), receivedFrom = "CourtOrClerk", summary = "Distance raised" },
            }), HttpStatusCode.Forbidden)));

        // Serving is an officer's: 201 with the entry, which the order then shows.
        var served = await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/service", new
        {
            entry = new { outcome = "Served", servedOn = Today(), servedByUserId = officer.UserId, place = "Front desk, police headquarters" },
        }), HttpStatusCode.Created);
        var entryId = served.GetProperty("id").GetGuid();
        var order = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.Equal("Served", order.GetProperty("serviceState").GetString());
        Assert.Equal(entryId, Assert.Single(order.GetProperty("history").GetProperty("service").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task AnotherAgencysOrder_IsNotFoundOnEveryRoute_WithNothingOfItInTheBody()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();
        var caseNumber = Unique("MAG");
        var id = await CreateOrderAsync(clerk, restrained, victim, caseNumber);
        var number = (await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}"))).GetProperty("recordNumber").GetInt64();

        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, ApiTestHost.AgencyB));
        var answers = new[]
        {
            await other.GetAsync($"/api/v1/protection-orders/{id}"),
            await other.GetAsync($"/api/v1/protection-orders/by-number/{number}"),
            await other.GetAsync($"/api/v1/protection-orders/{id}/confidential"),
            await other.GetAsync($"/api/v1/protection-orders/{id}/lock"),
            await other.PostAsync($"/api/v1/protection-orders/{id}/lock"),
            await other.PutAsync($"/api/v1/protection-orders/{id}", new { details = (await CreateBodyAsync(other, restrained, victim, caseNumber)).Details }),
            await other.PostAsync($"/api/v1/protection-orders/{id}/service", new { entry = new { outcome = "Served", servedOn = Today() } }),
            await other.PutAsync($"/api/v1/protection-orders/{id}/links", new { }),
        };
        foreach (var answer in answers)
        {
            var problem = await Problem.ReadAsync(answer, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(caseNumber, problem.GetRawText());
        }

        // The other agency's list and the person's section leave the order out.
        Assert.Empty((await JsonAsync(await other.GetAsync($"/api/v1/protection-orders?search={caseNumber}"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await other.GetAsync($"/api/v1/names/{victim}/protection-orders"))).EnumerateArray());

        // A name in another jurisdiction is not found.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await elsewhere.GetAsync($"/api/v1/names/{victim}/protection-orders"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task WithTheModuleSwitchedOff_EveryRouteIsRefused_WithNothingOfTheOrder()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var (restrained, victim) = await PartiesAsync();
        var caseNumber = Unique("MAG");
        var id = await CreateOrderAsync(clerk, restrained, victim, caseNumber);

        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var adminClient = await host.SignedInAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsync($"/api/v1/modules/{ModuleCatalog.ProtectionOrders}",
            new { enabled = false, expectedVersion = 0 })).StatusCode);

        // The module is switched off: 403 (`module-switched-off`), with nothing of the order in the body.
        foreach (var answer in new[]
        {
            await clerk.GetAsync($"/api/v1/protection-orders/{id}"),
            await clerk.GetAsync($"/api/v1/protection-orders?search={caseNumber}"),
            await clerk.PostAsync($"/api/v1/protection-orders/{id}/lock"),
            await clerk.GetAsync($"/api/v1/names/{victim}/protection-orders"),
        })
        {
            var problem = await Problem.ReadAsync(answer, HttpStatusCode.Forbidden);
            Assert.DoesNotContain(caseNumber, problem.GetRawText());
        }
    }

    [Fact]
    public async Task ALockHeldByAnother_Is409NamingThem_AndASupervisorTakesItOverForTheHolderShown()
    {
        var holder = await host.CreateUserAsync(RoleNames.Records);
        using var holding = await host.SignedInAsync(holder);
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(holding, restrained, victim);
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/protection-orders/{id}/lock")).StatusCode);

        // Another clerk's save and an officer's service are refused while the holder edits, naming them.
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var read = await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}"));
        var refused = await Problem.ReadAsync(await clerk.PutAsync($"/api/v1/protection-orders/{id}",
            new { details = (await CreateBodyAsync(clerk, restrained, victim, Unique("MAG"), partyIds: PartyIds(read))).Details }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.ownership", Problem.Code(refused));
        Assert.Equal(holder.UserId, refused.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Equal(holder.DisplayName, refused.GetProperty("lockedBy").GetProperty("displayName").GetString());
        Assert.Contains("protection order", refused.GetProperty("detail").GetString());

        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var serviceRefused = await Problem.ReadAsync(await officer.PostAsync($"/api/v1/protection-orders/{id}/service",
            new { entry = new { outcome = "Served", servedOn = Today(), servedByText = "Constable, Precinct 2" } }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.ownership", Problem.Code(serviceRefused));
        Assert.Equal(holder.UserId, serviceRefused.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(serviceRefused.GetProperty("canTakeOver").GetBoolean());

        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor);
        using var supervising = await host.SignedInAsync(supervisor);
        var advice = await JsonAsync(await supervising.GetAsync($"/api/v1/protection-orders/{id}/lock"));
        Assert.True(advice.GetProperty("canTakeOver").GetBoolean());

        // A takeover for a holder the screen no longer shows is refused; for the holder shown it goes through.
        var wrongHolder = await Problem.ReadAsync(await supervising.PostAsync($"/api/v1/protection-orders/{id}/lock/take-over",
            new { reason = "Court called with a correction", expectedHolderUserId = Guid.NewGuid() }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.takeover.conflict", Problem.Code(wrongHolder));
        Assert.Equal(HttpStatusCode.NoContent, (await supervising.PostAsync($"/api/v1/protection-orders/{id}/lock/take-over",
            new { reason = "Court called with a correction", expectedHolderUserId = holder.UserId })).StatusCode);

        var after = await JsonAsync(await supervising.GetAsync($"/api/v1/protection-orders/{id}/lock"));
        Assert.Equal(supervisor.UserId, after.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(after.GetProperty("canTakeOver").GetBoolean());

        // The former holder learns who took it.
        var lost = await Problem.ReadAsync(await holding.PostAsync($"/api/v1/protection-orders/{id}/lock/renew"), HttpStatusCode.Conflict);
        Assert.Equal(supervisor.UserId, lost.GetProperty("takenOver").GetProperty("userId").GetGuid());
    }

    /// <summary>
    /// Between a lock lapsing and the cleanup sweep releasing it, the order and its lock read as free (#449's open thread,
    /// which found the same gap here): the read and <c>GET /lock</c> report the lock as it stands, so another clerk's
    /// Modify takes it.
    /// </summary>
    [Fact]
    public async Task ALapsedLock_ReadsAsFree_BeforeTheSweep_AndAnotherClerkTakesIt()
    {
        var holder = await host.CreateUserAsync(RoleNames.Records);
        using var holding = await host.SignedInAsync(holder);
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(holding, restrained, victim);
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/protection-orders/{id}/lock")).StatusCode);

        var clerk = await host.CreateUserAsync(RoleNames.Records);
        using var clerking = await host.SignedInAsync(clerk);
        var live = await JsonAsync(await clerking.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.True(live.GetProperty("isLocked").GetBoolean());
        Assert.Equal(holder.UserId, live.GetProperty("lockedByUserId").GetGuid());

        await host.ExpireLockAsync("ProtectionOrders", id);

        var read = await JsonAsync(await clerking.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.False(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("lockedByUserId").ValueKind);
        var lockRead = await JsonAsync(await clerking.GetAsync($"/api/v1/protection-orders/{id}/lock"));
        Assert.False(lockRead.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, lockRead.GetProperty("lockedBy").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await clerking.PostAsync($"/api/v1/protection-orders/{id}/lock")).StatusCode);
        var taken = await JsonAsync(await clerking.GetAsync($"/api/v1/protection-orders/{id}/lock"));
        Assert.Equal(clerk.UserId, taken.GetProperty("lockedBy").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task TheHistory_IsRecordedAndWithdrawnThroughItsOwnRoutes()
    {
        var clerk = await host.CreateUserAsync(RoleNames.Records);
        using var client = await host.SignedInAsync(clerk);
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(client, restrained, victim);
        var other = await CreateOrderAsync(client, victim, restrained);

        var service = (await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/service",
            new { entry = new { outcome = "Served", servedOn = Today(), servedByUserId = clerk.UserId } }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/protection-orders/{id}/service/{service}/withdraw",
            new { reason = "Entered on the wrong order" })).StatusCode);
        var unknownEntry = await Problem.ReadAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/service/{Guid.NewGuid()}/withdraw",
            new { reason = "No such entry" }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(unknownEntry));

        var modification = (await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/modifications", new
        {
            modification = new { modifiedOn = Today(), receivedOn = Today(), receivedFrom = "CourtOrClerk", summary = "Distance raised to 1,000 feet" },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var advisories = await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/expiry", new
        {
            change = new
            {
                expiry = new { kind = "Date", expiresOn = Today().AddDays(120) },
                reason = "CourtExtended",
                receivedOn = Today(),
                receivedFrom = "CourtOrClerk",
            },
        }));
        Assert.Equal(JsonValueKind.Array, advisories.ValueKind);

        var custody = (await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/custody-notices", new
        {
            notice = new { kind = "Confined", occurredOn = Today(), receivedOn = Today(), receivedFrom = "OtherAgency" },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var link = (await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/related",
            new { link = new { otherOrderId = other, kind = "OtherSideOf" } }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // An order of another agency named in the body is refused as about the body, not the route's order.
        using var agencyB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, ApiTestHost.AgencyB));
        var elsewhere = await CreateOrderAsync(agencyB, restrained, victim);
        var notThere = await Problem.ReadAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/related",
            new { link = new { otherOrderId = elsewhere, kind = "Related" } }), HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain(elsewhere.ToString(), notThere.GetRawText());

        var incident = await CreateIncidentAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/v1/protection-orders/{id}/links", new { incidentId = incident })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await client.PutAsync($"/api/v1/protection-orders/{id}/links", new { incidentId = Guid.NewGuid() })).StatusCode);

        var termination = (await JsonAsync(await client.PostAsync($"/api/v1/protection-orders/{id}/terminations", new
        {
            termination = new { kind = "Vacated", effectiveOn = Today(), receivedOn = Today(), receivedFrom = "CourtOrClerk" },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var ended = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.Equal("Terminated", ended.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/protection-orders/{id}/terminations/{termination}/withdraw",
            new { reason = "Vacated order was for another case" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/protection-orders/{id}/custody-notices/{custody}/withdraw",
            new { reason = "Another person of that name" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/protection-orders/{id}/modifications/{modification}/withdraw",
            new { reason = "Recorded twice" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/protection-orders/{id}/related/{link}")).StatusCode);

        var read = await JsonAsync(await client.GetAsync($"/api/v1/protection-orders/{id}"));
        var history = read.GetProperty("history");
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(history.GetProperty("service").EnumerateArray()).GetProperty("withdrawal").ValueKind);
        Assert.Single(history.GetProperty("expiryChanges").EnumerateArray());
        Assert.Empty(history.GetProperty("relatedOrders").EnumerateArray());
        Assert.Equal(incident, read.GetProperty("linkedIncident").GetProperty("id").GetGuid());
        Assert.NotEqual("Terminated", read.GetProperty("status").GetString());
        Assert.Equal(Today().AddDays(120), DateOnly.Parse(read.GetProperty("expiresOn").GetString()!));
    }

    [Fact]
    public async Task TheConfidentialDetails_AreReadAndWrittenApart_AndNeverInTheOrder()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(clerk, restrained, victim);
        var order = await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}"));
        var protectedParty = order.GetProperty("parties").EnumerateArray().Single(p => p.GetProperty("role").GetString() == "Protected").GetProperty("id").GetGuid();
        var place = Assert.Single(order.GetProperty("places").EnumerateArray()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/protection-orders/{id}/confidential", new
        {
            contacts = new[] { new { partyId = protectedParty, address = new { street = HiddenStreet, city = "Austin", state = "TX", zip = "78701" }, phone = HiddenPhone } },
            places = new[] { new { placeId = place, description = "The blue house on the corner" } },
        })).StatusCode);

        var details = await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}/confidential"));
        var contact = Assert.Single(details.GetProperty("contacts").EnumerateArray());
        Assert.Equal(HiddenPhone, contact.GetProperty("phone").GetString());
        Assert.Equal(HiddenStreet, contact.GetProperty("address").GetProperty("street").GetString());

        // The order itself says only that they exist, to every reader.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var seen = await officer.GetAsync($"/api/v1/protection-orders/{id}");
        var text = await seen.Content.ReadAsStringAsync();
        Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("hasConfidentialDetails").GetBoolean());
        Assert.DoesNotContain(HiddenPhone, text);
        Assert.DoesNotContain(HiddenStreet, text);

        // A supervisor may correct the order but holds no confidential access by default.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await supervisor.PutAsync($"/api/v1/protection-orders/{id}/confidential", new { contacts = Array.Empty<object>(), places = Array.Empty<object>() }),
            HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task APlaceOfServiceNamingTheVictimsAddress_IsWithheldFromOthers_ButNeverFromWhoeverRecordedIt()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(clerk, restrained, victim);
        var order = await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}"));
        var protectedParty = order.GetProperty("parties").EnumerateArray().Single(p => p.GetProperty("role").GetString() == "Protected").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/protection-orders/{id}/confidential", new
        {
            contacts = new[] { new { partyId = protectedParty, address = new { street = HiddenStreet, city = "Austin", state = "TX", zip = "78701" } } },
            places = Array.Empty<object>(),
        })).StatusCode);

        // An officer records service at a place that names the victim's street, among other guesses. They see what they
        // wrote, so whether it matched tells them nothing.
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var serving = await host.SignedInAsync(officer);
        var place = $"12 Quiet Lane, then {HiddenStreet}, then 16 Quiet Lane";
        Assert.Equal(HttpStatusCode.Created, (await serving.PostAsync($"/api/v1/protection-orders/{id}/service",
            new { entry = new { outcome = "NotServed", servedOn = Today(), servedByUserId = officer.UserId, place } })).StatusCode);
        var own = Assert.Single((await JsonAsync(await serving.GetAsync($"/api/v1/protection-orders/{id}"))).GetProperty("history").GetProperty("service").EnumerateArray());
        Assert.Equal(place, own.GetProperty("place").GetString());
        Assert.False(own.GetProperty("placeWithheld").GetBoolean());

        // Every other reader without the confidential details has it withheld.
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var text = await (await colleague.GetAsync($"/api/v1/protection-orders/{id}")).Content.ReadAsStringAsync();
        var theirs = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("history").GetProperty("service").EnumerateArray());
        Assert.True(theirs.GetProperty("placeWithheld").GetBoolean());
        Assert.Equal(JsonValueKind.Null, theirs.GetProperty("place").ValueKind);
        Assert.DoesNotContain(HiddenStreet, text);
    }

    [Fact]
    public async Task ABodyNamingARecordThatIsNotThere_Is422_AndAConfidentialSaveWithAListLeftOut_Is400()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();

        // A party's name outside the jurisdiction: about the body, not the route.
        var missingName = await Problem.ReadAsync(await clerk.PostAsync("/api/v1/protection-orders",
            await CreateBodyAsync(clerk, restrained, Guid.NewGuid(), Unique("MAG"))), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("refused", Problem.Code(missingName));

        var id = await CreateOrderAsync(clerk, restrained, victim);
        var read = await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clerk.PutAsync($"/api/v1/protection-orders/{id}", new
        {
            details = (await CreateBodyAsync(clerk, Guid.NewGuid(), victim, Unique("MAG"))).Details,
        })).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await clerk.PutAsync($"/api/v1/protection-orders/{Guid.NewGuid()}", new
        {
            details = (await CreateBodyAsync(clerk, restrained, victim, Unique("MAG"), partyIds: PartyIds(read))).Details,
        }), HttpStatusCode.NotFound)));

        // A misspelt list is a 400, never a save that wipes the details.
        var misspelt = await Problem.ReadAsync(await clerk.PutAsync($"/api/v1/protection-orders/{id}/confidential",
            new { contact = Array.Empty<object>(), places = Array.Empty<object>() }), HttpStatusCode.BadRequest);
        Assert.True(misspelt.GetProperty("errors").TryGetProperty("Contacts", out _), misspelt.GetRawText());
    }

    [Fact]
    public async Task ASupervisor_DeletesWithAReasonAndRestores()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(clerk, restrained, victim);

        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var noReason = await Problem.ReadAsync(
            await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/protection-orders/{id}", new { reason = " " }), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("Reason", out _), noReason.GetRawText());

        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/protection-orders/{id}", new { reason = "Entered twice" })).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await supervisor.GetAsync($"/api/v1/protection-orders/{id}"), HttpStatusCode.NotFound)));

        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/protection-orders/{id}/restore"));
        Assert.Equal(id, restored.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync($"/api/v1/protection-orders/{id}")).StatusCode);
    }

    [Fact]
    public async Task ALinkTheWriterCannotSee_IsKept_WhateverTheySendForIt()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var (restrained, victim) = await PartiesAsync();
        var id = await CreateOrderAsync(clerk, restrained, victim);
        var incident = await CreateIncidentAsync(clerk);
        var other = await CreateIncidentAsync(clerk);
        var arrest = await CreateArrestAsync(supervisor);
        object Links(Guid? incidentId, Guid? arrestId) => new { incidentId, arrestId };
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/protection-orders/{id}/links", Links(incident, arrest))).StatusCode);

        // The incident is restricted from the clerk (sensitive, which a records clerk does not hold, and no part in it),
        // and the arrest is deleted, hidden from every reader: the order shows the clerk neither link.
        await host.RestrictRecordAsync(incident, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{arrest}")).StatusCode);
        var shown = await JsonAsync(await clerk.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("linkedIncident").ValueKind);
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("linkedArrest").ValueKind);

        // Sending back what it shows (none) keeps both, as does naming the hidden incident by its id; naming another
        // incident in its place is refused as about the body, saying nothing of the one kept.
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/protection-orders/{id}/links", Links(null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/protection-orders/{id}/links", Links(incident, null))).StatusCode);
        var replaced = await Problem.ReadAsync(
            await clerk.PutAsync($"/api/v1/protection-orders/{id}/links", Links(other, null)), HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain(incident.ToString(), replaced.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var replacedArrest = await Problem.ReadAsync(await clerk.PutAsync($"/api/v1/protection-orders/{id}/links",
            Links(null, await CreateArrestAsync(supervisor))), HttpStatusCode.UnprocessableEntity);
        Assert.DoesNotContain(arrest.ToString(), replacedArrest.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // The supervisor, who may see the restricted incident, still reads it; the arrest comes back with its restore.
        var kept = await JsonAsync(await supervisor.GetAsync($"/api/v1/protection-orders/{id}"));
        Assert.Equal(incident, kept.GetProperty("linkedIncident").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("linkedArrest").ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.PostAsync($"/api/v1/arrests/{arrest}/restore")).StatusCode);
        Assert.Equal(arrest, (await JsonAsync(await supervisor.GetAsync($"/api/v1/protection-orders/{id}")))
            .GetProperty("linkedArrest").GetProperty("id").GetGuid());

        // A deleted incident is hidden from every reader, the supervisor too (its read model keeps the row, marked deleted):
        // the link is kept whatever is sent for it, and comes back with the restore.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/protection-orders/{id}/links", Links(other, arrest))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{other}")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await supervisor.GetAsync($"/api/v1/protection-orders/{id}"))).GetProperty("linkedIncident").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/protection-orders/{id}/links", Links(null, arrest))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await supervisor.PutAsync($"/api/v1/protection-orders/{id}/links", Links(incident, arrest))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.PostAsync($"/api/v1/incidents/{other}/restore")).StatusCode);
        Assert.Equal(other, (await JsonAsync(await supervisor.GetAsync($"/api/v1/protection-orders/{id}")))
            .GetProperty("linkedIncident").GetProperty("id").GetGuid());

        // A link the writer can see is still theirs to clear.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/protection-orders/{id}/links", Links(other, null))).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await supervisor.GetAsync($"/api/v1/protection-orders/{id}"))).GetProperty("linkedArrest").ValueKind);
    }

    [Fact]
    public async Task AnEmptyNameSection_AddsNoViewOfTheName_AndAnUnknownNameIsNotFound()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        using var officer = await host.SignedInAsync(officerAccount);
        var (person, _) = await PartiesAsync();

        var unknown = Guid.NewGuid();
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/names/{person}/protection-orders"))).EnumerateArray());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.GetAsync($"/api/v1/names/{unknown}/protection-orders"), HttpStatusCode.NotFound)));

        // Each read is the section's own Search row, naming the id asked; neither reads the name, so no View of it is added.
        // The unknown name's row says it was not found, as the View it replaces did.
        var rows = await host.AuditRowsForAsync(officerAccount.UserId);
        Assert.DoesNotContain(rows, r => r.RequestName == "GetNameByIdQuery");
        var searches = rows.Where(r => r.RequestName == "GetProtectionOrdersForNameQuery").ToDictionary(r => r.AggregateId, r => r.Outcome);
        Assert.Equal(2, searches.Count);
        Assert.Equal("Succeeded", searches[person]);
        Assert.Equal("NotFound", searches[unknown]);
    }

    [Fact]
    public async Task TheDocument_ListsTheRoutes_WithTheEnumerationsAsStrings()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");
        foreach (var path in new[]
        {
            "/api/v1/protection-orders", "/api/v1/protection-orders/{id}", "/api/v1/protection-orders/by-number/{recordNumber}",
            "/api/v1/protection-orders/{id}/confidential", "/api/v1/protection-orders/{id}/lock/take-over",
            "/api/v1/protection-orders/{id}/service", "/api/v1/protection-orders/{id}/links", "/api/v1/names/{id}/protection-orders",
        })
            Assert.True(paths.TryGetProperty(path, out _), path);

        // The create's 201 is the full result (id, record number, advisories), which the screen needs to open the new
        // order: one schema, never the record-number-only body a second 201 would put in its place.
        var created = paths.GetProperty("/api/v1/protection-orders").GetProperty("post").GetProperty("responses").GetProperty("201")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.EndsWith("/CreateProtectionOrderResult", created);
        var result = document.GetProperty("components").GetProperty("schemas").GetProperty("CreateProtectionOrderResult");
        Assert.Contains(result.GetProperty("required").EnumerateArray(), r => r.GetString() == "id");

        var status = document.GetProperty("components").GetProperty("schemas").GetProperty("ProtectionOrderStatus");
        Assert.Contains(status.GetProperty("enum").EnumerateArray(), v => v.GetString() == "Terminated");
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..20];

    /// <summary>Two people in the name index, made by an officer (who may add names).</summary>
    private async Task<(Guid Restrained, Guid Victim)> PartiesAsync()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        return (await CreatePersonAsync(officer), await CreatePersonAsync(officer));
    }

    internal static async Task<Guid> CreateOrderAsync(ApiClient client, Guid restrained, Guid victim, string? caseNumber = null) =>
        (await JsonAsync(await client.PostAsync("/api/v1/protection-orders",
            await CreateBodyAsync(client, restrained, victim, caseNumber ?? Unique("MAG"))), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static IReadOnlyDictionary<string, Guid> PartyIds(JsonElement order) =>
        order.GetProperty("parties").EnumerateArray().ToDictionary(p => p.GetProperty("role").GetString()!, p => p.GetProperty("id").GetGuid());

    /// <summary>
    /// A Texas magistrate's order for emergency protection, issued yesterday and expiring in 75 days, in a create body;
    /// with <paramref name="partyIds"/>, the parties keep their ids, as a correction sends them.
    /// </summary>
    private static async Task<OrderBody> CreateBodyAsync(
        ApiClient client, Guid restrained, Guid victim, string caseNumber, string? judge = null, string courtName = "Magistrate, Precinct 2",
        IReadOnlyDictionary<string, Guid>? partyIds = null)
    {
        var options = await JsonAsync(await client.GetAsync("/api/v1/protection-orders/options"));
        Guid Option(string list, string value) =>
            options.GetProperty(list).EnumerateArray().Single(o => o.GetProperty("value").GetString() == value).GetProperty("id").GetGuid();

        var today = Today();
        var details = new
        {
            typeId = Option("types", TexasProtectionOrderTypes.EmergencyProtection),
            issuingCourtName = courtName,
            courtCaseNumber = caseNumber,
            judgeName = judge,
            issuedOn = today.AddDays(-1),
            receivedOn = today,
            receivedFrom = "Magistrate",
            parties = new object[]
            {
                new { partyId = partyIds?.GetValueOrDefault("Restrained"), role = "Restrained", nameId = restrained },
                new { partyId = partyIds?.GetValueOrDefault("Protected"), role = "Protected", nameId = victim, relationshipId = Option("relationships", "Spouse") },
            },
            conditions = new object[] { new { conditionId = Option("conditions", NcicProtectionOrderConditions.StayAway), appliesTo = "RestrainedPerson", details = "500 feet of the residence" } },
            places = new object[] { new { kind = "Residence", minimumDistance = 500, distanceUnit = "Feet" } },
        };
        return new OrderBody(details, new { kind = "Date", expiresOn = today.AddDays(75) });
    }

    /// <summary>A create body: the order's details and its expiry, as <c>CreateProtectionOrderCommand</c> takes them.</summary>
    private sealed record OrderBody(object Details, object Expiry);
}
