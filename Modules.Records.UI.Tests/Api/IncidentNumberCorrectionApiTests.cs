using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// <c>POST /incidents/{id}/correct-number</c> (the owner's ruling of 14 December 2026): the only way to change an existing
/// incident's number, for users granted <c>incident.correct-number</c> (Records, Records supervisor and Admin by default),
/// with a reason; a save that changes the number is refused, and the actions say whether the correction is offered.
/// </summary>
public sealed class IncidentNumberCorrectionApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_records_clerk_corrects_the_number_with_a_reason_and_the_record_shows_what_it_replaced()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var clerkAccount = await host.CreateUserAsync(RoleNames.Records);
        using var clerk = await host.SignedInAsync(clerkAccount);
        var id = await CreateIncidentAsync(officer);
        var previous = await NumberAsync(officer, id);
        const string corrected = "26-corr01";

        Assert.True((await ActionAsync(clerk, id)).GetProperty("allowed").GetBoolean());
        var dto = await JsonAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/correct-number",
            new { incidentNumber = corrected, reason = "The CAD number was typed for the incident number." }));

        Assert.Equal(corrected.ToUpperInvariant(), dto.GetProperty("details").GetProperty("incidentNum").GetString());
        Assert.Equal(previous, dto.GetProperty("previousIncidentNum").GetString());
        Assert.Equal("The CAD number was typed for the incident number.", dto.GetProperty("numberCorrectionReason").GetString());
        Assert.Equal(clerkAccount.UserId, dto.GetProperty("numberCorrectedByUserId").GetGuid());
        Assert.Equal(corrected.ToUpperInvariant(), await NumberAsync(officer, id));
    }

    [Fact]
    public async Task An_officer_or_a_patrol_supervisor_gets_403_and_the_actions_say_so()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var id = await CreateIncidentAsync(officer);
        var number = await NumberAsync(officer, id);

        foreach (var client in new[] { officer, supervisor })
        {
            Assert.Equal("forbidden", (await ActionAsync(client, id)).GetProperty("code").GetString());
            var refused = await Problem.ReadAsync(await client.PostAsync($"/api/v1/incidents/{id}/correct-number",
                new { incidentNumber = "26-NOPE1", reason = "Typed wrong." }), HttpStatusCode.Forbidden);
            Assert.Equal("forbidden", Problem.Code(refused));
        }
        Assert.Equal(number, await NumberAsync(officer, id));
    }

    [Fact]
    public async Task Another_agencys_incident_is_not_found()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var clerkB = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, ApiTestHost.AgencyB));
        var id = await CreateIncidentAsync(officer);
        var number = await NumberAsync(officer, id);

        var refused = await Problem.ReadAsync(await clerkB.PostAsync($"/api/v1/incidents/{id}/correct-number",
            new { incidentNumber = "26-AGB01", reason = "Typed wrong." }), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(refused));
        Assert.Equal(number, await NumberAsync(officer, id));
    }

    [Fact]
    public async Task A_bad_number_or_a_missing_reason_is_400_on_its_field_and_a_taken_number_is_422()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var id = await CreateIncidentAsync(officer);
        var other = await CreateIncidentAsync(officer);

        var invalid = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/correct-number",
            new { incidentNumber = "26 0001", reason = " " }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        var errors = invalid.GetProperty("errors");
        Assert.Equal("The incident number can't have a blank in it (NIBRS error 115).", errors.GetProperty("IncidentNumber")[0].GetString());
        Assert.Equal("Say why the incident number is being corrected.", errors.GetProperty("Reason")[0].GetString());

        var taken = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/correct-number",
            new { incidentNumber = await NumberAsync(officer, other), reason = "Typed wrong." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.number.taken", Problem.Code(taken));
    }

    [Fact]
    public async Task A_save_that_changes_the_number_is_422_and_names_the_action()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var id = await CreateIncidentAsync(officer);
        var number = await NumberAsync(officer, id);

        var refused = await Problem.ReadAsync(await officer.SaveAsync($"/api/v1/incidents/{id}",
            new { incidentNum = number + "9", description = "Changed" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.number.read-only", Problem.Code(refused));
        Assert.Contains("Correct incident number", refused.GetProperty("detail").GetString());
        Assert.Equal(number, await NumberAsync(officer, id));
    }

    [Fact]
    public async Task While_another_user_edits_the_report_the_correction_is_409_naming_them()
    {
        var holderAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var holder = await host.SignedInAsync(holderAccount);
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var id = await CreateIncidentAsync(holder);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        var action = await ActionAsync(clerk, id);
        Assert.Equal("record.locked", action.GetProperty("code").GetString());
        var refused = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/correct-number",
            new { incidentNumber = "26-LOCK01", reason = "Typed wrong." }), HttpStatusCode.Conflict);
        Assert.Equal("record.locked", Problem.Code(refused));
        Assert.Equal(holderAccount.UserId, refused.GetProperty("lockedBy").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task The_actions_offer_the_correction_on_an_open_report_and_not_once_it_is_voided()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var id = await CreateCompleteIncidentAsync(officer);
        Assert.Equal("Open", (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"))).GetProperty("status").GetString());
        Assert.True((await ActionAsync(clerk, id)).GetProperty("allowed").GetBoolean());

        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/void", new { reason = "Duplicate of another report" }));

        var action = await ActionAsync(clerk, id);
        Assert.False(action.GetProperty("allowed").GetBoolean());
        Assert.Equal("incident.number.voided", action.GetProperty("code").GetString());
        var refused = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/incidents/{id}/correct-number",
            new { incidentNumber = "26-VOID01", reason = "Typed wrong." }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.number.voided", Problem.Code(refused));
    }

    [Fact]
    public async Task The_openapi_document_has_the_route_its_request_and_the_action()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var document = await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"));

        Assert.True(document.GetProperty("paths").TryGetProperty("/api/v1/incidents/{id}/correct-number", out _));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        var request = schemas.GetProperty("CorrectIncidentNumberRequest").GetProperty("properties");
        Assert.True(request.TryGetProperty("incidentNumber", out _) && request.TryGetProperty("reason", out _));
        Assert.True(schemas.GetProperty("IncidentActionsDto").GetProperty("properties").TryGetProperty("correctNumber", out _));
        var incident = schemas.GetProperty("IncidentDto").GetProperty("properties");
        foreach (var name in new[] { "previousIncidentNum", "numberCorrectionReason", "numberCorrectedAtUtc", "numberCorrectedByUserId" })
            Assert.True(incident.TryGetProperty(name, out _), name);
    }

    private static async Task<string?> NumberAsync(ApiClient client, Guid id) =>
        (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();

    private static async Task<JsonElement> ActionAsync(ApiClient client, Guid id) =>
        (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}/actions"))).GetProperty("correctNumber");
}
