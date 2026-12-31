using System.Net;
using System.Reflection;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;
using Modules.Records.UI.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Warrants through the HTTP API (roadmap 1.16, PR 4), end to end over the real host: entry, correction under the lock and
/// the version, the history and its withdrawals, service by arrest, the name section and the name list's markers, sealed
/// warrants under either notice setting, and who can see and do what across agencies and roles.
/// </summary>
public sealed class WarrantApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task RecordsClerk_EntersLocksCorrectsReadsBackReleasesListsAndFindsItOnTheName()
    {
        var clerk = await host.CreateUserAsync(RoleNames.Records);
        using var client = await host.SignedInAsync(clerk);
        var subject = await PersonAsync();
        var number = Unique("CPF");

        var created = await client.PostAsync("/api/v1/warrants", await CreateBodyAsync(client, subject, number));
        var result = await JsonAsync(created, HttpStatusCode.Created);
        var id = result.GetProperty("id").GetGuid();
        var recordNumber = result.GetProperty("recordNumber").GetInt64();
        Assert.Equal(JsonValueKind.Array, result.GetProperty("advisories").ValueKind);
        Assert.Equal($"/api/v1/warrants/{id}", created.Headers.Location?.OriginalString);

        var read = await JsonAsync(await client.GetAsync($"/api/v1/warrants/{id}"));
        Assert.Equal(number, read.GetProperty("warrantNumber").GetString());
        Assert.Equal("Active", read.GetProperty("status").GetString());
        Assert.Equal("Misdemeanor", read.GetProperty("level").GetString());
        Assert.Equal("InStatePickupOnly", read.GetProperty("extradition").GetString());
        Assert.Equal("D", read.GetProperty("extraditionCode").GetString());
        Assert.Equal("Amount", read.GetProperty("bond").GetProperty("kind").GetString());
        Assert.Equal(NcicCautionCodes.ArmedAndDangerous, Assert.Single(read.GetProperty("cautions").EnumerateArray()).GetProperty("value").GetString());
        Assert.Equal(subject, read.GetProperty("subject").GetProperty("nameId").GetGuid());
        Assert.EndsWith("confirm before acting.", read.GetProperty("statusSentence").GetString());
        var version = read.GetProperty("version").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/warrants/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/warrants/{id}/lock/renew")).StatusCode);

        var corrected = await DetailsAsync(client, subject, number, judge: "Hon. A. Reyes");
        var saved = await JsonAsync(await client.PutAsync($"/api/v1/warrants/{id}", new { details = corrected, expectedVersion = version }));
        Assert.Equal("Hon. A. Reyes", saved.GetProperty("judgeName").GetString());
        Assert.NotEqual(version, saved.GetProperty("version").GetGuid());
        Assert.Equal(JsonValueKind.Array, saved.GetProperty("advisories").ValueKind);
        Assert.True(saved.GetProperty("isLocked").GetBoolean());
        Assert.Equal(clerk.UserId, saved.GetProperty("lockedByUserId").GetGuid());

        // A save over the version the edit began with, once another save has moved it, is refused.
        var stale = await Problem.ReadAsync(
            await client.PutAsync($"/api/v1/warrants/{id}", new { details = corrected, expectedVersion = version }), HttpStatusCode.Conflict);
        Assert.Equal("concurrency", Problem.Code(stale));

        Assert.True((await JsonAsync(await client.GetAsync($"/api/v1/warrants/{id}/lock"))).GetProperty("isLocked").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/warrants/{id}/lock")).StatusCode);

        var byNumber = await JsonAsync(await client.GetAsync($"/api/v1/warrants/by-number/{recordNumber}"));
        Assert.Equal(id, byNumber.GetProperty("id").GetGuid());
        Assert.False(byNumber.GetProperty("isLocked").GetBoolean());

        // The number travels only in a body, matched ignoring case; the GET filters by everything else.
        var found = await JsonAsync(await client.PostAsync("/api/v1/warrants/search", new { search = number.ToLowerInvariant(), status = new[] { "Active" } }));
        var row = Assert.Single(found.GetProperty("items").EnumerateArray());
        Assert.Equal(id, row.GetProperty("id").GetGuid());
        Assert.Equal("Active", row.GetProperty("status").GetString());
        Assert.Empty((await JsonAsync(await client.PostAsync("/api/v1/warrants/search", new { search = number, status = new[] { "Served" } })))
            .GetProperty("items").EnumerateArray());
        var bySubject = await JsonAsync(await client.GetAsync($"/api/v1/warrants?subjectNameId={subject}&status=Active&checkPending=true&sort=num"));
        Assert.Equal(id, Assert.Single(bySubject.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // The name record's section and the name list's marker.
        var onName = Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray());
        Assert.Equal(id, onName.GetProperty("id").GetGuid());
        Assert.False(onName.GetProperty("restricted").GetBoolean());
        Assert.True(onName.GetProperty("isActive").GetBoolean());
        var other = await PersonAsync();
        var marker = Assert.Single((await JsonAsync(await client.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject, other } })))
            .EnumerateArray());
        Assert.Equal(subject, marker.GetProperty("nameId").GetGuid());
        Assert.Equal(1, marker.GetProperty("activeCount").GetInt32());
        Assert.False(marker.GetProperty("restricted").GetBoolean());
        Assert.Empty((await JsonAsync(await client.GetAsync($"/api/v1/names/{other}/warrants"))).EnumerateArray());
    }

    [Fact]
    public async Task InvalidFields_Return400WithTheValidatorsFieldNames_AndALeftOutChoiceIsNotDefaulted()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var subject = await PersonAsync();

        var problem = await Problem.ReadAsync(await client.PostAsync("/api/v1/warrants",
            await CreateBodyAsync(client, subject, Unique("CPF"), courtName: "")), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(problem.GetProperty("errors").TryGetProperty("Details.IssuingCourtName", out _), problem.GetRawText());

        // A charge list sent as null is a 400 on its field, not a fault.
        var details = await DetailsAsync(client, subject, Unique("CPF"));
        var noCharges = await Problem.ReadAsync(await client.PostAsync("/api/v1/warrants",
            new { details = With(details, "charges", null) }), HttpStatusCode.BadRequest);
        Assert.True(noCharges.GetProperty("errors").TryGetProperty("Details.Charges", out _), noCharges.GetRawText());

        // The level and extradition decide the NCIC extradition code: left out, the body is refused rather than read as
        // "felony, full extradition".
        foreach (var field in new[] { "level", "extradition" })
            Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
                await client.PostAsync("/api/v1/warrants", new { details = Without(details, field) }), HttpStatusCode.BadRequest)));

        // History bodies are flat; their validators key the fields as Input.<field>.
        var id = await CreateWarrantAsync(client, subject);
        var noArrest = await Problem.ReadAsync(await client.PostAsync($"/api/v1/warrants/{id}/service",
            new { method = "Arrested", servedAt = DateTimeOffset.UtcNow, byText = "Deputy Ames" }), HttpStatusCode.BadRequest);
        Assert.True(noArrest.GetProperty("errors").TryGetProperty("Input.ArrestId", out _), noArrest.GetRawText());

        // A closing entry, a service or a confirmation without what it means is refused, never recorded as the first choice.
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await client.PostAsync($"/api/v1/warrants/{id}/status",
            new { effectiveOn = Today(), learnedOn = Today(), learnedFrom = "Court" }), HttpStatusCode.BadRequest)));
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await client.PostAsync($"/api/v1/warrants/{id}/service",
            new { servedAt = DateTimeOffset.UtcNow, byText = "Deputy Ames" }), HttpStatusCode.BadRequest)));
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(await client.PostAsync($"/api/v1/warrants/{id}/confirmations",
            new { confirmedAt = DateTimeOffset.UtcNow, with = "Court" }), HttpStatusCode.BadRequest)));
        Assert.Equal("Active", (await JsonAsync(await client.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("status").GetString());

        var noReason = await Problem.ReadAsync(await client.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = " " }), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("Reason", out _), noReason.GetRawText());

        var tooMany = await Problem.ReadAsync(await client.PostAsync("/api/v1/warrants/active-for-names",
            new { nameIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() }), HttpStatusCode.BadRequest);
        Assert.True(tooMany.GetProperty("errors").TryGetProperty("NameIds", out _), tooMany.GetRawText());

        var badPage = await Problem.ReadAsync(await client.GetAsync("/api/v1/warrants?pageSize=100000"), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(badPage));
    }

    [Fact]
    public async Task AnOfficer_ReadsConfirmsAttemptsAndServes_ButMayNotEnterCloseOrValidate()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var subject = await PersonAsync();
        var id = await CreateWarrantAsync(clerk, subject);
        var options = await JsonAsync(await clerk.GetAsync("/api/v1/warrants/options"));

        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/warrants/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/warrants/options")).StatusCode);

        foreach (var answer in new[]
        {
            await client.PostAsync("/api/v1/warrants", await CreateBodyAsync(client, subject, Unique("CPF"))),
            await client.PostAsync($"/api/v1/warrants/{id}/lock"),
            await client.PostAsync($"/api/v1/warrants/{id}/status", Recall()),
            await client.PostAsync($"/api/v1/warrants/{id}/checks", new { }),
            await client.PostAsync($"/api/v1/warrants/{id}/validations", new { validatedOn = Today(), contactKind = "Clerk", outcome = "StillValid" }),
            await client.PostAsync($"/api/v1/warrants/{id}/state-file", new { kind = "Entered", on = Today(), byUserId = officer.UserId }),
            await client.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = "Court order" }),
        })
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(answer, HttpStatusCode.Forbidden)));

        // Serving is an officer's: confirmation, attempt and service, each 201 with its entry, which the warrant then shows.
        var confirmation = (await JsonAsync(await client.PostAsync($"/api/v1/warrants/{id}/confirmations", new
        {
            confirmedAt = DateTimeOffset.UtcNow.AddMinutes(-20), with = "Clerk", outcome = "Confirmed", withWhom = "Night clerk",
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/v1/warrants/{id}/attempts", new
        {
            attemptedAt = DateTimeOffset.UtcNow.AddMinutes(-15), resultId = Option(options, "attemptResults"), byUserId = officer.UserId,
            addressTried = "200 Elm St",
        })).StatusCode);
        var service = (await JsonAsync(await client.PostAsync($"/api/v1/warrants/{id}/service", new
        {
            method = "Surrendered", servedAt = DateTimeOffset.UtcNow.AddMinutes(-5), byUserId = officer.UserId, confirmationId = confirmation,
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var warrant = await JsonAsync(await client.GetAsync($"/api/v1/warrants/{id}"));
        Assert.Equal("Served", warrant.GetProperty("status").GetString());
        var served = Assert.Single(warrant.GetProperty("history").GetProperty("services").EnumerateArray());
        Assert.Equal(service, served.GetProperty("id").GetGuid());
        Assert.Equal("Surrendered", served.GetProperty("method").GetString());

        // Withdrawing a service makes the warrant active again: a records task, not an officer's.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/warrants/{id}/service/{service}/withdraw", new { reason = "Wrong warrant" }), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task ADispatcher_RecordsARecallAtNight_ButNoOtherClosing()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var id = await CreateWarrantAsync(clerk, await PersonAsync());

        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await dispatcher.PostAsync($"/api/v1/warrants/{id}/status", new
        {
            kind = "ReturnedUnserved", effectiveOn = Today(), learnedOn = Today(), learnedFrom = "Court",
        }), HttpStatusCode.Forbidden)));

        var recalled = await JsonAsync(await dispatcher.PostAsync($"/api/v1/warrants/{id}/status", Recall()), HttpStatusCode.Created);
        Assert.NotEqual(Guid.Empty, recalled.GetProperty("entryId").GetGuid());
        Assert.False(recalled.GetProperty("stateFileClearPending").GetBoolean());
        Assert.Equal("Recalled", (await JsonAsync(await dispatcher.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("status").GetString());

        // A second closing is refused while one stands.
        Assert.Equal("warrant.closed", Problem.Code(await Problem.ReadAsync(
            await dispatcher.PostAsync($"/api/v1/warrants/{id}/status", Recall()), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task ServiceByArrest_LinksTheArrestAndClosesTheWarrant_AndAnotherPersonsArrestCannotServeIt()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var subject = await PersonAsync();
        // Issued before the arrest helper's fixed date (20 November 2026), which an arrest that serves it cannot precede.
        var id = await CreateWarrantAsync(clerk, subject, issuedOn: new DateOnly(2026, 11, 1));

        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var draft = await CreateArrestAsync(client, subject);
        var otherPerson = await FinalizedArrestAsync(client, await CreatePersonAsync(client));
        var arrest = await FinalizedArrestAsync(client, subject);

        object ServeWith(Guid arrestId) => new { method = "Arrested", arrestId, servedAt = DateTimeOffset.UtcNow, byUserId = officer.UserId };
        Assert.Equal("warrant.service.other-person", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/warrants/{id}/service", ServeWith(otherPerson)), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("warrant.invalid", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/warrants/{id}/service", ServeWith(draft)), HttpStatusCode.UnprocessableEntity)));
        // An arrest that is not there is about the body, not the route's warrant.
        Assert.Equal("refused", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/warrants/{id}/service", ServeWith(Guid.NewGuid())), HttpStatusCode.UnprocessableEntity)));

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/v1/warrants/{id}/service", ServeWith(arrest))).StatusCode);

        var warrant = await JsonAsync(await client.GetAsync($"/api/v1/warrants/{id}"));
        Assert.Equal("Served", warrant.GetProperty("status").GetString());
        Assert.Equal(arrest, Assert.Single(warrant.GetProperty("history").GetProperty("services").EnumerateArray())
            .GetProperty("arrest").GetProperty("id").GetGuid());
        Assert.Equal(id, Assert.Single((await JsonAsync(await client.GetAsync($"/api/v1/arrests/{arrest}/warrants"))).EnumerateArray())
            .GetProperty("id").GetGuid());
        Assert.Empty((await JsonAsync(await client.GetAsync($"/api/v1/arrests/{otherPerson}/warrants"))).EnumerateArray());
        Assert.Empty((await JsonAsync(await client.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }))).EnumerateArray());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await client.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/warrants"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task AnotherAgencysWarrant_IsNotFoundOnEveryRoute_WithNothingOfItInTheBody()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var subject = await PersonAsync();
        var number = Unique("CPF");
        var id = await CreateWarrantAsync(clerk, subject, number);
        var recordNumber = (await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("recordNumber").GetInt64();
        var attempt = await RecordAttemptAsync(clerk, id);

        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, ApiTestHost.AgencyB));
        using var otherSupervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        await AssertNotFoundEverywhereAsync(other, otherSupervisor, id, recordNumber, attempt, number, subject, sealer: other);

        // The other agency's lists, the person's section and the marker leave the warrant out.
        Assert.Empty((await JsonAsync(await other.PostAsync("/api/v1/warrants/search", new { search = number }))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await other.GetAsync($"/api/v1/warrants?subjectNameId={subject}"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await other.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray());
        Assert.Empty((await JsonAsync(await other.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }))).EnumerateArray());

        // A name in another jurisdiction is not found.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await elsewhere.GetAsync($"/api/v1/names/{subject}/warrants"), HttpStatusCode.NotFound)));
    }

    [Fact]
    public async Task ASealedWarrant_DropsOutOfAPinnedList_AndCannotBePinnedByAReaderWhoMayNotSeeIt()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var number = Unique("PINSEAL");
        var id = await CreateWarrantAsync(clerk, await PersonAsync(), number);
        var route = $"/api/v1/me/pins/Warrant/{id}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync(route, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync(route, new { })).StatusCode);
        Assert.Equal(number, Assert.Single((await JsonAsync(await supervisor.GetAsync("/api/v1/me/pins"))).GetProperty("items").EnumerateArray())
            .GetProperty("identifier").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = "Sealed indictment" })).StatusCode);

        // The supervisor may not read sealed warrants: the pin is gone from their list without a word, and pinning is refused as for no warrant.
        var list = await supervisor.GetAsync("/api/v1/me/pins");
        var text = await list.Content.ReadAsStringAsync();
        Assert.Empty(JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray());
        Assert.DoesNotContain(number, text);
        await Problem.ReadAsync(await supervisor.GetAsync(route), HttpStatusCode.NotFound);
        var sealedRefusal = await Problem.ReadAsync(await supervisor.PutAsync(route, new { }), HttpStatusCode.NotFound);
        var absentRefusal = await Problem.ReadAsync(await supervisor.PutAsync($"/api/v1/me/pins/Warrant/{Guid.NewGuid()}", new { }), HttpStatusCode.NotFound);
        Assert.Equal(absentRefusal.GetProperty("detail").GetString(), sealedRefusal.GetProperty("detail").GetString());
        Assert.DoesNotContain(number, sealedRefusal.GetRawText());
        // Whoever may read sealed warrants keeps theirs.
        Assert.Equal(id, Assert.Single((await JsonAsync(await clerk.GetAsync("/api/v1/me/pins"))).GetProperty("items").EnumerateArray()).GetProperty("recordId").GetGuid());
    }

    [Fact]
    public async Task ASealedWarrant_IsAbsentWithoutTheSealedPermission_AndOnlyARestrictedNoticeIsOnTheName()
    {
        var agency = Guid.NewGuid();
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var subject = await PersonAsync();
        var number = Unique("SEAL");
        var id = await CreateWarrantAsync(clerk, subject, number);
        var recordNumber = (await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("recordNumber").GetInt64();
        var attempt = await RecordAttemptAsync(clerk, id);
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = "Sealed indictment" })).StatusCode);
        Assert.True((await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("isSealed").GetBoolean());

        // A supervisor and an officer of the agency read warrants, but not sealed ones: every route answers as for no warrant.
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await AssertNotFoundEverywhereAsync(officer, supervisor, id, recordNumber, attempt, number, subject);
        Assert.Empty((await JsonAsync(await supervisor.PostAsync("/api/v1/warrants/search", new { search = number }))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await supervisor.GetAsync($"/api/v1/warrants?subjectNameId={subject}"))).GetProperty("items").EnumerateArray());

        // Naming the sealed warrant as the one that supersedes another reads exactly as naming none.
        var other = await CreateWarrantAsync(clerk, await PersonAsync());
        object Superseded(Guid later) => new { kind = "Superseded", effectiveOn = Today(), learnedOn = Today(), learnedFrom = "Court", supersededByWarrantId = later };
        var bySealed = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/warrants/{other}/status", Superseded(id)), HttpStatusCode.UnprocessableEntity);
        var byNone = await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/warrants/{other}/status", Superseded(Guid.NewGuid())), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(Problem.Code(byNone), Problem.Code(bySealed));
        Assert.Equal(byNone.GetProperty("detail").GetString(), bySealed.GetProperty("detail").GetString());
        Assert.DoesNotContain(number, bySealed.GetRawText());

        // Under the default RestrictedNotice: the name section says only that one is on file, and the marker that it is restricted.
        var section = await officer.GetAsync($"/api/v1/names/{subject}/warrants");
        var sectionText = await section.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, section.StatusCode);
        var notice = Assert.Single(JsonDocument.Parse(sectionText).RootElement.EnumerateArray());
        Assert.True(notice.GetProperty("restricted").GetBoolean());
        foreach (var withheld in new[] { "id", "recordNumber", "warrantNumber", "typeLabel", "issuingCourtName", "issuedOn", "level", "bond" })
            Assert.Equal(JsonValueKind.Null, notice.GetProperty(withheld).ValueKind);
        Assert.Empty(notice.GetProperty("offenses").EnumerateArray());
        Assert.Empty(notice.GetProperty("cautions").EnumerateArray());
        Assert.DoesNotContain(number, sectionText);
        Assert.DoesNotContain(id.ToString(), sectionText);
        var marker = Assert.Single((await JsonAsync(await officer.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }))).EnumerateArray());
        Assert.True(marker.GetProperty("restricted").GetBoolean());
        Assert.Equal(0, marker.GetProperty("activeCount").GetInt32());

        // The records clerk, who holds the sealed-warrant permission, sees it everywhere.
        Assert.Equal(id, Assert.Single((await JsonAsync(await clerk.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(id, Assert.Single((await JsonAsync(await clerk.PostAsync("/api/v1/warrants/search", new { search = number }))).GetProperty("items").EnumerateArray())
            .GetProperty("id").GetGuid());

        // Under Hidden it leaves no trace for the others: no notice, no marker.
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.SealedWarrantNotice, SealedWarrantNoticeModes.Hidden);
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray());
        Assert.Empty((await JsonAsync(await officer.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }))).EnumerateArray());

        // Unsealed by the clerk, it is an ordinary warrant again.
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{id}/unseal")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/warrants/{id}")).StatusCode);
    }

    [Fact]
    public async Task TheNameSection_GivesOneRestrictedNoticeHoweverManyAreSealed_AndTheAccessRowNamesEachOne()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var subject = await PersonAsync();
        var sealedIds = new[] { await CreateWarrantAsync(clerk, subject), await CreateWarrantAsync(clerk, subject) };
        foreach (var sealedId in sealedIds)
            Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{sealedId}/seal", new { reason = "Sealed indictment" })).StatusCode);
        var open = await CreateWarrantAsync(clerk, subject);

        // An officer reads warrants but not sealed ones: one restricted item, whatever the number behind it, then the open one.
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(officerAccount);
        var section = await officer.GetAsync($"/api/v1/names/{subject}/warrants");
        var text = await section.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, section.StatusCode);
        var items = JsonDocument.Parse(text).RootElement.EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.True(items[0].GetProperty("restricted").GetBoolean());
        Assert.False(items[0].GetProperty("isSealed").GetBoolean());
        Assert.Equal(open, items[1].GetProperty("id").GetGuid());
        Assert.False(items[1].GetProperty("isSealed").GetBoolean());
        foreach (var sealedId in sealedIds)
            Assert.DoesNotContain(sealedId.ToString(), text, StringComparison.OrdinalIgnoreCase);

        // The access row still names every warrant the answer stood for, each sealed one by its id (1.3 D17, D21), and
        // counts warrants, not items.
        var row = Assert.Single(await host.AuditRowsForAsync(officerAccount.UserId), r => r.RequestName == "GetWarrantsForNameQuery");
        Assert.Equal(3, row.SubjectCount);
        var named = (await host.AuditSubjectsAsync(row.Id)).Select(s => s.RecordId).ToHashSet();
        Assert.Equal(new HashSet<Guid?> { subject, sealedIds[0], sealedIds[1], open }, named);

        // The records clerk holds warrant.confidential: the warrants themselves, each sealed one marked as sealed.
        var clerkItems = (await JsonAsync(await clerk.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray().ToList();
        Assert.DoesNotContain(clerkItems, i => i.GetProperty("restricted").GetBoolean());
        Assert.Equal(sealedIds.ToHashSet(), clerkItems.Where(i => i.GetProperty("isSealed").GetBoolean()).Select(i => i.GetProperty("id").GetGuid()).ToHashSet());
        Assert.False(clerkItems.Single(i => i.GetProperty("id").GetGuid() == open).GetProperty("isSealed").GetBoolean());
    }

    [Fact]
    public async Task AnEmptyNameSection_AddsNoViewOfTheName_AndAnUnknownNameIsNotFound()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid());
        using var officer = await host.SignedInAsync(officerAccount);
        var subject = await PersonAsync();

        var unknown = Guid.NewGuid();
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray());
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(
            await officer.GetAsync($"/api/v1/names/{unknown}/warrants"), HttpStatusCode.NotFound)));

        // Each read is the section's own Search row, naming the id asked; neither reads the name, so no View of it is added.
        // The unknown name's row says it was not found, as the View it replaces did.
        var rows = await host.AuditRowsForAsync(officerAccount.UserId);
        Assert.DoesNotContain(rows, r => r.RequestName == "GetNameByIdQuery");
        var searches = rows.Where(r => r.RequestName == "GetWarrantsForNameQuery").ToDictionary(r => r.AggregateId, r => r.Outcome);
        Assert.Equal(2, searches.Count);
        Assert.Equal("Succeeded", searches[subject]);
        Assert.Equal("NotFound", searches[unknown]);
    }

    [Fact]
    public async Task WithoutWarrantRead_TheNameSectionAndMarkerAreRefused_AndWithTheModuleOff_EveryRouteIs()
    {
        // An agency that took warrant.read from its officers (set first: an agency's roles are cached on its first request).
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.WarrantRead).ToArray());
        // And dispatchers who read warrants but not names or arrests.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            RolePermissions.For(RoleNames.Dispatcher).Where(p => p is not (Permissions.NameRead or Permissions.ArrestRead)).ToArray());
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var subject = await PersonAsync();
        var number = Unique("CPF");
        var id = await CreateWarrantAsync(clerk, subject, number);

        // Its officers are refused the name section and the marker (403), never told "none".
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        foreach (var answer in new[]
        {
            await officer.GetAsync($"/api/v1/names/{subject}/warrants"),
            await officer.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }),
            await officer.GetAsync($"/api/v1/warrants/{id}"),
        })
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(answer, HttpStatusCode.Forbidden)));

        // The name section and the marker need name.read too, and an arrest's warrants arrest.read.
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        Assert.Equal(HttpStatusCode.OK, (await dispatcher.GetAsync($"/api/v1/warrants/{id}")).StatusCode);
        foreach (var answer in new[]
        {
            await dispatcher.GetAsync($"/api/v1/names/{subject}/warrants"),
            await dispatcher.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }),
            await dispatcher.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/warrants"),
        })
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(answer, HttpStatusCode.Forbidden)));

        // The module switched off: 403 module-switched-off on every route, with nothing of the warrant in the body.
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));

        // Arrests switched off: the warrants an arrest served say so (module-switched-off), as every arrest route does.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(
            await clerk.GetAsync($"/api/v1/arrests/{Guid.NewGuid()}/warrants"), HttpStatusCode.Forbidden)));

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Warrants}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        foreach (var answer in new[]
        {
            await clerk.GetAsync($"/api/v1/warrants/{id}"),
            await clerk.GetAsync("/api/v1/warrants"),
            await clerk.PostAsync("/api/v1/warrants/search", new { search = number }),
            await clerk.PostAsync($"/api/v1/warrants/{id}/lock"),
            await clerk.PostAsync($"/api/v1/warrants/{id}/status", Recall()),
            await clerk.GetAsync($"/api/v1/names/{subject}/warrants"),
            await clerk.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = new[] { subject } }),
        })
        {
            var problem = await Problem.ReadAsync(answer, HttpStatusCode.Forbidden);
            Assert.Equal("module-switched-off", Problem.Code(problem));
            Assert.DoesNotContain(number, problem.GetRawText());
        }
    }

    [Fact]
    public async Task ALockHeldByAnother_Is409NamingThem_HistoryIsStillRecorded_AndASupervisorTakesItOverForTheHolderShown()
    {
        var holder = await host.CreateUserAsync(RoleNames.Records);
        using var holding = await host.SignedInAsync(holder);
        var subject = await PersonAsync();
        var number = Unique("CPF");
        var id = await CreateWarrantAsync(holding, subject, number);
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/warrants/{id}/lock")).StatusCode);

        // Another clerk's save is refused while the holder edits, naming them.
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var refused = await Problem.ReadAsync(await clerk.PutAsync($"/api/v1/warrants/{id}",
            new { details = await DetailsAsync(clerk, subject, number) }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.ownership", Problem.Code(refused));
        Assert.Equal(holder.UserId, refused.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.Equal(holder.DisplayName, refused.GetProperty("lockedBy").GetProperty("displayName").GetString());
        Assert.False(refused.GetProperty("canTakeOver").GetBoolean());
        Assert.Contains("warrant", refused.GetProperty("detail").GetString());
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/warrants/{id}/lock/take-over",
            new { reason = "Court called with a correction", expectedHolderUserId = holder.UserId }), HttpStatusCode.Forbidden)));

        // What happens to the warrant never waits on the lock (D26): an officer records a locate while the clerk types.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync($"/api/v1/warrants/{id}/locate", new
        {
            holdingAgency = "Sample County Sheriff's Office", heldSince = Today(), pickup = "Pickup Friday",
        })).StatusCode);

        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor);
        using var supervising = await host.SignedInAsync(supervisor);
        Assert.True((await JsonAsync(await supervising.GetAsync($"/api/v1/warrants/{id}/lock"))).GetProperty("canTakeOver").GetBoolean());

        // A takeover for a holder the screen no longer shows is refused; for the holder shown it goes through.
        var wrongHolder = await Problem.ReadAsync(await supervising.PostAsync($"/api/v1/warrants/{id}/lock/take-over",
            new { reason = "Court called with a correction", expectedHolderUserId = Guid.NewGuid() }), HttpStatusCode.Conflict);
        Assert.Equal("record.lock.takeover.conflict", Problem.Code(wrongHolder));
        Assert.Equal(HttpStatusCode.NoContent, (await supervising.PostAsync($"/api/v1/warrants/{id}/lock/take-over",
            new { reason = "Court called with a correction", expectedHolderUserId = holder.UserId })).StatusCode);

        var after = await JsonAsync(await supervising.GetAsync($"/api/v1/warrants/{id}/lock"));
        Assert.Equal(supervisor.UserId, after.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.False(after.GetProperty("canTakeOver").GetBoolean());

        // The former holder learns who took it.
        var lost = await Problem.ReadAsync(await holding.PostAsync($"/api/v1/warrants/{id}/lock/renew"), HttpStatusCode.Conflict);
        Assert.Equal(supervisor.UserId, lost.GetProperty("takenOver").GetProperty("userId").GetGuid());
    }

    /// <summary>
    /// Between a lock lapsing and the cleanup sweep releasing it, the warrant and its lock read as free (#449's open
    /// thread): the read and <c>GET /lock</c> report the lock as it stands, not as the record last stored it, so a screen
    /// offers Modify and another clerk's Modify takes it.
    /// </summary>
    [Fact]
    public async Task ALapsedLock_ReadsAsFree_BeforeTheSweep_AndAnotherClerkTakesIt()
    {
        var holder = await host.CreateUserAsync(RoleNames.Records);
        using var holding = await host.SignedInAsync(holder);
        var subject = await PersonAsync();
        var id = await CreateWarrantAsync(holding, subject, Unique("LAP"));
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/warrants/{id}/lock")).StatusCode);

        var clerk = await host.CreateUserAsync(RoleNames.Records);
        using var clerking = await host.SignedInAsync(clerk);
        var live = await JsonAsync(await clerking.GetAsync($"/api/v1/warrants/{id}"));
        Assert.True(live.GetProperty("isLocked").GetBoolean());
        Assert.Equal(holder.UserId, live.GetProperty("lockedByUserId").GetGuid());

        await host.ExpireLockAsync("Warrants", id);

        var read = await JsonAsync(await clerking.GetAsync($"/api/v1/warrants/{id}"));
        Assert.False(read.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("lockedByUserId").ValueKind);
        var lockRead = await JsonAsync(await clerking.GetAsync($"/api/v1/warrants/{id}/lock"));
        Assert.False(lockRead.GetProperty("isLocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, lockRead.GetProperty("lockedBy").ValueKind);
        Assert.False(lockRead.GetProperty("canTakeOver").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await clerking.PostAsync($"/api/v1/warrants/{id}/lock")).StatusCode);
        var taken = await JsonAsync(await clerking.GetAsync($"/api/v1/warrants/{id}/lock"));
        Assert.Equal(clerk.UserId, taken.GetProperty("lockedBy").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task TheHistory_IsRecordedAndWithdrawnThroughItsOwnRoutes()
    {
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var subject = await PersonAsync();
        var id = await CreateWarrantAsync(clerk, subject);

        var confirmation = await EntryAsync(clerk, id, "confirmations",
            new { confirmedAt = DateTimeOffset.UtcNow.AddHours(-1), with = "StateFile", outcome = "NotConfirmed" });
        var attempt = await RecordAttemptAsync(clerk, id);
        var locate = await EntryAsync(clerk, id, "locate", new { holdingAgency = "Sample County Sheriff's Office", heldSince = Today() });
        var validation = await EntryAsync(clerk, id, "validations", new { validatedOn = Today(), contactKind = "Clerk", outcome = "StillValid" });
        var entered = await EntryAsync(clerk, id, "state-file", new { kind = "Entered", on = Today(), byUserId = clerkAccount.UserId, number = "TX123456" });

        var attention = (await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("attention").EnumerateArray()
            .Select(a => a.GetString()).ToList();
        Assert.Contains("not-confirmed", attention);
        Assert.Contains("located", attention);

        // Another clerk checks the entry against the warrant; its maker may not.
        Assert.Equal("warrant.check.self", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync($"/api/v1/warrants/{id}/checks", new { note = "Matches" }), HttpStatusCode.UnprocessableEntity)));
        using var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        Assert.Equal(HttpStatusCode.Created, (await second.PostAsync($"/api/v1/warrants/{id}/checks", null)).StatusCode);

        // Each entry is withdrawn by its own route; an id not on the warrant as that kind is a 404.
        foreach (var (route, entry) in new[]
        {
            ("confirmations", confirmation), ("attempts", attempt), ("locate", locate), ("validations", validation), ("state-file", entered),
        })
            Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{id}/{route}/{entry}/withdraw",
                new { reason = "Recorded on the wrong warrant" })).StatusCode);
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/warrants/{id}/attempts/{Guid.NewGuid()}/withdraw",
            new { reason = "No such entry" }), HttpStatusCode.NotFound)));
        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/warrants/{id}/service/{attempt}/withdraw",
            new { reason = "An attempt is not a service" }), HttpStatusCode.NotFound)));

        // A closing recorded as entered in the state file asks for the cancel there.
        Assert.Equal(HttpStatusCode.Created, (await clerk.PostAsync($"/api/v1/warrants/{id}/state-file",
            new { kind = "Entered", on = Today(), byText = "TCIC operator 4" })).StatusCode);
        var recalled = await JsonAsync(await clerk.PostAsync($"/api/v1/warrants/{id}/status", Recall()), HttpStatusCode.Created);
        Assert.True(recalled.GetProperty("stateFileClearPending").GetBoolean());
        Assert.Contains("TCIC", recalled.GetProperty("reminder").GetString());
        var closing = recalled.GetProperty("entryId").GetGuid();
        Assert.Equal(id, Assert.Single((await JsonAsync(await clerk.GetAsync("/api/v1/warrants?stateClearPending=true&pageSize=100")))
            .GetProperty("items").EnumerateArray(), w => w.GetProperty("id").GetGuid() == id).GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{id}/status/{closing}/withdraw",
            new { reason = "The recall was for another defendant" })).StatusCode);

        // A superseding warrant the caller cannot see, or none, is about the body: a 422, not a 404.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clerk.PostAsync($"/api/v1/warrants/{id}/status", new
        {
            kind = "Superseded", effectiveOn = Today(), learnedOn = Today(), learnedFrom = "Court", supersededByWarrantId = Guid.NewGuid(),
        })).StatusCode);

        // Links to the records the warrant came from.
        var incident = await CreateIncidentAsync(clerk);
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/warrants/{id}/links",
            new { incidentId = incident, citationId = (Guid?)null, caseId = (Guid?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clerk.PutAsync($"/api/v1/warrants/{id}/links",
            new { incidentId = Guid.NewGuid(), citationId = (Guid?)null, caseId = (Guid?)null })).StatusCode);

        var read = await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"));
        Assert.Equal("Active", read.GetProperty("status").GetString());
        Assert.Equal(incident, read.GetProperty("linkedIncident").GetProperty("id").GetGuid());
        var history = read.GetProperty("history");
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(history.GetProperty("attempts").EnumerateArray()).GetProperty("withdrawal").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(history.GetProperty("statusEntries").EnumerateArray()).GetProperty("withdrawal").ValueKind);
        Assert.Equal("Recalled", Assert.Single(history.GetProperty("statusEntries").EnumerateArray()).GetProperty("kind").GetString());
        Assert.Single(history.GetProperty("checks").EnumerateArray());
    }

    [Fact]
    public async Task ASupervisor_DeletesWithAReasonAndRestores_ButNotOnceSomethingIsRecorded()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var subject = await PersonAsync();
        var id = await CreateWarrantAsync(clerk, subject);
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await clerk.SendAsync(HttpMethod.Delete, $"/api/v1/warrants/{id}", new { reason = "Entered twice" }), HttpStatusCode.Forbidden)));

        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var noReason = await Problem.ReadAsync(
            await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/warrants/{id}", new { reason = " " }), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("Reason", out _), noReason.GetRawText());

        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/warrants/{id}", new { reason = "Entered twice" })).StatusCode);
        foreach (var answer in new[]
        {
            await supervisor.GetAsync($"/api/v1/warrants/{id}"),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/lock"),
            await supervisor.PutAsync($"/api/v1/warrants/{id}", new { details = await DetailsAsync(supervisor, subject, Unique("CPF")) }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/status", Recall()),
            await clerk.PostAsync($"/api/v1/warrants/{id}/attempts", new { attemptedAt = DateTimeOffset.UtcNow, resultId = Guid.NewGuid(), byText = "Deputy" }),
        })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(answer, HttpStatusCode.NotFound)));
        Assert.Empty((await JsonAsync(await clerk.GetAsync($"/api/v1/names/{subject}/warrants"))).EnumerateArray());

        var restored = await JsonAsync(await supervisor.PostAsync($"/api/v1/warrants/{id}/restore"));
        Assert.Equal(id, restored.GetProperty("id").GetGuid());

        await RecordAttemptAsync(clerk, id);
        Assert.Equal("warrant.delete.not-allowed", Problem.Code(await Problem.ReadAsync(
            await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/warrants/{id}", new { reason = "Entered twice" }), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task TheAuditTrail_RecordsEachRequest_WithoutTheWarrantsNumbersOrTheNameAsWritten()
    {
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var subject = await PersonAsync();
        var number = Unique("AUD");
        var caseNumber = Unique("CC");
        var asWritten = $"AUDITED-{Guid.NewGuid():N}"[..30];
        var body = await DetailsAsync(clerk, subject, number, courtCaseNumber: caseNumber, nameAsWritten: asWritten);
        var id = (await JsonAsync(await clerk.PostAsync("/api/v1/warrants", new { details = body }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        // Each request goes through (one refused before the pipeline would write no row, and prove nothing).
        Assert.Equal(id, Assert.Single((await JsonAsync(await clerk.PostAsync("/api/v1/warrants/search", new { search = number })))
            .GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Created, (await clerk.PostAsync($"/api/v1/warrants/{id}/attempts", new
        {
            attemptedAt = DateTimeOffset.UtcNow, resultId = Option(await JsonAsync(await clerk.GetAsync("/api/v1/warrants/options")), "attemptResults"),
            byText = asWritten, note = $"Spoke to a neighbour about {number}",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = $"Sealed: {caseNumber}" })).StatusCode);

        var rows = await host.AuditRowsForAsync(clerkAccount.UserId);
        Assert.Contains(rows, r => r.AggregateId == id);
        foreach (var text in new[] { number, caseNumber, asWritten })
            Assert.Equal(0, await host.AuditRowsSayingAsync(text));
        // What somebody typed is among the attempt's values, and a number there only where they typed it into a note.
        Assert.True(await host.AuditRowsContainingAsync("\"New\":\"AUDITED-") > 0);
        Assert.Equal(0, await host.AuditRowsContainingAsync($"\"New\":\"{number}"));
        Assert.Equal(0, await host.AuditRowsContainingAsync($"\"New\":\"{caseNumber}"));
    }

    [Fact]
    public async Task ASealedWarrantsLockTakeover_KeepsNoTypedReason_InTheTrailOrTheNotice()
    {
        // An agency whose supervisors may read sealed warrants (set first: an agency's roles are cached on its first request),
        // so one can take a sealed warrant's lock over.
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor), Permissions.WarrantConfidential]);
        var holder = await host.CreateUserAsync(RoleNames.Records, agency);
        using var holding = await host.SignedInAsync(holder);
        var number = Unique("SEAL");
        var id = await CreateWarrantAsync(holding, await PersonAsync(), number);
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = "Sealed indictment" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holding.PostAsync($"/api/v1/warrants/{id}/lock")).StatusCode);

        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervising = await host.SignedInAsync(supervisor);
        Assert.Equal(HttpStatusCode.NoContent, (await supervising.PostAsync($"/api/v1/warrants/{id}/lock/take-over",
            new { reason = $"Court called about warrant {number}", expectedHolderUserId = holder.UserId })).StatusCode);

        // The trail and the former holder's notice say who took it and that the reason was withheld, never what was typed.
        Assert.Equal(0, await host.AuditRowsContainingAsync(number));
        Assert.True(await host.AuditRowsContainingAsync(WarrantLockHandlers.SealedTakeoverReason) > 0);
        var lost = await Problem.ReadAsync(await holding.PostAsync($"/api/v1/warrants/{id}/lock/renew"), HttpStatusCode.Conflict);
        Assert.Equal(supervisor.UserId, lost.GetProperty("takenOver").GetProperty("userId").GetGuid());
        Assert.DoesNotContain(number, lost.GetRawText());
    }

    [Fact]
    public async Task ALinkTheWriterCannotSee_IsKept_WhateverTheySendForIt()
    {
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateWarrantAsync(clerk, await PersonAsync());
        var incident = await CreateIncidentAsync(clerk);
        var other = await CreateIncidentAsync(clerk);
        object Links(Guid? incidentId) => new { incidentId, citationId = (Guid?)null, caseId = (Guid?)null };
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/warrants/{id}/links", Links(incident))).StatusCode);

        // Deleted, the incident is hidden from every reader: the warrant shows no link, and sending back what it shows
        // (none) keeps the link, while naming another incident is refused as about the body.
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{incident}")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("linkedIncident").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PutAsync($"/api/v1/warrants/{id}/links", Links(null))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await clerk.PutAsync($"/api/v1/warrants/{id}/links", Links(other))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await supervisor.PostAsync($"/api/v1/incidents/{incident}/restore")).StatusCode);
        Assert.Equal(incident, (await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("linkedIncident").GetProperty("id").GetGuid());

        // All three links are required in the body: a misspelt one is refused, never a link cleared.
        Assert.Equal("bad-request", Problem.Code(await Problem.ReadAsync(
            await clerk.PutAsync($"/api/v1/warrants/{id}/links", new { incident = other }), HttpStatusCode.BadRequest)));
        Assert.Equal(incident, (await JsonAsync(await clerk.GetAsync($"/api/v1/warrants/{id}"))).GetProperty("linkedIncident").GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task TheDocument_ListsTheRoutes_WithTheEnumerationsAsStrings_AndNoNumberInTheGetsQuery()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");
        foreach (var path in new[]
        {
            "/api/v1/warrants", "/api/v1/warrants/search", "/api/v1/warrants/options", "/api/v1/warrants/{id}",
            "/api/v1/warrants/by-number/{recordNumber}", "/api/v1/warrants/{id}/links", "/api/v1/warrants/{id}/seal",
            "/api/v1/warrants/{id}/unseal", "/api/v1/warrants/{id}/restore", "/api/v1/warrants/{id}/lock", "/api/v1/warrants/{id}/lock/take-over",
            "/api/v1/warrants/{id}/confirmations", "/api/v1/warrants/{id}/attempts", "/api/v1/warrants/{id}/attempts/{entryId}/withdraw",
            "/api/v1/warrants/{id}/locate", "/api/v1/warrants/{id}/service", "/api/v1/warrants/{id}/service/{entryId}/withdraw",
            "/api/v1/warrants/{id}/status", "/api/v1/warrants/{id}/status/{entryId}/withdraw", "/api/v1/warrants/{id}/checks",
            "/api/v1/warrants/{id}/validations", "/api/v1/warrants/{id}/state-file", "/api/v1/warrants/active-for-names",
            "/api/v1/names/{id}/warrants", "/api/v1/arrests/{id}/warrants",
        })
            Assert.True(paths.TryGetProperty(path, out _), path);

        var list = paths.GetProperty("/api/v1/warrants").GetProperty("get").GetProperty("parameters").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()!.ToLowerInvariant()).ToList();
        Assert.Contains("subjectnameid", list);
        Assert.DoesNotContain("search", list);

        // The create's 201 is the full result (id, record number, advisories), which a screen needs to open the new warrant.
        var created = paths.GetProperty("/api/v1/warrants").GetProperty("post").GetProperty("responses").GetProperty("201")
            .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.EndsWith("/CreateWarrantResult", created);
        Assert.True(document.GetProperty("components").GetProperty("schemas").TryGetProperty("CreateWarrantResult", out _));

        var status = document.GetProperty("components").GetProperty("schemas").GetProperty("WarrantStatus");
        Assert.Contains(status.GetProperty("enum").EnumerateArray(), v => v.GetString() == "ReturnedUnserved");
    }

    [Fact]
    public void TheRequestBodies_CarryEveryFieldTheCommandsTake()
    {
        // A field added to a domain input must reach the API too, or a client could never set it.
        AssertCarries(typeof(WarrantDetails), typeof(WarrantDetailsRequest));
        AssertCarries(typeof(WarrantConfirmationInput), typeof(WarrantConfirmationRequest), ("ConfirmedAtUtc", "ConfirmedAt"));
        AssertCarries(typeof(WarrantAttemptInput), typeof(WarrantAttemptRequest), ("AttemptedAtUtc", "AttemptedAt"));
        AssertCarries(typeof(WarrantLocateInput), typeof(WarrantLocateRequest));
        AssertCarries(typeof(WarrantServiceInput), typeof(WarrantServiceRequest), ("ServedAtUtc", "ServedAt"));
        AssertCarries(typeof(WarrantStatusInput), typeof(WarrantStatusRequest));
        AssertCarries(typeof(WarrantValidationInput), typeof(WarrantValidationRequest));
        AssertCarries(typeof(WarrantStateFileEntryInput), typeof(WarrantStateFileEntryRequest));

        static void AssertCarries(Type domain, Type request, params (string Domain, string Request)[] renamed)
        {
            var carried = request.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToHashSet();
            foreach (var property in domain.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite || p.GetMethod is not null))
            {
                if (property.Name == "EqualityContract")
                    continue;
                var name = renamed.FirstOrDefault(r => r.Domain == property.Name).Request ?? property.Name;
                Assert.True(carried.Contains(name), $"{request.Name} does not carry {domain.Name}.{property.Name}");
            }
        }
    }

    // ---- Helpers ----

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..20];

    private static object Recall() => new { kind = "Recalled", effectiveOn = Today(), learnedOn = Today(), learnedFrom = "Court" };

    /// <summary>A person in the name index, made by an officer (who may add names).</summary>
    private async Task<Guid> PersonAsync()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        return await CreatePersonAsync(officer);
    }

    private static Guid Option(JsonElement options, string list, string? value = null) =>
        options.GetProperty(list).EnumerateArray().First(o => value is null || o.GetProperty("value").GetString() == value).GetProperty("id").GetGuid();

    internal static async Task<Guid> CreateWarrantAsync(ApiClient client, Guid subject, string? number = null, DateOnly? issuedOn = null) =>
        (await JsonAsync(await client.PostAsync("/api/v1/warrants", await CreateBodyAsync(client, subject, number ?? Unique("CPF"), issuedOn: issuedOn)),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<Guid> EntryAsync(ApiClient client, Guid id, string route, object body) =>
        (await JsonAsync(await client.PostAsync($"/api/v1/warrants/{id}/{route}", body), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<Guid> RecordAttemptAsync(ApiClient client, Guid id) =>
        await EntryAsync(client, id, "attempts", new
        {
            attemptedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            resultId = Option(await JsonAsync(await client.GetAsync("/api/v1/warrants/options")), "attemptResults"),
            byText = "Deputy Ames",
        });

    /// <summary>An arrest of the person, opened and finalized under the lock, as an officer makes one; its id.</summary>
    private static async Task<Guid> FinalizedArrestAsync(ApiClient client, Guid nameId)
    {
        var id = await CreateArrestAsync(client, nameId);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await JsonAsync(await client.PostAsync($"/api/v1/arrests/{id}/open"));
        Assert.True((await JsonAsync(await client.PostAsync($"/api/v1/arrests/{id}/finalize"))).GetProperty("isFinalized").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        return id;
    }

    /// <summary>Every route of a warrant the caller cannot see answers 404 with nothing of it in the body.</summary>
    private static async Task AssertNotFoundEverywhereAsync(
        ApiClient reader, ApiClient supervisor, Guid id, long recordNumber, Guid attempt, string number, Guid subject, ApiClient? sealer = null)
    {
        var answers = new List<HttpResponseMessage>
        {
            await reader.GetAsync($"/api/v1/warrants/{id}"),
            await reader.GetAsync($"/api/v1/warrants/by-number/{recordNumber}"),
            await reader.GetAsync($"/api/v1/warrants/{id}/lock"),
            await reader.PostAsync($"/api/v1/warrants/{id}/attempts", new { attemptedAt = DateTimeOffset.UtcNow, resultId = Guid.NewGuid(), byText = "Deputy" }),
            await reader.PostAsync($"/api/v1/warrants/{id}/service", new { method = "Surrendered", servedAt = DateTimeOffset.UtcNow, byText = "Deputy" }),
            await reader.PostAsync($"/api/v1/warrants/{id}/confirmations", new { confirmedAt = DateTimeOffset.UtcNow, with = "Court", outcome = "Confirmed" }),
            await reader.PostAsync($"/api/v1/warrants/{id}/locate", new { holdingAgency = "Sample County", heldSince = Today() }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/lock"),
            await supervisor.PutAsync($"/api/v1/warrants/{id}", new { details = await DetailsAsync(supervisor, subject, number) }),
            await supervisor.PutAsync($"/api/v1/warrants/{id}/links", new { incidentId = (Guid?)null, citationId = (Guid?)null, caseId = (Guid?)null }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/status", Recall()),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/checks", new { }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/validations", new { validatedOn = Today(), contactKind = "Clerk", outcome = "StillValid" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/state-file", new { kind = "Entered", on = Today(), byText = "Operator" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/attempts/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/confirmations/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/locate/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/service/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/status/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/validations/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/state-file/{attempt}/withdraw", new { reason = "Error" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/lock/renew"),
            await supervisor.DeleteAsync($"/api/v1/warrants/{id}/lock"),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/lock/take-over", new { reason = "Court called" }),
            await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/warrants/{id}", new { reason = "Entered twice" }),
            await supervisor.PostAsync($"/api/v1/warrants/{id}/restore"),
        };
        if (sealer is not null)
        {
            answers.Add(await sealer.PostAsync($"/api/v1/warrants/{id}/seal", new { reason = "Court order" }));
            answers.Add(await sealer.PostAsync($"/api/v1/warrants/{id}/unseal"));
        }
        foreach (var answer in answers)
        {
            var problem = await Problem.ReadAsync(answer, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain(number, problem.GetRawText());
        }
    }

    /// <summary>
    /// A Texas municipal court's capias pro fine for a Class C failure to appear, issued twelve days ago and received ten
    /// days ago, with a cash bond, "armed and dangerous" and in-state pick-up only, as a create body.
    /// </summary>
    private static async Task<object> CreateBodyAsync(
        ApiClient client, Guid subject, string number, string courtName = "Sample City Municipal Court", DateOnly? issuedOn = null) =>
        new { details = await DetailsAsync(client, subject, number, courtName: courtName, issuedOn: issuedOn) };

    private static async Task<Dictionary<string, object?>> DetailsAsync(
        ApiClient client, Guid subject, string number, string? judge = null, string courtName = "Sample City Municipal Court",
        DateOnly? issuedOn = null, string? courtCaseNumber = null, string nameAsWritten = "SAMPLE, PAT")
    {
        var options = await JsonAsync(await client.GetAsync("/api/v1/warrants/options"));
        var issued = issuedOn ?? Today().AddDays(-12);
        return new Dictionary<string, object?>
        {
            ["typeId"] = Option(options, "types", TexasWarrantTypes.CapiasProFine),
            ["warrantNumber"] = number,
            ["courtCaseNumber"] = courtCaseNumber,
            ["issuingCourtName"] = courtName,
            ["judgeName"] = judge,
            ["issuedOn"] = issued,
            ["receivedOn"] = issued.AddDays(2),
            ["subjectNameId"] = subject,
            ["subjectNameAsOnWarrant"] = nameAsWritten,
            ["level"] = "Misdemeanor",
            ["charges"] = new object[] { new { offenseText = "Failure to appear (Class C)", counts = 1, ncicOffenseCode = "5015" } },
            ["bondKind"] = "Amount",
            ["bondAmount"] = 350.00m,
            ["bondTypeId"] = Option(options, "bondTypes"),
            ["cautionIds"] = new[] { Option(options, "cautions", NcicCautionCodes.ArmedAndDangerous) },
            ["extradition"] = "InStatePickupOnly",
            ["extraditionLimits"] = "Pick up within the county only",
            ["stateFileOwner"] = "ThisAgency",
        };
    }

    private static Dictionary<string, object?> With(Dictionary<string, object?> details, string key, object? value) =>
        new(details) { [key] = value };

    private static Dictionary<string, object?> Without(Dictionary<string, object?> details, string key)
    {
        var copy = new Dictionary<string, object?>(details);
        copy.Remove(key);
        return copy;
    }
}
