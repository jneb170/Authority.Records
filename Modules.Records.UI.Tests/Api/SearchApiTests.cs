using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Authority.Records.Testing;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.14 PR 4: <c>POST /api/v1/search</c> answers exactly what <see cref="SearchAllQuery"/> answers the same user,
/// under the query's permission, validator, visibility rules and pseudonym rule, and the antiforgery rule of every POST.
/// A kind the caller cannot read is absent from the answer and from <c>searchedKinds</c>.
/// </summary>
public sealed class SearchApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    /// <summary>
    /// The jurisdiction these tests search. A rebuild of the read models is counted per jurisdiction across every test host
    /// in the process, and a search that meets one fails (A6), so these tests stay out of the one the other classes share
    /// and rebuild.
    /// </summary>
    private static readonly Guid Jurisdiction = Guid.NewGuid();

    /// <summary>An account in an agency of its own (or <paramref name="agency"/>), in <see cref="Jurisdiction"/>.</summary>
    private Task<TestAccount> UserAsync(string role, Guid? agency = null) =>
        host.CreateUserAsync(role, agency ?? Guid.NewGuid(), jurisdictionId: Jurisdiction);

    [Fact]
    public async Task A_search_answers_what_the_query_answers_the_same_user_with_its_groups_and_paging()
    {
        var account = await UserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var word = UniqueWord();
        var nameId = await CreatePersonAsync(officer, word);
        var locations = new List<Guid>();
        for (var i = 0; i < 3; i++)
            locations.Add(await CreateLocationAsync(officer, $"{100 + i} {word} Elm"));

        var all = await SearchAsync(officer, new { term = word });
        Assert.Equal(Serialize(await host.SendAsAsync(account, new SearchAllQuery(word))), all.GetRawText());
        Assert.Contains(nameId, Ids(all, SearchKinds.Person));
        Assert.Equal(locations.Order(), Ids(all, SearchKinds.Location).Order());
        Assert.Equal(SearchKinds.All, all.GetProperty("searchedKinds").EnumerateArray().Select(k => k.GetString()));

        // One kind, paged: the body's page and pageSize reach the query as its page number and size.
        var paged = await SearchAsync(officer, new { term = word, kind = SearchKinds.Location, page = 2, pageSize = 2 });
        Assert.Equal(Serialize(await host.SendAsAsync(account, new SearchAllQuery(word, SearchKinds.Location, 2, 2))), paged.GetRawText());
        var group = Assert.Single(paged.GetProperty("groups").EnumerateArray());
        Assert.Equal((3, false), (group.GetProperty("count").GetInt32(), group.GetProperty("countIsCapped").GetBoolean()));
        Assert.Single(group.GetProperty("items").EnumerateArray());
        Assert.Equal((2, 2), (paged.GetProperty("pageNumber").GetInt32(), paged.GetProperty("pageSize").GetInt32()));
        Assert.Equal([SearchKinds.Location], paged.GetProperty("searchedKinds").EnumerateArray().Select(k => k.GetString()));
    }

    [Fact]
    public async Task A_search_needs_a_session_the_antiforgery_token_and_a_term_the_validator_accepts()
    {
        using var signedOut = host.NewClient();
        await signedOut.RefreshAntiforgeryTokenAsync();
        Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(
            await signedOut.PostAsync("/api/v1/search", new { term = "Main" }), HttpStatusCode.Unauthorized)));

        using var officer = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        var forged = await officer.SendAsync(HttpMethod.Post, "/api/v1/search", new { term = "Main" }, withToken: false);
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(forged, HttpStatusCode.BadRequest)));

        foreach (var (body, field) in new (object, string)[]
        {
            (new { term = "ab" }, "Term"),
            (new { }, "Term"),
            (new { term = "Main", kind = "Warrant" }, "Kind"),
            (new { term = "Main", kind = SearchKinds.Location, pageSize = ListPaging.MaxPageSize + 1 }, "PageSize"),
            (new { term = "Main", kind = SearchKinds.Location, page = 0 }, "PageNumber"),
        })
        {
            var refused = await Problem.ReadAsync(await officer.PostAsync("/api/v1/search", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(refused));
            Assert.True(refused.GetProperty("errors").TryGetProperty(field, out _), refused.GetRawText());
        }
    }

    /// <summary>
    /// Hidden means absent over the route too: another agency's report and another jurisdiction's name are neither shown
    /// nor named, while the names the jurisdiction's agencies share are.
    /// </summary>
    [Fact]
    public async Task Another_agencys_report_and_another_jurisdictions_name_are_absent()
    {
        using var owner = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        using var neighbour = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));

        var incidentId = await CreateCompleteIncidentAsync(owner);
        var recordNumber = (await JsonAsync(await owner.GetAsync($"/api/v1/incidents/{incidentId}"))).GetProperty("recordNumber").GetInt64();
        var number = recordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var surname = UniqueWord();
        var nameId = await CreatePersonAsync(owner, surname);

        Assert.Contains(incidentId, Ids(await SearchAsync(owner, new { term = number }), SearchKinds.Incident));
        var byNeighbour = await SearchAsync(neighbour, new { term = number });
        Assert.DoesNotContain(incidentId.ToString(), byNeighbour.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SearchKinds.Incident, byNeighbour.GetProperty("searchedKinds").EnumerateArray().Select(k => k.GetString()));

        Assert.Contains(nameId, Ids(await SearchAsync(neighbour, new { term = surname }), SearchKinds.Person));
        var byOutsider = await SearchAsync(outsider, new { term = surname });
        Assert.DoesNotContain(nameId.ToString(), byOutsider.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SearchKinds.Person, byOutsider.GetProperty("searchedKinds").EnumerateArray().Select(k => k.GetString()));
    }

    /// <summary>
    /// Roadmap 1.17, D22: a field contact is found by its record number, with nobody on it in the answer, and by its own agency alone.
    /// </summary>
    [Fact]
    public async Task A_field_contact_is_found_by_its_number_and_names_nobody()
    {
        using var officer = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        using var neighbour = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        var surname = UniqueWord();
        // Days ago, so that it is never past the agency's retention period (D19).
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-10).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var reason = (await JsonAsync(await officer.GetAsync("/api/v1/field-contacts/options"))).GetProperty("reasons")[0];
        var contact = await JsonAsync(await officer.PostAsync("/api/v1/field-contacts", new
        {
            details = new
            {
                kind = "Consensual", reasonId = reason.GetProperty("id").GetGuid(), contactedAt = $"{day}T22:30:00-05:00",
                locationId = await CreateLocationAsync(officer), persons = new[] { new { role = "Contacted", nameId = await CreatePersonAsync(officer, surname) } },
            },
        }), HttpStatusCode.Created);
        var (id, number) = (contact.GetProperty("id").GetGuid(), contact.GetProperty("recordNumber").GetInt64());
        var term = number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var found = await SearchAsync(officer, new { term });
        var row = Assert.Single(Items(found, SearchKinds.FieldContact));
        Assert.Equal((id, $"#{term}", day, "Draft"), (row.GetProperty("recordId").GetGuid(), row.GetProperty("title").GetString(),
            row.GetProperty("date").GetString(), row.GetProperty("status").GetString()));
        Assert.Equal(["Consensual encounter", reason.GetProperty("label").GetString()], row.GetProperty("details").EnumerateArray().Select(d => d.GetString()));
        Assert.DoesNotContain(surname, found.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Ids(await SearchAsync(officer, new { term = surname }), SearchKinds.FieldContact));

        var byNeighbour = await SearchAsync(neighbour, new { term });
        Assert.DoesNotContain(id.ToString(), byNeighbour.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SearchKinds.FieldContact, byNeighbour.GetProperty("searchedKinds").EnumerateArray().Select(k => k.GetString()));
    }

    [Fact]
    public async Task A_role_without_records_read_is_refused()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead).ToArray(), Jurisdiction);
        using var limited = await host.SignedInAsync(await UserAsync(RoleNames.Officer, agency));

        var refused = await Problem.ReadAsync(await limited.PostAsync("/api/v1/search", new { term = "Main" }), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(refused));
    }

    [Fact]
    public async Task A_reader_without_vehicle_read_gets_no_vehicle_group_and_no_vehicle_kind_searched()
    {
        using var owner = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        var vin = VehicleApiTests.NewVin();
        var vehicleId = await VehicleApiTests.CreateVehicleAsync(owner, vin);
        Assert.Contains(vehicleId, Ids(await SearchAsync(owner, new { term = vin }), SearchKinds.Vehicle));

        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.VehicleRead).ToArray(), Jurisdiction);
        using var limited = await host.SignedInAsync(await UserAsync(RoleNames.Officer, agency));

        var found = await SearchAsync(limited, new { term = vin });

        Assert.DoesNotContain(found.GetProperty("groups").EnumerateArray(), g => g.GetProperty("kind").GetString() == SearchKinds.Vehicle);
        var searched = found.GetProperty("searchedKinds").EnumerateArray().Select(k => k.GetString()).ToList();
        Assert.DoesNotContain(SearchKinds.Vehicle, searched);
        Assert.Contains(SearchKinds.Person, searched);
        Assert.DoesNotContain(vehicleId.ToString(), found.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Asked for by kind, the vehicles are not searched either: nothing is found, and nothing is said to be searched.
        var byKind = await SearchAsync(limited, new { term = vin, kind = SearchKinds.Vehicle });
        Assert.Empty(byKind.GetProperty("groups").EnumerateArray());
        Assert.Empty(byKind.GetProperty("searchedKinds").EnumerateArray());
    }

    /// <summary>
    /// 1.14 Q1 over the API (D12, D13): with pseudonyms on screens, a reader without <c>records.pseudonym</c> finds no
    /// protected victim by name or by "Last, First"; a holder finds the true name with the pseudonym beside it.
    /// </summary>
    [Fact]
    public async Task A_protected_victim_is_left_out_for_a_non_holder_and_shown_with_the_pseudonym_to_a_holder()
    {
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim", jurisdictionId: Jurisdiction);
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On, Jurisdiction);
        using var clerk = await host.SignedInAsync(await UserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await UserAsync(RoleNames.Officer, agency));

        var surname = UniqueWord();
        var incident = await CreateCompleteIncidentAsync(clerk);
        var name = await JsonAsync(await clerk.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = surname, firstName = "Alma", dateOfBirth = "1980-06-01" }), HttpStatusCode.Created);
        var nameId = name.GetProperty("name").GetProperty("id").GetGuid();

        // Before the pseudonym, both find the person.
        Assert.Contains(nameId, Ids(await SearchAsync(officer, new { term = surname }), SearchKinds.Person));

        var involvement = (await JsonAsync(await clerk.PostAsync($"/api/v1/incidents/{incident}/persons", new { nameId, roleId = victimRole }),
            HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();
        await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "A.B.", basis = "FamilyViolence", formReceivedOn = "2026-11-20" }), HttpStatusCode.Created);

        foreach (var term in new[] { surname, $"{surname}, Alma", $"{surname} 1980" })
        {
            var hidden = await SearchAsync(officer, new { term });
            Assert.DoesNotContain(nameId, Ids(hidden, SearchKinds.Person));
            Assert.DoesNotContain(nameId.ToString(), hidden.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(nameId, Ids(await SearchAsync(officer, new { term, kind = SearchKinds.Person }), SearchKinds.Person));
        }

        var shown = await SearchAsync(clerk, new { term = surname });
        var row = Items(shown, SearchKinds.Person).Single(i => i.GetProperty("recordId").GetGuid() == nameId);
        Assert.Equal("A.B.", row.GetProperty("pseudonym").GetString());
        Assert.StartsWith(surname, row.GetProperty("title").GetString());
    }

    [Fact]
    public async Task The_document_describes_the_search_its_body_its_answer_and_its_refusals()
    {
        using var client = await host.SignedInAsync(await UserAsync(RoleNames.Officer));
        var document = await JsonAsync(await client.GetAsync("/api/v1/openapi.json"));
        var post = document.GetProperty("paths").GetProperty("/api/v1/search").GetProperty("post");

        Assert.Contains("#/components/schemas/SearchRequest",
            post.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetRawText());
        Assert.Contains("#/components/schemas/SearchAllResult",
            post.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetRawText());
        foreach (var status in new[] { "400", "403", "429", "503" })
            Assert.True(post.GetProperty("responses").TryGetProperty(status, out _), status);
        var description = post.GetProperty("description").GetString()!;
        foreach (var code in new[] { ApiProblems.SearchTimeoutCode, ApiProblems.SearchRebuildingCode, ApiProblems.SearchBusyCode, ApiProblems.AuditUnavailableCode })
            Assert.Contains(code, description);

        // The body is the client's fields; the query's audit tokens are worked out from the term, never sent.
        var request = document.GetProperty("components").GetProperty("schemas").GetProperty("SearchRequest").GetProperty("properties");
        Assert.Equal(["kind", "organizationType", "organizationTypeNotRecorded", "page", "pageSize", "term"],
            request.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var item = document.GetProperty("components").GetProperty("schemas").GetProperty("SearchResultItemDto").GetProperty("properties");
        Assert.True(item.TryGetProperty("organizationType", out _));
        Assert.True(item.TryGetProperty("closedOn", out _));
    }

    /// <summary>
    /// 1.14 PR 6 over HTTP: the organization type filter narrows the Organization group to a type or to those not recorded,
    /// as the query does; each row carries the type and the closed date; and a filter the validator refuses is a 400 keyed
    /// by its field.
    /// </summary>
    [Fact]
    public async Task The_organization_type_filter_narrows_the_organizations_and_each_row_carries_the_type_and_closed_date()
    {
        var account = await UserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var word = UniqueWord();
        // The closed one is first by name, so its place after the open one is the closed date's doing.
        var hardware = await CreateOrganizationAsync(officer, $"{word} Appliances", "Business");
        var academy = await CreateOrganizationAsync(officer, $"{word} Studio", null);
        var version = (await JsonAsync(await officer.GetAsync($"/api/v1/names/{hardware}"))).GetProperty("version").GetGuid();
        await JsonAsync(await officer.PutAsync($"/api/v1/names/{hardware}/organization",
            new { organizationType = "Business", closedOn = "2025-08-31", expectedVersion = version }));

        var typed = await SearchAsync(officer, new { term = word, kind = SearchKinds.Organization, organizationType = "business" });
        Assert.Equal(Serialize(await host.SendAsAsync(account, new SearchAllQuery(word, SearchKinds.Organization, 1, ListPaging.DefaultPageSize, "business"))),
            typed.GetRawText());
        var row = Assert.Single(Items(typed, SearchKinds.Organization));
        Assert.Equal((hardware, "Business", "2025-08-31"),
            (row.GetProperty("recordId").GetGuid(), row.GetProperty("organizationType").GetString(), row.GetProperty("closedOn").GetString()));

        var unrecorded = await SearchAsync(officer, new { term = word, organizationTypeNotRecorded = true });
        Assert.Equal([academy], Ids(unrecorded, SearchKinds.Organization));
        var academyRow = Assert.Single(Items(unrecorded, SearchKinds.Organization));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null),
            (academyRow.GetProperty("organizationType").ValueKind, academyRow.GetProperty("closedOn").ValueKind));
        Assert.Equal([academy, hardware], Ids(await SearchAsync(officer, new { term = word, kind = SearchKinds.Organization }), SearchKinds.Organization));

        foreach (var (body, field) in new (object, string)[]
        {
            (new { term = word, kind = SearchKinds.Organization, organizationType = "Gang" }, "OrganizationType"),
            (new { term = word, organizationType = "School", organizationTypeNotRecorded = true }, "OrganizationTypeNotRecorded"),
            (new { term = word, kind = SearchKinds.Person, organizationType = "School" }, "Kind"),
        })
        {
            var refused = await Problem.ReadAsync(await officer.PostAsync("/api/v1/search", body), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(refused));
            Assert.True(refused.GetProperty("errors").TryGetProperty(field, out _), refused.GetRawText());
        }
    }

    private static async Task<Guid> CreateOrganizationAsync(ApiClient client, string name, string? type)
    {
        var created = await JsonAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Business", lastOrBusinessName = name, organizationType = type }), HttpStatusCode.Created);
        return created.GetProperty("name").GetProperty("id").GetGuid();
    }

    internal static string UniqueWord()
    {
        // Letters only, so the word is read as a name and a street word, never as a plate or a number.
        var letters = Guid.NewGuid().ToString("N")[..10].Select(c => (char)('a' + Convert.ToInt32(c.ToString(), 16)));
        return "Srch" + string.Concat(letters);
    }

    internal static async Task<JsonElement> SearchAsync(ApiClient client, object body) =>
        await JsonAsync(await client.PostAsync("/api/v1/search", body));

    internal static IEnumerable<JsonElement> Items(JsonElement result, string kind) =>
        result.GetProperty("groups").EnumerateArray()
            .Where(g => g.GetProperty("kind").GetString() == kind)
            .SelectMany(g => g.GetProperty("items").EnumerateArray());

    internal static List<Guid> Ids(JsonElement result, string kind) =>
        Items(result, kind).Select(i => i.GetProperty("recordId").GetGuid()).ToList();

    private static string Serialize(SearchAllResult result) => JsonSerializer.Serialize(result, ApiClient.Json);
}

/// <summary>
/// Roadmap 1.14 A6 over HTTP: one user runs at most two searches at once and a third is refused with <c>search-busy</c>
/// (429) until one ends, while another user is not held back; a search that waits out its budget for a rebuild of the read
/// models is a 503 <c>search-rebuilding</c>; and the term stays out of every log line, while the audit row keeps it as
/// <c>FreeText</c> allows. The host holds a user's searches at a gate inside the pipeline, so the test waits for the
/// searches to arrive there, never for a number of seconds.
/// </summary>
public sealed class SearchApiLimitsTests(SearchApiLimitsTests.Host host) : IClassFixture<SearchApiLimitsTests.Host>
{
    /// <summary>The jurisdiction these tests search, out of the one other classes rebuild (see <c>SearchApiTests</c>).</summary>
    private static readonly Guid Jurisdiction = Guid.NewGuid();

    private Task<TestAccount> UserAsync(string role) => host.CreateUserAsync(role, Guid.NewGuid(), jurisdictionId: Jurisdiction);

    [Fact]
    public async Task A_third_search_at_once_from_any_session_of_the_user_is_busy_until_one_ends_and_another_user_is_not_held_back()
    {
        var account = await UserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        using var otherSession = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await UserAsync(RoleNames.Officer));

        var held = host.Gate.Hold(account.UserId);
        try
        {
            var first = officer.PostAsync("/api/v1/search", new { term = "Main" });
            var second = officer.PostAsync("/api/v1/search", new { term = "Elm" });
            await held.ArrivedAsync(2);

            // A third, from another session of the same user, is answered at once: it never reaches the gate.
            var third = otherSession.PostAsync("/api/v1/search", new { term = "Oak" });
            Assert.True(await Task.WhenAny(third, held.NextArrivalAsync()) == third, "A third search at once was let through.");
            var busy = await Problem.ReadAsync(await third, HttpStatusCode.TooManyRequests);
            Assert.Equal(ApiProblems.SearchBusyCode, Problem.Code(busy));
            Assert.Equal("Too many searches at once", busy.GetProperty("title").GetString());
            Assert.Equal(2, held.Arrived);

            // Another user's searches are counted apart.
            await JsonAsync(await colleague.PostAsync("/api/v1/search", new { term = "Oak" }));

            held.Open();
            await JsonAsync(await first);
            await JsonAsync(await second);
            await JsonAsync(await officer.PostAsync("/api/v1/search", new { term = "Oak" }));
        }
        finally
        {
            held.Open();
        }
    }

    [Fact]
    public async Task A_search_that_waits_out_its_budget_for_a_rebuild_is_refused_as_rebuilding()
    {
        // A jurisdiction of its own: a rebuild is held for one jurisdiction, and no other test searches this one.
        var jurisdiction = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: jurisdiction));

        // The search waits for the rebuild until its budget runs out: shortened for this test alone, so the search answers
        // as soon as it runs out rather than after ten seconds.
        host.Search.Budget = TimeSpan.FromMilliseconds(300);
        try
        {
            using var rebuild = RebuildReadModelsHandler.Begin(jurisdiction);
            var problem = await Problem.ReadAsync(await officer.PostAsync("/api/v1/search", new { term = "Main" }), HttpStatusCode.ServiceUnavailable);
            Assert.Equal(ApiProblems.SearchRebuildingCode, Problem.Code(problem));
            Assert.Equal("The lists are being rebuilt. Try again shortly.", problem.GetProperty("detail").GetString());
        }
        finally
        {
            host.Search.Budget = new SearchOptions().Budget;
        }

        await JsonAsync(await officer.PostAsync("/api/v1/search", new { term = "Main" }));
    }

    [Fact]
    public async Task The_term_is_in_no_log_line_and_the_audit_row_keeps_it_with_an_ssn_masked()
    {
        var account = await UserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var word = SearchApiTests.UniqueWord();

        await JsonAsync(await officer.PostAsync("/api/v1/search", new { term = $"{word} 123-45-6789" }));
        await Problem.ReadAsync(await officer.PostAsync("/api/v1/search", new { term = $"{word} a b c d e f" }), HttpStatusCode.BadRequest);

        // The request lines were captured, and none names the term.
        Assert.Contains(host.Logs.Lines, l => l.Contains("/api/v1/search", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, l => l.Contains(word, StringComparison.OrdinalIgnoreCase));

        // One row a search, the refused one included.
        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == nameof(SearchAllQuery)).ToList();
        Assert.Equal([AuditOutcomes.Rejected, AuditOutcomes.Succeeded], rows.Select(r => r.Outcome).Order());
        foreach (var row in rows)
            IdentifierLeakAssert.NotInText($"{row.Message} {row.Payload}", "123-45-6789", "123456789");
        Assert.Contains(rows, r => r.Payload.Contains(word, StringComparison.Ordinal) && r.Payload.Contains("SSN", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The real host with a gate in the search's pipeline that holds the searches of one user until opened, the search's
    /// options (its budget the default unless a test shortens it), and every log line at the production levels (and the
    /// request lines) captured.
    /// </summary>
    public sealed class Host : ApiTestHost
    {
        public SearchGate Gate { get; } = new();

        /// <summary>Read by each search's handler when it is made.</summary>
        public SearchOptions Search { get; } = new();

        public LineCapture Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Information");
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(Gate);
                services.AddTransient<IPipelineBehavior<SearchAllQuery, SearchAllResult>, GateBehavior>();
                services.AddSingleton(Options.Create(Search));
            });
        }
    }

    /// <summary>Holds one user's searches until opened, and counts those that arrived.</summary>
    public sealed class SearchGate
    {
        private volatile Hold? _hold;

        public Hold Hold(Guid userId) => _hold = new Hold(userId);

        internal Hold? Current => _hold;
    }

    public sealed class Hold(Guid userId)
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _arrivals = new(0);
        private int _arrived;

        public Guid UserId { get; } = userId;

        public int Arrived => Volatile.Read(ref _arrived);

        public Task OpenTask => _open.Task;

        public void Open() => _open.TrySetResult();

        internal void Arrive()
        {
            Interlocked.Increment(ref _arrived);
            _arrivals.Release();
        }

        /// <summary>Ends when one more search arrives at the gate.</summary>
        public Task NextArrivalAsync() => _arrivals.WaitAsync();

        /// <summary>Waits for <paramref name="count"/> searches to arrive at the gate, with a long guard against hanging.</summary>
        public async Task ArrivedAsync(int count)
        {
            for (var i = 0; i < count; i++)
                Assert.True(await _arrivals.WaitAsync(TimeSpan.FromSeconds(60)), "The searches did not reach the gate.");
        }
    }

    private sealed class GateBehavior(SearchGate gate, Microsoft.AspNetCore.Http.IHttpContextAccessor http)
        : IPipelineBehavior<SearchAllQuery, SearchAllResult>
    {
        public async Task<SearchAllResult> Handle(SearchAllQuery request, RequestHandlerDelegate<SearchAllResult> next, CancellationToken cancellationToken)
        {
            if (gate.Current is { } hold
                && Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
                && userId == hold.UserId)
            {
                hold.Arrive();
                await hold.OpenTask.WaitAsync(cancellationToken);
            }
            return await next();
        }
    }

    /// <summary>Every log line the host writes at the levels its configuration lets through.</summary>
    public sealed class LineCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{category}: {formatter(state, exception)} {exception}");
        }
    }
}
