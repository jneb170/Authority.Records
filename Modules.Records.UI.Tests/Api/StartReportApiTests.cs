using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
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

    /// <summary>Run once, by the next report asked for its duplicates, then forgotten: its people have been looked up, and nothing is saved yet.</summary>
    public Func<Task>? AfterThePeopleWereRead { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services
            .AddScoped<IValidator<CreateIncidentCommand>>(_ => new Step<CreateIncidentCommand>(() =>
            {
                var step = BeforeTheSave;
                BeforeTheSave = null;
                return step?.Invoke();
            }))
            .AddScoped<IValidator<FindPossibleDuplicateIncidentsQuery>>(_ => new Step<FindPossibleDuplicateIncidentsQuery>(() =>
            {
                var step = AfterThePeopleWereRead;
                AfterThePeopleWereRead = null;
                return step?.Invoke();
            })));
    }

    private sealed class Step<T>(Func<Task?> run) : AbstractValidator<T>
    {
        public override async Task<ValidationResult> ValidateAsync(ValidationContext<T> context, CancellationToken cancellation = default)
        {
            if (run() is { } step)
                await step;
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

    private static long Sequence(string? number) => long.Parse(number![(number!.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture);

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

    /// <summary>Two new people of one request said to be two: what the single create keeps of such an answer is kept, though the index holds neither yet.</summary>
    [Fact]
    public async Task Two_new_people_said_to_be_two_leave_the_answer_and_its_reason_on_the_trail()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.NameDuplicateStrongMatch, NameDuplicateStrongMatchModes.RequireReason);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var twin = Unique("Vandermeer");
        var key = Guid.NewGuid();
        object Body(string? reason) => new
        {
            startKey = key,
            description = "Twins",
            people = new object[]
            {
                new { @ref = "p1", @new = NewPerson(twin, "Joris", "1990-01-15"), roles = new[] { new { roleId = witness } } },
                new
                {
                    @ref = "p2", differentFromRefs = new[] { "p1" }, roles = new[] { new { roleId = witness } },
                    @new = new { nameType = "Person", lastOrBusinessName = twin, firstName = "Joris", dateOfBirth = "1990-01-15", notDuplicateReason = reason },
                },
            },
        };

        var asked = await Problem.ReadAsync(await client.PostAsync(Route, Body(null)), HttpStatusCode.Conflict);
        var question = Assert.Single(asked.GetProperty("people").EnumerateArray());
        Assert.True(question.GetProperty("reasonRequired").GetBoolean() && question.GetProperty("reasonMissing").GetBoolean());

        await ReadAsync(await client.PostAsync(Route, Body("Twin brothers, both present")), HttpStatusCode.Created);

        using var scope = host.Services.CreateScope();
        var names = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Names.IgnoreQueryFilters()
            .Where(n => n.LastOrBusinessName == twin).OrderBy(n => n.RecordNumber).Select(n => new { n.Id, n.RecordNumber }).ToListAsync();
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.EventType == "NameCreatedDespiteMatches");
        Assert.Equal(names[1].Id, row.AggregateId);
        var payload = JsonSerializer.Deserialize<JsonElement>(row.Payload);
        Assert.Equal("Twin brothers, both present", payload.GetProperty("Reason").GetString());
        var other = Assert.Single(payload.GetProperty("Matches").EnumerateArray());
        Assert.Equal((names[0].Id, names[0].RecordNumber), (other.GetProperty("NameId").GetGuid(), other.GetProperty("RecordNumber").GetInt64()));
        Assert.Equal("ConfirmWithReason", other.GetProperty("Action").GetString());
        Assert.NotEmpty(other.GetProperty("Evidence").EnumerateArray());
        // The parts' own change rows are the trail of a report that was saved: the request adds none of its own.
        Assert.DoesNotContain(await host.AuditRowsForAsync(officer.UserId), r => r.RequestName == nameof(StartReportCommand) && r.Outcome == AuditOutcomes.Succeeded);
    }

    /// <summary>
    /// Another reporting officer beside the time it occurred, which the page's save refuses in one save: whoever could work on the report is
    /// named, also where a child on it restricts it on that date, and whoever could not is refused with nothing saved.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Another_reporting_officer_is_named_with_the_time_when_they_could_see_the_report(bool aChild, bool holdsJuvenile)
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        var colleague = await host.CreateUserAsync(RoleNames.Officer, agency);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, holdsJuvenile ? OfficerBut(string.Empty, Permissions.RestrictedJuvenile) : OfficerBut(string.Empty));
        using var client = await host.SignedInAsync(officer);
        var suspect = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Suspect", "Suspect");
        var charge = await host.AddChargeAsync(agency);
        var rows = await RowsAsync(agency);

        var response = await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "A child on it",
            occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6)),
            officers = new object[] { new { role = "Reporting", userId = colleague.UserId }, new { role = "Assisting", userId = officer.UserId } },
            chargeIds = new[] { charge },
            people = new[] { new { @ref = "p1", @new = NewPerson(Unique("Young"), holdsJuvenile ? "Robin" : "Pat", aChild ? (holdsJuvenile ? "2012-09-17" : "2013-05-06") : "1983-05-06"), roles = new[] { new { roleId = suspect } } } },
        });

        if (aChild && !holdsJuvenile)
        {
            var problem = await RefusedAsync(response, "report", agency, rows);
            Assert.Equal("officers.reporting.cannot-act", Problem.Code(problem));
            return;
        }
        var incident = (await ReadAsync(response, HttpStatusCode.Created)).GetProperty("incidentId").GetGuid();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(["Assisting:" + officer.UserId, "Reporting:" + colleague.UserId],
            (await db.OfficersOfRecord.IgnoreQueryFilters().Where(o => o.OwnerId == incident).ToListAsync()).Select(o => $"{o.Role}:{o.UserId}").Order());
        Assert.Equal(aChild, await db.RestrictedRecords.IgnoreQueryFilters().AnyAsync(r => r.RecordId == incident && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0));
        Assert.Equal(1, await db.IncidentChargeLinks.IgnoreQueryFilters().CountAsync(l => l.IncidentId == incident));
        Assert.NotNull(await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident).Select(i => i.OccurredOn).SingleAsync());
    }

    /// <summary>What the times or the list of officers rule out by themselves is refused before the number is taken.</summary>
    [Fact]
    public async Task Times_out_of_order_and_a_malformed_list_of_officers_take_no_number()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var charge = await host.AddChargeAsync(agency);
        async Task<long> NumberAsync() => Sequence((await ReadAsync(await client.PostAsync("/api/v1/incidents", new { description = "For its number" }), HttpStatusCode.Created))
            .GetProperty("details").GetProperty("incidentNum").GetString());
        var number = await NumberAsync();
        var rows = await RowsAsync(agency);

        // Occurred later than now, when a report that does not say is taken as reported.
        var later = await RefusedAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(), description = "Tomorrow", occurredOn = DateTimeOffset.UtcNow.AddDays(1), chargeIds = new[] { charge },
        }), "report", agency, rows);
        Assert.Equal("incident.reported-on.before-start", Problem.Code(later));
        var twice = new { role = "Reporting", userId = officer.UserId };
        await RefusedAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "Two", officers = new[] { twice, twice } }), "report", agency, rows);
        // A null in the list is refused on its field, never an error 500.
        var problem = await Problem.ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "None", officers = new object?[] { null } }), HttpStatusCode.BadRequest);
        Assert.Contains("Officers", problem.GetProperty("errors").EnumerateObject().Select(e => e.Name));

        Assert.Equal(number + 1, await NumberAsync());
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

    /// <summary>The count that all visitors share is not in the request's own (it can fill up in between), so it refuses a part inside the transaction.</summary>
    [Fact]
    public async Task The_limit_all_demo_visitors_share_refuses_a_part_and_leaves_nothing()
    {
        var (agency, jurisdiction) = (Guid.NewGuid(), Guid.NewGuid());
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency, jurisdictionId: jurisdiction, demoVisitor: true));
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness", jurisdictionId: jurisdiction);
        var rows = await RowsAsync(agency);
        var limits = host.Services.GetRequiredService<IOptions<DemoRateLimitOptions>>().Value;
        var shared = limits.MaxCreatesPerWindowAllVisitors;
        limits.MaxCreatesPerWindowAllVisitors = 1;
        try
        {
            // The report is the one record left to them all, so its person is refused.
            var problem = await RefusedAsync(await client.PostAsync(Route, new
            {
                startKey = Guid.NewGuid(),
                description = "The demo is busy",
                people = new[] { new { @ref = "p1", @new = NewPerson(Unique("Busy"), "Val"), roles = new[] { new { roleId = witness } } } },
            }), "people[0]", agency, rows);
            Assert.Equal("demo-limit", Problem.Code(problem));
        }
        finally
        {
            limits.MaxCreatesPerWindowAllVisitors = shared;
        }
    }

    [Fact]
    public async Task Two_sends_of_one_key_that_race_are_settled_by_the_index_and_the_loser_is_answered_like_any_later_send()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        using var second = await host.SignedInAsync(officer);

        // The same request twice: the one that loses the race answers with the report the other saved, though that report is by then one of
        // the same call, and its number one in use.
        var same = new { startKey = Guid.NewGuid(), incidentNum = Unique("26"), cfsNum = Unique("CFS"), description = "Raced, the same" };
        HttpResponseMessage? winner = null;
        host.BeforeTheSave = async () => winner = await second.PostAsync(Route, same);
        var loser = await ReadAsync(await client.PostAsync(Route, same), HttpStatusCode.OK);
        var won = await ReadAsync(winner!, HttpStatusCode.Created);
        Assert.True(loser.GetProperty("alreadyStarted").GetBoolean());
        Assert.Equal(won.GetProperty("incidentId").GetGuid(), loser.GetProperty("incidentId").GetGuid());

        same = same with { startKey = Guid.NewGuid(), incidentNum = "", cfsNum = Unique("CFS") };
        host.BeforeTheSave = async () => winner = await second.PostAsync(Route, same);
        loser = await ReadAsync(await client.PostAsync(Route, same), HttpStatusCode.OK);
        Assert.Equal((await ReadAsync(winner!, HttpStatusCode.Created)).GetProperty("incidentId").GetGuid(), loser.GetProperty("incidentId").GetGuid());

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

    /// <summary>The officer's own permissions, <paramref name="without"/> taken away and <paramref name="grants"/> put in their place.</summary>
    private static string[] OfficerBut(string without, params string[] grants) =>
        [.. RolePermissions.For(RoleNames.Officer).Where(p => p != without), .. grants];

    /// <summary>The refusal leaves nothing, whatever its status: under 500, with the part of the page it came from.</summary>
    private async Task<JsonElement> RefusedAsync(HttpResponseMessage response, string part, Guid agency, Rows before)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode is >= 400 and < 500, $"{(int)response.StatusCode}: {text}");
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        Assert.True(problem.TryGetProperty("part", out var named), text);
        Assert.Equal(part, named.GetString());
        Assert.Equal(before, await RowsAsync(agency));
        return problem;
    }

    /// <summary>
    /// What a role holds for its own reports, or its unit's, covers a report that is not committed yet: the check of each command's
    /// scope reads the report, its author and its unit through the shared context (E20). Read on another connection it would not be
    /// there, and every person, detail and narrative would be refused as not found.
    /// </summary>
    [Theory]
    [InlineData(PermissionScope.Own)]
    [InlineData(PermissionScope.Unit)]
    public async Task A_scope_narrower_than_the_agency_covers_the_report_being_saved(PermissionScope scope)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.OrganizationScope, OrganizationScopes.Units);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, OfficerBut(Permissions.RecordsWrite, PermissionScopes.Grant(Permissions.RecordsWrite, scope)));
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var unit = (await ReadAsync(await admin.PostAsync("/api/v1/units", new { name = Unique("North"), kind = 0 }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ReadAsync(await admin.PostAsync($"/api/v1/personnel/{officer.UserId}/assignments",
            new { unitId = unit, position = 0, kind = 0, startsOn = (await host.AgencyTodayAsync(agency)).AddDays(-30).ToString("yyyy-MM-dd") }), HttpStatusCode.Created);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");

        var saved = await ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Alarm",
            people = new object[] { new { @ref = "p1", @new = NewPerson(Unique("Lindqvist"), "Bo"), roles = new[] { new { roleId = witness, statementTaken = true } } } },
            narrative = new { title = "Narrative", content = "Checked the doors." },
        }), HttpStatusCode.Created);

        using var services = host.Services.CreateScope();
        var id = saved.GetProperty("incidentId").GetGuid();
        Assert.Equal(unit, await services.ServiceProvider.GetRequiredService<AppDbContext>().Incidents.IgnoreQueryFilters()
            .Where(i => i.Id == id).Select(i => i.OwningUnitId).SingleAsync());
    }

    [Fact]
    public async Task A_place_takes_a_reader_of_locations_one_that_exists_and_a_new_one()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        Guid there;
        using (var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency)))
            there = await ApiRecords.CreateLocationAsync(admin);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, OfficerBut(Permissions.LocationRead));
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var rows = await RowsAsync(agency);

        // One that exists is refused as one that does not: the answer says nothing of whether it is there.
        var known = await RefusedAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "At a place", place = new { locationId = there } }), "place", agency, rows);
        var unknown = await RefusedAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "At a place", place = new { locationId = Guid.NewGuid() } }), "place", agency, rows);
        Assert.Equal(unknown.GetProperty("detail").GetString(), known.GetProperty("detail").GetString());
        Assert.Equal(unknown.GetProperty("status").GetInt32(), known.GetProperty("status").GetInt32());

        var made = await RefusedAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(), description = "At a new place", place = new { @new = new { streetAddress = $"9 {Unique("Juniper")} Way", city = "Plano" } },
        }), "place", agency, rows);
        Assert.Equal("forbidden", Problem.Code(made));
    }

    /// <summary>A name that is only a juvenile's is hidden from an officer who can see none of its records (roadmap 1.3, D15): it is not there for them here either.</summary>
    [Fact]
    public async Task A_name_the_user_cannot_see_is_refused_as_one_that_does_not_exist()
    {
        var agency = Guid.NewGuid();
        var suspect = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Suspect", "Suspect");
        using var author = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var last = Unique("Younger");
        var juvenile = (await ReadAsync(await author.PostAsync("/api/v1/names", NewPerson(last, "Sam", DateTime.UtcNow.Date.AddYears(-14).ToString("yyyy-MM-dd"))),
            HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var theirs = await ApiRecords.CreateIncidentAsync(author);
        await ReadAsync(await author.PostAsync($"/api/v1/incidents/{theirs}/persons", new { nameId = juvenile, roleId = suspect }), HttpStatusCode.Created);
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var rows = await RowsAsync(agency);
        object With(Guid name) => new { startKey = Guid.NewGuid(), description = "With somebody", people = new[] { new { nameId = name, roles = new[] { new { roleId = suspect } } } } };

        var hidden = await RefusedAsync(await outsider.PostAsync(Route, With(juvenile)), "people[0]", agency, rows);
        var absent = await RefusedAsync(await outsider.PostAsync(Route, With(Guid.NewGuid())), "people[0]", agency, rows);

        Assert.Equal((absent.GetProperty("status").GetInt32(), Problem.Code(absent), absent.GetProperty("detail").GetString()),
            (hidden.GetProperty("status").GetInt32(), Problem.Code(hidden), hidden.GetProperty("detail").GetString()));
        Assert.DoesNotContain(last, hidden.GetRawText(), StringComparison.OrdinalIgnoreCase);
        // The author, who can see them, adds them.
        await ReadAsync(await author.PostAsync(Route, With(juvenile)), HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_report_from_a_call_carries_it_and_takes_somebody_who_can_see_the_call_while_the_module_is_on()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        var call = await host.AddCallAsync(agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var rows = await RowsAsync(agency);
        object From(Guid id) => new { startKey = Guid.NewGuid(), description = "From a call", fromCallId = id };

        // Hidden from patrol, and refused as a call that is not there.
        var hidden = await RefusedAsync(await officer.PostAsync(Route, From(call.Id)), "report", agency, rows);
        var absent = await RefusedAsync(await officer.PostAsync(Route, From(Guid.NewGuid())), "report", agency, rows);
        Assert.Equal(absent.GetProperty("detail").GetString(), hidden.GetProperty("detail").GetString());
        Assert.DoesNotContain(call.Number, hidden.GetRawText(), StringComparison.Ordinal);

        var saved = await ReadAsync(await supervisor.PostAsync(Route, From(call.Id)), HttpStatusCode.Created);
        var incident = saved.GetProperty("incident");
        Assert.Equal(call.Number, incident.GetProperty("details").GetProperty("cfsNum").GetString());
        using (var scope = host.Services.CreateScope())
        {
            var link = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CallIncidentLinks.IgnoreQueryFilters().SingleAsync(l => l.CallId == call.Id);
            Assert.Equal(saved.GetProperty("incidentId").GetGuid(), link.IncidentId);
        }

        // With the module of calls off nobody starts a report from one, and with incidents off nobody starts one at all.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Interfaces}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        await RefusedAsync(await supervisor.PostAsync(Route, From(call.Id)), "report", agency, await RowsAsync(agency));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Incidents}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        rows = await RowsAsync(agency);
        var off = await Problem.ReadAsync(await supervisor.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "No call" }), HttpStatusCode.Forbidden);
        Assert.Equal("module-switched-off", Problem.Code(off));
        Assert.Equal(rows, await RowsAsync(agency));
    }

    [Fact]
    public async Task A_new_person_the_agency_links_by_itself_is_no_question_and_the_answer_names_them_by_the_pages_key()
    {
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        await host.EnableNameAutoLinkingAsync(jurisdiction);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency, jurisdictionId: jurisdiction);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness", jurisdictionId: jurisdiction);
        var last = Unique("Linked");
        var existing = (await ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI88421" }), HttpStatusCode.Created)).GetProperty("name");
        var rows = await RowsAsync(agency);

        var saved = await ReadAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "Somebody known",
            people = new object[]
            {
                new { @ref = "new", @new = NewPerson(Unique("Maddox"), "Al"), roles = new[] { new { roleId = witness } } },
                new { @ref = "known", @new = new { nameType = "Person", lastOrBusinessName = last, firstName = "Ike", fbiNumber = "FBI88421", heightInches = 70 }, roles = new[] { new { roleId = witness } } },
            },
        }), HttpStatusCode.Created);

        var linked = Assert.Single(saved.GetProperty("linked").EnumerateArray());
        Assert.Equal("known", linked.GetProperty("ref").GetString());
        Assert.Equal(existing.GetProperty("recordNumber").GetInt64(), linked.GetProperty("nameRecordNumber").GetInt64());
        // Names of fields, never what was typed in them.
        Assert.Contains("Height", linked.GetProperty("detailsNotKept").EnumerateArray().Select(d => d.GetString()));
        Assert.DoesNotContain("FBI88421", linked.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(rows.Names + 1, (await RowsAsync(agency)).Names);
        var persons = await ReadAsync(await client.GetAsync($"/api/v1/incidents/{saved.GetProperty("incidentId").GetGuid()}/persons"), HttpStatusCode.OK);
        Assert.Contains(existing.GetProperty("id").GetGuid().ToString(), persons.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // The same record twice on one request, by its id and by the number that links to it, or by that number twice: the second's
        // details would take the place of the first's, so it is refused under the second one.
        rows = await RowsAsync(agency);
        var roles = new[] { new { roleId = witness, statementTaken = true } };
        object ById(string @ref) => new { @ref, nameId = existing.GetProperty("id").GetGuid(), roles };
        object ByNumber(string @ref) => new { @ref, @new = new { nameType = "Person", lastOrBusinessName = last, firstName = "Isaac", fbiNumber = "FBI88421" }, roles };
        foreach (var (first, later) in new[] { (ById("a"), ByNumber("b")), (ByNumber("a"), ByNumber("b")) })
        {
            var twice = await RefusedAsync(await client.PostAsync(Route,
                new { startKey = Guid.NewGuid(), description = "One person twice", people = new[] { first, later } }), "people[1]", agency, rows);
            Assert.Contains(StartReportHandler.PersonTwice, twice.GetProperty("errors").GetProperty("People[1].New.FbiNumber").GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Two_records_merged_into_one_are_one_person_of_the_request()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        async Task<Guid> CreateAsync(string first) => (await ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = Unique("Merged"), firstName = first }), HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var (kept, retired) = (await CreateAsync("Moe"), await CreateAsync("Moses"));
        await ReadAsync(await clerk.PostAsync("/api/v1/names/merge",
            new { survivorNameId = kept, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person" }), HttpStatusCode.OK);
        var rows = await RowsAsync(agency);

        var problem = await RefusedAsync(await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "One person by two numbers",
            people = new[] { new { nameId = kept, roles = new[] { new { roleId = witness } } }, new { nameId = retired, roles = new[] { new { roleId = witness } } } },
        }), "people[1]", agency, rows);
        Assert.Contains(StartReportHandler.PersonTwice, problem.GetProperty("errors").GetProperty("People[1].NameId").GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The same merge, made by a clerk after the request's people were looked up: the link of the second answers with the entry the first
    /// one made, and its details would have replaced the first's.
    /// </summary>
    [Fact]
    public async Task Two_records_merged_while_the_report_is_being_saved_are_one_person_of_the_request()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        async Task<Guid> CreateAsync(string first) => (await ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = Unique("Mergednow"), firstName = first }), HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var (kept, retired) = (await CreateAsync("Moe"), await CreateAsync("Moses"));
        Rows? rows = null;
        host.AfterThePeopleWereRead = async () =>
        {
            await ReadAsync(await clerk.PostAsync("/api/v1/names/merge",
                new { survivorNameId = kept, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person" }), HttpStatusCode.OK);
            rows = await RowsAsync(agency);
        };

        var refused = await client.PostAsync(Route, new
        {
            startKey = Guid.NewGuid(),
            description = "One person by two numbers",
            people = new[]
            {
                new { nameId = kept, roles = new[] { new { roleId = witness, descriptionAtTime = "In a red coat" } } },
                new { nameId = retired, roles = new[] { new { roleId = witness, descriptionAtTime = "In a blue coat" } } },
            },
        });

        Assert.NotNull(rows);
        var problem = await RefusedAsync(refused, "people[1]", agency, rows);
        Assert.Contains(StartReportHandler.PersonTwice, problem.GetProperty("errors").GetProperty("People[1].Roles[0].RoleId").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_place_that_may_be_on_file_is_a_question_whether_or_not_the_request_asked()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var street = $"412 {Unique("Sorrel")} St";
        var there = await ApiRecords.CreateLocationAsync(client, street);
        var rows = await RowsAsync(agency);
        var key = Guid.NewGuid();
        object At(Guid[]? different = null) => new { startKey = key, description = "At a place on file", place = new { @new = new { streetAddress = street, city = "Plano", confirmedDifferentFrom = different } } };

        var problem = await Problem.ReadAsync(await client.PostAsync(Route, At()), HttpStatusCode.Conflict);

        Assert.Equal("report.possible-duplicates", Problem.Code(problem));
        Assert.Equal(there, Assert.Single(problem.GetProperty("place").GetProperty("matches").EnumerateArray()).GetProperty("locationId").GetGuid());
        Assert.Empty(problem.GetProperty("people").EnumerateArray());
        Assert.DoesNotContain(street, problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(rows, await RowsAsync(agency));

        // "Not the same" makes the place; "Use this one" is the same request with its id, and makes none.
        await ReadAsync(await client.PostAsync(Route, At([there])), HttpStatusCode.Created);
        Assert.Equal(rows.Locations + 1, (await RowsAsync(agency)).Locations);
        var used = await ReadAsync(await client.PostAsync(Route, new { startKey = Guid.NewGuid(), description = "At that place", place = new { locationId = there } }), HttpStatusCode.Created);
        Assert.Equal(there, used.GetProperty("incident").GetProperty("locationId").GetGuid());
        Assert.Equal(rows.Locations + 1, (await RowsAsync(agency)).Locations);
    }

    [Fact]
    public async Task A_match_the_agency_blocks_is_answered_only_with_the_record_that_exists_and_the_refusal_is_on_the_trail()
    {
        var agency = Guid.NewGuid();
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var last = Unique("Blockwell");
        var existing = (await ReadAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = last, firstName = "Ira", dateOfBirth = "1980-04-05", fbiNumber = "FBI55190" }), HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var rows = await RowsAsync(agency);
        var key = Guid.NewGuid();
        object With(object person) => new { startKey = key, description = "Blocked", people = new[] { person } };
        var roles = new[] { new { roleId = witness } };

        // Confirmed and with a reason, as a match that is only a question would be answered.
        var problem = await Problem.ReadAsync(await client.PostAsync(Route, With(new
        {
            @ref = "p1", roles,
            @new = new
            {
                nameType = "Person", lastOrBusinessName = last, firstName = "Ira", dateOfBirth = "1980-04-05", fbiNumber = "FBI55190",
                reviewedMatchNameIds = new[] { existing }, notDuplicateReason = "Somebody else",
            },
        })), HttpStatusCode.Conflict);

        var question = Assert.Single(problem.GetProperty("people").EnumerateArray());
        Assert.True(question.GetProperty("blocked").GetBoolean());
        Assert.Equal(existing, Assert.Single(question.GetProperty("matches").EnumerateArray()).GetProperty("candidate").GetProperty("nameId").GetGuid());
        Assert.DoesNotContain("FBI55190", problem.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(rows, await RowsAsync(agency));

        // One row of the attempt: refused, naming who was shown, and nothing of what was typed.
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.RequestName == nameof(StartReportCommand));
        Assert.NotEqual(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal((AuditSubjects.Name, existing), (row.RecordType, row.AggregateId)); // one record lives on the row itself
        foreach (var typed in new[] { "FBI55190", last, "Somebody else", "1980-04-05" })
            Assert.DoesNotContain(typed, row.Message + row.Payload, StringComparison.OrdinalIgnoreCase);
        // Filed under a name it found, as a refused name create's is: with a victim's name protected in the agency, whoever may not see every
        // one reads no number there.
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var victim = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        var protects = (await ReadAsync(await clerk.PostAsync("/api/v1/incidents", new { description = "Another" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var entry = (await ReadAsync(await clerk.PostAsync($"/api/v1/incidents/{protects}/persons", new { nameId = existing, roleId = victim }), HttpStatusCode.Created))
            .GetProperty("involvementId").GetGuid();
        await ReadAsync(await clerk.PostAsync($"/api/v1/involvements/{entry}/pseudonym",
            new { pseudonym = "A.B.", basis = "FamilyViolence", formReceivedOn = "2026-11-20" }), HttpStatusCode.Created);
        var reader = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            [.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.RecordsPseudonym).Append(Permissions.AuditRead).Distinct()]);
        var log = await host.SendAsAsync(reader, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(UserId: officer.UserId, PageSize: 100)));
        var shown = Assert.Single(log.Items, r => r.Id == row.Id);
        Assert.Equal((null, Guid.Empty), (shown.RecordNumber, shown.AggregateId));

        // "Use this one".
        rows = await RowsAsync(agency);
        await ReadAsync(await client.PostAsync(Route, With(new { nameId = existing, roles })), HttpStatusCode.Created);
        Assert.Equal(rows.Names, (await RowsAsync(agency)).Names);
    }

    /// <summary>
    /// A court order that took something out of the report emptied its digest and left its key (roadmap 1.20): whatever is sent with the
    /// key now, the page's own request too, is answered that the report is saved. So no guess at what was taken out is told right from
    /// wrong, and no second report is made with it.
    /// </summary>
    [Fact]
    public async Task After_a_court_order_emptied_the_digest_every_request_with_the_key_is_answered_alike_and_makes_nothing()
    {
        var agency = Guid.NewGuid();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var witness = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Witness", "Witness");
        var key = Guid.NewGuid();
        object With(string last) => new { startKey = key, description = "Taken out later", people = new[] { new { @ref = "p1", @new = NewPerson(last, "Kit"), roles = new[] { new { roleId = witness } } } } };
        var name = Unique("Ordered");
        var id = (await ReadAsync(await client.PostAsync(Route, With(name)), HttpStatusCode.Created)).GetProperty("incidentId").GetGuid();
        using (var scope = host.Services.CreateScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Incidents.IgnoreQueryFilters().Where(i => i.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.StartDigest, (string?)null)));
        var rows = await RowsAsync(agency);

        var right = await Problem.ReadAsync(await client.PostAsync(Route, With(name)), HttpStatusCode.Conflict);
        var wrong = await Problem.ReadAsync(await client.PostAsync(Route, With(Unique("Guessed"))), HttpStatusCode.Conflict);

        Assert.Equal("report.already-started", Problem.Code(right));
        Assert.Equal(id, right.GetProperty("incidentId").GetGuid());
        Assert.Equal(Problem.WithoutTrace(right.GetRawText()), Problem.WithoutTrace(wrong.GetRawText()));
        Assert.Equal(rows, await RowsAsync(agency));
    }

    /// <summary>
    /// A report a court sealed is closed to the officer who wrote it (3.3, D18). Its key still answers them with the id and number they were
    /// given when it was saved, word for word as the key of a report that was deleted does, so the answer doesn't say which of the two
    /// happened; and nothing in their own audit log says that a sealed record was touched (3.3, D25), where anybody else's says only that.
    /// </summary>
    [Fact]
    public async Task A_sealed_report_answers_its_own_key_as_a_deleted_one_does_and_the_log_tells_its_writer_of_no_seal()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, OfficerBut(string.Empty, Permissions.AuditRead));
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.RecordsSupervisor, agency));
        using var stranger = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        async Task<(Guid Id, long Number, string Told)> ClosedAsync(Func<Guid, Task> close)
        {
            var key = Guid.NewGuid();
            object Body(string description) => new { startKey = key, description };
            var saved = await ReadAsync(await client.PostAsync(Route, Body("Loud music")), HttpStatusCode.Created);
            var (id, number) = (saved.GetProperty("incidentId").GetGuid(), saved.GetProperty("recordNumber").GetInt64());
            await close(id);
            await Problem.ReadAsync(await client.GetAsync($"/api/v1/incidents/{id}"), HttpStatusCode.NotFound);
            var rows = await RowsAsync(agency);

            var same = await ReadAsync(await client.PostAsync(Route, Body("Loud music")), HttpStatusCode.OK);
            Assert.Equal((id, number), (same.GetProperty("incidentId").GetGuid(), same.GetProperty("recordNumber").GetInt64()));
            Assert.Equal(JsonValueKind.Null, same.GetProperty("incident").ValueKind);
            var more = await Problem.ReadAsync(await client.PostAsync(Route, Body("Loud music, and a fight")), HttpStatusCode.Conflict);
            Assert.Equal((id, number), (more.GetProperty("incidentId").GetGuid(), more.GetProperty("recordNumber").GetInt64()));
            var theirs = await Problem.ReadAsync(await stranger.PostAsync(Route, Body("Loud music")), HttpStatusCode.BadRequest);
            Assert.False(theirs.TryGetProperty("incidentId", out _));
            Assert.Equal(rows, await RowsAsync(agency));

            var told = string.Join('\n', same.GetRawText(), Problem.WithoutTrace(more.GetRawText()), Problem.WithoutTrace(theirs.GetRawText()));
            return (id, number, told.Replace(id.ToString(), "ID", StringComparison.OrdinalIgnoreCase)
                .Replace(number.ToString(System.Globalization.CultureInfo.InvariantCulture), "NUMBER", StringComparison.Ordinal));
        }

        var deleted = await ClosedAsync(async id =>
        {
            (await supervisor.PostAsync($"/api/v1/incidents/{id}/lock")).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{id}")).StatusCode);
        });
        var @sealed = await ClosedAsync(id =>
            host.RestrictRecordAsync(id, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sealed, removeGrants: false));
        Assert.Equal(deleted.Told, @sealed.Told);

        // The audit log: to the auditor each send is one about a sealed record, and no more; to the writer it's what they typed and were told.
        const string sealedRecord = "Sealed record";
        await host.AuditRowsForAsync(officer.UserId);
        async Task<List<JsonElement>> SendsAsync(ApiClient reader) =>
            [.. (await ReadAsync(await reader.PostAsync("/api/v1/audit/entries/search", new { userId = officer.UserId, pageSize = 200 }), HttpStatusCode.OK))
                .GetProperty("items").EnumerateArray()];
        var others = await SendsAsync(auditor);
        Assert.Equal(2, others.Count(row => row.GetProperty("recordType").GetString() == sealedRecord && row.GetProperty("category").GetString() == AuditCategories.Command));
        Assert.DoesNotContain(others, row => row.GetRawText().Contains(@sealed.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        var own = await SendsAsync(client);
        Assert.Equal(2, own.Count(row => row.GetProperty("eventType").GetString() == nameof(StartReportCommand)
            && row.GetProperty("recordNumber").ValueKind == JsonValueKind.Number && row.GetProperty("recordNumber").GetInt64() == @sealed.Number));
        Assert.DoesNotContain(own, row => row.GetProperty("recordType").GetString() == sealedRecord);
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
