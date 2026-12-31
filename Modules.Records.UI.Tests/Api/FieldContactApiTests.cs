using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Field contacts through the HTTP API (roadmap 1.17, PR 4a), end to end over the real host: entry, correction under the
/// lock and the version, submission, review and return, links, deletion, the lock's own routes, and what a caller who may not
/// is told. The rules themselves are the integration tests' (<c>FieldContactFlowTests</c>).
/// </summary>
public sealed class FieldContactApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Contacts = "/api/v1/field-contacts";

    // Days ago, so that no contact is past the agency's retention period (D19) whatever day the tests run on.
    private static readonly DateOnly Made10DaysAgo = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10);
    private static readonly string Day = Made10DaysAgo.ToString("O", CultureInfo.InvariantCulture);
    private static readonly string DayAfter = Made10DaysAgo.AddDays(1).ToString("O", CultureInfo.InvariantCulture);
    // Half past ten in the evening where the test agency is, with that day's offset (daylight or standard time), as the API answers it.
    private static readonly string Made = LocalOf(Made10DaysAgo.ToDateTime(new TimeOnly(22, 30)));

    private static string LocalOf(DateTime local) =>
        new DateTimeOffset(local, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago").GetUtcOffset(local)).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static object Described => new { role = "Contacted", descriptionAtTime = "Tall, green jacket", estimatedAgeLow = 30, estimatedAgeHigh = 40 };

    private static async Task<Guid> ReasonAsync(ApiClient client) =>
        (await JsonAsync(await client.GetAsync($"{Contacts}/options"))).GetProperty("reasons")[0].GetProperty("id").GetGuid();

    private static async Task<object> DetailsAsync(
        ApiClient client, string kind = "Consensual", string? legalBasis = null, string? narrative = null, Guid? place = null, object[]? persons = null) => new
    {
        kind, reasonId = await ReasonAsync(client), contactedAt = Made, locationId = place ?? await CreateLocationAsync(client),
        legalBasis, narrative, persons = persons ?? [Described],
    };

    private static async Task<JsonElement> CreateAsync(ApiClient client, object? details = null) =>
        await JsonAsync(await client.PostAsync(Contacts, new { details = details ?? await DetailsAsync(client) }), HttpStatusCode.Created);

    private static async Task LockAsync(ApiClient client, Guid id) =>
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Contacts}/{id}/lock")).StatusCode);

    private static async Task UnlockAsync(ApiClient client, Guid id) =>
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Contacts}/{id}/lock")).StatusCode);

    /// <summary>An officer, a colleague and a supervisor of an agency of their own.</summary>
    private async Task<(ApiClient Officer, TestAccount Account, ApiClient Colleague, ApiClient Supervisor)> AgencyAsync(Guid? agencyId = null)
    {
        var agency = agencyId ?? Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        return (await host.SignedInAsync(account), account, await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)),
            await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency)));
    }

    [Fact]
    public async Task An_officer_enters_a_detention_completes_it_and_submits_it_and_a_supervisor_reviews_it()
    {
        var (officer, account, _, supervisor) = await AgencyAsync();
        var options = await JsonAsync(await officer.GetAsync($"{Contacts}/options"));
        Assert.Equal(["Observation", "Consensual", "Detention", "MotorVehicleStop"],
            options.GetProperty("kinds").EnumerateArray().Select(k => k.GetProperty("value").GetString()));
        Assert.Equal(["Contacted", "Driver", "Passenger", "Companion"],
            options.GetProperty("personRoles").EnumerateArray().Select(r => r.GetProperty("value").GetString()));
        var place = await CreateLocationAsync(officer);

        var created = await CreateAsync(officer, await DetailsAsync(officer, "Detention", place: place));
        var id = created.GetProperty("id").GetGuid();
        var version = created.GetProperty("version").GetGuid();
        Assert.True(created.GetProperty("recordNumber").GetInt64() >= 70000);
        Assert.Equal("Draft", created.GetProperty("status").GetString());

        // Nothing changes without the lock, and what is missing is said when it is submitted.
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"{Contacts}/{id}/submit"), HttpStatusCode.Conflict)));
        await LockAsync(officer, id);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{Contacts}/{id}/lock/renew")).StatusCode);
        var incomplete = await Problem.ReadAsync(await officer.PostAsync($"{Contacts}/{id}/submit"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("field-contact.incomplete", Problem.Code(incomplete));
        Assert.Contains("Give the legal basis for the contact.", incomplete.GetProperty("detail").GetString());

        var details = await DetailsAsync(officer, "Detention", "Matched the broadcast description", place: place);
        var saved = await JsonAsync(await officer.PutAsync($"{Contacts}/{id}", new { details, expectedVersion = version }));
        Assert.NotEqual(version, saved.GetProperty("version").GetGuid());
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{Contacts}/{id}", new { details, expectedVersion = version }), HttpStatusCode.Conflict)));
        var submitted = await JsonAsync(await officer.PostAsync($"{Contacts}/{id}/submit", new { expectedVersion = saved.GetProperty("version").GetGuid() }));
        Assert.Equal("Submitted", submitted.GetProperty("status").GetString());
        Assert.True(submitted.GetProperty("awaitsReview").GetBoolean());

        // Held by its officer, so the supervisor is told by whom, and that they may take it over.
        var held = await Problem.ReadAsync(await supervisor.PostAsync($"{Contacts}/{id}/lock"), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(held));
        Assert.Equal(account.UserId, held.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        Assert.True(held.GetProperty("canTakeOver").GetBoolean());
        await UnlockAsync(officer, id);

        await LockAsync(supervisor, id);
        var reviewed = await JsonAsync(await supervisor.PostAsync($"{Contacts}/{id}/review"));
        Assert.True(reviewed.GetProperty("isReviewed").GetBoolean());
        Assert.False(reviewed.GetProperty("awaitsReview").GetBoolean());
        Assert.Equal("field-contact.reason-required", Problem.Code(await Problem.ReadAsync(
            await supervisor.PutAsync($"{Contacts}/{id}", new { details }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.OK, (await supervisor.PutAsync($"{Contacts}/{id}", new { details, reason = "Officer on leave" })).StatusCode);
        var returned = await JsonAsync(await supervisor.PostAsync($"{Contacts}/{id}/return", new { reason = "Which corner?" }));
        Assert.Equal("Draft", returned.GetProperty("status").GetString());
        await UnlockAsync(supervisor, id);
    }

    [Fact]
    public async Task A_vehicle_sent_back_as_withheld_keeps_its_plate_and_one_sent_back_empty_does_not()
    {
        // What a pseudonym hid when the form was loaded, and nothing hides at the save (the owner's ruling of 23 December 2026).
        var (officer, _, _, _) = await AgencyAsync();
        var (reasonId, locationId) = (await ReasonAsync(officer), await CreateLocationAsync(officer));
        object Details(object vehicle) => new
        {
            kind = "Consensual", reasonId, contactedAt = Made, locationId, persons = new[] { Described }, vehicles = new[] { vehicle },
        };
        var id = (await CreateAsync(officer, Details(new { plateNumber = "QRS4567", plateStateCode = "TX", description = "Blue van" }))).GetProperty("id").GetGuid();
        async Task<JsonElement> ReadAsync() => await JsonAsync(await officer.GetAsync($"{Contacts}/{id}"));
        await LockAsync(officer, id);
        foreach (var withheld in new[] { true, false })
        {
            var shown = await ReadAsync();
            var lineId = shown.GetProperty("vehicles")[0].GetProperty("lineId").GetGuid();
            await JsonAsync(await officer.PutAsync($"{Contacts}/{id}", new
            {
                expectedVersion = shown.GetProperty("version").GetGuid(), details = Details(new { lineId, description = "Blue van", vehicleWithheld = withheld }),
            }));
            Assert.Equal(withheld ? "QRS4567" : null, (await ReadAsync()).GetProperty("vehicles")[0].GetProperty("plateNumber").GetString());
        }
    }

    [Fact]
    public async Task A_field_that_is_wrong_is_a_400_on_that_field_and_a_choice_left_out_is_not_defaulted()
    {
        var (officer, _, _, _) = await AgencyAsync();
        var reason = await ReasonAsync(officer);
        var place = await CreateLocationAsync(officer);
        async Task OnAsync(string field, object? details)
        {
            var problem = await Problem.ReadAsync(await officer.PostAsync(Contacts, new { details }), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
        }

        var when = Made;
        await OnAsync("Details", null);
        await OnAsync("Details.Kind", new { reasonId = reason, contactedAt = when, locationId = place, persons = new[] { Described } });
        await OnAsync("Details.ReasonId", new { kind = "Consensual", contactedAt = when, locationId = place, persons = new[] { Described } });
        await OnAsync("Details.ContactedAt", new { kind = "Consensual", reasonId = reason, locationId = place, persons = new[] { Described } });
        await OnAsync("Details.LocationId", new { kind = "Consensual", reasonId = reason, contactedAt = when, persons = new[] { Described } });
        await OnAsync("Details.Persons", new { kind = "Consensual", reasonId = reason, contactedAt = when, locationId = place });
        await OnAsync("Details.Persons", new { kind = "Consensual", reasonId = reason, contactedAt = when, locationId = place, persons = new object?[] { null } });
        await OnAsync("Details.Persons[0].Role", new { kind = "Consensual", reasonId = reason, contactedAt = when, locationId = place, persons = new[] { new { descriptionAtTime = "Tall" } } });
        await OnAsync("Details.Vehicles", new { kind = "Consensual", reasonId = reason, contactedAt = when, locationId = place, persons = new[] { Described }, vehicles = new object?[] { null } });
        await OnAsync("Details.Actions", new { kind = "Consensual", reasonId = reason, contactedAt = when, locationId = place, persons = new[] { Described }, actions = new object?[] { null } });

        // An unknown word for a kind is a malformed body.
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PostAsync(Contacts, new
        {
            details = new { kind = "Frisk", reasonId = reason, contactedAt = when, locationId = place, persons = new[] { Described } },
        })).StatusCode);

        // The contact itself is not there to be found, so a record the body names that is not is a 422 that says which.
        foreach (var (details, message) in new (object, string)[]
                 {
                     (await DetailsAsync(officer, place: Guid.NewGuid()), "Location"),
                     (await DetailsAsync(officer, place: place, persons: [new { role = "Contacted", nameId = Guid.NewGuid() }]), "Name"),
                 })
        {
            var missing = await Problem.ReadAsync(await officer.PostAsync(Contacts, new { details }), HttpStatusCode.UnprocessableEntity);
            Assert.StartsWith(message, missing.GetProperty("detail").GetString());
        }
        var id = (await CreateAsync(officer)).GetProperty("id").GetGuid();
        await LockAsync(officer, id);
        await Problem.ReadAsync(await officer.PutAsync($"{Contacts}/{id}", new { details = await DetailsAsync(officer, place: Guid.NewGuid()) }),
            HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Another_officer_changes_nothing_and_another_agency_finds_nothing()
    {
        var (officer, account, colleague, supervisor) = await AgencyAsync();
        var id = (await CreateAsync(officer)).GetProperty("id").GetGuid();
        var details = await DetailsAsync(officer);

        async Task<HttpResponseMessage[]> WritesAsync(ApiClient client) =>
        [
            await client.PutAsync($"{Contacts}/{id}", new { details }), await client.PostAsync($"{Contacts}/{id}/submit"),
            await client.PostAsync($"{Contacts}/{id}/review"), await client.PostAsync($"{Contacts}/{id}/return", new { reason = "Why" }),
            await client.PostAsync($"{Contacts}/{id}/links", new { recordType = "Arrest", recordId = Guid.NewGuid() }),
            await client.PostAsync($"{Contacts}/{id}/lock"),
            await client.SendAsync(HttpMethod.Delete, $"{Contacts}/{id}", new { reason = "Mine" }), await client.PostAsync($"{Contacts}/{id}/restore"),
        ];

        foreach (var refused in await WritesAsync(colleague))
            Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));

        // Another agency's administrator, and a contact that is not there: the same answer.
        var other = await host.CreateUserAsync(RoleNames.Admin, Guid.NewGuid());
        using var stranger = await host.SignedInAsync(other);
        foreach (var missing in await WritesAsync(stranger))
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(missing, HttpStatusCode.NotFound)));
        await Problem.ReadAsync(await stranger.GetAsync($"{Contacts}/{id}/lock"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await stranger.DeleteAsync($"{Contacts}/{id}/lock"), HttpStatusCode.NotFound);
        // Asking after it is in their trail, as opening it would be.
        Assert.Contains(await host.AuditRowsForAsync(other.UserId), r =>
            r.RequestName == "GetFieldContactLockQuery" && r.Outcome == AuditOutcomes.NotFound && r.AggregateId == id);
        await Problem.ReadAsync(await officer.PostAsync($"{Contacts}/{Guid.NewGuid()}/submit"), HttpStatusCode.NotFound);

        // Signed out, and signed in without the antiforgery token.
        using var nobody = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync($"{Contacts}/options")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync($"{Contacts}/{id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.SendAsync(HttpMethod.Post, Contacts, new { details }, withToken: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.SendAsync(HttpMethod.Post, $"{Contacts}/{id}/submit", null, withToken: false)).StatusCode);

        // The officers a form offers.
        var choices = await JsonAsync(await officer.GetAsync($"{Contacts}/officer-choices"));
        Assert.Contains(choices.EnumerateArray(), c => c.GetProperty("userId").GetGuid() == account.UserId);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.SendAsync(HttpMethod.Delete, $"{Contacts}/{id}", new { reason = "Entered twice" })).StatusCode);
        await Problem.ReadAsync(await supervisor.GetAsync($"{Contacts}/{id}/lock"), HttpStatusCode.NotFound);
        Assert.Equal("Draft", (await JsonAsync(await supervisor.PostAsync($"{Contacts}/{id}/restore"))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_stop_is_tied_to_the_citation_it_led_to_and_a_tie_that_is_not_there_is_not_found()
    {
        var (officer, _, _, _) = await AgencyAsync();
        var citation = await CreateCitationAsync(officer);
        var id = (await CreateAsync(officer)).GetProperty("id").GetGuid();
        var links = $"{Contacts}/{id}/links";
        await LockAsync(officer, id);

        var linked = await JsonAsync(await officer.PostAsync(links, new { recordType = "Citation", recordId = citation }));
        Assert.Equal(linked.GetProperty("version").GetGuid(),
            (await JsonAsync(await officer.PostAsync(links, new { recordType = "Citation", recordId = citation }))).GetProperty("version").GetGuid());

        var missing = await Problem.ReadAsync(await officer.PostAsync(links, new { recordType = "Citation", recordId = Guid.NewGuid() }), HttpStatusCode.UnprocessableEntity);
        Assert.StartsWith("Citation", missing.GetProperty("detail").GetString());
        var wrong = await Problem.ReadAsync(await officer.PostAsync(links, new { recordType = "Warrant", recordId = citation }), HttpStatusCode.BadRequest);
        Assert.True(wrong.GetProperty("errors").TryGetProperty("RecordType", out _), wrong.GetRawText());
        await Problem.ReadAsync(await officer.DeleteAsync($"{links}/Arrest/{citation}"), HttpStatusCode.NotFound);

        Assert.Equal(HttpStatusCode.OK, (await officer.DeleteAsync($"{links}/Citation/{citation}")).StatusCode);
        await Problem.ReadAsync(await officer.DeleteAsync($"{links}/Citation/{citation}"), HttpStatusCode.NotFound);
    }

    /// <summary>A complete set of a stop's answers, with <paramref name="result"/>.</summary>
    private static object Answers(string result = "Citation", string? race = "White") => new
    {
        placeKind = "CityStreet", raceOrEthnicityKnownBefore = false, raceOrEthnicity = race, raceOrEthnicitySource = "Determined", gender = "Female",
        reason = "MovingTrafficViolation", searched = false, result, forceUsed = false,
    };

    /// <summary>A citation from a motor vehicle stop, of a person at a place.</summary>
    private static async Task<Guid> StopCitationAsync(ApiClient client)
    {
        var citation = await JsonAsync(await client.PostAsync("/api/v1/citations", new
        {
            description = "Speeding", issueDate = "2026-11-20T14:30:00", defendantNameId = await CreatePersonAsync(client),
            locationId = await CreateLocationAsync(client), fromMotorVehicleStop = true,
        }), HttpStatusCode.Created);
        Assert.Equal((true, true), (citation.GetProperty("fromMotorVehicleStop").GetBoolean(), citation.GetProperty("stopDataMissing").GetBoolean()));
        return citation.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Stop_data_is_recorded_from_the_citation_and_the_citation_leaves_the_list_of_those_missing_it()
    {
        var (officer, _, _, _) = await AgencyAsync();
        var options = (await JsonAsync(await officer.GetAsync($"{Contacts}/options"))).GetProperty("stopData");
        Assert.Equal("Code of Criminal Procedure arts. 2B.0053 and 2B.0054", options.GetProperty("authority").GetString());
        Assert.Equal(6, options.GetProperty("results").GetArrayLength());

        var citation = await StopCitationAsync(officer);
        async Task<int> MissingAsync() =>
            (await JsonAsync(await officer.GetAsync("/api/v1/citations?stopDataMissing=true"))).GetProperty("totalCount").GetInt32();
        Assert.Equal(1, await MissingAsync());

        // Not all of it yet: a draft, and what it needs.
        var made = await JsonAsync(await officer.PostAsync($"/api/v1/citations/{citation}/stop-contact", new
        {
            stopData = Answers(race: null), vehicle = new { plateNumber = "ABC1234", plateStateCode = "TX" },
        }));
        Assert.Equal("Give the driver's race or ethnicity.", Assert.Single(made.GetProperty("missing").EnumerateArray()).GetString());
        var stop = made.GetProperty("contact").GetProperty("id").GetGuid();
        Assert.Equal("Draft", made.GetProperty("contact").GetProperty("status").GetString());
        Assert.Equal(1, await MissingAsync());

        // Under the lock and the version, as every change of the contact.
        var change = new { stopData = Answers(), expectedVersion = made.GetProperty("contact").GetProperty("version").GetGuid() };
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{Contacts}/{stop}/stop-data", change), HttpStatusCode.Conflict)));
        await LockAsync(officer, stop);
        await JsonAsync(await officer.PutAsync($"{Contacts}/{stop}/stop-data", change));
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{Contacts}/{stop}/stop-data", change), HttpStatusCode.Conflict)));
        Assert.Equal("field-contact.stop-result", Problem.Code(await Problem.ReadAsync(
            await officer.PutAsync($"{Contacts}/{stop}/stop-data", new { stopData = Answers("VerbalWarning") }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("Submitted", (await JsonAsync(await officer.PostAsync($"{Contacts}/{stop}/submit"))).GetProperty("status").GetString());
        await UnlockAsync(officer, stop);

        Assert.Equal(0, await MissingAsync());
        var answers = (await JsonAsync(await officer.GetAsync($"{Contacts}/{stop}"))).GetProperty("stopData").GetProperty("answers");
        Assert.Equal(("White", false), (answers.GetProperty("raceOrEthnicity").GetString(), answers.GetProperty("searched").GetBoolean()));
        Assert.Equal(1, (await JsonAsync(await officer.GetAsync($"{Contacts}?stopReason=MovingTrafficViolation&hasStopData=true"))).GetProperty("totalCount").GetInt32());
        Assert.Equal("stop-contact-exists", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/citations/{citation}/stop-contact", new { stopData = Answers() }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("motor-vehicle-stop.answer", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"/api/v1/citations/{await NotFromAStopAsync(officer)}/stop-contact", new { stopData = Answers() }), HttpStatusCode.UnprocessableEntity)));
    }

    private static async Task<Guid> NotFromAStopAsync(ApiClient client) => (await JsonAsync(await client.PostAsync("/api/v1/citations", new
    {
        description = "Loud music", issueDate = "2026-11-20T14:30:00", fromMotorVehicleStop = false,
    }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    [Fact]
    public async Task An_arrest_is_linked_to_the_stop_by_its_number_and_a_body_that_says_both_or_nothing_is_refused()
    {
        var (officer, _, colleague, _) = await AgencyAsync();
        var citation = await StopCitationAsync(officer);
        var number = (await JsonAsync(await officer.PostAsync($"/api/v1/citations/{citation}/stop-contact", new
        {
            stopData = Answers("CitationAndArrest"),
        }))).GetProperty("contact").GetProperty("recordNumber").GetInt64();
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(officer)}/stop-contact";

        var both = await Problem.ReadAsync(await officer.PostAsync(arrest, new { stopNumber = number, stopData = Answers() }), HttpStatusCode.BadRequest);
        Assert.True(both.GetProperty("errors").TryGetProperty("StopNumber", out _), both.GetRawText());
        var nothing = await Problem.ReadAsync(await officer.PostAsync(arrest, new { }), HttpStatusCode.BadRequest);
        Assert.True(nothing.GetProperty("errors").TryGetProperty("StopData", out _), nothing.GetRawText());
        var wrong = await Problem.ReadAsync(await officer.PostAsync(arrest, new
        {
            stopData = Answers(), locationId = Guid.Empty, vehicle = new { plateNumber = new string('9', 60) },
        }), HttpStatusCode.BadRequest);
        foreach (var field in new[] { "LocationId", "Vehicle.PlateNumber" })
            Assert.True(wrong.GetProperty("errors").TryGetProperty(field, out _), wrong.GetRawText());
        // The stop is the body's to name, so one that is not there is a 422; the record is the route's, a 404.
        await Problem.ReadAsync(await officer.PostAsync(arrest, new { stopNumber = 999_999 }), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{Guid.NewGuid()}/stop-contact", new { stopNumber = number }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/arrests/{Guid.NewGuid()}/stop-contact", new { stopData = Answers() }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await colleague.PostAsync(arrest, new { stopNumber = number }), HttpStatusCode.Forbidden);

        var linked = await JsonAsync(await officer.PostAsync(arrest, new { stopNumber = number }));
        Assert.Equal(number, linked.GetProperty("contact").GetProperty("recordNumber").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.SendAsync(HttpMethod.Post, arrest, new { stopNumber = number }, withToken: false)).StatusCode);
        using var nobody = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/api/v1/arrests?stopDataMissing=true")).StatusCode);
    }

    [Fact]
    public async Task A_contact_open_elsewhere_names_its_holder_when_it_is_taken_over_deleted_or_moved_to_another_unit()
    {
        var agency = Guid.NewGuid();
        var (officer, account, _, supervisor) = await AgencyAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var unitId = (await JsonAsync(await admin.PostAsync("/api/v1/units", new { name = "Vice " + Guid.NewGuid().ToString("N")[..6], kind = 0 }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var id = (await CreateAsync(officer)).GetProperty("id").GetGuid();
        await LockAsync(officer, id);

        foreach (var refused in new[]
                 {
                     await supervisor.SendAsync(HttpMethod.Delete, $"{Contacts}/{id}", new { reason = "Entered twice" }),
                     await supervisor.PutAsync($"/api/v1/records/field-contacts/{id}/owning-unit", new { unitId }),
                 })
        {
            var held = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            Assert.Equal("record.locked", Problem.Code(held));
            Assert.Equal(account.UserId, held.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{Contacts}/{id}/lock/take-over",
            new { reason = "Shift change", expectedHolderUserId = account.UserId })).StatusCode);
        var status = await JsonAsync(await supervisor.GetAsync($"{Contacts}/{id}/lock"));
        Assert.True(status.GetProperty("isLocked").GetBoolean());
        Assert.NotEqual(account.UserId, status.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        await UnlockAsync(supervisor, id);
    }

    [Fact]
    public async Task With_the_module_switched_off_every_route_is_refused_and_says_so()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var details = await DetailsAsync(officer);
        var id = (await CreateAsync(officer, details)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.FieldContacts}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        foreach (var response in new[]
                 {
                     await officer.GetAsync($"{Contacts}/options"), await officer.GetAsync($"{Contacts}/officer-choices"),
                     await officer.GetAsync(Contacts), await officer.GetAsync($"{Contacts}/{id}"), await admin.GetAsync($"{Contacts}/review-queue"),
                     await officer.GetAsync($"/api/v1/citations/{Guid.NewGuid()}/field-contacts"),
                     await officer.GetAsync($"/api/v1/names/{Guid.NewGuid()}/field-contacts"), await officer.GetAsync($"/api/v1/vehicles/{Guid.NewGuid()}/field-contacts"),
                     await officer.GetAsync($"/api/v1/locations/{Guid.NewGuid()}/field-contacts"),
                     await officer.PostAsync($"{Contacts}/search", new { platePattern = "ABC1234" }), await admin.PostAsync($"{Contacts}/export"),
                     await officer.PostAsync(Contacts, new { details }), await officer.PutAsync($"{Contacts}/{id}", new { details }),
                     await officer.PostAsync($"{Contacts}/{id}/submit"), await officer.PostAsync($"{Contacts}/{id}/lock"),
                     await officer.GetAsync($"{Contacts}/{id}/lock"), await officer.DeleteAsync($"{Contacts}/{id}/links/Arrest/{Guid.NewGuid()}"),
                     await admin.GetAsync($"{Contacts}/retention-queue"), await admin.GetAsync($"{Contacts}/retention-queue/{id}"),
                     await admin.PostAsync($"{Contacts}/{id}/holds", new { reason = "Appeal", reviewOn = "2030-01-01" }),
                     await admin.SendAsync(HttpMethod.Delete, $"{Contacts}/{id}/holds/{Guid.NewGuid()}", new { reason = "Dismissed" }),
                     await admin.GetAsync($"{Contacts}/disposals"),
                     await admin.PostAsync($"{Contacts}/disposals", new { fieldContactIds = new[] { id }, scheduleItem = "PS4125-05a", reason = "Past its period" }),
                     await admin.PostAsync($"{Contacts}/disposals/{Guid.NewGuid()}/confirm", new { expectedVersion = Guid.NewGuid() }),
                     await admin.PostAsync($"{Contacts}/disposals/{Guid.NewGuid()}/withdraw"),
                 })
        {
            var refused = await Problem.ReadAsync(response, HttpStatusCode.Forbidden);
            Assert.Equal("module-switched-off", Problem.Code(refused));
            Assert.Equal(ModuleCatalog.FieldContacts, refused.GetProperty("module").GetString());
        }
    }

    [Fact]
    public async Task What_a_contact_says_is_in_the_audit_trail_only_as_an_old_and_a_new_value()
    {
        var (officer, account, _, _) = await AgencyAsync();
        // Letters alone: a run of nine or ten digits would be kept as a code.
        var secret = "Zz" + string.Concat(Guid.NewGuid().ToString("N").Select(c => char.IsDigit(c) ? (char)(c - '0' + 'g') : c));
        var id = (await CreateAsync(officer, await DetailsAsync(officer, "Detention", $"Basis {secret}", $"Said {secret}",
            persons: [new { role = "Contacted", descriptionAtTime = secret }]))).GetProperty("id").GetGuid();
        await LockAsync(officer, id);
        await JsonAsync(await officer.PutAsync($"{Contacts}/{id}", new { details = await DetailsAsync(officer, "Detention", secret, $"{secret} again") }));
        // A refused save's row names the contact and quotes nothing either.
        await Problem.ReadAsync(await officer.PutAsync($"{Contacts}/{id}", new { details = await DetailsAsync(officer, "Detention", "", secret, persons: [new { descriptionAtTime = secret }]) }),
            HttpStatusCode.BadRequest);

        Assert.Equal(0, await host.AuditRowsSayingAsync(secret));
        // The save alone keeps it, as the old and the new value of what it changed.
        Assert.Equal(1, await host.AuditRowsContainingAsync(secret));
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.AggregateId == id && r.Outcome != "Succeeded");
    }

    // ---- Reading (PR 4b) ----

    private static async Task<List<Guid>> IdsAsync(ApiClient client, string path) =>
        (await JsonAsync(await client.GetAsync(path))) is var answer && answer.ValueKind == JsonValueKind.Array
            ? answer.EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList()
            : answer.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

    [Fact]
    public async Task A_contact_is_at_the_address_its_creation_gave_and_is_listed_queued_and_on_its_report()
    {
        var (officer, account, colleague, supervisor) = await AgencyAsync();
        var citation = await CreateCitationAsync(officer);
        var response = await officer.PostAsync(Contacts, new { details = await DetailsAsync(officer, "Detention", "Matched the broadcast description") });
        var created = await JsonAsync(response, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"{Contacts}/{id}", response.Headers.Location?.OriginalString);

        var contact = await JsonAsync(await officer.GetAsync(response.Headers.Location!.OriginalString));
        Assert.Equal(("Detention", "Draft", Made),
            (contact.GetProperty("kind").GetString(), contact.GetProperty("status").GetString(), contact.GetProperty("contactedAt").GetString()));
        Assert.Equal(created.GetProperty("version").GetGuid(), contact.GetProperty("version").GetGuid());
        Assert.True(contact.GetProperty("steps").GetProperty("change").GetProperty("allowed").GetBoolean());
        Assert.Equal(id, (await JsonAsync(await colleague.GetAsync($"{Contacts}/by-number/{created.GetProperty("recordNumber").GetInt64()}"))).GetProperty("id").GetGuid());

        await LockAsync(officer, id);
        await JsonAsync(await officer.PostAsync($"{Contacts}/{id}/links", new { recordType = "Citation", recordId = citation }));
        await JsonAsync(await officer.PostAsync($"{Contacts}/{id}/submit"));
        await UnlockAsync(officer, id);

        Assert.Equal([id], await IdsAsync(colleague, $"{Contacts}?kind=Detention&kind=Observation&status=Submitted&awaitingReview=true&reportingOfficerUserId={account.UserId}&from={Day}&to={Day}"));
        Assert.Empty(await IdsAsync(colleague, $"{Contacts}?from={DayAfter}"));
        Assert.Equal([id], await IdsAsync(supervisor, $"{Contacts}/review-queue?pageSize=10"));
        Assert.Equal([id], await IdsAsync(officer, $"/api/v1/citations/{citation}/field-contacts"));
        await Problem.ReadAsync(await officer.GetAsync($"{Contacts}/review-queue"), HttpStatusCode.Forbidden);
        foreach (var report in new[] { "incidents", "arrests", "citations" })
            await Problem.ReadAsync(await officer.GetAsync($"/api/v1/{report}/{Guid.NewGuid()}/field-contacts"), HttpStatusCode.NotFound);

        // Days the wrong way round, and a page too large, are said on their fields.
        var refused = await Problem.ReadAsync(await officer.GetAsync($"{Contacts}?from=2026-07-15&to=2026-07-14"), HttpStatusCode.BadRequest);
        Assert.True(refused.GetProperty("errors").TryGetProperty("To", out _), refused.GetRawText());
        await Problem.ReadAsync(await officer.GetAsync($"{Contacts}?pageSize=5000"), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await officer.GetAsync($"{Contacts}?kind=Frisk"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Opening_a_contact_leaves_a_row_and_a_restricted_ones_opening_a_second_and_nobody_else_learns_of_it()
    {
        var agency = Guid.NewGuid();
        var (officer, account, colleague, _) = await AgencyAsync(agency);
        var reviewer = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(reviewer);
        var created = await CreateAsync(officer, await DetailsAsync(officer, persons: [new { role = "Contacted", descriptionAtTime = "Slim, grey hood", estimatedAgeLow = 13, estimatedAgeHigh = 15 }]));
        var (id, number) = (created.GetProperty("id").GetGuid(), created.GetProperty("recordNumber").GetInt64());

        Assert.Equal(id, (await JsonAsync(await supervisor.GetAsync($"{Contacts}/{id}"))).GetProperty("id").GetGuid());
        Assert.Equal([id], await IdsAsync(supervisor, Contacts));
        var rows = await host.AuditRowsForAsync(reviewer.UserId);
        Assert.Contains(rows, r => r.RequestName == "GetFieldContactByIdQuery" && r.Outcome == AuditOutcomes.Succeeded && r.AggregateId == id);
        Assert.Contains(rows, r => r.EventType == IRestrictedRecordAccessLog.Opened && r.AggregateId == id);
        Assert.Contains(rows, r => r.RequestName == "GetFieldContactsPageQuery" && r.Outcome == AuditOutcomes.Succeeded);

        // A colleague is given the answer of a contact that is not there, by either address, and an empty list.
        var other = await Problem.ReadAsync(await colleague.GetAsync($"{Contacts}/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
        foreach (var path in new[] { $"{Contacts}/{id}", $"{Contacts}/by-number/{number}" })
        {
            var missing = await Problem.ReadAsync(await colleague.GetAsync(path), HttpStatusCode.NotFound);
            Assert.Equal((other.GetProperty("title").GetString(), other.GetProperty("detail").GetString()),
                (missing.GetProperty("title").GetString(), missing.GetProperty("detail").GetString()));
        }
        Assert.Empty(await IdsAsync(colleague, Contacts));
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.AggregateId == id); // the officer's own, who entered it
    }

    // ---- Search, the sections of a name, a vehicle and a location, and the export (PR 4c) ----

    private static async Task<Guid> PersonAsync(ApiClient client, string lastName) => (await JsonAsync(await client.PostAsync("/api/v1/names",
        new { nameType = "Person", lastOrBusinessName = lastName, firstName = "Jordan", dateOfBirth = "1990-05-20" }), HttpStatusCode.Created))
        .GetProperty("name").GetProperty("id").GetGuid();

    [Fact]
    public async Task A_contact_is_found_by_who_what_and_where_and_listed_on_each_records_page()
    {
        var (officer, _, colleague, _) = await AgencyAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (person, place) = (await PersonAsync(officer, $"Contactkept{tag}"), await CreateLocationAsync(officer, $"120 Contactway{tag}"));
        var plate = "Q" + tag[..6].ToUpperInvariant();
        var vehicle = await VehicleApiTests.CreateVehicleAsync(officer, VehicleApiTests.NewVin(), plate);
        var id = (await CreateAsync(officer, new
        {
            kind = "Consensual", reasonId = await ReasonAsync(officer), contactedAt = Made, locationId = place,
            persons = new object[] { new { role = "Contacted", nameId = person }, Described },
            vehicles = new object[] { new { vehicleId = vehicle, plateNumber = plate, plateStateCode = "TX" } },
        })).GetProperty("id").GetGuid();

        async Task<List<Guid>> SearchAsync(object body) =>
            (await JsonAsync(await colleague.PostAsync($"{Contacts}/search", body))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        foreach (var body in new object[]
                 {
                     new { name = $"contactkept{tag}, jor" }, new { nameId = person }, new { nameId = person, dateOfBirth = "1990-05-20" },
                     new { platePattern = plate.ToLowerInvariant(), plateStateCode = "TX" }, new { vehicleId = vehicle }, new { locationId = place },
                     new { addressContains = $"120 contactway{tag}" },
                     new { name = $"contactkept{tag}", vehicleId = vehicle, locationId = place, from = Day, to = Day, purpose = "Burglary follow-up", pageSize = 5 },
                 })
            Assert.True((await SearchAsync(body)).SequenceEqual([id]), body.ToString());
        Assert.Empty(await SearchAsync(new { nameId = person, from = DayAfter }));
        Assert.Empty(await SearchAsync(new { nameId = person, platePattern = "ZZZ9999" }));

        // A name says too whether one was withheld; the other two are pages.
        var onName = await JsonAsync(await colleague.GetAsync($"/api/v1/names/{person}/field-contacts?pageSize=10"));
        Assert.False(onName.GetProperty("withheld").GetBoolean());
        var row = Assert.Single(onName.GetProperty("contacts").GetProperty("items").EnumerateArray());
        Assert.Equal((id, $"Contactkept{tag}, Jordan"), (row.GetProperty("id").GetGuid(), row.GetProperty("person").GetProperty("name").GetString()));
        Assert.Equal([id], await IdsAsync(colleague, $"/api/v1/vehicles/{vehicle}/field-contacts"));
        Assert.Equal([id], await IdsAsync(colleague, $"/api/v1/locations/{place}/field-contacts?pageNumber=1"));

        // Refusals: what is wrong is on its field, and a record that is not there is not found, here or at another agency's reader.
        foreach (var (field, body) in new (string, object?)[]
                 {
                     ("Name", new { from = "2026-07-01" }), ("Name", new { name = "S" }), ("PlatePattern", new { platePattern = "A*" }),
                     ("PlateStateCode", new { name = "Sample", plateStateCode = "TX" }), ("To", new { name = "Sample", from = "2026-07-02", to = "2026-07-01" }),
                 })
        {
            var refused = await Problem.ReadAsync(await colleague.PostAsync($"{Contacts}/search", body), HttpStatusCode.BadRequest);
            Assert.True(refused.GetProperty("errors").TryGetProperty(field, out _), refused.GetRawText());
        }
        await Problem.ReadAsync(await colleague.GetAsync($"/api/v1/names/{person}/field-contacts?pageSize=5000"), HttpStatusCode.BadRequest);
        foreach (var record in new[] { "names", "vehicles", "locations" })
            await Problem.ReadAsync(await colleague.GetAsync($"/api/v1/{record}/{Guid.NewGuid()}/field-contacts"), HttpStatusCode.NotFound);

        // The record indices are the jurisdiction's; the contacts on them are each agency's own.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        Assert.Empty(await IdsAsync(elsewhere, $"/api/v1/vehicles/{vehicle}/field-contacts"));
        Assert.Empty((await JsonAsync(await elsewhere.PostAsync($"{Contacts}/search", new { vehicleId = vehicle }))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_search_is_recorded_with_its_purpose_and_without_the_plate_and_needs_one_where_the_agency_says_so()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.FieldContactSearchPurpose, FieldContactSearchPurposes.Required);
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        Assert.True((await JsonAsync(await officer.GetAsync($"{Contacts}/options"))).GetProperty("searchPurposeRequired").GetBoolean());

        var plate = "Q" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
        var refused = await Problem.ReadAsync(await officer.PostAsync($"{Contacts}/search", new { platePattern = plate }), HttpStatusCode.BadRequest);
        Assert.True(refused.GetProperty("errors").TryGetProperty("Purpose", out _), refused.GetRawText());
        // No digits: a run of nine or ten, which a random id can hold, is kept as an SSN's or a phone's token.
        const string purpose = "Follow-up to the break-ins on Elm Street";
        await JsonAsync(await officer.PostAsync($"{Contacts}/search", new { platePattern = plate, purpose }));

        Assert.Equal(1, await host.AuditRowsContainingAsync(purpose));
        Assert.Equal(0, await host.AuditRowsContainingAsync(plate));
        Assert.Equal(2, (await host.AuditRowsForAsync(account.UserId)).Count(r => r.RequestName == "SearchFieldContactsQuery"));
    }

    // ---- Retention, holds and disposal (PR 6a and 6b) ----

    /// <summary>Four years old, which nobody could enter: past the default period of 36 months.</summary>
    private async Task ExpireAsync(params Guid[] ids)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var made = DateTime.UtcNow.Date.AddYears(-4);
        await db.FieldContacts.IgnoreQueryFilters().Where(c => ids.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.ContactedAtUtc, made));
        await db.FieldContactReadModels.Where(c => ids.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.ContactedAtUtc, made));
    }

    [Fact]
    public async Task A_contact_past_its_period_is_opened_from_the_retention_queue_and_a_hold_puts_it_back()
    {
        var agency = Guid.NewGuid();
        var (officer, _, _, supervisor) = await AgencyAsync(agency);
        var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var id = (await CreateAsync(officer)).GetProperty("id").GetGuid();
        var recent = (await CreateAsync(officer)).GetProperty("id").GetGuid();
        await ExpireAsync(id);

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.GetAsync($"{Contacts}/{id}"), HttpStatusCode.NotFound)));
        Assert.Equal([recent], await IdsAsync(officer, Contacts));
        foreach (var refused in new[] { officer, supervisor })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await refused.GetAsync($"{Contacts}/retention-queue")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await refused.GetAsync($"{Contacts}/retention-queue/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await refused.PostAsync($"{Contacts}/{id}/holds", new { reason = "Appeal", reviewOn = "2030-01-01" })).StatusCode);
        }

        var queue = await JsonAsync(await records.GetAsync($"{Contacts}/retention-queue"));
        var row = Assert.Single(queue.GetProperty("contacts").GetProperty("items").EnumerateArray());
        Assert.Equal((id, 0), (row.GetProperty("contact").GetProperty("id").GetGuid(), queue.GetProperty("restrictedCount").GetInt32()));
        var opened = await JsonAsync(await records.GetAsync($"{Contacts}/retention-queue/{id}"));
        Assert.True(opened.GetProperty("retention").GetProperty("isExpired").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await records.GetAsync($"{Contacts}/retention-queue/{recent}")).StatusCode);

        // What a hold needs, each said where the form can show it.
        var invalid = await Problem.ReadAsync(await records.PostAsync($"{Contacts}/{id}/holds", new { }), HttpStatusCode.BadRequest);
        Assert.Equal(["Reason", "ReviewOn"], invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal("field-contact.hold", Problem.Code(await Problem.ReadAsync(
            await records.PostAsync($"{Contacts}/{id}/holds", new { reason = "Appeal", reviewOn = today.AddDays(400) }), HttpStatusCode.UnprocessableEntity)));

        var saved = await JsonAsync(await records.PostAsync($"{Contacts}/{id}/holds", new { reason = "Named in an open appeal", reviewOn = today.AddDays(90) }));
        Assert.False(saved.GetProperty("isExpired").GetBoolean());
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await officer.GetAsync($"{Contacts}/{id}"))).GetProperty("retention").ValueKind);
        var held = Assert.Single((await JsonAsync(await records.GetAsync($"{Contacts}/retention-queue?view=Held"))).GetProperty("contacts").GetProperty("items").EnumerateArray());
        Assert.Equal("Named in an open appeal", held.GetProperty("hold").GetProperty("reason").GetString());
        Assert.False((await JsonAsync(await records.GetAsync($"{Contacts}/retention-queue/{id}"))).GetProperty("retention").GetProperty("isExpired").GetBoolean());

        var hold = $"{Contacts}/{id}/holds/{saved.GetProperty("holdId").GetGuid()}";
        Assert.Equal(HttpStatusCode.BadRequest, (await records.DeleteAsync(hold)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await records.SendAsync(HttpMethod.Delete, $"{Contacts}/{id}/holds/{Guid.NewGuid()}", new { reason = "Dismissed" })).StatusCode);
        Assert.True((await JsonAsync(await records.SendAsync(HttpMethod.Delete, hold, new { reason = "Dismissed" }))).GetProperty("isExpired").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"{Contacts}/{id}")).StatusCode);
        Assert.Equal("field-contact.hold", Problem.Code(await Problem.ReadAsync(
            await records.SendAsync(HttpMethod.Delete, hold, new { reason = "Again" }), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task Expired_contacts_are_disposed_of_when_a_second_person_confirms_it()
    {
        const string Disposals = $"{Contacts}/disposals";
        var agency = Guid.NewGuid();
        var (officer, _, _, supervisor) = await AgencyAsync(agency);
        var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var second = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var secret = "Zz" + Guid.NewGuid().ToString("N");
        var first = await CreateAsync(officer, await DetailsAsync(officer, "Detention", $"Basis {secret}", $"Said {secret}"));
        var (id, other) = (first.GetProperty("id").GetGuid(), (await CreateAsync(officer)).GetProperty("id").GetGuid());
        await ExpireAsync(id, other);
        object Of(params Guid[] ids) => new { fieldContactIds = ids, scheduleItem = "PS4125-05a", reason = "Past its period" };
        static Task<JsonElement> RefusedAsync(HttpResponseMessage response, HttpStatusCode status) => Problem.ReadAsync(response, status);

        foreach (var refused in new[] { officer, supervisor })
            foreach (var response in new[]
                     {
                         await refused.GetAsync(Disposals), await refused.PostAsync(Disposals, Of(id)),
                         await refused.PostAsync($"{Disposals}/{Guid.NewGuid()}/confirm", new { expectedVersion = Guid.NewGuid() }),
                         await refused.PostAsync($"{Disposals}/{Guid.NewGuid()}/withdraw"),
                     })
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // What a proposal needs, each said where the form can show it; and one contact that is not on the queue refuses them all.
        var invalid = await RefusedAsync(await records.PostAsync(Disposals, new { }), HttpStatusCode.BadRequest);
        Assert.Equal(["FieldContactIds", "Reason", "ScheduleItem"], invalid.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal("field-contact.disposal-selection-changed", Problem.Code(await RefusedAsync(await records.PostAsync(Disposals, Of(id, Guid.NewGuid())), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NotFound, (await records.PostAsync($"{Disposals}/{Guid.NewGuid()}/withdraw")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await records.PostAsync($"{Disposals}/{Guid.NewGuid()}/confirm", new { expectedVersion = Guid.NewGuid() })).StatusCode);

        var withdrawn = (await JsonAsync(await records.PostAsync(Disposals, Of(id, other)))).GetProperty("id").GetGuid();
        Assert.Equal("field-contact.disposal", Problem.Code(await RefusedAsync(await second.PostAsync(Disposals, Of(other)), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("Withdrawn", (await JsonAsync(await second.PostAsync($"{Disposals}/{withdrawn}/withdraw"))).GetProperty("status").GetString());

        var proposed = await JsonAsync(await records.PostAsync(Disposals, Of(id)));
        var confirm = $"{Disposals}/{proposed.GetProperty("id").GetGuid()}/confirm";
        var version = new { expectedVersion = proposed.GetProperty("version").GetGuid() };
        var listed = Assert.Single((await JsonAsync(await second.GetAsync(Disposals))).GetProperty("items").EnumerateArray());
        Assert.Equal((true, 1, "Past its period"), (listed.GetProperty("canConfirm").GetBoolean(), listed.GetProperty("contactCount").GetInt32(), listed.GetProperty("reason").GetString()));
        Assert.Equal("field-contact.disposal-another-user", Problem.Code(await RefusedAsync(await records.PostAsync(confirm, version), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.BadRequest, (await second.PostAsync(confirm, new { })).StatusCode);
        Assert.Equal("concurrency", Problem.Code(await RefusedAsync(await second.PostAsync(confirm, new { expectedVersion = Guid.NewGuid() }), HttpStatusCode.Conflict)));

        var confirmed = await ApiTestHost.SendOnceNoRebuildRunsAsync(() => second.PostAsync(confirm, version), FieldContactDisposal.BusyCode);
        Assert.Equal("Confirmed", (await JsonAsync(confirmed)).GetProperty("status").GetString());
        Assert.Equal("field-contact.disposal-not-open", Problem.Code(await RefusedAsync(await second.PostAsync(confirm, version), HttpStatusCode.Conflict)));
        var kept = Assert.Single((await JsonAsync(await second.GetAsync($"{Disposals}?view=Confirmed"))).GetProperty("items").EnumerateArray());
        var contact = Assert.Single(kept.GetProperty("contacts").EnumerateArray());
        Assert.Equal((JsonValueKind.Null, first.GetProperty("recordNumber").GetInt64()), (contact.GetProperty("id").ValueKind, contact.GetProperty("recordNumber").GetInt64()));
        Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync($"{Contacts}/retention-queue/{id}")).StatusCode);
        var left = Assert.Single((await JsonAsync(await second.GetAsync($"{Contacts}/retention-queue"))).GetProperty("contacts").GetProperty("items").EnumerateArray());
        Assert.Equal((other, JsonValueKind.Null), (left.GetProperty("contact").GetProperty("id").GetGuid(), left.GetProperty("disposalId").ValueKind));
        using var scope = host.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<AppDbContext>().FieldContacts.IgnoreQueryFilters().Where(c => c.Id == id).Select(c => c.Narrative).SingleAsync());
    }

    [Fact]
    public async Task The_list_leaves_as_a_file_with_the_bodys_filters_for_someone_who_may_export()
    {
        var agency = Guid.NewGuid();
        var (officer, _, _, _) = await AgencyAsync(agency);
        using var records = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (kept, other) = (await PersonAsync(officer, $"Exportkept{tag}"), await PersonAsync(officer, $"Exportother{tag}"));
        await CreateAsync(officer, await DetailsAsync(officer, "Detention", "Matched the description", persons: [new { role = "Contacted", nameId = kept }]));
        await CreateAsync(officer, await DetailsAsync(officer, persons: [new { role = "Contacted", nameId = other }]));

        var response = await records.PostAsync($"{Contacts}/export", new { kind = new[] { "Detention" }, pageNumber = 99, pageSize = 1 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("field-contacts", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var csv = await response.Content.ReadAsStringAsync();
        Assert.Contains($"Exportkept{tag}", csv);
        Assert.DoesNotContain($"Exportother{tag}", csv);
        Assert.Contains($"Exportother{tag}", await (await records.PostAsync($"{Contacts}/export")).Content.ReadAsStringAsync());
        Assert.Equal(2, await host.RecordOutputCountAsync(agency, RecordOutputs.FieldContactList));

        // A wrong filter is on its field, as on the list. Officers do not hold records.export by default.
        var refused = await Problem.ReadAsync(await records.PostAsync($"{Contacts}/export", new { from = "2026-07-15", to = "2026-07-14" }), HttpStatusCode.BadRequest);
        Assert.True(refused.GetProperty("errors").TryGetProperty("To", out _), refused.GetRawText());
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.PostAsync($"{Contacts}/export"), HttpStatusCode.Forbidden)));
    }
}
