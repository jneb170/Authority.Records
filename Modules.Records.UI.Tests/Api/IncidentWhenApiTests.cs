using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Post-MVP item 2, "When it happened", over the real host: the create's <c>reportedOn</c>, the save's <c>when</c>
/// (left out keeps both times, given replaces both), and the refusals as the API answers them.
/// </summary>
public sealed class IncidentWhenApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly TimeSpan Cst = TimeSpan.FromHours(-6);
    // Found at opening: in at 02:47, out at 02:58, reported at 06:40 (CST, 15 January 2025).
    private static readonly DateTimeOffset From = new(2025, 1, 15, 2, 47, 0, Cst);
    private static readonly DateTimeOffset To = new(2025, 1, 15, 2, 58, 0, Cst);
    private static readonly DateTimeOffset Reported = new(2025, 1, 15, 6, 40, 0, Cst);
    private static readonly DateTimeOffset Future = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Chicago = "America/Chicago";

    [Fact]
    public async Task Create_TakesReportedOn_AndASave_ReplacesTheTimesOnlyWhenItSendsWhen()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var created = await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description = "Burglary found at opening", reportedOn = Reported }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var url = $"/api/v1/incidents/{id}";
        var number = created.GetProperty("details").GetProperty("incidentNum").GetString();
        Assert.Equal(Reported.UtcDateTime, Instant(created, "reportedOn"));
        Assert.Equal(-360, created.GetProperty("reportedOnOffsetMinutes").GetInt32());
        Assert.Null(Instant(created, "occurredTo"));

        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync(url, new
        {
            incidentNum = number,
            occurredOn = From,
            occurredOnTimeZoneId = Chicago,
            when = new { occurredTo = To, reportedOn = Reported },
        })).StatusCode);
        var read = await JsonAsync(await client.GetAsync(url));
        Assert.Equal((To.UtcDateTime, Reported.UtcDateTime), (Instant(read, "occurredTo"), Instant(read, "reportedOn")));
        Assert.Equal(-360, read.GetProperty("occurredToOffsetMinutes").GetInt32());

        // A client written before `when` existed leaves both as they are.
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync(url, new
        {
            incidentNum = number,
            description = "Burglary of a building",
            occurredOn = From,
            occurredOnTimeZoneId = Chicago,
        })).StatusCode);
        read = await JsonAsync(await client.GetAsync(url));
        Assert.Equal((To.UtcDateTime, Reported.UtcDateTime), (Instant(read, "occurredTo"), Instant(read, "reportedOn")));

        // Given, `when` replaces both: the end left out of it is cleared.
        Assert.Equal(HttpStatusCode.OK, (await client.SaveAsync(url, new
        {
            incidentNum = number,
            occurredOn = From,
            occurredOnTimeZoneId = Chicago,
            when = new { reportedOn = Reported.AddMinutes(-30) },
        })).StatusCode);
        read = await JsonAsync(await client.GetAsync(url));
        Assert.Null(Instant(read, "occurredTo"));
        Assert.Equal(Reported.AddMinutes(-30).UtcDateTime, Instant(read, "reportedOn"));
    }

    [Fact]
    public async Task TimesOutOfOrder_AreRefusedOnTheirFields_OrWithTheDomainsCodeWhenWhenIsLeftOut()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        var created = await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description = "Out of order", reportedOn = Reported }), HttpStatusCode.Created);
        var url = $"/api/v1/incidents/{created.GetProperty("id").GetGuid()}";
        var number = created.GetProperty("details").GetProperty("incidentNum").GetString();

        Assert.Equal("Enter when it occurred from before when it occurred to.",
            await FieldErrorAsync(client, url, new { incidentNum = number, when = new { occurredTo = To } }, "When.OccurredTo"));
        Assert.Equal("Occurred to can't be before occurred from.",
            await FieldErrorAsync(client, url, new { incidentNum = number, occurredOn = To, when = new { occurredTo = From } }, "When.OccurredTo"));
        Assert.Equal("Reported on can't be before occurred from.",
            await FieldErrorAsync(client, url, new { incidentNum = number, occurredOn = Reported.AddHours(1), when = new { reportedOn = Reported } }, "When.ReportedOn"));
        Assert.Equal("Reported on can't be in the future.",
            await FieldErrorAsync(client, url, new { incidentNum = number, when = new { reportedOn = Future } }, "When.ReportedOn"));

        // Left out, the stored report time still holds: a start moved past it is the domain's refusal.
        var moved = await Problem.ReadAsync(await client.SaveAsync(url, new
        {
            incidentNum = number,
            occurredOn = Reported.AddHours(1),
            occurredOnTimeZoneId = Chicago,
        }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("incident.reported-on.before-start", Problem.Code(moved));
    }

    [Fact]
    public async Task Create_RefusesAReportedOnInTheFuture_AndTakesTheMinuteItIsCreatedWhenLeftOut()
    {
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);

        var refused = await Problem.ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "Later", reportedOn = Future }), HttpStatusCode.BadRequest);
        Assert.Equal("Reported on can't be in the future.", refused.GetProperty("errors").GetProperty("ReportedOn")[0].GetString());

        var before = DateTime.UtcNow.AddMinutes(-1);
        var created = await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description = "Now" }), HttpStatusCode.Created);
        var after = DateTime.UtcNow;
        var reported = Instant(created, "reportedOn")!.Value;
        Assert.InRange(reported, before, after);
        Assert.Equal(0, reported.Second);
    }

    private static async Task<string?> FieldErrorAsync(ApiClient client, string url, object body, string field)
    {
        var problem = await Problem.ReadAsync(await client.SaveAsync(url, body), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        return problem.GetProperty("errors").GetProperty(field)[0].GetString();
    }

    private static DateTime? Instant(JsonElement record, string property) =>
        record.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.GetDateTime().ToUniversalTime()
            : null;
}
