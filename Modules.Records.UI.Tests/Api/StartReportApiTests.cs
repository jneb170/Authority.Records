using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>A host whose create of a report can be made to lose a race: a step runs once, after the request's start key was looked up and before it saves.</summary>
public sealed class StartReportHost : ApiTestHost
{
    /// <summary>Run once, by the next report the host validates, then forgotten.</summary>
    public Func<Task>? BeforeTheSave { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddScoped<IValidator<CreateIncidentCommand>>(_ => new Step(this)));
    }

    private sealed class Step(StartReportHost host) : AbstractValidator<CreateIncidentCommand>
    {
        public override async Task<ValidationResult> ValidateAsync(ValidationContext<CreateIncidentCommand> context, CancellationToken cancellation = default)
        {
            if (host.BeforeTheSave is { } step)
            {
                host.BeforeTheSave = null;
                await step();
            }
            return new ValidationResult();
        }
    }
}

/// <summary>
/// <c>POST /api/v1/incidents/start</c> (roadmap 4.13, entry by type, E19 to E24) over the real host, whose records database gives
/// every context a connection of its own: a whole report saved at once or not at all, sent twice and saved once, every
/// duplicate question at once, and each part refused as its own request would refuse it, with nothing saved.
/// </summary>
public sealed class StartReportApiTests(StartReportHost host) : IClassFixture<StartReportHost>
{
    private const string Route = "/api/v1/incidents/start";

    private static string Unique(string text) => $"{text}-{Guid.NewGuid():N}"[..(text.Length + 9)];

    private static long Sequence(string? number) => long.Parse(number![(number.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Rows(int Incidents, int Names, int Locations, int Links, int Narratives, int Outbox, int ChangeRows, int ReadModels);

    /// <summary>Everything of an agency a start request could leave, the deleted and the hidden included.</summary>
    private async Task<Rows> RowsAsync(Guid agencyId)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new Rows(
            await db.Incidents.IgnoreQueryFilters().CountAsync(i => i.AgencyId == agencyId),
            await db.Names.IgnoreQueryFilters().CountAsync(n => n.AgencyId == agencyId),
            await db.Locations.IgnoreQueryFilters().CountAsync(),
            await db.NameInvolvements.IgnoreQueryFilters().CountAsync(l => l.AgencyId == agencyId),
            await db.Narratives.IgnoreQueryFilters().CountAsync(),
            await db.OutboxMessages.CountAsync(),
            await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync(a => a.AgencyId == agencyId && a.RequestName == null),
            await db.IncidentReadModels.IgnoreQueryFilters().CountAsync(i => i.AgencyId == agencyId));
    }

    private async Task<int> UndeliveredAsync()
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages.CountAsync(m => m.ProcessedOnUtc == null);
    }

    private static object NewPerson(string last, string first, string? dateOfBirth = null) =>
        new { nameType = "Person", lastOrBusinessName = last, firstName = first, dateOfBirth };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
    }

    [Fact]
    public async Task A_whole_report_is_saved_at_once_and_is_in_the_lists_when_the_answer_arrives()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var victim = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var charge = await host.AddChargeAsync(agency);
        var known = (await ReadAsync(await client.PostAsync("/api/v1/names", NewPerson(Unique("Okafor"), "Ada", "1988-02-03")), HttpStatusCode.Created)).GetProperty("name");
        var street = Unique("Larkspur");
        var last = Unique("Brandt");
        var before = await RowsAsync(agency);
        var undelivered = await UndeliveredAsync();
        var occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6));

        var response = await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Burglary of a garage",
            cfsNum = Unique("CFS"),
            occurredOn,
            occurredOnTimeZoneId = "America/Chicago",
            chargeIds = new[] { charge },
            place = new { @new = new { streetAddress = $"100 {street} Ln", city = "Plano" } },
            people = new object[]
            {
                new { nameId = known.GetProperty("id").GetGuid(), roles = new[] { new { roleId = witness } } },
                new { @ref = "p1", @new = NewPerson(last, "Karl", "1971-07-09"), roles = new object[] { new { roleId = victim, statementTaken = true, descriptionAtTime = "Grey jacket" }, new { roleId = witness } } },
                new { @ref = "p2", @new = new { nameType = "Person", lastOrBusinessName = "Unknown", isUnidentified = true }, roles = new object[] { new { roleId = witness, estimatedAgeLow = 20, estimatedAgeHigh = 30 } } },
            },
            narrative = new { title = "Narrative", content = "The garage door was forced." },
        });

        var started = await ReadAsync(response, HttpStatusCode.Created);
        var id = started.GetProperty("incidentId").GetGuid();
        Assert.False(started.GetProperty("alreadyStarted").GetBoolean());
        Assert.Empty(started.GetProperty("linked").EnumerateArray());
        Assert.Equal($"/api/v1/incidents/{id}", response.Headers.Location?.OriginalString);
        var incident = started.GetProperty("incident");
        Assert.Equal("Draft", incident.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(incident.GetProperty("details").GetProperty("incidentNum").GetString()));
        Assert.Equal(occurredOn.UtcDateTime, incident.GetProperty("occurredOn").GetDateTime().ToUniversalTime());
        Assert.NotEqual(JsonValueKind.Null, incident.GetProperty("locationId").ValueKind);

        // Each part is there, made by its own command: the people in their roles with the report's own details, the charge,
        // the narrative.
        var persons = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/persons"), HttpStatusCode.OK);
        Assert.Equal(4, persons.GetProperty("people").GetArrayLength());
        Assert.Contains(persons.GetProperty("people").EnumerateArray(), p => p.GetProperty("descriptionAtTime").GetString() == "Grey jacket");
        Assert.Single((await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/charges"), HttpStatusCode.OK)).EnumerateArray());
        Assert.Single((await ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}/narratives"), HttpStatusCode.OK)).EnumerateArray());

        var after = await RowsAsync(agency);
        Assert.Equal(before.Incidents + 1, after.Incidents);
        Assert.Equal(before.Names + 2, after.Names);
        Assert.Equal(before.Locations + 1, after.Locations);
        Assert.Equal(before.Links + 4, after.Links);
        Assert.Equal(before.Narratives + 1, after.Narratives);
        // Delivered with the commit: the report is in the list's read model, and the outbox has nothing of it left to deliver.
        Assert.Equal(before.ReadModels + 1, after.ReadModels);
        Assert.True(after.Outbox > before.Outbox);
        Assert.Equal(undelivered, await UndeliveredAsync());
        // The change rows are the request's audit, written with it.
        Assert.True(after.ChangeRows > before.ChangeRows);
    }

    [Fact]
    public async Task Sent_twice_it_is_saved_once_and_an_addition_after_a_save_is_never_dropped_in_silence()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var other = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        using var theirs = await host.SignedInAsync(other);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var key = Guid.NewGuid();
        object Body(params object[] people) => new { startKey = key, description = "Loud music", people };
        var first = new { @ref = "p1", @new = NewPerson(Unique("Ibarra"), "Luz"), roles = new[] { new { roleId = witness } } };

        var saved = await ReadAsync(await client.PostAsync(Route, Body(first)), HttpStatusCode.Created);
        var id = saved.GetProperty("incidentId").GetGuid();
        var rows = await RowsAsync(agency);

        // A lost answer, a double press, a retry after a timeout: the same request answers with the report it saved.
        var again = await ReadAsync(await client.PostAsync(Route, Body(first)), HttpStatusCode.OK);
        Assert.True(again.GetProperty("alreadyStarted").GetBoolean());
        Assert.Equal(id, again.GetProperty("incidentId").GetGuid());
        Assert.Equal(id, again.GetProperty("incident").GetProperty("id").GetGuid());
        Assert.Equal(rows, await RowsAsync(agency));

        // The officer added a person after a try that had in fact saved: the answer names the saved report, and adds nothing.
        var added = new { @ref = "p2", @new = NewPerson(Unique("Novak"), "Jan"), roles = new[] { new { roleId = witness } } };
        var problem = await Problem.ReadAsync(await client.PostAsync(Route, Body(first, added)), HttpStatusCode.Conflict);
        Assert.Equal("report.already-started", Problem.Code(problem));
        Assert.Equal(id, problem.GetProperty("incidentId").GetGuid());
        Assert.Equal(saved.GetProperty("recordNumber").GetInt64(), problem.GetProperty("recordNumber").GetInt64());
        Assert.Equal(rows, await RowsAsync(agency));

        // Somebody else's key is not a key: invalid, with nothing of the report it belongs to.
        var refused = await theirs.PostAsync(Route, Body(first));
        var invalid = await Problem.ReadAsync(refused, HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(invalid));
        Assert.True(invalid.GetProperty("errors").TryGetProperty("StartKey", out _));
        var text = await refused.Content.ReadAsStringAsync();
        Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("incidentId", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(rows, await RowsAsync(agency));
    }

    [Fact]
    public async Task Every_duplicate_question_comes_at_once_and_takes_no_number_and_the_answers_save_the_report()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var last = Unique("Delacroix");
        var twin = Unique("Achterberg");
        var cfs = Unique("CFS");
        var existing = (await ReadAsync(await client.PostAsync("/api/v1/names", NewPerson(last, "Marie", "1979-09-30")), HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var earlier = await ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "The first report of the call", cfsNum = cfs }), HttpStatusCode.Created);
        var rows = await RowsAsync(agency);
        var key = Guid.NewGuid();
        object Body(object? answers1 = null, string[]? different = null, Guid[]? notTheSame = null) => new
        {
            startKey = key,
            description = "A second report of the same call",
            cfsNum = cfs,
            notTheSameReportAs = notTheSame,
            people = new object[]
            {
                new { @ref = "p1", @new = answers1 ?? NewPerson(last, "Marie", "1979-09-30"), roles = new[] { new { roleId = witness } } },
                new { @ref = "p2", @new = NewPerson(twin, "Joris", "1990-01-15"), roles = new[] { new { roleId = witness } } },
                new { @ref = "p3", @new = NewPerson(twin, "Joris", "1990-01-15"), differentFromRefs = different, roles = new[] { new { roleId = witness } } },
            },
        };

        var problem = await Problem.ReadAsync(await client.PostAsync(Route, Body()), HttpStatusCode.Conflict);

        Assert.Equal("report.possible-duplicates", Problem.Code(problem));
        var people = problem.GetProperty("people").EnumerateArray().ToList();
        Assert.Equal(["p1", "p3"], people.Select(p => p.GetProperty("ref").GetString()));
        // The index's match, in the shape the name create's own check answers with.
        var match = Assert.Single(people[0].GetProperty("matches").EnumerateArray());
        Assert.Equal(existing, match.GetProperty("candidate").GetProperty("nameId").GetGuid());
        Assert.False(people[0].GetProperty("blocked").GetBoolean());
        // Two new entries of the one request that may be the same person.
        Assert.Equal("p2", Assert.Single(people[1].GetProperty("sameAsEntries").EnumerateArray()).GetProperty("ref").GetString());
        // And the report itself, against the same call.
        var report = Assert.Single(problem.GetProperty("reports").EnumerateArray());
        Assert.Equal(earlier.GetProperty("id").GetGuid(), report.GetProperty("incidentId").GetGuid());
        Assert.Equal(rows, await RowsAsync(agency));

        // The answers, each where its own check takes it: the report is saved, with the next number (the questions took none).
        var answered = await ReadAsync(await client.PostAsync(Route, Body(
            new { nameType = "Person", lastOrBusinessName = last, firstName = "Marie", dateOfBirth = "1979-09-30", reviewedMatchNameIds = new[] { existing } },
            ["p2"], [earlier.GetProperty("id").GetGuid()])), HttpStatusCode.Created);
        Assert.Equal(
            Sequence(earlier.GetProperty("details").GetProperty("incidentNum").GetString()) + 1,
            Sequence(answered.GetProperty("incident").GetProperty("details").GetProperty("incidentNum").GetString()));
        Assert.Equal(rows.Names + 3, (await RowsAsync(agency)).Names);
    }

    [Fact]
    public async Task A_part_the_user_may_not_save_is_a_403_that_names_the_part_and_saves_nothing_and_takes_no_number()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        // A role that may write reports and read names, but not add to the name index.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [Permissions.IncidentRead, Permissions.IncidentWrite, Permissions.RecordsWrite, Permissions.NameRead, Permissions.LocationRead]);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var earlier = await ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "Before" }), HttpStatusCode.Created);
        var rows = await RowsAsync(agency);

        var problem = await Problem.ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Shoplifting",
            people = new object[] { new { @ref = "p1", @new = NewPerson(Unique("Quist"), "Per"), roles = new[] { new { roleId = witness } } } },
        }), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(problem));
        Assert.Equal("people[0]", problem.GetProperty("part").GetString());
        Assert.Equal(rows, await RowsAsync(agency));

        // No number was taken: the next report has the next one.
        var next = await ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "After" }), HttpStatusCode.Created);
        Assert.Equal(
            Sequence(earlier.GetProperty("details").GetProperty("incidentNum").GetString()) + 1,
            Sequence(next.GetProperty("incident").GetProperty("details").GetProperty("incidentNum").GetString()));
    }

    [Fact]
    public async Task A_field_a_part_refuses_is_a_400_on_the_requests_own_path()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var rows = await RowsAsync(agency);

        var problem = await Problem.ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Trespass",
            people = new object[]
            {
                new { @ref = "p1", @new = NewPerson(Unique("Rahim"), "Sam"), roles = new[] { new { roleId = witness } } },
                new { @ref = "p2", @new = new { nameType = "Person", lastOrBusinessName = "" }, roles = new object[] { new { roleId = witness, estimatedAgeLow = 400 } } },
            },
            narrative = new { title = "", content = "Text" },
        }), HttpStatusCode.BadRequest);

        Assert.Equal("validation", Problem.Code(problem));
        var fields = problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToList();
        Assert.Contains("People[1].New.LastOrBusinessName", fields);
        Assert.Contains("People[1].Roles[0].EstimatedAgeLow", fields);
        Assert.Contains("Narrative.Title", fields);
        Assert.DoesNotContain(fields, f => f.StartsWith("People[0]", StringComparison.Ordinal));
        Assert.Equal(rows, await RowsAsync(agency));
    }

    [Fact]
    public async Task A_refusal_of_the_last_step_leaves_nothing_of_the_steps_before_it_but_the_number()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var charge = await host.AddChargeAsync(agency);
        var earlier = await ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "Before" }), HttpStatusCode.Created);
        var rows = await RowsAsync(agency);
        var undelivered = await UndeliveredAsync();
        var key = Guid.NewGuid();
        object Body(Guid? kind) => new
        {
            startKey = key,
            description = "Criminal mischief",
            occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6)),
            chargeIds = new[] { charge },
            place = new { @new = new { streetAddress = $"7 {Unique("Hollis")} St", city = "Plano" } },
            people = new object[] { new { @ref = "p1", @new = NewPerson(Unique("Tamm"), "Eva"), roles = new[] { new { roleId = witness, statementTaken = true } } } },
            // Not a kind of the agency's list: only the narrative's own create finds that out, after everything else is saved.
            narrative = new { title = "Narrative", content = "Text", kindId = kind },
        };

        var refused = await client.PostAsync(Route, Body(Guid.NewGuid()));

        Assert.False(refused.IsSuccessStatusCode);
        Assert.True((int)refused.StatusCode < 500, await refused.Content.ReadAsStringAsync());
        var problem = JsonSerializer.Deserialize<JsonElement>(await refused.Content.ReadAsStringAsync(), ApiClient.Json);
        Assert.Equal("narrative", problem.GetProperty("part").GetString());
        // No report, name, place, link, narrative, change row, outbox row or read-model row.
        Assert.Equal(rows, await RowsAsync(agency));
        Assert.Equal(undelivered, await UndeliveredAsync());

        // The same key saves the report once the page is put right; the number the refused try took is the one accepted gap.
        var saved = await ReadAsync(await client.PostAsync(Route, Body(null)), HttpStatusCode.Created);
        Assert.Equal(
            Sequence(earlier.GetProperty("details").GetProperty("incidentNum").GetString()) + 2,
            Sequence(saved.GetProperty("incident").GetProperty("details").GetProperty("incidentNum").GetString()));
    }

    [Fact]
    public async Task A_typed_number_takes_none_from_the_sequence_and_one_in_use_is_refused_before_anything_is_saved()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var earlier = await ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "Before" }), HttpStatusCode.Created);
        var typed = Unique("TYPED");

        var saved = await ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), incidentNum = typed, description = "Typed" }), HttpStatusCode.Created);
        Assert.Equal(typed, saved.GetProperty("incident").GetProperty("details").GetProperty("incidentNum").GetString());

        var rows = await RowsAsync(agency);
        var taken = await Problem.ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), incidentNum = typed, description = "Again" }), HttpStatusCode.BadRequest);
        Assert.True(taken.GetProperty("errors").TryGetProperty("Details.IncidentNum", out _));
        Assert.Equal(rows, await RowsAsync(agency));

        var next = await ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "After" }), HttpStatusCode.Created);
        Assert.Equal(
            Sequence(earlier.GetProperty("details").GetProperty("incidentNum").GetString()) + 1,
            Sequence(next.GetProperty("incident").GetProperty("details").GetProperty("incidentNum").GetString()));
    }

    [Fact]
    public async Task A_demo_visitor_without_room_for_the_whole_request_is_refused_before_anything_is_saved_and_a_resend_counts_nothing()
    {
        var agency = Guid.NewGuid();
        var visitor = await host.CreateUserAsync(RoleNames.Officer, agency, demoVisitor: true);
        using var client = await host.SignedInAsync(visitor);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var rows = await RowsAsync(agency);
        object Person(string @ref) => new { @ref, @new = NewPerson(Unique("Visitor"), "Val"), roles = new[] { new { roleId = witness } } };

        // The report and two new people are three records, and the account may make two in the window.
        var tooMany = await Problem.ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(), description = "Too much", people = new[] { Person("p1"), Person("p2") },
        }), HttpStatusCode.TooManyRequests);
        Assert.Equal("demo-limit", Problem.Code(tooMany));
        Assert.Contains("room for 3 new records", tooMany.GetProperty("detail").GetString());
        Assert.Contains($"has {ApiTestHost.DemoCreatesPerWindow} left", tooMany.GetProperty("detail").GetString());
        Assert.Equal(rows, await RowsAsync(agency));

        // What fits is saved whole, and uses the account's room up.
        var body = new { startKey = Guid.NewGuid(), description = "Fits", people = new[] { Person("p1") } };
        var saved = await ReadAsync(await client.PostAsync(Route, body), HttpStatusCode.Created);

        // The same request again counts nothing: it answers with the saved report, though the account has no room left.
        var again = await ReadAsync(await client.PostAsync(Route, body), HttpStatusCode.OK);
        Assert.Equal(saved.GetProperty("incidentId").GetGuid(), again.GetProperty("incidentId").GetGuid());
        var full = await Problem.ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "No room" }), HttpStatusCode.TooManyRequests);
        Assert.Contains("has 0 left", full.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Two_sends_of_one_key_that_race_are_settled_by_the_index_and_the_loser_is_answered_like_any_later_send()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        using var second = await host.SignedInAsync(officer);

        // The same request twice: the one that loses the race answers with the report the other saved.
        var same = new { startKey = Guid.NewGuid(), description = "Raced, the same" };
        HttpResponseMessage? winner = null;
        host.BeforeTheSave = async () => winner = await second.PostAsync(Route, same);
        var loser = await ReadAsync(await client.PostAsync(Route, same), HttpStatusCode.OK);
        var won = await ReadAsync(winner!, HttpStatusCode.Created);
        Assert.True(loser.GetProperty("alreadyStarted").GetBoolean());
        Assert.Equal(won.GetProperty("incidentId").GetGuid(), loser.GetProperty("incidentId").GetGuid());

        // Two requests that differ: the loser's addition is not dropped in silence, and it is never an error 500.
        var key = Guid.NewGuid();
        host.BeforeTheSave = async () => winner = await second.PostAsync(Route, new { startKey = key, description = "Raced, first" });
        var rows = await RowsAsync(agency);
        var problem = await Problem.ReadAsync(await client.PostAsync(Route, new { startKey = key, description = "Raced, with more" }), HttpStatusCode.Conflict);
        won = await ReadAsync(winner!, HttpStatusCode.Created);
        Assert.Equal("report.already-started", Problem.Code(problem));
        Assert.Equal(won.GetProperty("incidentId").GetGuid(), problem.GetProperty("incidentId").GetGuid());
        Assert.Equal(rows.Incidents + 1, (await RowsAsync(agency)).Incidents);
    }

    [Fact]
    public async Task Only_a_person_starts_a_report_this_way()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var rows = await RowsAsync(agency);
        var command = new StartReportRequest(Guid.NewGuid(), Description: "By the worker").ToCommand();

        // The interface engine's worker, acting with a person's services, is still not a person.
        await host.InApiScopeAsync(officer, async services =>
        {
            using (InterfaceEngineWork.Begin())
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => services.GetRequiredService<MediatR.ISender>().Send(command));
            return true;
        });

        Assert.Equal(rows, await RowsAsync(agency));
    }
}
