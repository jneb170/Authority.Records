using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.SetFilingCaseNumber;
using Modules.Records.Application.Cases.Queries.GetCaseAssignees;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetMyCaseTasks;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.Citations.Queries.GetCitationsByJurisdiction;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.DemoVisits;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;
using Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;
using Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.Locations.Queries.GetLocationsByJurisdiction;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Queries.SearchLocations;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.PropertyItems.Queries.SearchPropertyBySerial;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Application.Retention;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Warrants;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Application.Users.Queries.GetLockedOutAdministrators;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Api;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.DemoVisits;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Modules.Records.UI.Tests.Postgres;

/// <summary>
/// Roadmap 1.6D, PR 3, "the query sweep" (<c>Documents/specs/1.6D-postgresql.md</c>, section 6): the existing suites
/// run on in-memory SQLite, which takes a <see cref="DateTime"/> of any kind, ignores text lengths and translates every
/// query it is given. Here the real host runs on PostgreSQL with the demo agency seeded, and every list and search query
/// a page or <c>/api/v1</c> uses runs with each of its sort columns, both ways, and each of its date filters; the queries
/// that put a wall-clock value and an instant in one expression run on rows with and without the instant; each create
/// endpoint is sent text one character longer than its column; and a case filing's disclosed activity is checked to
/// stay unchanged after a save, although PostgreSQL keeps microseconds where .NET keeps ticks.
/// </summary>
/// <remarks>
/// <para>Requests go as the app sends them: through the HTTP API signed in as the demo account where an endpoint
/// exists, and otherwise through MediatR in a scope that looks to the host like an <c>/api</c> request, so the tenant
/// and the user come from the signed-in principal (<see cref="HttpTenantProvider"/>, <see cref="HttpCurrentUserContext"/>)
/// and the whole pipeline (permissions, validation, the demo limits) runs.</para>
/// <para>Sort columns and filter values are read from the code (the sort-field constants, the queue enum, the
/// duplicate statuses), so a new one is swept without changing this file. One fixture, so one host and one seeded
/// database: the tests in a class run one after another, and the ones that change rows put them back.</para>
/// </remarks>
public sealed class PostgresQuerySweepTests(PostgresHost host, ITestOutputHelper output) : IClassFixture<PostgresHost>
{
    private const string DemoEmail = DemoUserDefaults.Email;
    private const string AdminEmail = DemoUserDefaults.AdminEmail;

    /// <summary>A Supervisor in the demo agency who is not a demo account, so the demo limits (the create quota and the
    /// per-write size cap, which runs before validation) do not stand between a request and its validator.</summary>
    private const string OfficerEmail = "sweep.officer@query-sweep.example";

    private const string SuperEmail = "sweep.super@query-sweep.example";

    /// <summary>An administrator in the demo agency who is not a demo account: makes a role of the agency's own (roadmap 1.3R PR 3a).</summary>
    private const string RoleAdminEmail = "sweep.admin@query-sweep.example";

    /// <summary>An administrator of the demo agency who is locked out, for the Super page's list (roadmap 1.5).</summary>
    private const string LockedAdminEmail = "sweep.locked@query-sweep.example";

    /// <summary>A Command member: reads the audit log without managing it (roadmap 1.4 PR 5c, D20).</summary>
    private const string CommandEmail = "sweep.command@query-sweep.example";

    /// <summary>A records clerk: holds nibrs.submit, the restricted permission the NIBRS submission's own requests need (roadmap 1.15).</summary>
    private const string ClerkEmail = "sweep.clerk@query-sweep.example";

    private static readonly bool[] BothWays = [false, true];

    private static readonly StringComparer EnUs = StringComparer.Create(CultureInfo.GetCultureInfo("en-US"), ignoreCase: false);

    // A window every seeded record falls in, and one none does.
    private static readonly DateTime WideFrom = new(2000, 1, 1);
    private static readonly DateTime EmptyFrom = new(1900, 1, 1);
    private static readonly DateTime EmptyTo = new(1900, 1, 2);
    private static DateTime WideTo => DateTime.UtcNow.Date.AddDays(2);

    // ---------------------------------------------------------------------------------------------------------------
    // 1. Every list and search query, each sort column both ways, each date filter.
    // ---------------------------------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task TheIncidentLists_RunEverySortBothWays_AndEachDateFilter_ThroughTheApi()
    {
        using var client = await SignedInAsync(DemoEmail);
        var runs = 0;

        foreach (var route in new[] { "/api/v1/incidents", "/api/v1/incidents/deleted" })
        {
            var current = route == "/api/v1/incidents";
            foreach (var sort in ConstantsOf(typeof(IncidentListSortFields)))
            {
                foreach (var descending in BothWays)
                {
                    var items = IncidentItems(await GetOkAsync(client, $"{route}?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}"));
                    if (current)
                        Assert.NotEmpty(items);
                    if (IncidentSortKeys.TryGetValue(sort, out var key))
                        AssertOrdered(items.Select(key), descending, $"{route} sorted by {sort}");
                    runs++;
                }
            }

            // The created filters are DateTime: sent as a date, as UTC and with an offset, as a client may send them.
            foreach (var (label, query, expectRows) in ApiDateWindows("createdFrom", "createdTo", dateOnly: false))
            {
                var items = IncidentItems(await GetOkAsync(client, $"{route}?{query}&pageSize={ListPaging.MaxPageSize}"));
                if (current)
                    AssertRows(items.Count, expectRows, $"{route} created {label}");
                runs++;
            }
        }

        // The text filters lower-case both sides, so mixed case finds the seeded rows on PostgreSQL too.
        var first = IncidentItems(await GetOkAsync(client, "/api/v1/incidents")).First();
        var number = first.GetProperty("details").GetProperty("incidentNum").GetString()!;
        var byNumber = IncidentItems(await GetOkAsync(client, $"/api/v1/incidents?incidentNum={Uri.EscapeDataString(MixCase(number))}"));
        Assert.Contains(byNumber, i => i.GetProperty("recordNumber").GetInt64() == first.GetProperty("recordNumber").GetInt64());
        var status = first.GetProperty("status").GetString()!;
        Assert.NotEmpty(IncidentItems(await GetOkAsync(client, $"/api/v1/incidents?status={Uri.EscapeDataString(MixCase(status))}")));
        await GetOkAsync(client, "/api/v1/incidents?status=archived"); // brings archived reports back; the seed may have none
        runs += 3;

        output.WriteLine($"Incident list and deleted list: {runs} requests.");
    }

    [PostgresFact]
    public async Task TheIncidentSearch_AndThePossibleDuplicateCheck_Run_ThroughTheApi()
    {
        using var client = await SignedInAsync(DemoEmail);

        var newest = IncidentItems(await GetOkAsync(client, "/api/v1/incidents/search"));
        Assert.NotEmpty(newest);
        AssertOrdered(newest.Select(i => (object?)i.GetProperty("recordNumber").GetInt64()), descending: true, "incident search, newest first");

        var sample = newest.First();
        var recordNumber = sample.GetProperty("recordNumber").GetInt64();
        foreach (var term in new[] { recordNumber.ToString(CultureInfo.InvariantCulture), sample.GetProperty("details").GetProperty("incidentNum").GetString()! })
        {
            var found = IncidentItems(await GetOkAsync(client, $"/api/v1/incidents/search?q={Uri.EscapeDataString(term)}"));
            Assert.Contains(found, i => i.GetProperty("recordNumber").GetInt64() == recordNumber);
        }
        Assert.Single(IncidentItems(await GetOkAsync(client, "/api/v1/incidents/search?q=&pageSize=1&page=2")));

        // The duplicate check compares OccurredOn (an instant) with a window around the value sent.
        var withPlace = IncidentItems(await GetOkAsync(client, $"/api/v1/incidents?pageSize={ListPaging.MaxPageSize}"))
            .First(i => i.TryGetProperty("locationId", out var l) && l.ValueKind == JsonValueKind.String
                        && i.TryGetProperty("occurredOn", out var o) && o.ValueKind == JsonValueKind.String);
        var occurredOn = withPlace.GetProperty("occurredOn").GetDateTime();
        foreach (var sent in new[] { occurredOn.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                                     new DateTimeOffset(occurredOn, TimeSpan.Zero).ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture) })
        {
            var response = await client.PostAsync("/api/v1/incidents/possible-duplicates", new
            {
                cfsNumber = withPlace.GetProperty("details").GetProperty("cfsNum").GetString(),
                locationId = withPlace.GetProperty("locationId").GetGuid(),
                occurredOn = sent,
            });
            var json = await ReadOkAsync(response, "possible duplicates");
            Assert.Contains(json.EnumerateArray(), d => d.GetProperty("recordNumber").GetInt64() == withPlace.GetProperty("recordNumber").GetInt64());
        }
    }

    [PostgresFact]
    public async Task TheArrestList_RunsEverySortBothWays_AndEachDateFilter_ThroughTheApi()
    {
        using var client = await SignedInAsync(DemoEmail);
        var runs = 0;

        // The deleted list (1.25 PR 8) reads the arrests themselves, not the read model: each sort and filter both ways
        // too, over two deleted drafts of the officer's (the seed deletes none), deleted by the demo supervisor.
        using (var officer = await SignedInAsync(OfficerEmail))
        {
            foreach (var arrestedAt in new[] { "2026-11-01T10:00:00", "2026-11-02T09:00:00" })
            {
                var created = await ReadOkAsync(await officer.PostAsync("/api/v1/arrests",
                    new { nameId = await CreateNameAsync(officer, "Deletedsweep"), arrestedAt }), "arrest to delete", HttpStatusCode.Created);
                Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/arrests/{created.GetProperty("id").GetGuid()}")).StatusCode);
            }
        }

        foreach (var route in new[] { "/api/v1/arrests", "/api/v1/arrests/deleted" })
        {
            foreach (var sort in ConstantsOf(typeof(ArrestListSortFields)))
            {
                foreach (var descending in BothWays)
                {
                    var items = PageItems(await GetOkAsync(client, $"{route}?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}"));
                    Assert.NotEmpty(items);
                    if (ArrestSortKeys.TryGetValue(sort, out var key))
                        AssertOrdered(items.Select(key), descending, $"{route} sorted by {sort}");
                    runs++;
                }
            }

            foreach (var (label, query, expectRows) in ApiDateWindows("arrestedFrom", "arrestedTo", dateOnly: true))
            {
                AssertRows(PageItems(await GetOkAsync(client, $"{route}?{query}")).Count, expectRows, $"{route} {label}");
                runs++;
            }
        }

        // The deleted list's text filters lower-case both sides too, and its status is matched by its name.
        Assert.NotEmpty(PageItems(await GetOkAsync(client, "/api/v1/arrests/deleted?suspectContains=dELETEDSWEEP&status=dRAF")));
        runs++;

        var sample = PageItems(await GetOkAsync(client, "/api/v1/arrests")).First(a => a.TryGetProperty("suspectName", out var s) && s.ValueKind == JsonValueKind.String);
        var suspect = sample.GetProperty("suspectName").GetString()!.Split(',')[0].Trim();
        Assert.Contains(PageItems(await GetOkAsync(client, $"/api/v1/arrests?suspectContains={Uri.EscapeDataString(MixCase(suspect))}")),
            a => a.GetProperty("id").GetGuid() == sample.GetProperty("id").GetGuid());
        Assert.NotEmpty(PageItems(await GetOkAsync(client, $"/api/v1/arrests?status={Uri.EscapeDataString(MixCase(sample.GetProperty("status").GetString()!))}")));
        runs += 2;

        output.WriteLine($"Arrest list and deleted list: {runs} requests.");
    }

    [PostgresFact]
    public async Task TheCitationList_RunsEverySortBothWays_AndEachDateFilter()
    {
        var runs = 0;
        foreach (var sort in ConstantsOf(typeof(CitationListSortFields)))
        {
            foreach (var descending in BothWays)
            {
                var page = await SendAsync(DemoEmail, new GetCitationsPageQuery(SortField: sort, SortDescending: descending, PageSize: ListPaging.MaxPageSize));
                Assert.NotEmpty(page.Items);
                if (CitationSortKeys.TryGetValue(sort, out var key))
                    AssertOrdered(page.Items.Select(key), descending, $"citations sorted by {sort}");
                runs++;
            }
        }

        foreach (var (label, from, to, expectRows) in DateWindows(WideFrom))
        {
            var page = await SendAsync(DemoEmail, new GetCitationsPageQuery(IssuedFrom: from, IssuedTo: to));
            AssertRows(page.Items.Count, expectRows, $"citations issued {label}");
            runs++;
        }

        foreach (var issued in new bool?[] { true, false, null })
        {
            foreach (var needsCorrection in BothWays)
            {
                await SendAsync(DemoEmail, new GetCitationsPageQuery(IsIssued: issued, NeedsCorrection: needsCorrection));
                runs++;
            }
        }

        var sample = (await SendAsync(DemoEmail, new GetCitationsPageQuery())).Items.First(c => c.Description.Length > 3);
        var found = await SendAsync(DemoEmail, new GetCitationsPageQuery(DescriptionContains: MixCase(sample.Description[..4])));
        Assert.Contains(found.Items, c => c.Id == sample.Id);
        runs++;

        output.WriteLine($"Citation list: {runs} queries.");
    }

    [PostgresFact]
    public async Task TheNameList_AndTheNameSearch_RunEverySortBothWays_AndEachDateOfBirthFilter()
    {
        using var client = await SignedInAsync(DemoEmail);
        var runs = 0;

        foreach (var sort in ConstantsOf(typeof(NameListSortFields)))
        {
            foreach (var descending in BothWays)
            {
                var items = PageItems(await GetOkAsync(client, $"/api/v1/names?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}"));
                Assert.NotEmpty(items);
                if (NameSortKeys.TryGetValue(sort, out var key))
                    AssertOrdered(items.Select(key.Key), key.Reversed ? !descending : descending, $"names sorted by {sort}");
                runs++;
            }
        }

        var oldest = new DateTime(1900, 1, 1);
        foreach (var (label, query, expectRows) in ApiDateWindows("dateOfBirthFrom", "dateOfBirthTo", dateOnly: true, wideFrom: oldest))
        {
            AssertRows(PageItems(await GetOkAsync(client, $"/api/v1/names?{query}")).Count, expectRows, $"names born {label}");
            runs++;
        }

        // The Names search page sends the same criteria unpaged.
        foreach (var (label, from, to, expectRows) in DateWindows(oldest))
        {
            AssertRows((await SendAsync(DemoEmail, new SearchNamesQuery(DateOfBirthFrom: from, DateOfBirthTo: to))).Count, expectRows, $"name search born {label}");
            runs++;
        }

        var sample = PageItems(await GetOkAsync(client, "/api/v1/names?nameType=Person")).First();
        var last = sample.GetProperty("lastOrBusinessName").GetString()!;
        Assert.Contains(PageItems(await GetOkAsync(client, $"/api/v1/names?nameContains={Uri.EscapeDataString(MixCase(last))}")),
            n => n.GetProperty("id").GetGuid() == sample.GetProperty("id").GetGuid());
        Assert.Contains(await SendAsync(DemoEmail, new SearchNamesQuery(NameType: "Person", NameContains: MixCase(last))), n => n.Id == sample.GetProperty("id").GetGuid());
        runs += 2;

        // An organization's type and "type not recorded" (roadmap 1.13 PR 2), on the demo's organizations.
        Assert.Contains(PageItems(await GetOkAsync(client, "/api/v1/names?organizationType=school")),
            n => n.GetProperty("lastOrBusinessName").GetString() == "Prairie Creek High School");
        Assert.Contains(PageItems(await GetOkAsync(client, "/api/v1/names?organizationTypeNotRecorded=true&pageSize=200")),
            n => n.GetProperty("lastOrBusinessName").GetString() == "Cedar Elm Credit Union");
        Assert.All(await SendAsync(DemoEmail, new SearchNamesQuery(OrganizationType: OrganizationTypes.Business)),
            n => Assert.Equal((NameTypes.Business, OrganizationTypes.Business), (n.NameType, n.OrganizationType)));
        Assert.Contains(await SendAsync(DemoEmail, new SearchNamesQuery(OrganizationTypeNotRecorded: true)),
            n => n.LastOrBusinessName == "Cedar Elm Credit Union");
        runs += 4;

        // An organization's identifier (roadmap 1.13 PR 3a): the LIKE prefilter on the upper-cased value (PostgreSQL's LIKE
        // minds letter case), then the exact match, through the POST body and the Names search page. A permit stored in lower
        // case is found written in upper case with other separators; a part of it is not.
        using (var writer = await SignedInAsync(OfficerEmail))
        {
            var permit = (await SendAsync(OfficerEmail, new GetPicklistItemsQuery(PicklistTypes.NameIdentifierType)))
                .Single(i => i.Value == OrganizationIdentifierTypes.SalesTaxPermit).Id;
            var shop = (await ReadOkAsync(await writer.PostAsync("/api/v1/names",
                    new { nameType = "Business", lastOrBusinessName = "Sweep Permit Supply" }), "POST /api/v1/names", HttpStatusCode.Created))
                .GetProperty("name").GetProperty("id").GetGuid();
            await ReadOkAsync(await writer.PostAsync($"/api/v1/names/{shop}/identifiers",
                new { identifierTypeId = permit, value = "mb-3120-77x", issuingAuthority = "TX" }), "POST identifiers");

            var found = PageItems(await ReadOkAsync(await client.PostAsync("/api/v1/names/search", new { identifierValue = "MB 312077X" }),
                "POST /api/v1/names/search (identifierValue)"));
            Assert.Equal(shop, Assert.Single(found).GetProperty("id").GetGuid());
            Assert.Equal(shop, Assert.Single(await SendAsync(DemoEmail, new SearchNamesQuery(IdentifierValue: "Mb3120-77X"))).Id);
            Assert.Empty(await SendAsync(DemoEmail, new SearchNamesQuery(IdentifierValue: "312077")));
            runs += 3;
        }

        // An organization's people and its store's organizations (roadmap 1.13 PR 4): the demo pharmacy's key holder and
        // emergency contact, the premises filter on calendar dates and the closed date, and the person's own profile.
        var pharmacy = (await SendAsync(DemoEmail, new SearchNamesQuery(NameType: NameTypes.Business, NameContains: "Cottonbell Pharmacy")))
            .Single(n => n.LastOrBusinessName == "Cottonbell Pharmacy");
        var people = PageItems(await GetOkAsync(client, $"/api/v1/names/{pharmacy.Id}/people"));
        Assert.Equal(["EmergencyContact", "KeyHolder"], people.Select(p => p.GetProperty("role").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.String, people.Single(p => p.GetProperty("role").GetString() == "EmergencyContact")
            .GetProperty("dueForReviewSince").ValueKind);
        var here = PageItems(await GetOkAsync(client, $"/api/v1/locations/{pharmacy.PrimaryLocationId}/organizations"));
        Assert.Equal(2, here.Single(o => o.GetProperty("nameId").GetGuid() == pharmacy.Id).GetProperty("contacts").GetArrayLength());
        var keyHolder = people.Single(p => p.GetProperty("role").GetString() == "KeyHolder").GetProperty("nameId").GetGuid();
        Assert.Contains((await SendAsync(DemoEmail, new GetNameProfileQuery(keyHolder)))!.Organizations, o => o.OrganizationNameId == pharmacy.Id);
        runs += 3;

        output.WriteLine($"Name list and name search: {runs} requests.");
    }

    [PostgresFact]
    public async Task TheLocationList_AndTheLocationSearch_RunEverySortBothWays_AndEachFilter()
    {
        using var client = await SignedInAsync(DemoEmail);
        var runs = 0;

        // By distance only from a point, which the search in a body takes (below).
        foreach (var sort in ConstantsOf(typeof(LocationListSortFields)).Where(s => s != LocationListSortFields.Distance))
        {
            foreach (var descending in BothWays)
            {
                var items = PageItems(await GetOkAsync(client, $"/api/v1/locations?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}"));
                Assert.NotEmpty(items);
                if (LocationSortKeys.TryGetValue(sort, out var key))
                    AssertOrdered(items.Select(key), descending, $"locations sorted by {sort}");
                runs++;
            }
        }

        var sample = PageItems(await GetOkAsync(client, $"/api/v1/locations?pageSize={ListPaging.MaxPageSize}"))
            .First(l => !string.IsNullOrEmpty(Text(l, "zip")) && !string.IsNullOrEmpty(Text(l, "city")));
        var id = sample.GetProperty("id").GetGuid();
        var street = Text(sample, "streetAddress")!;
        var city = Text(sample, "city")!;
        var zip = Text(sample, "zip")!;
        foreach (var query in new[] { $"addressContains={Uri.EscapeDataString(MixCase(street))}", $"city={Uri.EscapeDataString(MixCase(city))}", $"zip={Uri.EscapeDataString(zip[..3])}" })
        {
            Assert.Contains(PageItems(await GetOkAsync(client, $"/api/v1/locations?{query}&pageSize={ListPaging.MaxPageSize}")), l => l.GetProperty("id").GetGuid() == id);
            runs++;
        }

        // Roadmap 1.12 PR 4: the filters only a body takes, one by one, together, and as the export reads them.
        var all = PageItems(await GetOkAsync(client, $"/api/v1/locations?pageSize={ListPaging.MaxPageSize}"));
        var numbered = all.First(l => int.TryParse(Text(l, "streetNumber"), CultureInfo.InvariantCulture, out _) && !string.IsNullOrEmpty(Text(l, "streetAddress")));
        var number = int.Parse(Text(numbered, "streetNumber")!, CultureInfo.InvariantCulture);
        var placed = all.First(l => l.GetProperty("latitude").ValueKind == JsonValueKind.Number);
        var (latitude, longitude) = (placed.GetProperty("latitude").GetDouble(), placed.GetProperty("longitude").GetDouble());
        var named = all.First(l => !string.IsNullOrEmpty(Text(l, "commonPlaceName")));
        (object Body, JsonElement? Found)[] bodies =
        [
            (new { addressContains = MixCase(Text(numbered, "streetAddress")!), streetNumberFrom = number, streetNumberTo = number }, numbered),
            (new { addressContains = "K Ave & 15th St" }, null),
            (new { kind = "Address" }, numbered),
            (new { crossStreetContains = "k avenue" }, null),
            (new { placeName = MixCase(Text(named, "commonPlaceName")!) }, named),
            (new { nearLatitude = latitude, nearLongitude = longitude, radiusMeters = 50 }, placed),
            (new { nearLatitude = latitude, nearLongitude = longitude, radiusMeters = 5000, descending = true, kind = "Address", city = "a", placeName = "a", addressContains = "a" }, null),
        ];
        // Roadmap 1.12 PR 6b: by a beat of the demo's. The job that places the locations may not have come to them yet.
        var beats = (await GetOkAsync(client, "/api/v1/area-layers")).EnumerateArray().First(l => Text(l, "kind") == "Beat").GetProperty("id").GetGuid();
        foreach (var (body, found) in bodies.Append((new { areaLayerId = beats, areaCode = "11", city = "a" }, null)))
        {
            var items = PageItems(await ReadOkAsync(await client.PostAsync("/api/v1/locations/search", body), "locations/search"));
            if (found is { } expected)
                Assert.Contains(items, l => l.GetProperty("id").GetGuid() == expected.GetProperty("id").GetGuid());
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/v1/locations/export", body)).StatusCode);
            runs += 2;
        }

        // The duplicate check (D12): each kind's strong lookup and the three that support, for a user who may see deleted locations and one who may not.
        (object Body, JsonElement? Found)[] probes =
        [
            (new { streetNumber = Text(numbered, "streetNumber"), streetAddress = MixCase(Text(numbered, "streetAddress")!), streetTypeId = Text(numbered, "streetTypeId"),
                preDirectionId = Text(numbered, "preDirectionId"), postDirectionId = Text(numbered, "postDirectionId"), aptSuite = Text(numbered, "aptSuite"),
                city = MixCase(Text(numbered, "city")!), stateId = Text(numbered, "stateId"), zip = Text(numbered, "zip"), placeNames = new[] { "Nowhere" } }, numbered),
            (new { kind = "Intersection", streetAddress = "15th St", crossStreetName = "K Ave", city = "Plano" }, null),
            (new { kind = "NamedPlace", placeNames = new[] { MixCase(Text(named, "commonPlaceName")!), "Nowhere" }, city = Text(named, "city"), zip = Text(named, "zip") }, named),
            (new { kind = "NamedPlace", placeNames = new[] { "Nowhere" }, zip = "75074" }, null),
            (new { kind = "CoordinatesOnly", latitude, longitude, excludeLocationId = numbered.GetProperty("id").GetGuid() }, placed.GetProperty("id").GetGuid() == numbered.GetProperty("id").GetGuid() ? null : placed),
        ];
        using (var officer = await SignedInAsync(OfficerEmail))
            foreach (var (body, found) in probes)
            {
                Assert.True((await officer.PostAsync("/api/v1/locations/matches", body)).IsSuccessStatusCode);
                var matches = await ReadOkAsync(await client.PostAsync("/api/v1/locations/matches", body), "locations/matches");
                if (found is { } expected)
                    Assert.Contains(matches.EnumerateArray(), m => m.GetProperty("locationId").GetGuid() == expected.GetProperty("id").GetGuid());
                runs += 2;
            }

        // The older search, which no screen sends: it ignores case as the list does.
        Assert.Contains(await SendAsync(DemoEmail, new SearchLocationsQuery(AddressContains: MixCase(street))), l => l.Id == id);
        Assert.Contains(await SendAsync(DemoEmail, new SearchLocationsQuery(City: MixCase(city), Zip: zip)), l => l.Id == id);
        var place = PageItems(await GetOkAsync(client, $"/api/v1/locations?pageSize={ListPaging.MaxPageSize}"))
            .Select(l => Text(l, "commonPlaceName")).FirstOrDefault(p => !string.IsNullOrEmpty(p));
        if (place is not null)
        {
            Assert.NotEmpty(PageItems(await GetOkAsync(client, $"/api/v1/locations?commonPlaceName={Uri.EscapeDataString(MixCase(place))}")));
            Assert.NotEmpty(await SendAsync(DemoEmail, new SearchLocationsQuery(CommonPlaceName: MixCase(place))));
            runs += 2;
        }
        runs += 2;

        output.WriteLine($"Location list and location search: {runs} requests.");
    }

    /// <summary>
    /// Roadmap 1.14: the search across indices, through its route (<c>POST /api/v1/search</c>, PR 4), for a term of each
    /// reading, every kind and a term holding the characters LIKE treats as special.
    /// </summary>
    [PostgresFact]
    public async Task TheSearchAcrossIndices_RunsEachReading_AndEachKind()
    {
        using var client = await SignedInAsync(DemoEmail);
        var incident = IncidentItems(await GetOkAsync(client, "/api/v1/incidents/search")).First();
        var recordNumber = incident.GetProperty("recordNumber").GetInt64();
        var location = PageItems(await GetOkAsync(client, $"/api/v1/locations?pageSize={ListPaging.MaxPageSize}"))
            .First(l => !string.IsNullOrEmpty(Text(l, "streetNumber")) && !string.IsNullOrEmpty(Text(l, "streetAddress")));
        var address = $"{Text(location, "streetNumber")} {MixCase(Text(location, "streetAddress")!)}";

        foreach (var term in new[] { MixCase(incident.GetProperty("details").GetProperty("incidentNum").GetString()!), recordNumber.ToString(CultureInfo.InvariantCulture) })
            Assert.Contains(SearchItems(await SearchAsync(client, term), SearchKinds.Incident), i => i.GetProperty("recordNumber").GetInt64() == recordNumber);
        Assert.Contains(SearchItems(await SearchAsync(client, address), SearchKinds.Location),
            l => l.GetProperty("recordId").GetGuid() == location.GetProperty("id").GetGuid());

        // A vehicle by its plate, VIN and VIN's end, and an item by its serial, as the demo's lists show them (PR 3a, second part).
        var vehicle = PageItems(await GetOkAsync(client, $"/api/v1/vehicles?pageSize={ListPaging.MaxPageSize}"))
            .First(v => !string.IsNullOrEmpty(Text(v, "vin")) && !string.IsNullOrEmpty(Text(v, "currentPlateNumber")));
        var vin = Text(vehicle, "vin")!;
        foreach (var term in new[] { MixCase(Text(vehicle, "currentPlateNumber")!), MixCase(vin), vin[^6..] })
            Assert.Contains(SearchItems(await SearchAsync(client, term), SearchKinds.Vehicle),
                v => v.GetProperty("recordId").GetGuid() == vehicle.GetProperty("id").GetGuid());
        var item = PageItems(await GetOkAsync(client, $"/api/v1/property?pageSize={ListPaging.MaxPageSize}"))
            .First(p => (Text(p, "serialNumber")?.Count(char.IsLetterOrDigit) ?? 0) >= PropertyNumbers.MinimumMatchLength);
        Assert.Contains(SearchItems(await SearchAsync(client, MixCase(Text(item, "serialNumber")!)), SearchKinds.Property),
            p => p.GetProperty("recordId").GetGuid() == item.GetProperty("id").GetGuid());

        // A demo person by surname and by "Last, First", whatever the case typed (the matcher's keys and the read model's text).
        var person = PageItems(await GetOkAsync(client, "/api/v1/names?nameType=Person"))
            .First(n => !string.IsNullOrWhiteSpace(Text(n, "firstName")));
        foreach (var term in new[] { MixCase(Text(person, "lastOrBusinessName")!), $"{Text(person, "lastOrBusinessName")}, {MixCase(Text(person, "firstName")!)}" })
            Assert.Contains(SearchItems(await SearchAsync(client, term), SearchKinds.Person),
                n => n.GetProperty("recordId").GetGuid() == person.GetProperty("id").GetGuid());

        // A field contact by its record number, the one thing that finds it (roadmap 1.17, D22).
        var contact = PageItems(await GetOkAsync(client, "/api/v1/field-contacts")).First();
        var contactNumber = contact.GetProperty("recordNumber").GetInt64().ToString(CultureInfo.InvariantCulture);
        Assert.Equal(contact.GetProperty("id").GetGuid(),
            Assert.Single(SearchItems(await SearchAsync(client, contactNumber), SearchKinds.FieldContact)).GetProperty("recordId").GetGuid());

        string[] readings = ["ABC1234", "1HGCM82633A004352", "01/02/1990 Smith", "2015 Ford F150", "N Main St", "26_%\\x", "Vu T", "Doyle, K 1980", "Smyth"];
        foreach (var term in readings)
            await SearchAsync(client, term);
        foreach (var kind in SearchKinds.All)
            await SearchAsync(client, "Main", kind, page: 2, pageSize: 5);
    }

    private static async Task<JsonElement> SearchAsync(ApiClient client, string term, string? kind = null, int? page = null, int? pageSize = null) =>
        await ReadOkAsync(await client.PostAsync("/api/v1/search", new { term, kind, page, pageSize }), $"POST /api/v1/search ({kind ?? "every kind"})");

    /// <summary>The rows of a search's group of <paramref name="kind"/>, none when it found nothing of that kind.</summary>
    private static IEnumerable<JsonElement> SearchItems(JsonElement result, string kind) =>
        result.GetProperty("groups").EnumerateArray()
            .Where(g => g.GetProperty("kind").GetString() == kind)
            .SelectMany(g => g.GetProperty("items").EnumerateArray());

    [PostgresFact]
    public async Task TheChargeSearch_RunsWithEachFilter_AndEachEffectiveDate()
    {
        using var client = await SignedInAsync(DemoEmail);

        var all = Elements(await GetOkAsync(client, "/api/v1/charges"));
        Assert.NotEmpty(all);
        var assault = Elements(await GetOkAsync(client, "/api/v1/charges?q=AsSaUlT"));
        Assert.NotEmpty(assault);
        Assert.True(assault.Count < all.Count, "q narrows the charge search");
        Assert.NotEmpty(Elements(await GetOkAsync(client, $"/api/v1/charges?q=assault&effectiveOn={DateTime.UtcNow:yyyy-MM-dd}")));
        Assert.NotEmpty(Elements(await GetOkAsync(client, "/api/v1/charges?citationEligibleOnly=true")));

        // The admin charge browser's switches, which the API does not offer.
        foreach (var inactive in BothWays)
            foreach (var historical in BothWays)
                foreach (var otherStates in BothWays)
                    foreach (var effectiveOn in new DateOnly?[] { null, DateOnly.FromDateTime(DateTime.UtcNow), new DateOnly(2019, 9, 1) })
                        await SendAsync(AdminEmail, new SearchChargesQuery("theft", inactive, CitationEligibleOnly: false, effectiveOn, historical, otherStates));
    }

    [PostgresFact]
    public async Task EveryCaseQueue_Runs_WithAndWithoutASearch_AndTheCaseloadAndTaskLists()
    {
        var all = await SendAsync(DemoEmail, new GetCasesQuery(CaseQueue.All));
        Assert.NotEmpty(all);
        var term = all.First().IncidentNum;
        var runs = 0;

        foreach (var queue in Enum.GetValues<CaseQueue>())
        {
            foreach (var search in new[] { null, term, "no such case" })
            {
                var rows = await SendAsync(DemoEmail, new GetCasesQuery(queue, Search: search));
                if (search == "no such case")
                    Assert.Empty(rows);
                runs++;
            }
        }

        // The seed puts cases in these queues, and nothing here takes them out.
        foreach (var queue in new[] { CaseQueue.Open, CaseQueue.Screening, CaseQueue.Approvals, CaseQueue.Suspended })
            Assert.NotEmpty(await SendAsync(DemoEmail, new GetCasesQuery(queue)));
        Assert.Contains(await SendAsync(DemoEmail, new GetCasesQuery(CaseQueue.All, Search: term)), c => c.IncidentNum == term);

        var investigator = all.First(c => c.PrimaryInvestigatorUserId is not null).PrimaryInvestigatorUserId;
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetCasesQuery(CaseQueue.Open, InvestigatorUserId: investigator)));

        Assert.True((await SendAsync(DemoEmail, new GetCaseQueueCountsQuery())).Open > 0);
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetCaseloadQuery()));
        await SendAsync(DemoEmail, new GetMyCaseTasksQuery());
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetCaseAssigneesQuery()));
        runs += 9;

        output.WriteLine($"Case queues: {runs} queries.");
    }

    [PostgresFact]
    public async Task TheAuditLog_RunsEverySortBothWays_AndEachFilter()
    {
        var runs = 0;
        foreach (var sort in ConstantsOf(typeof(AuditLogSortFields)))
        {
            foreach (var descending in BothWays)
            {
                var result = await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SortField: sort, SortDescending: descending, PageSize: 200)));
                Assert.NotEmpty(result.Items);
                if (AuditSortKeys.TryGetValue(sort, out var key))
                    AssertOrdered(result.Items.Select(key), descending, $"audit log sorted by {sort}");
                runs++;
            }
        }

        foreach (var (label, from, to, expectRows) in DateWindows(WideFrom))
        {
            var result = await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(FromUtc: from, ToUtc: to)));
            AssertRows(result.Items.Count, expectRows, $"audit log {label}");
            runs++;
        }

        var sample = (await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest()))).Items.First(i => i.RecordNumber is not null);
        foreach (var request in new[]
                 {
                     new AuditLogSearchRequest(Severity: sample.Severity),
                     new AuditLogSearchRequest(RecordType: sample.RecordType),
                     new AuditLogSearchRequest(ActionType: sample.ActionType),
                     new AuditLogSearchRequest(RecordNumber: sample.RecordNumber),
                     new AuditLogSearchRequest(UserId: sample.UserId),
                     // Roadmap 1.4 PR 6b: the record by its number and type, its listed subjects included, and the filters by
                     // outcome, source, session, request and address.
                     new AuditLogSearchRequest(RecordNumber: sample.RecordNumber, SubjectRecordType: sample.RecordType),
                     new AuditLogSearchRequest(Outcome: sample.Outcome),
                     new AuditLogSearchRequest(Source: sample.Source),
                     new AuditLogSearchRequest(CorrelationId: sample.CorrelationId),
                 })
        {
            Assert.NotEmpty((await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(request))).Items);
            runs++;
        }

        // Roadmap 1.4 PR 6b2: the message search, in any letter case, within a month; and the identifier lookup, whose tokens
        // are matched in the message and the payload (nothing may hold this number: only the SQL is checked).
        var shown = (await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .First(i => i.Message.Length >= 6 && !i.RecordDeleted && !i.RecordRestricted && !i.VictimPseudonymWithheld);
        Assert.NotEmpty((await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            SearchText: shown.Message[..6].ToUpperInvariant(), FromUtc: shown.OccurredOnUtc.AddDays(-15), ToUtc: shown.OccurredOnUtc.AddDays(15))))).Items);
        await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            IdentifierKind: nameof(AuditIdentifier.SocialSecurityNumber), Identifier: "987-65-4320")));
        runs += 2;

        // The session and address filters, and a change row's request outcome, read with their own SQL; the sampled row may
        // have neither, so only the query is checked here.
        await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            SessionId: sample.SessionId ?? "none", ClientAddress: sample.ClientAddress ?? "none", Category: AuditCategories.Change)));
        runs++;

        // A reader who does not manage the log (Command): the audit-read and integrity rows and the audit settings' history are
        // left out through a subquery on the settings (roadmap 1.4 PR 5c, D20). The audit settings themselves are a manager's.
        await EnsureAccountAsync(CommandEmail, RoleNames.Command, enrolMfa: false);
        var forCommand = await SendAsync(CommandEmail, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)));
        Assert.NotEmpty(forCommand.Items);
        Assert.DoesNotContain(forCommand.Items, i => i.ActionType == nameof(AuditKind.AuditRead));
        Assert.Equal(4, (await SendAsync(AdminEmail, new GetAuditSettingsQuery())).Settings.Count);
        runs += 2;

        // Command does not hold records.pseudonym, and the seeded data has one in force: every row about a name is marked by one
        // condition over its type, files, photos, payload and listed records, and left out of the request and text filters
        // (roadmap 1.27, the owner's ruling of 22 December 2026).
        var number = await ReadAsync(async db => await (from p in db.VictimPseudonyms.IgnoreQueryFilters()
                                                        join n in db.Names.IgnoreQueryFilters() on p.NameId equals n.Id
                                                        where p.WithdrawnAtUtc == null
                                                        select n.RecordNumber).FirstAsync());
        await SendAsync(AdminEmail, new GetNameByRecordNumberQuery(number));
        var byNumber = new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: number, SubjectRecordType: "Name"));
        var view = (await SendAsync(AdminEmail, byNumber)).Items.First(i => i.EventType == nameof(GetNameByRecordNumberQuery));
        var withheld = (await SendAsync(CommandEmail, byNumber)).Items.Single(i => i.Id == view.Id);
        Assert.Equal((AuditLogNameRows.WithheldMessage, string.Empty, null, number, true),
            (withheld.Message, withheld.Payload, withheld.CorrelationId, withheld.RecordNumber, withheld.NameDetailsWithheld));
        foreach (var request in new[]
                 {
                     new AuditLogSearchRequest(CorrelationId: view.CorrelationId),
                     new AuditLogSearchRequest(SearchText: view.Message, FromUtc: view.OccurredOnUtc.AddDays(-1), ToUtc: view.OccurredOnUtc.AddDays(1)),
                 })
        {
            Assert.DoesNotContain((await SendAsync(CommandEmail, new GetJurisdictionAuditLogsQuery(request))).Items, i => i.Id == view.Id);
            runs++;
        }
        runs += 3;

        // The Super log runs the same filters and sorts over every jurisdiction, in three scopes.
        await EnsureAccountAsync(SuperEmail, RoleNames.Super, enrolMfa: false);
        foreach (var scope in ConstantsOf(typeof(AuditLogScopes)))
        {
            foreach (var sort in ConstantsOf(typeof(AuditLogSortFields)))
            {
                await SendAsync(SuperEmail, new GetSuperAuditLogsQuery(new AuditLogSearchRequest(SortField: sort, Scope: scope, FromUtc: WideFrom, ToUtc: WideTo)));
                runs++;
            }
        }

        // A name closed to them (1.3, D15) asks what its records are, a field contact's retention among it. Asked for by number, so that its
        // rows are on the page whatever the other tests of the class wrote.
        var closed = await ReadAsync(async db => await (from j in db.JuvenileOnlyNameRecords
                                                        join n in db.Names.IgnoreQueryFilters() on j.NameId equals n.Id
                                                        orderby n.RecordNumber
                                                        select n.RecordNumber).FirstAsync());
        var aboutClosed = (await SendAsync(SuperEmail, new GetSuperAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: closed, SubjectRecordType: "Name")))).Items;
        Assert.NotEmpty(aboutClosed);
        Assert.All(aboutClosed, i => Assert.Equal((true, string.Empty), (i.RecordRestricted, i.Payload)));
        runs++;

        // A number is looked for in every type's table at once when no type is asked for, whichever agency's the record is.
        var vehicle = await ReadAsync(db => db.Vehicles.IgnoreQueryFilters().OrderBy(v => v.RecordNumber).Select(v => new { v.Id, v.RecordNumber }).FirstAsync());
        Assert.Contains((await SendAsync(SuperEmail, new GetSuperAuditLogsQuery(new AuditLogSearchRequest(RecordNumber: vehicle.RecordNumber)))).Items,
            i => i.AggregateId == vehicle.Id);
        runs++;

        // What former jurisdiction administrators left (roadmap 3.11 PR 13c): the accounts, then the counts of whoever writes no
        // reports, this Super user among them.
        await SendAsync(SuperEmail, new GetFormerAdministratorTemplatesQuery());
        runs++;

        // Who has tried the demo (roadmap 0.1): the list and its counts, and what is done to it every minute.
        await AssertDemoVisitsRunAsync();
        runs += 2;

        // Which administrators are locked out (roadmap 1.5): one, whom the agency's other administrator could unlock, so who can sign in
        // is read as well.
        await EnsureAccountAsync(LockedAdminEmail, RoleNames.Admin, enrolMfa: false);
        var (lockedId, region, _) = await UserAsync(LockedAdminEmail);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Check(await users.SetLockoutEndDateAsync((await users.FindByEmailAsync(LockedAdminEmail))!, DateTimeOffset.UtcNow.AddYears(100)));
        }
        Assert.False((await SendAsync(SuperEmail, new GetLockedOutAdministratorsQuery(region))).Single(p => p.UserId == lockedId).CanUnlock);
        runs++;

        output.WriteLine($"Audit logs and Super's lists of accounts: {runs} queries.");
    }

    private async Task AssertDemoVisitsRunAsync()
    {
        var scopes = host.Services.GetRequiredService<IServiceScopeFactory>();
        using var scope = scopes.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var session = await accounts.UserSessions.OrderByDescending(s => s.LastActivityUtc).Select(s => new { s.Id, s.LastActivityUtc }).FirstAsync();
        var log = host.Services.GetRequiredService<DemoVisitLog>();
        await log.EnteredAsync("before-" + session.Id[..8], "Supervisor", "10.1.2.3", automatic: false);
        await log.RoleChangedAsync("before-" + session.Id[..8], "between", "Patrol officer");
        await log.RoleChangedAsync("between", session.Id, "Supervisor");
        await accounts.DemoVisits.ExecuteUpdateAsync(set => set.SetProperty(v => v.LastActiveUtc, session.LastActivityUtc.AddMinutes(-5)));
        accounts.DemoVisits.Add(new RecordedDemoVisit
        {
            SessionId = "old", Roles = "Supervisor", StartedUtc = DateTime.UtcNow.AddDays(-400), LastActiveUtc = DateTime.UtcNow.AddDays(-400),
        });
        await accounts.SaveChangesAsync();

        var upkeep = new DemoVisitUpkeep(scopes, host.Services.GetRequiredService<IIpPlaces>(), Options.Create(new DemoModeOptions { Enabled = true }),
            TimeProvider.System, NullLogger<DemoVisitUpkeep>.Instance);
        await upkeep.CopyActivityAsync(default);
        await upkeep.FindPlacesAsync(default);
        await upkeep.RemoveOldAsync(default);

        var visits = await SendAsync(SuperEmail, new GetDemoVisitsQuery());
        var visit = Assert.Single(visits.Visits.Items);
        Assert.Equal(("Supervisor, Patrol officer", "10.1.2.3", 1, 0), (visit.Roles, visit.Address, visits.VisitorsLastSevenDays, visits.AutomaticChecks));
        Assert.True(visit.LastActiveUtc >= session.LastActivityUtc);
        Assert.Empty((await SendAsync(SuperEmail, new GetDemoVisitsQuery(Automatic: true))).Visits.Items);
        Assert.Equal(0, await accounts.DemoVisits.CountAsync(v => v.PlaceCheckedUtc == null));
    }

    /// <summary>
    /// Roadmap 1.20 PR 7a (3.3 D18, D25): what a sealed arrest closes beside itself runs SQL of its own once one is sealed: the person's
    /// details learned from it, the searches that no longer use them, and the audit log's filters, which leave its rows out,
    /// a search's that found it among them.
    /// </summary>
    [PostgresFact]
    public async Task WithASealedArrest_TheNameQueries_AndEachAuditFilter_Run_AndShowNothingOfIt()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var person = await CreateNameAsync(client, "Sealsweep");
        var role = (await SendAsync(OfficerEmail, new GetPicklistItemsQuery(PicklistTypes.NameInvolvementRole))).First();
        var openReport = await ApiRecords.CreateIncidentAsync(client);
        await SendAsync(OfficerEmail, new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, openReport, person, role.Id));
        var arrest = await ApiRecords.CreateArrestAsync(client, person);
        // Somebody only an alias and a date of birth from the arrest make like them.
        var like = await CreateNameAsync(client, "Sealalias", dateOfBirth: "1988-03-04");
        var alias = await ReadAsync(db => db.Names.IgnoreQueryFilters().Where(n => n.Id == like).Select(n => n.LastOrBusinessName).SingleAsync());
        await SendAsync(OfficerEmail, new SaveNameAliasCommand(person, null, null, alias, "Quinn", null, InvolvementOwnerTypes.Arrest, arrest));
        await SendAsync(OfficerEmail, new SaveNameAdditionalDateOfBirthCommand(person, null, new DateTime(1988, 3, 4), InvolvementOwnerTypes.Arrest, arrest));
        var number = await ReadAsync(db => db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrest).Select(a => a.RecordNumber).SingleAsync());
        var personNumber = await ReadAsync(db => db.Names.IgnoreQueryFilters().Where(n => n.Id == person).Select(n => n.RecordNumber).SingleAsync());
        var (_, jurisdictionId, agencyId) = await UserAsync(OfficerEmail);

        async Task<bool> FoundAsync() =>
            (await SendAsync(OfficerEmail, new SearchNamesQuery(NameContains: alias))).Any(n => n.Id == person)
            | (await SendAsync(OfficerEmail, new SearchAllQuery(alias))).Groups.SelectMany(g => g.Items).Any(i => i.RecordId == person)
            | (await SendAsync(OfficerEmail, new FindNameMatchesQuery(NameTypes.Person, alias, "Quinn"))).Any(m => m.NameId == person);
        Assert.True(await FoundAsync());
        Assert.Contains((await SendAsync(OfficerEmail, new GetNameProfileQuery(person)))!.Aliases, x => x.LastOrBusinessName == alias);
        // The two are on the reviewer's queue until the arrest is sealed.
        await SendAsync(AdminEmail, new ScanNameDuplicatesCommand(FullScan: true));
        async Task<bool> QueuedAsync() => (await SendAsync(AdminEmail, new GetNameDuplicateCandidatesQuery(Take: GetNameDuplicateCandidatesQuery.MaxPageSize))).Items
            .Any(p => p.First.NameId == like || p.Second.NameId == like);
        Assert.True(await QueuedAsync());
        var place = await ReadAsync(db => db.LocationReadModels.IgnoreQueryFilters().Where(l => l.JurisdictionId == jurisdictionId).Select(l => l.Id).FirstAsync());
        var rows = await ReadAsync(db => db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(x => x.AggregateId == arrest || x.RestrictedRecordId == arrest).Select(x => new { x.Id, x.CorrelationId }).ToListAsync());
        Assert.NotEmpty(rows);
        // What the reader of the log did about it themselves, before the seal and after it.
        var (admin, _, _) = await UserAsync(AdminEmail);
        Assert.NotNull(await SendAsync(AdminEmail, new GetArrestByIdQuery(arrest)));
        var theirChange = AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "ArrestDetailsUpdated", "Information", DateTime.UtcNow, jurisdictionId, arrest, 2,
            AuditSubjects.Arrest, "Update", admin, "Changed by the reader.", "{}", agencyId: agencyId);
        await ReadAsync(async db =>
        {
            db.AuditLogReadModels.Add(theirChange);
            return await db.SaveChangesAsync();
        });

        await ReadAsync(async db =>
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrest, jurisdictionId, agencyId, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed, DateTime.UtcNow));
            return await db.SaveChangesAsync();
        });
        try
        {
            Assert.False(await FoundAsync());
            Assert.DoesNotContain((await SendAsync(OfficerEmail, new GetNameProfileQuery(person)))!.Aliases, x => x.LastOrBusinessName == alias);
            Assert.False(await QueuedAsync());
            await SendAsync(AdminEmail, new ScanNameDuplicatesCommand(FullScan: true));
            Assert.False(await QueuedAsync());
            await SendAsync(OfficerEmail, new GetLocationOrganizationsQuery(place));

            var about = rows.Select(x => x.Id).ToHashSet();
            async Task<List<AuditLogEntryDto>> AuditAsync(AuditLogSearchRequest request) =>
                (await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(request with { PageSize = 200 }))).Items.Where(i => about.Contains(i.Id)).ToList();
            var (from, to) = (DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
            var masked = await AuditAsync(new(FromUtc: from, ToUtc: to));
            Assert.NotEmpty(masked);
            Assert.All(masked, i => Assert.Equal((AuditLogQueryExecutor.SealedMessage, null, Guid.Empty), (i.Message, i.RecordNumber, i.AggregateId)));
            foreach (var request in new AuditLogSearchRequest[]
                     {
                         new(RecordType: RestrictableRecordTypes.Arrest), new(RecordNumber: number), new(RecordNumber: number, SubjectRecordType: RestrictableRecordTypes.Arrest),
                         new(ActionType: "Create"), new(CorrelationId: rows.Select(x => x.CorrelationId).FirstOrDefault(c => c is not null) ?? Guid.NewGuid()),
                         new(SearchText: "arrest", FromUtc: from, ToUtc: to), new(RecordNumber: personNumber), new(SortField: AuditLogSortFields.RecordType),
                     })
                Assert.Empty(await AuditAsync(request));

            // The reader's own: what they asked for reads as if there were no such record, and what they changed of it is not there.
            Assert.Null(await SendAsync(AdminEmail, new GetArrestByRecordNumberQuery(number)));
            async Task<List<AuditLogEntryDto>> TheirsAsync(AuditLogSearchRequest request) =>
                [.. (await SendAsync(AdminEmail, new GetJurisdictionAuditLogsQuery(request with { UserId = admin, FromUtc = from, ToUtc = to, PageSize = 200 }))).Items];
            foreach (var request in new AuditLogSearchRequest[] { new(), new(RecordType: RestrictableRecordTypes.Arrest), new(SortField: AuditLogSortFields.RecordType, Category: nameof(AuditKind.View)) })
            {
                var theirs = await TheirsAsync(request);
                Assert.DoesNotContain(theirs, i => i.Id == theirChange.Id);
                var opened = theirs.First(i => i.EventType == nameof(GetArrestByIdQuery) && i.AggregateId == arrest);
                Assert.Equal((RestrictableRecordTypes.Arrest, null, false), (opened.RecordType, opened.NavigationUrl, opened.RecordRestricted));
                Assert.Contains(theirs, i => i.EventType == nameof(GetArrestByRecordNumberQuery) && i.RecordNumber == number && !i.RecordRestricted);
            }
            Assert.Equal(nameof(GetArrestByRecordNumberQuery), Assert.Single(await TheirsAsync(new(RecordNumber: number, Category: nameof(AuditKind.View)))).EventType);

            // A search that found it behind an open report, and a name behind both: every record a search lists is asked about, for a reader from
            // whom the rows about names are withheld as well.
            await EnsureAccountAsync(CommandEmail, RoleNames.Command, enrolMfa: false);
            var search = AuditLogReadModel.CreateAccess(new AuditAccessEntry
            {
                Category = AuditCategories.Search, ActionType = nameof(AuditKind.Search), EventType = nameof(SearchAllQuery), Outcome = AuditOutcomes.Succeeded,
                Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = jurisdictionId, AgencyId = agencyId, Source = "Web", Message = "Searched.",
                Subjects = [AuditSubject.ById(AuditSubjects.Incident, openReport), AuditSubject.ById(AuditSubjects.Arrest, arrest), AuditSubject.ById(AuditSubjects.Name, person)],
            }, null);
            await ReadAsync(async db =>
            {
                db.AuditLogReadModels.Add(search);
                return await db.SaveChangesAsync();
            });
            foreach (var reader in new[] { AdminEmail, CommandEmail })
            {
                async Task<AuditLogEntryDto?> SearchRowAsync(string? type) => (await SendAsync(reader, new GetJurisdictionAuditLogsQuery(
                    new AuditLogSearchRequest(RecordType: type, FromUtc: from, ToUtc: to, PageSize: 200)))).Items.SingleOrDefault(i => i.Id == search.Id);
                Assert.Equal(AuditLogQueryExecutor.SealedMessage, (await SearchRowAsync(null))?.Message);
                Assert.Null(await SearchRowAsync(AuditSubjects.Incident));
            }
        }
        finally
        {
            await ReadAsync(db => db.Set<RestrictedRecord>().Where(r => r.RecordId == arrest).ExecuteDeleteAsync());
        }
    }

    /// <summary>
    /// The seal is written as the check after a restore writes it, with nobody signed in and no agency to ask for. The host then has no user
    /// or jurisdiction to give, and refuses instead of answering; the report's counts and its case's clock are redone all the same.
    /// </summary>
    [PostgresFact]
    public async Task ASealWrittenWithNobodySignedIn_TakesItsArrestAndCitationOutOfTheReportsCounts_AndTheCasesClock()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var report = await ApiRecords.CreateCompleteIncidentAsync(client);
        var review = await SendAsync(OfficerEmail, new SubmitIncidentForReviewCommand(report));
        await SendAsync(AdminEmail, new ApproveIncidentReportCommand(report, review));
        var arrest = await ApiRecords.CreateArrestAsync(client, incidentId: report);
        var citation = await ApiRecords.CreateCitationAsync(client, incidentRecordNumbers:
            [await ReadAsync(db => db.Incidents.IgnoreQueryFilters().Where(i => i.Id == report).Select(i => i.RecordNumber).SingleAsync())]);
        var openedCase = await SendAsync(AdminEmail, new OpenCaseCommand(report));
        var (_, jurisdictionId, agencyId) = await UserAsync(OfficerEmail);

        Task<(int Arrests, int Citations)> CountsAsync() => ReadAsync(async db =>
        {
            var row = await db.IncidentReadModels.IgnoreQueryFilters().SingleAsync(i => i.Id == report);
            return (row.ArrestCount, row.CitationCount);
        });
        Task<DateTime?> UnfiledAsync() => ReadAsync(db => db.CaseReadModels.IgnoreQueryFilters().Where(c => c.Id == openedCase).Select(c => c.UnfiledArrestAtUtc).SingleAsync());
        Assert.Equal((1, 1), await CountsAsync());
        Assert.NotNull(await UnfiledAsync());

        async Task MarkAsync(bool isSealed) => await ReadAsync(async db =>
        {
            foreach (var (id, type) in new[] { (arrest, RestrictableRecordTypes.Arrest), (citation, RestrictableRecordTypes.Citation) })
            {
                if (isSealed)
                    db.Set<RestrictedRecord>().Add(new RestrictedRecord(id, jurisdictionId, agencyId, type, RecordRestrictions.Sealed, DateTime.UtcNow));
                else
                    db.Set<RestrictedRecord>().Remove(await db.Set<RestrictedRecord>().SingleAsync(r => r.RecordId == id));
            }
            return await db.SaveChangesAsync();
        });

        await MarkAsync(isSealed: true);
        Assert.Equal((0, 0), await CountsAsync());
        Assert.Null(await UnfiledAsync());

        await MarkAsync(isSealed: false);
        Assert.Equal((1, 1), await CountsAsync());
        Assert.NotNull(await UnfiledAsync());
    }

    private const string RecordsClerkEmail = "sweep.records@query-sweep.example";

    /// <summary>
    /// Records' check of approved reports (post-MVP item 14): both lists with each filter, the officer's own list, a
    /// report's own read and the marks on the NIBRS queue, with the agency's check on. The lists are an anti-join over
    /// the checks, the supplements and the amendments, which must translate on PostgreSQL whatever the seed holds.
    /// </summary>
    [PostgresFact]
    public async Task TheRecordsCheckLists_TheOfficersList_AReportsRead_AndTheQueueMarks_Run_WithTheCheckOn()
    {
        await EnsureAccountAsync(RecordsClerkEmail, RoleNames.Records, enrolMfa: true);
        var clerk = await UserAsync(RecordsClerkEmail);
        // On from a day before any seeded report was approved, written as the stored row is: the command would refuse a past day.
        await InApiScopeAsync(AdminEmail, async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            await db.AgencyConfigurations.IgnoreQueryFilters()
                .Where(c => c.AgencyId == clerk.AgencyId && c.Key == ConfigurationKeys.RecordsReviewFrom).ExecuteDeleteAsync();
            db.AgencyConfigurations.Add(new AgencyConfiguration(clerk.JurisdictionId, clerk.AgencyId, ConfigurationKeys.RecordsReviewFrom, "2020-01-01"));
            await db.SaveChangesAsync();
            return true;
        });

        RecordsCheckListDto? toCheck = null;
        foreach (var list in RecordsCheckLists.All)
        {
            foreach (var (unit, officer, days) in new (Guid?, Guid?, int?)[]
                     { (null, null, null), (Guid.NewGuid(), null, null), (null, clerk.Id, null), (null, null, 3), (Guid.NewGuid(), clerk.Id, 3) })
            {
                var page = await SendAsync(RecordsClerkEmail, new GetReportsForRecordsCheckQuery(list, unit, officer, days, PageSize: 5));
                Assert.True(page.On);
                if (list == RecordsCheckLists.ToCheck && unit is null && officer is null && days is null)
                    toCheck = page;
            }
        }
        Assert.True((await SendAsync(RecordsClerkEmail, new GetReportsSentBackByRecordsToMeQuery())).On);
        Assert.True((await SendAsync(DemoEmail, new GetReportsSentBackByRecordsToMeQuery())).On);

        // One report through the steps, where the seed holds an approved one: read, sent back (so both lists and the
        // marks have a row to find) and taken back by checking it.
        if (toCheck!.Items.FirstOrDefault(i => i.CannotCheckReason is null) is { } report)
        {
            var read = await SendAsync(RecordsClerkEmail, new GetIncidentRecordsCheckQuery(report.IncidentId));
            Assert.Equal(RecordsCheckStates.Due, read.State);
            await SendAsync(RecordsClerkEmail, new SendIncidentBackFromRecordsCommand(report.IncidentId, read.BasisUtc!.Value, "The victim's date of birth is missing.", read.Last?.Id));
            var waiting = await SendAsync(RecordsClerkEmail, new GetReportsForRecordsCheckQuery(RecordsCheckLists.WithOfficer, PageSize: 100));
            Assert.Contains(waiting.Items, i => i.IncidentId == report.IncidentId);
            Assert.Equal(toCheck.ToCheckCount - 1, waiting.ToCheckCount);
            var marks = await InApiScopeAsync(RecordsClerkEmail, services => RecordsCheckMarks.ForAsync(
                services.GetRequiredService<AppDbContext>(), clerk.AgencyId, [report.IncidentId], TimeProvider.System, CancellationToken.None));
            Assert.Equal(RecordsCheckStates.WithOfficer, marks[report.IncidentId].State);
            var sentBack = await SendAsync(RecordsClerkEmail, new GetIncidentRecordsCheckQuery(report.IncidentId));
            await SendAsync(RecordsClerkEmail, new CheckIncidentForRecordsCommand(report.IncidentId, sentBack.BasisUtc!.Value, sentBack.Last!.Id));
            Assert.Equal(RecordsCheckStates.Checked, (await SendAsync(RecordsClerkEmail, new GetIncidentRecordsCheckQuery(report.IncidentId))).State);
        }

        // The NIBRS work queue with the marks of its incident reports (decision 8). The records clerk holds nibrs.report.
        await SendAsync(RecordsClerkEmail, new GetNibrsWorkQueueQuery());
    }

    [PostgresFact]
    public async Task WhereARecordStandsOnTheRecordsSchedule_IsAnswered_ForReportsArrestsAndCitations()
    {
        await EnsureAccountAsync(RecordsClerkEmail, RoleNames.Records, enrolMfa: true);
        var clerk = await UserAsync(RecordsClerkEmail);
        string[] keys =
        [
            ConfigurationKeys.AgencyState, ConfigurationKeys.RecordsRetentionRulesIncidents, ConfigurationKeys.RecordsRetentionRulesArrests,
            ConfigurationKeys.RecordsRetentionRulesCitations,
        ];
        Task StoreAsync(IReadOnlyDictionary<string, string> values) => InApiScopeAsync(AdminEmail, async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            await db.AgencyConfigurations.IgnoreQueryFilters().Where(c => c.AgencyId == clerk.AgencyId && keys.Contains(c.Key)).ExecuteDeleteAsync();
            db.AgencyConfigurations.AddRange(values.Select(v => new AgencyConfiguration(clerk.JurisdictionId, clerk.AgencyId, v.Key, v.Value)));
            await db.SaveChangesAsync();
            return true;
        });

        var (before, records) = await InApiScopeAsync(AdminEmail, async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var stored = await db.AgencyConfigurations.Where(c => keys.Contains(c.Key)).ToDictionaryAsync(c => c.Key, c => c.Value);
            // Reports with the most beside them (a filing with the prosecutor, an arrest, a citation), closed ones, and arrests and citations of their own.
            var incidents = await db.CaseFilings.Select(f => f.IncidentId).Distinct().Take(3)
                .Concat(db.IncidentArrestLinks.Select(l => l.IncidentId).Distinct().Take(3))
                .Concat(db.IncidentCitationLinks.Select(l => l.IncidentId).Distinct().Take(3))
                .Concat(db.Incidents.Where(i => i.Status == RecordStatus.Closed).Select(i => i.Id).Take(5)).Distinct().ToListAsync();
            var arrests = await db.Arrests.Select(a => a.Id).Take(5).ToListAsync();
            var citations = await db.Citations.Select(c => c.Id).Take(5).ToListAsync();
            return (stored, incidents.Select(id => (InvolvementOwnerTypes.Incident, id))
                .Concat(arrests.Select(id => (InvolvementOwnerTypes.Arrest, id)))
                .Concat(citations.Select(id => (InvolvementOwnerTypes.Citation, id))).ToList());
        });
        Assert.All((string[])[InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation],
            type => Assert.Contains(records, r => r.Item1 == type));

        // A schedule that lets records go, in a state that has none of its own, so that every answer is worked out.
        const string Rules = "A=30y|X-1,B=20y|X-1,C=10y|X-1,D=8y|X-1,E=5y|X-1,N=3y|X-1";
        await StoreAsync(new Dictionary<string, string>
        {
            [ConfigurationKeys.AgencyState] = "OK", [ConfigurationKeys.RecordsRetentionRulesIncidents] = Rules,
            [ConfigurationKeys.RecordsRetentionRulesArrests] = Rules, [ConfigurationKeys.RecordsRetentionRulesCitations] = Rules,
        });
        try
        {
            // A report closed a month ago with nothing beside it: its period is under way.
            using var writer = await SignedInAsync(OfficerEmail);
            var closed = (await ReadOkAsync(await writer.PostAsync("/api/v1/incidents", new { description = "Records schedule sweep" }),
                "incident for the records schedule", HttpStatusCode.Created)).GetProperty("id").GetGuid();
            await InApiScopeAsync(AdminEmail, async services =>
            {
                var monthAgo = DateTime.UtcNow.AddDays(-30);
                return await services.GetRequiredService<AppDbContext>().Incidents.Where(i => i.Id == closed).ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.Status, RecordStatus.Closed).SetProperty(i => i.ClosedAtUtc, monthAgo)
                    .SetProperty(i => EF.Property<DateTime?>(i, "ModifiedAt"), monthAgo));
            });
            var underWay = await SendAsync(RecordsClerkEmail, new GetRecordRetentionStatusQuery(InvolvementOwnerTypes.Incident, closed));
            Assert.Equal(("NotYet", "N", "X-1"), (underWay!.Standing, underWay.Band, underWay.ScheduleItem));

            // The seeded ones run every query there is, whatever keeps them: a case, a prosecution or evidence.
            var answers = 0;
            foreach (var email in new[] { RecordsClerkEmail, AdminEmail })
                foreach (var (type, id) in records)
                    answers += await SendAsync(email, new GetRecordRetentionStatusQuery(type, id)) is null ? 0 : 1;
            Assert.True(answers > records.Count, $"{answers} answers about {records.Count} records.");
        }
        finally
        {
            await StoreAsync(before);
        }
    }

    [PostgresFact]
    public async Task ThePropertyIndex_ReviewQueues_NameQueues_AndUnpagedLists_Run()
    {
        var demo = await UserAsync(DemoEmail);
        var runs = 0;

        // The seed has no property yet; the queries still have to translate.
        foreach (var sort in ConstantsOf(typeof(PropertyListSortFields)))
        {
            foreach (var descending in BothWays)
            {
                foreach (var identifiable in BothWays)
                {
                    await SendAsync(DemoEmail, new GetPropertyItemsPageQuery(SortField: sort, SortDescending: descending, IdentifiableOnly: identifiable));
                    runs++;
                }
            }
        }
        await SendAsync(DemoEmail, new GetPropertyItemsPageQuery("13", "Z", "Apple", "iPhone", "phone"));
        await SendAsync(DemoEmail, new SearchPropertyBySerialQuery("ABC1234"));
        // The citations left for a person to link to a vehicle (1.9 PR 7): links joined to the citations the caller may write.
        foreach (var state in Modules.Records.Domain.Entities.CitationVehicleLinkStates.ToLink.Prepend(null))
            await SendAsync(DemoEmail, new Modules.Records.Application.Vehicles.Queries.GetCitationVehiclesToLinkQuery(state));

        await SendAsync(DemoEmail, new GetReportsAwaitingReviewQuery());
        await SendAsync(DemoEmail, new GetReportsReturnedToMeQuery());
        // The deciders' queue of requests to reopen a closed report (1.1 PR 8): a filter over the incident's owned rows.
        await SendAsync(DemoEmail, new GetReopenRequestsAwaitingDecisionQuery());

        // The NIBRS work queue (roadmap 1.2): its status filter, the per-source read filter and the newest-change order
        // translate on an empty table too. The demo administrator holds nibrs.report.
        foreach (var status in new NibrsReportStatus?[] { null, NibrsReportStatus.ChangedSinceAcceptance, NibrsReportStatus.DeletionNeeded })
        {
            await SendAsync(AdminEmail, new GetNibrsWorkQueueQuery(status));
            runs++;
        }

        // The locations to review (roadmap 1.12 PR 7b): each reason alone and all at once, over the seeded reports, beats, streets and notes.
        foreach (var reason in LocationReviewReasons.All.Prepend(null))
        {
            var queue = await SendAsync(AdminEmail, new GetLocationReviewQueueQuery(reason is null ? null : [reason], PageSize: 10));
            Assert.All(queue.Items, i => Assert.True(reason is null ? i.Reasons.Count > 0 : i.Reasons.Contains(reason)));
            runs++;
        }

        // The work queue's submission kinds (roadmap 1.15 PR 6b): the items awaiting an answer joined to their submissions, and
        // the rejected ones read across submissions, the latest at the state found and the unchanged ones built live (the
        // demo's first submission rejected its open-container citation). Then the last submission on the views of the records
        // that submission carried.
        foreach (var kind in Enum.GetValues<NibrsSubmittedQueueKind>())
        {
            await SendAsync(AdminEmail, new GetNibrsSubmittedQueueQuery(kind));
            runs++;
        }
        var carried = await InApiScopeAsync(AdminEmail, async services =>
            await services.GetRequiredService<AppDbContext>().NibrsSubmissions.IgnoreQueryFilters().AsNoTracking()
                .SelectMany(s => s.Items).Where(i => i.SourceId != null).Select(i => new { i.SourceKind, i.SourceId }).ToListAsync());
        // The demo's seed ran on PostgreSQL: its submission carried the narcotics incident and the citation.
        Assert.Equal([NibrsReportSourceKind.Incident, NibrsReportSourceKind.Citation], carried.Select(c => c.SourceKind!.Value).Order());
        foreach (var record in carried)
        {
            if (record.SourceKind == NibrsReportSourceKind.Incident)
                await SendAsync(AdminEmail, new GetIncidentNibrsQuery(record.SourceId!.Value));
            else if (record.SourceKind == NibrsReportSourceKind.Citation)
                await SendAsync(AdminEmail, new GetCitationNibrsQuery(record.SourceId!.Value));
            else
                await SendAsync(AdminEmail, new GetArrestNibrsQuery(record.SourceId!.Value));
            runs++;
        }

        // A month's due counts (roadmap 1.15 PR 4): the incidents' coalesced date range, the report rows not held by the
        // state and the items awaiting an outcome (owned rows read across submissions), filtered as the queue is. The
        // demo's first NIBRS month is set by its seed (1.15 PR 6b); set again here, so every count runs over a year.
        var month = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-1);
        await SendAsync(AdminEmail, new GetNibrsDueCountsQuery(month.Year, month.Month));
        await SendAsync(AdminEmail, new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsSubmissionStartMonth,
            NibrsSettings.StartMonth(new DateOnly(month.Year - 1, 1, 1))));
        await SendAsync(AdminEmail, new GetNibrsDueCountsQuery(month.Year, month.Month));
        runs += 2;

        // A month's submissions and their items (roadmap 1.15 PR 4b): the newest-first list, one submission's page with the
        // items it shows and holds, and its items under each filter, the reader's restrictions and read scope over the owned
        // rows' nullable source and the listed reasons' text match. The submission is written prepared, held items only, so
        // the host's worker has nothing to build; it is discarded after.
        var admin = await UserAsync(AdminEmail);
        var submissionId = await InApiScopeAsync(AdminEmail, async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var sequence = await db.NibrsSubmissions.IgnoreQueryFilters().CountAsync(s => s.AgencyId == admin.AgencyId) + 1;
            var submission = new Modules.Records.Domain.Factories.NibrsSubmissionFactory().Prepare(
                admin.JurisdictionId, admin.AgencyId, month.Year, month.Month, sequence, Modules.Records.Domain.Common.Nibrs.Submission.NibrsSubmissionFormat.TexasDpsFlatFile,
                "TX0000000", reportsCargoTheft: false, zeroReportRequested: false, DateOnly.FromDateTime(DateTime.UtcNow), admin.Id);
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), SourceRecordNumber = 1,
                HoldReasons = [NibrsHoldReasons.RejectedUnchanged], ContributingRecords = [new NibrsContributingRecord(NibrsReportSourceKind.Arrest, Guid.NewGuid())],
            });
            submission.MarkPrepared(null, DateTime.UtcNow);
            db.NibrsSubmissions.Add(submission);
            await db.SaveChangesAsync();
            return submission.Id;
        });
        await SendAsync(AdminEmail, new GetNibrsSubmissionsQuery());
        await SendAsync(AdminEmail, new GetNibrsSubmissionQuery(submissionId));
        runs += 2;
        foreach (var filter in new NibrsSubmissionItemFilter?[] { null, NibrsSubmissionItemFilter.Written, NibrsSubmissionItemFilter.Held, NibrsSubmissionItemFilter.Listed })
        {
            await SendAsync(AdminEmail, new GetNibrsSubmissionItemsQuery(submissionId, filter));
            runs++;
        }
        await SendAsync(AdminEmail, new GetNibrsSubmissionItemsQuery(submissionId, Outcome: NibrsSubmissionOutcome.Rejected));
        // Another role that holds nibrs.report, signed in as a user who restricted nothing.
        await EnsureAccountAsync(OfficerEmail, RoleNames.Supervisor, enrolMfa: true);
        await SendAsync(OfficerEmail, new GetNibrsSubmissionItemsQuery(submissionId));
        runs += 2;
        // The response lines matched to no item (1.15 PR 6a), under nibrs.submit: the count over the join to their responses (this
        // submission has none, so the page itself is not read; its order runs on PostgreSQL in PostgresNibrsSubmissionTests).
        await EnsureAccountAsync(ClerkEmail, RoleNames.Records, enrolMfa: true);
        await SendAsync(ClerkEmail, new GetNibrsSubmissionResultsQuery(submissionId));
        runs++;
        await InApiScopeAsync(AdminEmail, async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            (await db.NibrsSubmissions.IgnoreQueryFilters().SingleAsync(s => s.Id == submissionId)).Discard(admin.Id, confirmedNotUploaded: false, DateTime.UtcNow);
            return await db.SaveChangesAsync();
        });

        foreach (var status in ConstantsOf(typeof(NameDuplicateStatuses)))
        {
            await SendAsync(DemoEmail, new GetNameDuplicateCandidatesQuery(status));
            runs++;
        }
        foreach (var search in new[] { null, "bob", "Robert" })
        {
            foreach (var inactive in BothWays)
            {
                await SendAsync(AdminEmail, new GetNicknamesQuery(search, inactive));
                runs++;
            }
        }

        Assert.NotEmpty(await SendAsync(DemoEmail, new GetIncidentsByJurisdictionQuery(demo.JurisdictionId)));
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetArrestsByJurisdictionQuery()));
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetCitationsByJurisdictionQuery()));
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetNamesByJurisdictionQuery()));
        Assert.NotEmpty(await SendAsync(DemoEmail, new GetLocationsByJurisdictionQuery()));
        await SendAsync(DemoEmail, new GetDeletedIncidentsQuery(demo.JurisdictionId));
        runs += 10;

        // The Relationships page of each record type, on the first seeded record of each (see the run-demo skill).
        foreach (var type in ConstantsOf(typeof(RecordRelationshipRecordTypes)))
        {
            var first = type == RecordRelationshipRecordTypes.Location ? 20000 : 10000;
            Assert.NotNull(await SendAsync(DemoEmail, new GetRecordRelationshipsQuery(type, first)));
            runs++;
        }

        output.WriteLine($"Property, review, name-index and unpaged lists: {runs} queries.");
    }

    /// <summary>The hazard notes of a place (roadmap 1.12 PR 7a): the demo's own, one reviewed, one removed, and one that another agency shares.</summary>
    [PostgresFact]
    public async Task TheHazardNotesOfAPlace_AreReadReviewedAndRemoved_WithThoseAnotherAgencyShares()
    {
        var yard = await ReadAsync(db => db.PremiseNotes.IgnoreQueryFilters().Where(n => n.CategoryCode == "AccessCode")
            .Select(n => new { n.LocationId, n.JurisdictionId, n.AgencyId }).SingleAsync());
        var neighbor = Guid.NewGuid();
        await InApiScopeAsync(AdminEmail, async services =>
        {
            await using var db = services.GetRequiredService<AppDbContext>();
            db.AgencyConfigurations.Add(new AgencyConfiguration(yard.JurisdictionId, neighbor, ConfigurationKeys.PremiseNotesSharedInJurisdiction, "On"));
            db.PremiseNotes.Add(new PremiseNote(yard.JurisdictionId, neighbor, yard.LocationId, "Dog", "Guard dog at night", PremiseNoteSources.Report,
                new SourceReport(InvolvementOwnerTypes.Incident, Guid.NewGuid()), DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(6), Guid.NewGuid()));
            return await db.SaveChangesAsync();
        });

        var read = (await SendAsync(DemoEmail, new GetPremiseNotesQuery(yard.LocationId)))!;
        var due = Assert.Single(read.Notes);
        Assert.Equal(PremiseNoteStates.DueForReview, due.State);
        // Which brings the place to the review queue, before every location with none.
        var toReview = (await SendAsync(AdminEmail, new GetLocationReviewQueueQuery())).Items[0];
        Assert.Equal((yard.LocationId, LocationReviewReasons.NoteDue), (toReview.Location.Id, toReview.Reasons[0]));
        Assert.Equal("Guard dog at night", Assert.Single(read.Shared).Remarks);

        await SendAsync(AdminEmail, new ChangePremiseNoteCommand(yard.LocationId, due.Id, due.CategoryCode, due.Remarks, due.Version));
        var reviewed = Assert.Single((await SendAsync(AdminEmail, new GetPremiseNotesQuery(yard.LocationId)))!.Notes);
        Assert.Equal(PremiseNoteStates.Current, reviewed.State);
        await SendAsync(AdminEmail, new RemovePremiseNoteCommand(yard.LocationId, due.Id, "The gate was taken out", reviewed.Version));
        Assert.Empty((await SendAsync(DemoEmail, new GetPremiseNotesQuery(yard.LocationId)))!.Notes);
        Assert.Equal(PremiseNoteStates.Removed, Assert.Single((await SendAsync(AdminEmail, new GetPremiseNotesQuery(yard.LocationId, IncludePast: true)))!.Notes).State);

        // One learned from an arrest or a citation asks which incidents it is linked to, and of a citation which of them the reader can open.
        var (arrest, citation) = await ReadAsync(async db => (
            await db.IncidentArrestLinks.IgnoreQueryFilters().Where(l => !l.IsDeleted && db.Arrests.Any(a => a.Id == l.ArrestId && a.AgencyId == yard.AgencyId))
                .OrderBy(l => l.ArrestId).Select(l => l.ArrestId).FirstAsync(),
            await db.IncidentCitationLinks.IgnoreQueryFilters().Where(l => !l.IsDeleted && db.Citations.Any(c => c.Id == l.CitationId && c.AgencyId == yard.AgencyId))
                .OrderBy(l => l.CitationId).Select(l => l.CitationId).FirstAsync()));
        await SendAsync(AdminEmail, new WritePremiseNoteCommand(
            yard.LocationId, "Dog", "Dog in the office", PremiseNoteSources.Report, InvolvementOwnerTypes.Arrest, arrest));
        await SendAsync(AdminEmail, new WritePremiseNoteCommand(
            yard.LocationId, "Other", "Forklifts at the gate", PremiseNoteSources.Report, InvolvementOwnerTypes.Citation, citation));
        Assert.Equal([arrest, citation], (await SendAsync(AdminEmail, new GetPremiseNotesQuery(yard.LocationId)))!.Notes.Select(n => n.SourceOwnerId!.Value));
    }

    /// <summary>An evidence technician in the demo agency (roadmap 1.11): accepts and checks out the item the evidence sweep takes in.</summary>
    private const string TechEmail = "sweep.tech@query-sweep.example";

    /// <summary>
    /// Evidence items (roadmap 1.11 PR 3b): an item taken in on a draft of the test's own, accepted and checked out to a laboratory
    /// through the API, then the list with every sort both ways and each filter, the tag search, "my evidence", the item and its
    /// chain. The demo agency's evidence module is on since its screens (<see cref="DemoModules"/>), but a configuration may switch
    /// it off, so it is switched on for this test and back after it; the item stays, as evidence is never deleted.
    /// </summary>
    [PostgresFact]
    public async Task TheEvidenceQueries_RunEverySortBothWays_AndEachFilter_OnAnItemTakenInAndCheckedOut()
    {
        var module = (await SendAsync(AdminEmail, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Evidence);
        if (!module.IsSwitchedOn)
            await SendAsync(AdminEmail, new SetAgencyModuleCommand(ModuleCatalog.Evidence, true, module.Version, ConfirmRestrictedAccess: true));
        try
        {
            await SendAsync(AdminEmail, new Modules.Records.Application.Evidence.Locations.SeedEvidenceDefaultsCommand());
            using var writer = await SignedInAsync(OfficerEmail);
            var key = await EnsureAccountAsync(TechEmail, RoleNames.EvidenceTechnician, enrolMfa: true);
            using var tech = host.NewClient();
            Assert.Equal(HttpStatusCode.OK, (await tech.SignInAsync(new TestAccount(Guid.Empty, TechEmail, TechEmail, key), ApiTestHost.Password)).StatusCode);
            var locations = Elements(await GetOkAsync(tech, "/api/v1/evidence-locations"))
                .ToDictionary(l => l.GetProperty("code").GetString()!, l => l.GetProperty("id").GetGuid());

            var incident = (await ReadOkAsync(await writer.PostAsync("/api/v1/incidents", new { description = "Evidence sweep" }),
                "incident for evidence", HttpStatusCode.Created)).GetProperty("id").GetGuid();
            var property = (await ReadOkAsync(await writer.PostAsync("/api/v1/property", new
            {
                details = new { propertyDescriptionCode = "07", isIdentifiable = true, serialNumberState = "None", description = "Evidence sweep laptop" },
            }), "property for evidence", HttpStatusCode.Created)).GetProperty("id").GetGuid();
            var seized = (await SendAsync(OfficerEmail, new GetPicklistItemsQuery(PicklistTypes.PropertyInvolvementRole))).First(r => r.Value == NibrsCodes.LossSeized).Id;
            var entry = (await ReadOkAsync(await writer.PostAsync($"/api/v1/incidents/{incident}/property", new { propertyItemId = property, roleId = seized }),
                "property on the incident", HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();
            var taken = await ReadOkAsync(await writer.PostAsync("/api/v1/evidence", new
            {
                ownerId = incident, entryId = entry, custodyReason = "Evidence", categoryCode = "GeneralEvidence",
                values = new { quantity = 1, packagingCode = "PaperBag" }, dropOffLocationId = locations["MAIN-DROP"],
            }), "POST /api/v1/evidence", HttpStatusCode.Created);
            var id = taken.GetProperty("id").GetGuid();
            var tag = taken.GetProperty("tagNumber").GetString()!;
            await ReadOkAsync(await tech.PostAsync("/api/v1/evidence/custody-events",
                new { kind = "Accepted", itemIds = new[] { id }, locationId = locations["MAIN-GEN"], sealIntact = true }), "Accepted");
            await SweepDispositionsAsync(tech, writer, id);
            await SweepReturnAsync(tech, writer, id, entry);
            await ReadOkAsync(await tech.PostAsync("/api/v1/evidence/custody-events", new
            {
                kind = "CheckedOut", tags = new[] { tag }, party = new { partyCode = "CrimeLaboratory", personName = "Analyst Sweep" },
                purposeCode = "LaboratoryAnalysis", dueOn = new DateOnly(2099, 1, 15), externalReference = "LAB-SWEEP",
            }), "CheckedOut");

            var runs = 0;
            foreach (var sort in ConstantsOf(typeof(EvidenceListSortFields)))
            {
                foreach (var descending in BothWays)
                {
                    var items = PageItems(await GetOkAsync(tech, $"/api/v1/evidence?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}"));
                    Assert.Contains(items, i => i.GetProperty("id").GetGuid() == id);
                    runs++;
                }
            }
            foreach (var (filter, listed) in new[]
                     {
                         ("status=CheckedOut", true), ("status=InStorage", false), ($"locationId={locations["MAIN"]}", false),
                         ("custodyReason=Evidence", true), ("retentionClass=General", true), ("heldByMe=true", false), ("overdue=true", false), ("onHold=true", true), ("eligible=true", false),
                         ($"ownerType=Incident&ownerId={incident}", true),
                     })
            {
                var items = PageItems(await GetOkAsync(tech, $"/api/v1/evidence?{filter}&pageSize={ListPaging.MaxPageSize}"));
                Assert.Equal(listed, items.Any(i => i.GetProperty("id").GetGuid() == id));
                runs++;
            }
            // What may be looked at for release or disposal (PR 4b): not this one, checked out and on hold.
            Assert.DoesNotContain(PageItems(await GetOkAsync(tech, $"/api/v1/evidence/eligible?pageSize={ListPaging.MaxPageSize}")),
                i => i.GetProperty("item").GetProperty("id").GetGuid() == id);
            Assert.Equal(id, (await GetOkAsync(tech, $"/api/v1/evidence/by-tag/{tag.ToLowerInvariant()}")).GetProperty("id").GetGuid());
            await GetOkAsync(tech, "/api/v1/evidence/mine");
            await GetOkAsync(writer, "/api/v1/evidence/mine");
            Assert.Equal("CheckedOut", (await GetOkAsync(tech, $"/api/v1/evidence/{id}")).GetProperty("status").GetString());
            // Taken in, accepted, kept until a day (SweepDispositionsAsync) and checked out.
            Assert.Equal(4, (await GetOkAsync(tech, $"/api/v1/evidence/{id}/chain")).GetProperty("events").GetArrayLength());
            // The chain for court (PR 7b-1), whose check reads the accounts database as well.
            await PrintedAsync(tech, $"/api/v1/evidence/{id}/print", new { recipient = "Sweep County District Attorney" });
            // The recordings the report names (PR 8): one withdrawn and one in force, both read.
            foreach (var recording in new[] { "SWEEP-1", "SWEEP-2" })
                await ReadOkAsync(await writer.PostAsync($"/api/v1/incidents/{incident}/digital-evidence",
                        new { systemCode = "BodyWornCamera", externalId = recording, categoryCode = "Search", capturedAt = "2026-11-20T03:15:00Z" }),
                    "POST digital-evidence", HttpStatusCode.Created);
            var named = (await GetOkAsync(writer, $"/api/v1/incidents/{incident}/digital-evidence")).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
            Assert.Equal(HttpStatusCode.NoContent,
                (await writer.PostAsync($"/api/v1/incidents/{incident}/digital-evidence/{named[0]}/withdraw", new { reason = "Swept." })).StatusCode);
            Assert.Equal(named[1], Assert.Single((await GetOkAsync(tech, $"/api/v1/incidents/{incident}/digital-evidence")).EnumerateArray()).GetProperty("id").GetGuid());
            Assert.Equal(2, (await GetOkAsync(tech, $"/api/v1/incidents/{incident}/digital-evidence?includeWithdrawn=true")).GetArrayLength());
            // What holds it (PR 4a): its report is open; and a hold placed on the item, and one on the report, each lifted.
            using (var commander = await SignedInAsync(DemoEmail))
            {
                foreach (var (holds, body) in new (string, object)[]
                         {
                             ($"/api/v1/evidence/{id}/holds", new { reason = "Prosecutor", note = "Swept." }),
                             ("/api/v1/evidence-holds", new { ownerType = "Incident", ownerId = incident, reason = "LegalHold" }),
                         })
                {
                    var hold = (await ReadOkAsync(await commander.PostAsync(holds, body), $"POST {holds}", HttpStatusCode.Created)).GetProperty("id").GetGuid();
                    Assert.Equal(2, (await GetOkAsync(commander, $"/api/v1/evidence/{id}/holds")).GetProperty("holds").GetArrayLength());
                    Assert.Equal(HttpStatusCode.NoContent, (await commander.PostAsync($"/api/v1/evidence-holds/{hold}/lift", new { reason = "Swept." })).StatusCode);
                }
                Assert.Equal(3, (await GetOkAsync(commander, $"/api/v1/evidence/{id}/holds?includeLifted=true")).GetProperty("holds").GetArrayLength());
                Assert.False((await GetOkAsync(commander, $"/api/v1/evidence-holds?ownerType=Incident&ownerId={incident}&includeLifted=true")).GetProperty("prosecutionPending").GetBoolean());
                // The list as a file, and the tag on the incident's own report (PR 7b-2).
                await PrintedAsync(commander, "/api/v1/evidence/export", new { ownerType = "Incident", ownerId = incident, sort = "due" }, "text/csv");
                await PrintedAsync(commander, $"/api/v1/incidents/{incident}/report");
            }
            output.WriteLine($"Evidence: {runs + 21} requests.");
            await SweepCountsAsync(tech, locations["MAIN"], locations["MAIN-GEN"], tag);
        }
        finally
        {
            var now = (await SendAsync(AdminEmail, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Evidence);
            if (now.IsSwitchedOn != module.IsSwitchedOn)
                await SendAsync(AdminEmail, new SetAgencyModuleCommand(ModuleCatalog.Evidence, module.IsSwitchedOn, now.Version, ConfirmRestrictedAccess: true));
        }
    }

    /// <summary>A print or an export that answers a file.</summary>
    private static async Task PrintedAsync(ApiClient client, string path, object? body = null, string type = "application/pdf")
    {
        using var printed = await client.PostAsync(path, body);
        Assert.True(printed.StatusCode == HttpStatusCode.OK, $"POST {path} answered {(int)printed.StatusCode}: {await printed.Content.ReadAsStringAsync()}");
        Assert.Equal(type, printed.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// Requests to dispose of evidence (roadmap 1.11 PR 5a): the item asked to be kept, which is the kind every state offers, the list
    /// with every sort both ways and each filter, the request as the technician and as the item's case officer read it, then denied, so
    /// that the item is free again.
    /// </summary>
    private async Task SweepDispositionsAsync(ApiClient tech, ApiClient caseOfficer, Guid itemId)
    {
        const string dispositions = "/api/v1/evidence-dispositions";
        var request = (await ReadOkAsync(await tech.PostAsync(dispositions, new { kind = "Retain", terms = new { reason = "Swept." }, itemIds = new[] { itemId } }),
            $"POST {dispositions}", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var runs = 0;
        foreach (var sort in ConstantsOf(typeof(Modules.Records.Application.Evidence.Dispositions.EvidenceDispositionSortFields)))
        {
            foreach (var descending in BothWays)
            {
                Assert.Contains(PageItems(await GetOkAsync(tech, $"{dispositions}?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}")),
                    d => d.GetProperty("id").GetGuid() == request);
                runs++;
            }
        }
        foreach (var (filter, listed) in new[]
                 {
                     ("status=Requested", true), ("status=Approved", false), ("kind=Retain", true), ("kind=Destroy", false), ($"itemId={itemId}", true),
                     ("awaitingMySignOff=true", false), // nobody signs off an item that is kept
                 })
        {
            foreach (var client in new[] { tech, caseOfficer })
                Assert.Equal(listed, PageItems(await GetOkAsync(client, $"{dispositions}?{filter}&pageSize={ListPaging.MaxPageSize}")).Any(d => d.GetProperty("id").GetGuid() == request));
            runs += 2;
        }
        Assert.False(ItemOf(await GetOkAsync(tech, $"{dispositions}/{request}")).GetProperty("isCaseOfficer").GetBoolean());
        Assert.True(ItemOf(await GetOkAsync(caseOfficer, $"{dispositions}/{request}")).GetProperty("isCaseOfficer").GetBoolean());
        using var commander = await SignedInAsync(DemoEmail);
        var denied = await ReadOkAsync(await commander.PostAsync($"{dispositions}/{request}/decisions",
            new { termsVersion = 1, approve = false, itemIds = new[] { itemId }, note = "Swept." }), "decisions");
        Assert.Equal("Denied", denied.GetProperty("status").GetString());
        await PrintedAsync(tech, $"{dispositions}/{request}/print");
        // And one that is carried out, whose print reads the item's custody acts as well (PR 7b-2): kept until its day, so the item stays where it is.
        var kept = (await ReadOkAsync(await tech.PostAsync(dispositions, new { kind = "Retain", terms = new { reason = "Swept.", reviewOn = "2027-12-01" }, itemIds = new[] { itemId } }),
            "a request to keep it", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ReadOkAsync(await commander.PostAsync($"{dispositions}/{kept}/decisions", new { termsVersion = 1, approve = true, itemIds = new[] { itemId } }), "an approval");
        var completed = await ReadOkAsync(await tech.PostAsync($"{dispositions}/{kept}/carry-out", new { termsVersion = 1, itemIds = new[] { itemId } }), "carry-out");
        Assert.Equal("Completed", completed.GetProperty("status").GetString());
        await PrintedAsync(tech, $"{dispositions}/{kept}/print");
        output.WriteLine($"Evidence dispositions: {runs + 9} requests.");

        static JsonElement ItemOf(JsonElement request) => Assert.Single(request.GetProperty("items").EnumerateArray());
    }

    /// <summary>
    /// A return to the owner the report records (roadmap 1.11 PR 5b-2), read as two merges move its recipient to another name, as a relink
    /// corrects it and as a merge is undone; then cancelled, so that the item is free again.
    /// </summary>
    private async Task SweepReturnAsync(ApiClient tech, ApiClient writer, Guid itemId, Guid entry)
    {
        const string dispositions = "/api/v1/evidence-dispositions";
        var (first, second, third) = (await CreateNameAsync(writer, "Returnsweepa"), await CreateNameAsync(writer, "Returnsweepb"), await CreateNameAsync(writer, "Returnsweepc"));
        await SendAsync(OfficerEmail, new UpdatePropertyInvolvementCommand(entry, new ReportPropertyFactsInput { OwnerNameId = first }));
        var request = (await ReadOkAsync(await tech.PostAsync(dispositions, new { kind = "ReturnToOwner", terms = new { reason = "Swept." }, itemIds = new[] { itemId } }),
            "a return", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        async Task<Guid> RecipientAsync() => (await GetOkAsync(tech, $"{dispositions}/{request}")).GetProperty("terms").GetProperty("recipientNameId").GetGuid();
        Assert.Equal(first, await RecipientAsync());

        await SendAsync(DemoEmail, new MergeNamesCommand(second, first, [], "Swept."));
        var merge = await SendAsync(DemoEmail, new MergeNamesCommand(third, second, [], "Swept."));
        Assert.Equal(third, await RecipientAsync());
        Assert.Single(await SendAsync(DemoEmail, new GetNameLinksQuery(third)), l => l.RecordType == NameLinkRecordTypes.EvidenceRecipient);
        var numbers = await ReadAsync(db => db.Names.AsNoTracking().IgnoreQueryFilters().Where(n => n.MergedIntoNameId == null)
            .OrderByDescending(n => n.Id == third).Select(n => n.RecordNumber).Take(2).ToListAsync());
        Assert.Equal(1, (await SendAsync(DemoEmail, new GetNameMergePreviewQuery(numbers[0], numbers[1])))!.First.EvidenceReturns);
        await SendAsync(DemoEmail, new UnmergeNameCommand(merge.MergeId, "Swept."));
        Assert.Equal(second, await RecipientAsync());
        await SendAsync(DemoEmail, new RelinkNameRecordCommand(NameLinkRecordTypes.EvidenceRecipient, request, second, third, "Swept."));
        Assert.Equal(third, await RecipientAsync());
        Assert.Equal("Cancelled", (await ReadOkAsync(await tech.PostAsync($"{dispositions}/{request}/cancel", new { reason = "Swept." }), "cancel")).GetProperty("status").GetString());
        await PrintedAsync(tech, $"{dispositions}/{request}/print");
        output.WriteLine("Evidence returns: 14 requests.");
    }

    /// <summary>
    /// Counts (roadmap 1.11 PR 6): one of the property room opened, scanned and completed, read by each kind of outcome, and the
    /// list of them with every sort both ways and each filter. The sweep's item is out at the laboratory, so its tag is unexpected.
    /// </summary>
    private async Task SweepCountsAsync(ApiClient tech, Guid room, Guid shelf, string tag)
    {
        var count = (await ReadOkAsync(await tech.PostAsync("/api/v1/evidence-inventories", new { kind = "Inventory", locationId = room }),
            "POST /api/v1/evidence-inventories", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ReadOkAsync(await tech.PostAsync($"/api/v1/evidence-inventories/{count}/scans", new { locationId = shelf, tags = new[] { tag, "SWEEP-STRAY" } }), "scans");
        await GetOkAsync(tech, $"/api/v1/evidence-inventories/{count}?show=StillToFind");
        Assert.Equal(HttpStatusCode.NoContent, (await tech.PostAsync($"/api/v1/evidence-inventories/{count}/complete")).StatusCode);

        var runs = 0;
        foreach (var show in Enum.GetNames<Modules.Records.Application.Evidence.Inventories.EvidenceInventoryShow>())
        {
            var lines = PageItems((await GetOkAsync(tech, $"/api/v1/evidence-inventories/{count}?show={show}&pageSize={ListPaging.MaxPageSize}")).GetProperty("lines"));
            Assert.Equal(show is "Discrepancies" or "All", lines.Any(l => l.GetProperty("tagNumber").GetString() == tag));
            runs++;
        }
        foreach (var sort in ConstantsOf(typeof(Modules.Records.Application.Evidence.Inventories.EvidenceInventorySortFields)))
        {
            foreach (var descending in BothWays)
            {
                Assert.Contains(PageItems(await GetOkAsync(tech, $"/api/v1/evidence-inventories?sort={sort}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}")),
                    c => c.GetProperty("id").GetGuid() == count);
                runs++;
            }
        }
        foreach (var (filter, listed) in new[]
                 {
                     ("status=Completed", true), ("status=Open", false), ("kind=Inventory", true), ($"locationId={room}", true), ($"locationId={shelf}", false),
                 })
        {
            Assert.Equal(listed, PageItems(await GetOkAsync(tech, $"/api/v1/evidence-inventories?{filter}&pageSize={ListPaging.MaxPageSize}"))
                .Any(c => c.GetProperty("id").GetGuid() == count));
            runs++;
        }
        await PrintedAsync(tech, $"/api/v1/evidence-inventories/{count}/print");
        output.WriteLine($"Evidence counts: {runs + 5} requests.");
    }

    /// <summary>
    /// Warrants (roadmap 1.16, PR 4): the list with every sort both ways, each filter and each date window, the number
    /// search in a body in mixed case, every seeded warrant read by id and number with its name section and the warrants
    /// its arrest served, the name list's markers, and a warrant entered, corrected and given a history through the API.
    /// The demo agency has warrants switched on since their screens merged (PR 5); should the module be off for it (a
    /// configured <see cref="DemoModules.ConfigKey"/>), it is switched on for this test and back after it.
    /// </summary>
    [PostgresFact]
    public async Task TheWarrantQueries_RunEverySortBothWays_AndEachFilter_AndTheWrites_ThroughTheApi()
    {
        var module = (await SendAsync(AdminEmail, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Warrants);
        if (!module.IsSwitchedOn)
            await SendAsync(AdminEmail, new SetAgencyModuleCommand(ModuleCatalog.Warrants, true, module.Version, ConfirmRestrictedAccess: true));
        try
        {
            using var client = await SignedInAsync(DemoEmail);
            var runs = 0;
            var max = $"pageSize={ListPaging.MaxPageSize}";

            foreach (var sort in ConstantsOf(typeof(WarrantSortFields)))
            {
                foreach (var descending in BothWays)
                {
                    var items = PageItems(await GetOkAsync(client, $"/api/v1/warrants?sort={sort}&descending={Bool(descending)}&{max}"));
                    Assert.NotEmpty(items);
                    if (WarrantSortKeys.TryGetValue(sort, out var key))
                        AssertOrdered(items.Select(key), descending, $"warrants sorted by {sort}");
                    runs++;
                }
            }

            var filters = Enum.GetNames<WarrantStatus>().Select(v => $"status={v}")
                .Concat(Enum.GetNames<WarrantStateFileOwner>().Select(v => $"stateFileOwner={v}"))
                .Concat(["status=Active&status=Served", "pastStatedExpiry=true", "validationDueWithinDays=0", "validationDueWithinDays=365",
                    "checkPending=true", "stateClearPending=true", "needsAttention=true"]);
            foreach (var filter in filters)
            {
                await GetOkAsync(client, $"/api/v1/warrants?{filter}&{max}");
                runs++;
            }
            Assert.NotEmpty(PageItems(await GetOkAsync(client, $"/api/v1/warrants?needsAttention=true&{max}")));
            foreach (var (from, to) in new[] { ("receivedFrom", "receivedTo"), ("issuedFrom", "issuedTo") })
            {
                foreach (var (label, query, expectRows) in ApiDateWindows(from, to, dateOnly: true))
                {
                    AssertRows(PageItems(await GetOkAsync(client, $"/api/v1/warrants?{query}&{max}")).Count, expectRows, $"warrants {from} {label}");
                    runs++;
                }
            }

            // Each seeded warrant the demo supervisor may read (not the sealed one): found by its number in mixed case, read,
            // and its person's name section; the arrests that served them; the markers for all their people.
            var all = PageItems(await GetOkAsync(client, $"/api/v1/warrants?{max}"));
            foreach (var item in all)
            {
                var id = item.GetProperty("id").GetGuid();
                var found = PageItems(await ReadOkAsync(await client.PostAsync("/api/v1/warrants/search",
                    new { search = MixCase(item.GetProperty("warrantNumber").GetString()!) }), "POST /api/v1/warrants/search"));
                Assert.Contains(found, f => f.GetProperty("id").GetGuid() == id);
                var warrant = await GetOkAsync(client, $"/api/v1/warrants/{id}");
                Assert.Equal(id, (await GetOkAsync(client, $"/api/v1/warrants/by-number/{item.GetProperty("recordNumber").GetInt64()}")).GetProperty("id").GetGuid());
                Assert.Contains(Elements(await GetOkAsync(client, $"/api/v1/names/{item.GetProperty("subjectNameId").GetGuid()}/warrants")),
                    w => w.GetProperty("id").ValueKind != JsonValueKind.Null && w.GetProperty("id").GetGuid() == id);
                foreach (var service in warrant.GetProperty("history").GetProperty("services").EnumerateArray())
                    if (service.GetProperty("arrest").ValueKind == JsonValueKind.Object)
                        Assert.Contains(Elements(await GetOkAsync(client, $"/api/v1/arrests/{service.GetProperty("arrest").GetProperty("id").GetGuid()}/warrants")),
                            w => w.GetProperty("id").GetGuid() == id);
                runs += 4;
            }
            var people = all.Select(i => i.GetProperty("subjectNameId").GetGuid()).Distinct().ToArray();
            Assert.NotEmpty(Elements(await ReadOkAsync(await client.PostAsync("/api/v1/warrants/active-for-names", new { nameIds = people }),
                "POST /api/v1/warrants/active-for-names")));

            // The writes, as a supervisor who is not a demo account (no create quota).
            using var writer = await SignedInAsync(OfficerEmail);
            var options = await GetOkAsync(writer, "/api/v1/warrants/options");
            Guid Option(string list, string? value = null) => Elements(options.GetProperty(list))
                .First(o => value is null || o.GetProperty("value").GetString() == value).GetProperty("id").GetGuid();
            var today = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
            object Details(string judge) => new
            {
                typeId = Option("types", TexasWarrantTypes.CapiasProFine), warrantNumber = $"SWEEP-{Guid.NewGuid():N}"[..20],
                issuingCourtName = "Sample City Municipal Court", judgeName = judge, issuedOn = today.AddDays(-12), receivedOn = today.AddDays(-10),
                subjectNameId = people[0], subjectNameAsOnWarrant = "SWEEP, PAT", level = "Misdemeanor",
                charges = new[] { new { offenseText = "Failure to appear", counts = 1 } },
                bondKind = "Amount", bondAmount = 250.50m, bondTypeId = Option("bondTypes"),
                cautionIds = new[] { Option("cautions") }, extradition = "Full",
            };
            var created = await ReadOkAsync(await writer.PostAsync("/api/v1/warrants", new { details = Details("Hon. A") }), "POST /api/v1/warrants",
                HttpStatusCode.Created);
            var newId = created.GetProperty("id").GetGuid();
            var version = (await GetOkAsync(writer, $"/api/v1/warrants/{newId}")).GetProperty("version").GetGuid();
            Assert.Equal(HttpStatusCode.NoContent, (await writer.PostAsync($"/api/v1/warrants/{newId}/lock")).StatusCode);
            await ReadOkAsync(await writer.PutAsync($"/api/v1/warrants/{newId}", new { details = Details("Hon. B"), expectedVersion = version }),
                "PUT /api/v1/warrants/{id}");
            Assert.Equal(HttpStatusCode.NoContent, (await writer.DeleteAsync($"/api/v1/warrants/{newId}/lock")).StatusCode);
            var attempt = (await ReadOkAsync(await writer.PostAsync($"/api/v1/warrants/{newId}/attempts", new
            {
                attemptedAt = DateTimeOffset.UtcNow.AddMinutes(-30), resultId = Option("attemptResults"), byText = "Deputy Sweep",
            }), "POST attempts", HttpStatusCode.Created)).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.NoContent, (await writer.PostAsync($"/api/v1/warrants/{newId}/attempts/{attempt}/withdraw",
                new { reason = "Sweep" })).StatusCode);
            await ReadOkAsync(await writer.PostAsync($"/api/v1/warrants/{newId}/state-file",
                new { kind = "Entered", on = today, byText = "TCIC operator", number = "T1234" }), "POST state-file", HttpStatusCode.Created);
            var closing = await ReadOkAsync(await writer.PostAsync($"/api/v1/warrants/{newId}/status",
                new { kind = "Recalled", effectiveOn = today, learnedOn = today, learnedFrom = "Court" }), "POST status", HttpStatusCode.Created);
            Assert.True(closing.GetProperty("stateFileClearPending").GetBoolean());
            Assert.Contains(PageItems(await GetOkAsync(writer, $"/api/v1/warrants?stateClearPending=true&{max}")), w => w.GetProperty("id").GetGuid() == newId);
            Assert.Equal(HttpStatusCode.NoContent, (await writer.PostAsync($"/api/v1/warrants/{newId}/status/{closing.GetProperty("entryId").GetGuid()}/withdraw",
                new { reason = "Sweep" })).StatusCode);
            Assert.Equal("Active", (await GetOkAsync(writer, $"/api/v1/warrants/{newId}")).GetProperty("status").GetString());
            runs += 10;

            output.WriteLine($"Warrants: {runs} requests.");
        }
        finally
        {
            var now = (await SendAsync(AdminEmail, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.Warrants);
            if (now.IsSwitchedOn != module.IsSwitchedOn)
                await SendAsync(AdminEmail, new SetAgencyModuleCommand(ModuleCatalog.Warrants, module.IsSwitchedOn, now.Version, ConfirmRestrictedAccess: true));
        }
    }

    /// <summary>
    /// Field contacts (roadmap 1.17, PR 4b): the list with each filter and each date window, the deleted ones, the review queue,
    /// every seeded contact read by id and number, the contacts on each report they are linked to, a name's links and the
    /// merge preview's count. The module is switched on for this test, and back after it, where the demo agency has it off.
    /// </summary>
    [PostgresFact]
    public async Task TheFieldContactQueries_RunEachFilter_TheReviewQueue_AndTheSectionsOfReports()
    {
        var module = (await SendAsync(AdminEmail, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.FieldContacts);
        if (!module.IsSwitchedOn)
            await SendAsync(AdminEmail, new SetAgencyModuleCommand(ModuleCatalog.FieldContacts, true, module.Version, ConfirmRestrictedAccess: true));
        try
        {
            using var client = await SignedInAsync(DemoEmail);
            const string contacts = "/api/v1/field-contacts";
            var max = $"pageSize={ListPaging.MaxPageSize}";
            var all = PageItems(await GetOkAsync(client, $"{contacts}?{max}"));
            Assert.Equal(5, all.Count);
            AssertOrdered(all.Select(i => (IComparable?)i.GetProperty("contactedAt").GetDateTimeOffset().UtcDateTime), descending: true, "field contacts");

            foreach (var kind in Enum.GetNames<FieldContactKind>())
                AssertRows(PageItems(await GetOkAsync(client, $"{contacts}?kind={kind}&{max}")).Count, kind != nameof(FieldContactKind.Observation), $"contacts of kind {kind}");
            // The seeded stop holds its stop data, so no citation or arrest that says it came from one is missing any.
            Assert.Single(PageItems(await GetOkAsync(client, $"{contacts}?stopReason=MovingTrafficViolation&hasStopData=true&{max}")));
            Assert.Empty(PageItems(await GetOkAsync(client, $"{contacts}?hasStopData=false&{max}")));
            Assert.Empty(PageItems(await GetOkAsync(client, $"/api/v1/citations?stopDataMissing=true&{max}")));
            Assert.Empty(PageItems(await GetOkAsync(client, $"/api/v1/arrests?stopDataMissing=true&{max}")));
            Assert.Equal(5, PageItems(await GetOkAsync(client, $"{contacts}?status=Submitted&{max}")).Count);
            Assert.Empty(PageItems(await GetOkAsync(client, $"{contacts}?status=Draft&{max}")));
            Assert.Empty(PageItems(await GetOkAsync(client, $"{contacts}?deleted=true&{max}")));
            var waiting = Assert.Single(PageItems(await GetOkAsync(client, $"{contacts}?awaitingReview=true&{max}"))).GetProperty("id").GetGuid();
            Assert.Equal(waiting, Assert.Single(PageItems(await GetOkAsync(client, $"{contacts}/review-queue?{max}"))).GetProperty("id").GetGuid());
            foreach (var (label, query, expectRows) in ApiDateWindows("from", "to", dateOnly: true))
                AssertRows(PageItems(await GetOkAsync(client, $"{contacts}?{query}&{max}")).Count, expectRows, $"contacts {label}");

            foreach (var item in all)
            {
                var id = item.GetProperty("id").GetGuid();
                var contact = await GetOkAsync(client, $"{contacts}/{id}");
                Assert.Equal(id, (await GetOkAsync(client, $"{contacts}/by-number/{item.GetProperty("recordNumber").GetInt64()}")).GetProperty("id").GetGuid());
                // A stop's reason is in its stop data, not one of the agency's.
                if (item.GetProperty("reasonId") is { ValueKind: not JsonValueKind.Null } reason)
                    Assert.Contains(PageItems(await GetOkAsync(client, $"{contacts}?reasonId={reason.GetGuid()}&{max}")),
                        i => i.GetProperty("id").GetGuid() == id);
                else
                    Assert.Equal((nameof(FieldContactKind.MotorVehicleStop), "Moving traffic violation"),
                        (item.GetProperty("kind").GetString(), item.GetProperty("reason").GetString()));
                var officer = contact.GetProperty("officers")[0].GetProperty("userId").GetGuid();
                Assert.Contains(PageItems(await GetOkAsync(client, $"{contacts}?reportingOfficerUserId={officer}&{max}")), i => i.GetProperty("id").GetGuid() == id);
                foreach (var link in contact.GetProperty("links").EnumerateArray())
                    Assert.Equal(id, Assert.Single(Elements(await GetOkAsync(client,
                        $"/api/v1/{link.GetProperty("recordType").GetString()!.ToLowerInvariant()}s/{link.GetProperty("recordId").GetGuid()}/field-contacts"))).GetProperty("id").GetGuid());
            }

            // The retention queue (PR 6a): the sixth contact is expired, so only the queue has it, and the fifth is there for its hold.
            var expired = Assert.Single((await SendAsync(AdminEmail, new GetFieldContactRetentionQueueQuery(FieldContactRetentionView.Expired))).Contacts.Items);
            var held = Assert.Single((await SendAsync(AdminEmail, new GetFieldContactRetentionQueueQuery(FieldContactRetentionView.Held))).Contacts.Items);
            Assert.Equal((null, true), (expired.Hold, held.Hold!.IsInForce));
            var listed = all.Select(i => i.GetProperty("id").GetGuid()).ToList();
            Assert.DoesNotContain(expired.Contact.Id, listed);
            Assert.Contains(held.Contact.Id, listed);
            Assert.True((await SendAsync(AdminEmail, new GetFieldContactForRetentionQuery(expired.Contact.Id)))!.Retention!.IsExpired);

            // A person's links, and the count a merge shows.
            var stop = all.Single(i => i.GetProperty("kind").GetString() == nameof(FieldContactKind.MotorVehicleStop)).GetProperty("id").GetGuid();
            Assert.Equal("Citation", Assert.Single((await GetOkAsync(client, $"{contacts}/{stop}")).GetProperty("links").EnumerateArray()).GetProperty("recordType").GetString());
            var driver = (await GetOkAsync(client, $"{contacts}/{stop}")).GetProperty("persons")[0].GetProperty("nameId").GetGuid();
            Assert.Single(await SendAsync(AdminEmail, new GetNameLinksQuery(driver)), l => l.RecordType == NameLinkRecordTypes.FieldContactPerson);

            // Each way of searching (PR 4c), alone and together, and the contacts on a name's, a vehicle's and a location's page. The
            // seeded stop's car has no plate and no record, so those run and find nothing.
            async Task<List<JsonElement>> FindAsync(object body) =>
                PageItems(await ReadOkAsync(await client.PostAsync($"{contacts}/search", body), $"POST {contacts}/search {body}"));
            var place = (await GetOkAsync(client, $"{contacts}/{stop}")).GetProperty("locationId").GetGuid();
            var who = await ReadAsync(db => db.Names.AsNoTracking().IgnoreQueryFilters().Where(n => n.Id == driver)
                .Select(n => new { n.LastOrBusinessName, n.FirstName, n.DateOfBirth }).SingleAsync());
            var street = await ReadAsync(db => db.LocationReadModels.AsNoTracking().IgnoreQueryFilters().Where(l => l.Id == place).Select(l => l.StreetAddress).SingleAsync());
            var (name, dateOfBirth) = ($"{who.LastOrBusinessName}, {who.FirstName}", who.DateOfBirth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            foreach (var body in new object[]
                     {
                         new { name }, new { name = who.LastOrBusinessName.ToUpperInvariant() }, new { nameId = driver }, new { nameId = driver, dateOfBirth },
                         new { locationId = place }, new { addressContains = street }, new { name, addressContains = street, from = "2020-01-01", to = "2099-01-01", purpose = "Sweep" },
                     })
                Assert.Contains(await FindAsync(body), i => i.GetProperty("id").GetGuid() == stop);
            var vehicle = await ReadAsync(db => db.Vehicles.AsNoTracking().IgnoreQueryFilters().Where(v => !v.IsDeleted).Select(v => v.Id).FirstAsync());
            foreach (var body in new object[]
                     {
                         new { nameId = driver, to = "2020-01-01" }, new { platePattern = "ZZ?99*" }, new { platePattern = "ZZZ9999", plateStateCode = "TX" },
                         new { vehicleId = vehicle }, new { name, vehicleId = vehicle, platePattern = "ZZZ9999" },
                     })
                Assert.Empty(await FindAsync(body));
            Assert.Contains(PageItems((await GetOkAsync(client, $"/api/v1/names/{driver}/field-contacts")).GetProperty("contacts")), i => i.GetProperty("id").GetGuid() == stop);
            Assert.Contains(PageItems(await GetOkAsync(client, $"/api/v1/locations/{place}/field-contacts")), i => i.GetProperty("id").GetGuid() == stop);
            Assert.Empty(PageItems(await GetOkAsync(client, $"/api/v1/vehicles/{vehicle}/field-contacts")));
            var file = await SendAsync(AdminEmail, new ExportFieldContactListCommand(new GetFieldContactsPageQuery()));
            Assert.Contains(name, System.Text.Encoding.UTF8.GetString(file.Content));

            var numbers = await ReadAsync(db => db.Names.AsNoTracking().IgnoreQueryFilters().Where(n => n.MergedIntoNameId == null)
                .OrderByDescending(n => n.Id == driver).Select(n => n.RecordNumber).Take(2).ToListAsync());
            Assert.Equal(1, (await SendAsync(AdminEmail, new GetNameMergePreviewQuery(numbers[0], numbers[1])))!.First.FieldContacts);
        }
        finally
        {
            var now = (await SendAsync(AdminEmail, new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.FieldContacts);
            if (now.IsSwitchedOn != module.IsSwitchedOn)
                await SendAsync(AdminEmail, new SetAgencyModuleCommand(ModuleCatalog.FieldContacts, module.IsSwitchedOn, now.Version, ConfirmRestrictedAccess: true));
        }
    }

    /// <summary>
    /// The unit setup screen's queries (roadmap 1.3): units and shifts with and without the inactive ones, the agency's
    /// people across both contexts, each person's assignments, and each unit's members today, on a date before and after
    /// it, with and without the units beneath. A <see cref="DateOnly"/> is a <c>date</c> column on PostgreSQL.
    /// </summary>
    [PostgresFact]
    public async Task TheOrganizationQueries_Run_ForEachUnit_AndEachPerson()
    {
        var runs = 0;
        foreach (var inactive in BothWays)
        {
            await SendAsync(AdminEmail, new GetShiftsQuery(inactive));
            await SendAsync(AdminEmail, new GetOrgUnitsQuery(inactive));
            runs += 2;
        }

        var units = await SendAsync(AdminEmail, new GetOrgUnitsQuery(IncludeInactive: true));
        Assert.NotEmpty(units);
        var people = await SendAsync(AdminEmail, new GetPersonnelQuery());
        Assert.NotEmpty(people);
        runs += 2;

        foreach (var person in people)
        {
            await SendAsync(AdminEmail, new GetUserAssignmentsQuery(person.UserId));
            await SendAsync(AdminEmail, new GetPersonQuery(person.UserId));
            runs += 2;
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var unit in units)
        {
            foreach (var on in new DateOnly?[] { null, today.AddYears(-1), today.AddYears(1) })
            {
                foreach (var beneath in BothWays)
                {
                    await SendAsync(AdminEmail, new GetUnitMembersQuery(unit.Id, on, beneath));
                    runs++;
                }
            }
        }

        output.WriteLine($"Organization queries: {runs} queries over {units.Count} units and {people.Count} people.");
    }

    /// <summary>
    /// Roadmap 1.8 PR 5: a file's routes through the API on PostgreSQL. The upload (its sequence and the agency's count), the
    /// lists of each owner (each reads the pseudonym rule's facts: an incident's own, an arrest's linked incidents, a case's
    /// incident), the details and an edit, the content and a download (a numbered output), a removal and the list of removed
    /// files, and a restore.
    /// </summary>
    [PostgresFact]
    public async Task AnAttachment_IsUploadedListedServedRemovedAndRestored_ThroughTheApi()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var incident = (await ReadOkAsync(await client.PostAsync("/api/v1/incidents", new { description = "Attachment sweep" }),
            "incident", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var jpeg = new byte[4096];
        new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00 }.CopyTo(jpeg, 0);

        MultipartFormDataContent Form(string title)
        {
            var file = new ByteArrayContent(jpeg);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return new MultipartFormDataContent
            {
                { file, "file", "sweep.jpg" },
                { new StringContent("ScenePhotograph"), "typeCode" },
                { new StringContent(title), "title" },
                { new StringContent("2026-12-01T14:30:00-06:00"), "takenAt" },
            };
        }

        var list = $"/api/v1/incidents/{incident}/attachments";
        var first = await ReadOkAsync(await client.PostAsync(list, Form("First")), "upload", HttpStatusCode.Created);
        var second = await ReadOkAsync(await client.PostAsync(list, Form("Second")), "upload", HttpStatusCode.Created);
        Assert.Equal(first.GetProperty("sequence").GetInt32() + 1, second.GetProperty("sequence").GetInt32());
        var id = first.GetProperty("id").GetGuid();

        var listed = await GetOkAsync(client, list);
        Assert.Equal(["First", "Second"], listed.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()));
        Assert.False(listed.GetProperty("newFilesWithheld").GetBoolean());

        var version = (await GetOkAsync(client, $"/api/v1/attachments/{id}")).GetProperty("version").GetInt64();
        await ReadOkAsync(await client.SendAsync(HttpMethod.Patch, $"/api/v1/attachments/{id}",
            new { typeCode = "ScenePhotograph", title = "First, renamed", takenAt = "2026-12-01T14:30:00-06:00", expectedVersion = version }), "edit");

        var content = await client.GetAsync($"/api/v1/attachments/{id}/content");
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal(jpeg, await content.Content.ReadAsByteArrayAsync());
        var download = await client.PostAsync($"/api/v1/attachments/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(jpeg, await download.Content.ReadAsByteArrayAsync());

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.SendAsync(HttpMethod.Delete, $"/api/v1/attachments/{id}", new { reason = "Swept away" })).StatusCode);
        Assert.Single((await GetOkAsync(client, list)).GetProperty("items").EnumerateArray());
        Assert.Equal(2, (await GetOkAsync(client, $"{list}?includeRemoved=true")).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/attachments/{id}/restore")).StatusCode);
        Assert.Equal(2, (await GetOkAsync(client, list)).GetProperty("items").GetArrayLength());

        // The other owners' lists, each with its own reads for the pseudonym rule.
        var arrest = (await ReadOkAsync(await client.PostAsync("/api/v1/arrests",
                new { nameId = await CreateNameAsync(client, "Attachsweep"), arrestedAt = "2026-11-03T10:00:00", primaryIncidentId = incident }),
            "arrest", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ReadOkAsync(await client.PostAsync($"/api/v1/arrests/{arrest}/attachments", Form("Arrest photo")), "arrest upload", HttpStatusCode.Created);
        Assert.Single((await GetOkAsync(client, $"/api/v1/arrests/{arrest}/attachments")).GetProperty("items").EnumerateArray());
        var caseId = (await SendAsync(DemoEmail, new GetCasesQuery(CaseQueue.All))).First().Id;
        Assert.Equal(JsonValueKind.Array, (await GetOkAsync(client, $"/api/v1/cases/{caseId}/attachments")).GetProperty("items").ValueKind);
    }

    /// <summary>
    /// Post-MVP item 7: the family violence section saved and read, the check before the report is submitted, and the report's print, through
    /// the API on PostgreSQL.
    /// </summary>
    [PostgresFact]
    public async Task AFamilyViolenceSection_IsSavedReadAndPrinted_ThroughTheApi()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var incident = (await ReadOkAsync(await client.PostAsync("/api/v1/incidents", new { description = "Family violence sweep" }),
            "incident", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var role = (await SendAsync(OfficerEmail, new GetPicklistItemsQuery(PicklistTypes.NameInvolvementRole))).Single(r => r.Value == "Victim").Id;
        var victim = (await ReadOkAsync(await client.PostAsync($"/api/v1/incidents/{incident}/persons", new
        {
            nameId = await CreateNameAsync(client, "Familysweep"),
            roleId = role,
        }), "person", HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();

        var path = $"/api/v1/incidents/{incident}/family-violence";
        await GetOkAsync(client, path);
        await ReadOkAsync(await client.PutAsync(path, new
        {
            answer = "Yes", deadlyWeapon = true, militaryNoticeAt = (object?)null,
            victims = new[] { new { involvementId = victim, noticeNotGiven = "Refused", breathingImpeded = true, injury = "Serious" } },
        }), "section");
        var read = await GetOkAsync(client, path);
        Assert.Equal((true, "Serious"), (read.GetProperty("orderMandatory").GetBoolean(), read.GetProperty("victims")[0].GetProperty("injury").GetString()));
        await GetOkAsync(client, $"/api/v1/incidents/{incident}/readiness");
        var print = await client.PostAsync($"/api/v1/incidents/{incident}/report", new { });
        Assert.True(print.IsSuccessStatusCode, await print.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The arrests list's custody filters (post-MVP item 5), alone and together, over the read model as the page asks them:
    /// <c>PostgresArrestCustodyTests</c> says whom they find.
    /// </summary>
    [PostgresFact]
    public async Task TheArrestsListsCustodyFilters_RunOnPostgres()
    {
        var all = (await SendAsync(DemoEmail, new GetArrestsPageQuery())).TotalCount;
        foreach (var filter in new GetArrestsPageQuery[]
            {
                new(MagistrateDue: true), new(PastCustodyLimit: true), new(MagistrateDue: true, PastCustodyLimit: true, TrackingMissing: true), new(JuvenileDue: true),
                new(PastCustodyLimit: true, JuvenileDue: true),
            })
            Assert.InRange((await SendAsync(DemoEmail, filter)).TotalCount, 0, all);
    }

    /// <summary>
    /// The date filters through MediatR, as the Blazor pages send them, with each <see cref="DateTimeKind"/>: a date
    /// input gives Unspecified, a value computed from <see cref="DateTime.UtcNow"/> gives Utc. Npgsql refuses the wrong
    /// kind for a column, so each filter must reach the query through the column's converter.
    /// </summary>
    [PostgresFact]
    public async Task TheListDateFilters_TakeEveryDateTimeKind()
    {
        var runs = 0;
        foreach (var (label, from, to, expectRows) in DateWindows(WideFrom))
        {
            AssertRows((await SendAsync(DemoEmail, new GetIncidentsPageQuery(new IncidentListFilter(CreatedFrom: from, CreatedTo: to)))).Page.Items.Count, expectRows, $"incidents {label}");
            AssertRows((await SendAsync(DemoEmail, new GetArrestsPageQuery(ArrestedFrom: from, ArrestedTo: to))).Items.Count, expectRows, $"arrests {label}");
            runs += 2;
        }
        foreach (var (label, from, to, expectRows) in DateWindows(new DateTime(1900, 1, 1)))
        {
            AssertRows((await SendAsync(DemoEmail, new GetNamesPageQuery(new NameSearchCriteria(DateOfBirthFrom: from, DateOfBirthTo: to)))).Items.Count, expectRows, $"names {label}");
            runs++;
        }

        output.WriteLine($"Date filters by kind: {runs} queries.");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 2. Queries that put a wall-clock value (timestamp without time zone) and an instant (with time zone) together.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>GetInvolvementsByIndexEntryHandler</c> and <c>GetNameLinksHandler</c> sort by <c>InvolvedOn ?? LinkedAtUtc</c>,
    /// a calendar date or else an instant. In the database PostgreSQL refused that coalesce (timestamp without and with
    /// time zone), so the first now sorts after loading, as the second always did. One name is linked to three reports:
    /// first with no involvement date, then dated 2020, then dated 2024. Newest first is the undated one (linked today),
    /// 2024, 2020, which is not the order they were linked in.
    /// </summary>
    [PostgresFact]
    public async Task Involvements_SortByTheirDate_OrWhenLinked_WithAndWithoutAnInvolvementDate()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var nameId = await CreateNameAsync(client, "Involvementsort");

        var role = (await SendAsync(OfficerEmail, new GetPicklistItemsQuery(PicklistTypes.NameInvolvementRole))).First();
        // Three drafts of the test's own: an approved report changes only in an amendment (1.1 PR 3c), which is not what
        // this sweep is about, and the seeded reports are approved.
        var incidents = new List<(Guid Id, long RecordNumber)>();
        for (var i = 0; i < 3; i++)
        {
            var created = await ReadOkAsync(await client.PostAsync("/api/v1/incidents", new { description = $"Involvement sort {i}" }),
                "incident for involvements", HttpStatusCode.Created);
            incidents.Add((created.GetProperty("id").GetGuid(), created.GetProperty("recordNumber").GetInt64()));
        }

        var undated = await SendAsync(OfficerEmail, new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidents[0].Id, nameId, role.Id));
        var dated2020 = await SendAsync(OfficerEmail, new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidents[1].Id, nameId, role.Id, new DateTime(2020, 1, 15)));
        var dated2024 = await SendAsync(OfficerEmail, new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidents[2].Id, nameId, role.Id, new DateTime(2024, 6, 1)));

        var involvements = await SendAsync(OfficerEmail, new GetInvolvementsByIndexEntryQuery(MasterIndexTypes.Name, nameId));
        Assert.Equal(new[] { undated, dated2024, dated2020 }, involvements.Select(i => i.Id));
        Assert.Null(involvements[0].InvolvedOn);
        Assert.Equal(new DateTime(2024, 6, 1), involvements[1].InvolvedOn);
        Assert.Equal(DateTimeKind.Unspecified, involvements[1].InvolvedOn!.Value.Kind); // a calendar date
        Assert.Equal(DateTimeKind.Utc, involvements[1].LinkedAtUtc.Kind);                 // an instant

        var links = await SendAsync(OfficerEmail, new GetNameLinksQuery(nameId));
        Assert.Equal(new[] { undated, dated2024, dated2020 },
            links.Where(l => l.RecordType == NameLinkRecordTypes.Involvement).Select(l => l.RecordId));
        AssertOrdered(links.Select(l => (object?)l.Date), descending: true, "name links");

        // The other queries that read the same rows.
        Assert.NotNull(await SendAsync(OfficerEmail, new GetNameProfileQuery(nameId)));
        await SendAsync(OfficerEmail, new GetNameMergesQuery(nameId));
        await SendAsync(OfficerEmail, new GetNameProposedUpdatesQuery(nameId));
        Assert.Contains(await SendAsync(OfficerEmail, new GetInvolvementsByOwnerQuery(InvolvementOwnerTypes.Incident, incidents[1].Id)), i => i.Id == dated2020);
        await SendAsync(OfficerEmail, new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidents[1].Id));
        Assert.NotNull(await SendAsync(OfficerEmail, new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, incidents[1].RecordNumber)));
    }

    /// <summary>
    /// When a person, a vehicle or an item was last on a report (roadmap 4.13): an incident sorts by when it occurred, else was reported, else
    /// was entered, all instants, and an arrest and a citation by their wall clock, so no query puts the two kinds together. The person is then
    /// a victim with a pseudonym, whose name on each report is read as the report copied it.
    /// </summary>
    [PostgresFact]
    public async Task TheLastReport_OfANameAVehicleAndAnItem_Runs_AlsoForAVictimWithAPseudonym()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var nameId = await CreateNameAsync(client, "Lastreportsweep");
        var path = $"/api/v1/names/{nameId}/last-report";
        Assert.Equal(JsonValueKind.Null, (await GetOkAsync(client, path)).GetProperty("lastReport").ValueKind);

        var victim = (await SendAsync(OfficerEmail, new GetPicklistItemsQuery(PicklistTypes.NameInvolvementRole))).Single(r => r.Value == "Victim").Id;
        var incident = (await ReadOkAsync(await client.PostAsync("/api/v1/incidents", new { description = "Last report", reportedOn = "2025-03-02T03:30:00Z" }),
            "incident for the last report", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var onReport = await SendAsync(OfficerEmail, new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, nameId, victim));
        async Task<(string?, Guid, string?)> LastAsync()
        {
            var last = (await GetOkAsync(client, path)).GetProperty("lastReport");
            return (last.GetProperty("reportType").GetString(), last.GetProperty("reportId").GetGuid(), last.GetProperty("date").GetString());
        }
        Assert.Equal(("Incident", incident, "2025-03-01"), await LastAsync());
        await SendAsync(OfficerEmail, new RecordVictimPseudonymCommand(onReport, "S.W.", VictimPseudonyms.SexOffense, null, new DateOnly(2025, 4, 1)));
        Assert.Equal(("Incident", incident, "2025-03-01"), await LastAsync());

        var arrest = (await ReadOkAsync(await client.PostAsync("/api/v1/arrests", new { nameId, arrestedAt = "2025-03-05T23:30:00" }),
            "arrest for the last report", HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(("Arrest", arrest, "2025-03-05"), await LastAsync());

        // Every seeded vehicle and item: the newest report is told exactly when their page lists one.
        foreach (var (route, lists) in new[] { ("vehicles", new[] { "involvements", "propertyInvolvements", "citationLinks" }), ("property", ["involvements"]) })
        {
            var told = 0;
            foreach (var item in PageItems(await GetOkAsync(client, $"/api/v1/{route}?pageSize={ListPaging.MaxPageSize}")))
            {
                var reports = await GetOkAsync(client, $"/api/v1/{route}/{item.GetProperty("id").GetGuid()}/reports");
                var listed = lists.Any(l => reports.GetProperty(l) is { ValueKind: JsonValueKind.Array } rows && rows.GetArrayLength() > 0);
                Assert.Equal(listed, reports.GetProperty("lastReport").ValueKind == JsonValueKind.Object);
                told += listed ? 1 : 0;
            }
            Assert.True(told > 0, $"No seeded record under {route} is on a report.");
        }
    }

    /// <summary>
    /// The arrest and citation lists sort "when" by the instant: <c>ArrestedAtUtc</c> when the #134 backfill has filled
    /// it, and otherwise the wall-clock column moved by the agency's offset (and the citation equivalent). Written as a
    /// coalesce of the two columns, PostgreSQL refused it (timestamp with and without time zone), so the sort is now
    /// computed from the wall-clock column and the stored offset. One row in the middle loses its instant and offset,
    /// as a row the backfill has not reached; the order is then the one the rule gives, both ways, and the date
    /// filters still find it.
    /// </summary>
    [PostgresFact]
    public async Task TheArrestAndCitationLists_SortARowWithoutItsInstant_AmongTheOthers()
    {
        using var client = await SignedInAsync(DemoEmail);
        var demo = await UserAsync(DemoEmail);
        var shift = await LegacyShiftMinutesAsync(demo.AgencyId);

        var arrests = await ReadAsync(db => db.ArrestReadModels.IgnoreQueryFilters().Where(a => a.AgencyId == demo.AgencyId)
            .Select(a => new TimedRow(a.Id, a.RecordNumber, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.ArrestedAt)).ToListAsync());
        var citations = await ReadAsync(db => db.CitationReadModels.IgnoreQueryFilters().Where(c => c.AgencyId == demo.AgencyId)
            .Select(c => new TimedRow(c.Id, c.RecordNumber, c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.IssueDate)).ToListAsync());
        Assert.True(arrests.Count >= 3 && citations.Count >= 3, "the seed has at least three arrests and three citations");
        Assert.Contains(arrests, a => a.Utc is not null);
        Assert.Contains(citations, c => c.Utc is not null);
        foreach (var row in arrests.Concat(citations).Where(r => r.Utc is not null))
        {
            // What the sort relies on: a filled row's wall clock is its instant plus its stored offset.
            Assert.NotNull(row.Offset);
            Assert.Equal(row.Utc!.Value, DateTime.SpecifyKind(row.Local.AddMinutes(-row.Offset!.Value), DateTimeKind.Utc));
        }

        var legacyArrest = arrests.OrderBy(a => a.Key(shift)).ElementAt(arrests.Count / 2);
        var legacyCitation = citations.OrderBy(c => c.Key(shift)).ElementAt(citations.Count / 2);
        await ExecuteAsync($"UPDATE \"ArrestReadModels\" SET \"ArrestedAtUtc\" = NULL, \"ArrestedAtOffsetMinutes\" = NULL WHERE \"Id\" = '{legacyArrest.Id}'");
        await ExecuteAsync($"UPDATE \"CitationReadModels\" SET \"IssuedAtUtc\" = NULL, \"IssuedAtOffsetMinutes\" = NULL WHERE \"Id\" = '{legacyCitation.Id}'");
        try
        {
            var arrestRows = arrests.Select(a => a.Id == legacyArrest.Id ? a with { Utc = null, Offset = null } : a).ToList();
            var citationRows = citations.Select(c => c.Id == legacyCitation.Id ? c with { Utc = null, Offset = null } : c).ToList();

            foreach (var descending in BothWays)
            {
                var listed = PageItems(await GetOkAsync(client, $"/api/v1/arrests?sort={ArrestListSortFields.ArrestedAt}&descending={Bool(descending)}&pageSize={ListPaging.MaxPageSize}"))
                    .Select(a => a.GetProperty("recordNumber").GetInt64()).ToList();
                Assert.Equal(ExpectedOrder(arrestRows, shift, descending), listed);

                var cited = (await SendAsync(DemoEmail, new GetCitationsPageQuery(SortField: CitationListSortFields.IssueDate, SortDescending: descending, PageSize: ListPaging.MaxPageSize)))
                    .Items.Select(c => c.RecordNumber).ToList();
                Assert.Equal(ExpectedOrder(citationRows, shift, descending), cited);
            }

            // The filters compare the wall-clock column alone, so the row without its instant is still found.
            var day = legacyArrest.Local.Date;
            Assert.Contains(PageItems(await GetOkAsync(client, $"/api/v1/arrests?arrestedFrom={day:yyyy-MM-dd}&arrestedTo={day:yyyy-MM-dd}")),
                a => a.GetProperty("id").GetGuid() == legacyArrest.Id);
            Assert.Contains((await SendAsync(DemoEmail, new GetCitationsPageQuery(IssuedFrom: legacyCitation.Local.Date, IssuedTo: legacyCitation.Local.Date))).Items,
                c => c.Id == legacyCitation.Id);
        }
        finally
        {
            await ExecuteAsync($"UPDATE \"ArrestReadModels\" SET \"ArrestedAtUtc\" = {Timestamp(legacyArrest.Utc)}, \"ArrestedAtOffsetMinutes\" = {Number(legacyArrest.Offset)} WHERE \"Id\" = '{legacyArrest.Id}'");
            await ExecuteAsync($"UPDATE \"CitationReadModels\" SET \"IssuedAtUtc\" = {Timestamp(legacyCitation.Utc)}, \"IssuedAtOffsetMinutes\" = {Number(legacyCitation.Offset)} WHERE \"Id\" = '{legacyCitation.Id}'");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 3. Text one character longer than its column.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Fields whose create request reaches PostgreSQL with text longer than the column, because no validator stops it:
    /// PostgreSQL refuses the insert and the API answers 500 (SQLite stores it). The test asserts that current
    /// behaviour for these, so the gap is written down without failing CI, and fails once a validator is added, when the
    /// entry should be removed. Key: "route field".
    /// </summary>
    /// <remarks>
    /// Only the <c>/api/v1</c> create endpoints are swept. Commands that only the Blazor pages send are not: their widths,
    /// such as <c>Arrest.ArrestNum</c> and <c>Citation.CitationNum</c>, are covered by <c>RecordTextWidthValidationTests</c>.
    /// </remarks>
    private static readonly IReadOnlySet<string> FieldsWithNoLengthValidator = new HashSet<string>(StringComparer.Ordinal)
    {
        // Empty: Arrest.ArrestNum was the one field found here, and its validators now refuse a value over 50 characters.
    };

    /// <summary>Request fields the entity stores under another name: (request type, field) to the entity property.</summary>
    private static readonly IReadOnlyDictionary<(Type, string), string> StoredAs = new Dictionary<(Type, string), string>
    {
        [(typeof(CreateArrestRequest), nameof(CreateArrestRequest.EntryTimeZoneId))] = nameof(Arrest.TimeZoneId),
    };

    [PostgresFact]
    public async Task TheCreateEndpoints_RefuseTextLongerThanItsColumn_WithAValidationProblem()
    {
        using var client = await SignedInAsync(OfficerEmail);
        var arrestNameId = await CreateNameAsync(client, "Lengthsweeparrestee");
        var incident = await ReadOkAsync(await client.PostAsync("/api/v1/incidents", new { description = "Length sweep" }), "incident for narratives", HttpStatusCode.Created);
        var arrest = await ReadOkAsync(await client.PostAsync("/api/v1/arrests", new { nameId = arrestNameId, arrestedAt = "2026-11-01T10:00:00" }), "arrest for narratives", HttpStatusCode.Created);

        var endpoints = new CreateEndpoint[]
        {
            new("/api/v1/incidents", typeof(CreateIncidentRequest), typeof(Incident), () => new() { ["description"] = "Length sweep" }),
            new("/api/v1/names", typeof(CreateNameRequest), typeof(Name), () => new()
            {
                ["nameType"] = NameTypes.Person, ["lastOrBusinessName"] = UniqueSurname("Lengthsweep"), ["firstName"] = "Pat",
            }),
            new("/api/v1/locations", typeof(LocationRequest), typeof(Location), () => new()
            {
                ["streetNumber"] = "100", ["streetAddress"] = "Length Sweep Rd", ["city"] = "Plano", ["zip"] = "75074",
            }),
            new($"/api/v1/incidents/{incident.GetProperty("id").GetGuid()}/narratives", typeof(CreateNarrativeRequest), typeof(Narrative),
                () => new() { ["title"] = "Length sweep", ["content"] = "Body" }),
            new("/api/v1/arrests", typeof(CreateArrestRequest), typeof(Arrest), () => new()
            {
                ["nameId"] = arrestNameId, ["arrestedAt"] = "2026-11-01T10:00:00",
            }),
            new($"/api/v1/arrests/{arrest.GetProperty("id").GetGuid()}/narratives", typeof(CreateRecordNarrativeRequest), typeof(Narrative),
                () => new() { ["title"] = "Length sweep", ["content"] = "Body" }),
        };

        var lengths = await ReadAsync(db => Task.FromResult(db.GetService<IDesignTimeModel>().Model));
        var checkedFields = new List<string>();
        var unexpected = new List<string>();
        var noColumn = new List<string>();

        foreach (var endpoint in endpoints)
        {
            var columns = StringColumns(lengths.FindEntityType(endpoint.Entity) ?? throw new InvalidOperationException($"{endpoint.Entity.Name} is not in the model."));
            foreach (var field in endpoint.Request.GetProperties().Where(p => p.PropertyType == typeof(string)))
            {
                var json = JsonNamingPolicy.CamelCase.ConvertName(field.Name);
                var key = $"{RouteKey(endpoint.Route)} {json}";
                if (!columns.TryGetValue(StoredAs.GetValueOrDefault((endpoint.Request, field.Name), field.Name), out var column))
                {
                    noColumn.Add($"{key} (no {endpoint.Entity.Name} column of that name)");
                    continue;
                }
                if (column.MaxLength is not { } max)
                {
                    noColumn.Add($"{key} ({endpoint.Entity.Name}.{column.Name} has no maximum length)");
                    continue;
                }

                var body = endpoint.Body();
                body[json] = new string('A', max + 1);
                var response = await client.PostAsync(endpoint.Route, body);
                var text = await response.Content.ReadAsStringAsync();
                var outcome = $"{key}: {endpoint.Entity.Name}.{column.Name} max {max}, answered {(int)response.StatusCode}";
                checkedFields.Add(outcome);

                if (FieldsWithNoLengthValidator.Contains(key))
                {
                    // The documented gap: no validator, and PostgreSQL refuses the value.
                    if (response.StatusCode != HttpStatusCode.InternalServerError)
                        unexpected.Add($"{outcome}; listed in {nameof(FieldsWithNoLengthValidator)} but no longer a 500, so remove it: {text}");
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.BadRequest)
                {
                    unexpected.Add($"{outcome}, not 400: {text}");
                    continue;
                }
                var problem = JsonDocument.Parse(text).RootElement;
                if (Problem.Code(problem) != ApiProblems.ValidationCode
                    || !problem.GetProperty("errors").EnumerateObject().Any(e => e.Name.EndsWith(column.Name, StringComparison.OrdinalIgnoreCase)
                                                                              || e.Name.EndsWith(field.Name, StringComparison.OrdinalIgnoreCase)))
                    unexpected.Add($"{outcome}, but not a validation problem on the field: {text}");
            }
        }

        // A role of the agency's own (roadmap 1.3R PR 3a), made by an administrator: its name and description one character over
        // their columns are refused by the validator before PostgreSQL sees them.
        var roleColumns = StringColumns(lengths.FindEntityType(typeof(AgencyRole)) ?? throw new InvalidOperationException("AgencyRole is not in the model."));
        using (var admin = await SignedInAsync(RoleAdminEmail))
        {
            foreach (var (field, property) in new[] { ("name", nameof(AgencyRole.DisplayName)), ("description", nameof(AgencyRole.Description)) })
            {
                var max = roleColumns[property].MaxLength ?? throw new InvalidOperationException($"AgencyRole.{property} has no maximum length.");
                var body = new Dictionary<string, object?> { ["name"] = "Length sweep role", [field] = new string('A', max + 1) };
                var response = await admin.PostAsync("/api/v1/roles", body);
                var text = await response.Content.ReadAsStringAsync();
                var outcome = $"POST /api/v1/roles {field}: AgencyRole.{roleColumns[property].Name} max {max}, answered {(int)response.StatusCode}";
                checkedFields.Add(outcome);
                if (response.StatusCode != HttpStatusCode.BadRequest
                    || !JsonDocument.Parse(text).RootElement.GetProperty("errors").EnumerateObject().Any(e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase)))
                    unexpected.Add($"{outcome}, not a validation problem on the field: {text}");
            }
        }

        foreach (var line in checkedFields.Concat(noColumn.Select(n => "skipped: " + n)))
            output.WriteLine(line);
        Assert.True(unexpected.Count == 0, string.Join(Environment.NewLine, unexpected));
        Assert.True(checkedFields.Count >= 20, $"Only {checkedFields.Count} fields were checked.");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 4. A disclosed case activity stays unchanged after a save.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The robbery's case has a draft filing in the seed. An activity is logged with a time that has sub-microsecond
    /// digits (PostgreSQL keeps microseconds), the case is filed, something else is saved (the prosecutor's case number,
    /// another activity), and the filing read back must not list the first activity as changed since it was sent. The
    /// seeded filed case (the burglary) must not either.
    /// </summary>
    [PostgresFact]
    public async Task ACaseFilingsDisclosedActivity_StaysUnchanged_AfterASave()
    {
        var activityType = (await SendAsync(DemoEmail, new GetPicklistItemsQuery(PicklistTypes.CaseActivityType))).First().Value;

        var robbery = await CaseWithDraftFilingAsync();
        var performedOn = new DateTime((DateTime.UtcNow.AddHours(-1).Ticks / 10 * 10) + 7, DateTimeKind.Utc); // 700 ns past a microsecond
        var activityId = await SendAsync(DemoEmail, new LogCaseActivityCommand(robbery.CaseId, activityType, performedOn, "Query sweep: logged before filing."));

        var stored = await ReadAsync(db => db.CaseActivities.IgnoreQueryFilters().Where(a => a.Id == activityId).Select(a => a.PerformedOnUtc).SingleAsync());
        Assert.Equal(performedOn.Ticks / 10 * 10, stored.Ticks); // PostgreSQL dropped the last digit: the case this test is about
        Assert.Equal(DateTimeKind.Utc, stored.Kind);

        Assert.Equal(1, await SendAsync(DemoEmail, new FileCaseCommand(robbery.FilingId, CaseFilings.Methods[0].Code, Certified: true)));
        AssertDisclosedUnchanged(await FilingAsync(robbery.CaseId, robbery.FilingId), activityId, "right after filing");

        await SendAsync(DemoEmail, new SetFilingCaseNumberCommand(robbery.FilingId, "SWEEP-1"));
        var later = await SendAsync(DemoEmail, new LogCaseActivityCommand(robbery.CaseId, activityType, DateTime.UtcNow, "Query sweep: logged after filing."));

        var filing = await FilingAsync(robbery.CaseId, robbery.FilingId);
        AssertDisclosedUnchanged(filing, activityId, "after saving the case number and another activity");
        var undisclosed = Assert.Single(filing.Undisclosed);
        Assert.Equal(later, undisclosed.ItemId);
        Assert.False(undisclosed.IsChanged);

        // The seed filed the burglary from rows read back from PostgreSQL; only what it logged after filing is new.
        var burglary = await SendAsync(DemoEmail, new GetCaseByIncidentQuery(10000));
        Assert.NotNull(burglary);
        var seeded = await SendAsync(DemoEmail, new GetCaseFilingsQuery(burglary.Summary.Id));
        Assert.NotNull(seeded);
        var filed = seeded.Filings.Where(f => f.Disclosures.Count > 0).ToList();
        Assert.NotEmpty(filed);
        Assert.All(filed.SelectMany(f => f.Undisclosed), u => Assert.False(u.IsChanged, $"{u.Label} shows as changed since it was sent"));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Sending requests as a signed-in user
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Sends a MediatR request as <paramref name="email"/> would through <c>/api</c>: in a request scope of its own whose
    /// HTTP context is an API request with the account's principal (from the app's claims factory), so the tenant, the
    /// user and the permission checks come from that principal, as for <see cref="HttpTenantProvider"/> and
    /// <see cref="HttpCurrentUserContext"/>. The context is set before anything resolves the tenant provider, which is
    /// chosen per scope by the request path.
    /// </summary>
    private Task<T> SendAsync<T>(string email, IRequest<T> request) => SendAsync(email, sender => sender.Send(request));

    private Task SendAsync(string email, IRequest request) => SendAsync(email, async sender =>
    {
        await sender.Send(request);
        return true;
    });

    private Task<T> SendAsync<T>(string email, Func<ISender, Task<T>> send) =>
        InApiScopeAsync(email, services => send(services.GetRequiredService<ISender>()));

    private async Task<T> InApiScopeAsync<T>(string email, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("localhost");
        http.Request.Path = ApiRoutes.V1 + "/query-sweep";
        accessor.HttpContext = http;
        try
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email) ?? throw new InvalidOperationException($"No account {email}.");
            // In a session of the account's own, as a browser's request is: the session gate (roadmap 1.5 PR 3a) refuses a
            // browser's user without one.
            http.User = Modules.Records.UI.Tests.Api.ApiTestHost.WithSession(
                await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user),
                await Modules.Records.UI.Tests.Api.ApiTestHost.NewSessionAsync(services, user));
            // The agency a new session of the account works in (classic B0, D3, D4), as SessionStateMiddleware would put it.
            if (await services.GetRequiredService<ActiveAgencySwitcher>().NewSessionAsync(user, http.User, CancellationToken.None) is { } active)
                http.Features.Set(active);
            return await work(services);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    /// <summary>A client signed in through the API. The officer account is created on first use, with a second factor.</summary>
    private async Task<ApiClient> SignedInAsync(string email)
    {
        string? key = null;
        if (email == OfficerEmail)
            key = await EnsureAccountAsync(OfficerEmail, RoleNames.Supervisor, enrolMfa: true);
        else if (email == RoleAdminEmail)
            key = await EnsureAccountAsync(RoleAdminEmail, RoleNames.Admin, enrolMfa: true);

        var client = host.NewClient();
        var password = email == DemoEmail ? PostgresHost.DemoPassword : ApiTestHost.Password;
        var response = await client.SignInAsync(new TestAccount(Guid.Empty, email, email, key), password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>Creates an account in the demo agency (idempotent) and returns its authenticator key, if it has one.</summary>
    private async Task<string?> EnsureAccountAsync(string email, string role, bool enrolMfa)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var existing = await users.FindByEmailAsync(email);
        if (existing is not null)
            return enrolMfa ? await users.GetAuthenticatorKeyAsync(existing) : null;

        var demo = await users.FindByEmailAsync(DemoEmail) ?? throw new InvalidOperationException("The demo account was not seeded.");
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = "Sweep",
            LastName = role,
            IsActive = true,
            JurisdictionId = demo.JurisdictionId,
            AgencyId = demo.AgencyId,
        };
        Check(await users.CreateAsync(user, ApiTestHost.Password));
        Check(await users.AddToRoleAsync(user, role));
        if (!enrolMfa)
            return null;
        Check(await users.ResetAuthenticatorKeyAsync(user));
        Check(await users.SetTwoFactorEnabledAsync(user, true));
        return await users.GetAuthenticatorKeyAsync(user);
    }

    private async Task<(Guid Id, Guid JurisdictionId, Guid AgencyId)> UserAsync(string email)
    {
        using var scope = host.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email)
            ?? throw new InvalidOperationException($"No account {email}.");
        return (Guid.Parse(user.Id), user.JurisdictionId, user.AgencyId);
    }

    /// <summary>Reads through the records context, for arranging and checking rows a test changes.</summary>
    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = host.Services.CreateScope();
        await using var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await read(db);
    }

    /// <summary>Runs a statement on the records database.</summary>
    private Task ExecuteAsync(string sql) => PostgresTestServer.QueryAsync(host.AppDatabase, sql);

    /// <summary>What the arrest and citation lists add to a row the #134 backfill has not reached: minus the agency's offset now.</summary>
    private Task<double> LegacyShiftMinutesAsync(Guid agencyId) => InApiScopeAsync(DemoEmail, services =>
        Task.FromResult(-services.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(agencyId).GetUtcOffset(DateTime.UtcNow).TotalMinutes));

    private static async Task<Guid> CreateNameAsync(ApiClient client, string surnamePrefix, string? dateOfBirth = null)
    {
        var created = await client.PostAsync("/api/v1/names", new { nameType = NameTypes.Person, lastOrBusinessName = UniqueSurname(surnamePrefix), firstName = "Quinn", dateOfBirth });
        var body = await ReadOkAsync(created, "name", HttpStatusCode.Created);
        return body.GetProperty("name").GetProperty("id").GetGuid();
    }

    /// <summary>Letters only, so the name passes the name rules; unique, so the duplicate check finds nothing.</summary>
    private static string UniqueSurname(string prefix) =>
        prefix + new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(8).ToArray());

    private async Task<(Guid CaseId, Guid FilingId)> CaseWithDraftFilingAsync()
    {
        foreach (var row in await SendAsync(DemoEmail, new GetCasesQuery(CaseQueue.All)))
        {
            var filings = await SendAsync(DemoEmail, new GetCaseFilingsQuery(row.Id));
            if (filings?.Filings.FirstOrDefault(f => f.Status == CaseFilings.Draft) is { } draft)
                return (row.Id, draft.Id);
        }
        throw new InvalidOperationException("The seed has no case with a draft filing.");
    }

    private async Task<CaseFilingDto> FilingAsync(Guid caseId, Guid filingId)
    {
        var filings = await SendAsync(DemoEmail, new GetCaseFilingsQuery(caseId));
        Assert.NotNull(filings);
        return filings.Filings.Single(f => f.Id == filingId);
    }

    /// <summary>The activity went with the filing and is not listed as still to disclose; nothing shows as changed.</summary>
    private static void AssertDisclosedUnchanged(CaseFilingDto filing, Guid activityId, string when)
    {
        var listed = filing.Undisclosed.FirstOrDefault(u => u.ItemType == CaseFilings.ActivityItem && u.ItemId == activityId);
        Assert.True(listed is null,
            $"{when}: the activity is listed as {(listed?.IsChanged == true ? "changed since it was sent" : "not yet sent")}.");
        Assert.All(filing.Undisclosed, u => Assert.False(u.IsChanged, $"{when}: {u.Label} shows as changed since it was sent"));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Reading responses and checking order
    // ---------------------------------------------------------------------------------------------------------------

    private static async Task<JsonElement> GetOkAsync(ApiClient client, string url) =>
        await ReadOkAsync(await client.GetAsync(url), "GET " + url);

    private static async Task<JsonElement> ReadOkAsync(HttpResponseMessage response, string what, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{what}: expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static List<JsonElement> IncidentItems(JsonElement incidentsPage) =>
        incidentsPage.GetProperty("page").GetProperty("items").EnumerateArray().ToList();

    private static List<JsonElement> PageItems(JsonElement page) => page.GetProperty("items").EnumerateArray().ToList();

    private static List<JsonElement> Elements(JsonElement json) =>
        (json.ValueKind == JsonValueKind.Array ? json : json.GetProperty("items")).EnumerateArray().ToList();

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTime? Date(JsonElement element, string property) =>
        Text(element, property) is { } text ? DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null;

    private static string Bool(bool value) => value ? "true" : "false";

    /// <summary>"Burglary" becomes "bURGLARY": a filter that ignores case still finds it.</summary>
    private static string MixCase(string value) =>
        string.Concat(value.Select((c, i) => i % 2 == 0 ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));

    private static void AssertRows(int count, bool expectRows, string what) =>
        Assert.True(expectRows ? count > 0 : count == 0, $"{what}: {count} rows.");

    /// <summary>
    /// The keys are in the order asked for. Text compares as the databases' ICU en-US collation does (.NET uses ICU on
    /// Linux too). Nulls are left out: PostgreSQL puts them last ascending and first descending, SQLite the other way.
    /// </summary>
    private static void AssertOrdered(IEnumerable<object?> keys, bool descending, string what)
    {
        var present = keys.Where(k => k is not null).ToList();
        for (var i = 1; i < present.Count; i++)
        {
            var (a, b) = (present[i - 1]!, present[i]!);
            var compared = a is string x && b is string y ? EnUs.Compare(x, y) : Comparer<object>.Default.Compare(a, b);
            Assert.True(descending ? compared >= 0 : compared <= 0,
                $"{what} {(descending ? "descending" : "ascending")}: '{a}' comes before '{b}'.");
        }
    }

    /// <summary>The public string constants of a class: its sort columns, scopes or statuses.</summary>
    private static IReadOnlyList<string> ConstantsOf(Type type)
    {
        var values = type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.NotEmpty(values);
        return values;
    }

    /// <summary>From only, to only, both, and a window with nothing in it, each with every <see cref="DateTimeKind"/>.</summary>
    private static IEnumerable<(string Label, DateTime? From, DateTime? To, bool ExpectRows)> DateWindows(DateTime wideFrom)
    {
        foreach (var kind in Enum.GetValues<DateTimeKind>())
        {
            DateTime As(DateTime value) => DateTime.SpecifyKind(value, kind);
            yield return ($"from ({kind})", As(wideFrom), null, true);
            yield return ($"to ({kind})", null, As(WideTo), true);
            yield return ($"from and to ({kind})", As(wideFrom), As(WideTo), true);
            yield return ($"in an empty window ({kind})", As(EmptyFrom), As(EmptyTo), false);
        }
    }

    /// <summary>
    /// The same windows as query strings. A DateTime parameter is also sent with a time in UTC and with an offset, which
    /// the binder turns into other kinds; a DateOnly one takes a date alone.
    /// </summary>
    private static IEnumerable<(string Label, string Query, bool ExpectRows)> ApiDateWindows(string fromName, string toName, bool dateOnly, DateTime? wideFrom = null)
    {
        var formats = dateOnly
            ? new[] { "yyyy-MM-dd" }
            : new[] { "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss'-06:00'" };
        var from = wideFrom ?? WideFrom;
        foreach (var format in formats)
        {
            string F(DateTime value) => Uri.EscapeDataString(value.ToString(format, CultureInfo.InvariantCulture));
            yield return ($"from ({format})", $"{fromName}={F(from)}", true);
            yield return ($"to ({format})", $"{toName}={F(WideTo)}", true);
            yield return ($"from and to ({format})", $"{fromName}={F(from)}&{toName}={F(WideTo)}", true);
            yield return ($"in an empty window ({format})", $"{fromName}={F(EmptyFrom)}&{toName}={F(EmptyTo)}", false);
        }
    }

    private static readonly Dictionary<string, Func<JsonElement, object?>> WarrantSortKeys = new()
    {
        [WarrantSortFields.Received] = w => DateOnly.Parse(w.GetProperty("receivedOn").GetString()!, CultureInfo.InvariantCulture),
        [WarrantSortFields.Issued] = w => DateOnly.Parse(w.GetProperty("issuedOn").GetString()!, CultureInfo.InvariantCulture),
        [WarrantSortFields.RecordNumber] = w => w.GetProperty("recordNumber").GetInt64(),
    };

    // What each sort column orders by, where the response carries it. A column not listed here is still run.
    private static readonly Dictionary<string, Func<JsonElement, object?>> IncidentSortKeys = new()
    {
        [IncidentListSortFields.RecordNumber] = i => i.GetProperty("recordNumber").GetInt64(),
        [IncidentListSortFields.IncidentNum] = i => Text(i.GetProperty("details"), "incidentNum"),
        [IncidentListSortFields.Description] = i => Text(i.GetProperty("details"), "description"),
        [IncidentListSortFields.Status] = i => Text(i, "status"),
        [IncidentListSortFields.Arrests] = i => i.GetProperty("arrestCount").GetInt32(),
        [IncidentListSortFields.Created] = i => Date(i, "createdAtUtc"),
    };

    private static readonly Dictionary<string, Func<JsonElement, object?>> ArrestSortKeys = new()
    {
        [ArrestListSortFields.RecordNumber] = a => a.GetProperty("recordNumber").GetInt64(),
        [ArrestListSortFields.ArrestNum] = a => Text(a, "arrestNum"),
        [ArrestListSortFields.Status] = a => Text(a, "status"),
        // ArrestedAt orders by the instant, which the response does not carry: see the test of a row without it.
    };

    private static readonly Dictionary<string, (Func<JsonElement, object?> Key, bool Reversed)> NameSortKeys = new()
    {
        [NameListSortFields.RecordNumber] = (n => n.GetProperty("recordNumber").GetInt64(), false),
        [NameListSortFields.NameType] = (n => Text(n, "nameType"), false),
        [NameListSortFields.LastName] = (n => Text(n, "lastOrBusinessName"), false),
        [NameListSortFields.FirstName] = (n => Text(n, "firstName"), false),
        [NameListSortFields.DateOfBirth] = (n => Date(n, "dateOfBirth"), false),
        [NameListSortFields.Age] = (n => Date(n, "dateOfBirth"), true), // youngest first is the latest date of birth first
    };

    private static readonly Dictionary<string, Func<JsonElement, object?>> LocationSortKeys = new()
    {
        [LocationListSortFields.RecordNumber] = l => l.GetProperty("recordNumber").GetInt64(),
        [LocationListSortFields.Address] = l => Text(l, "streetAddress"),
        [LocationListSortFields.City] = l => Text(l, "city"),
        [LocationListSortFields.Zip] = l => Text(l, "zip"),
        [LocationListSortFields.CommonPlace] = l => Text(l, "commonPlaceName"),
    };

    private static readonly Dictionary<string, Func<CitationDto, object?>> CitationSortKeys = new()
    {
        [CitationListSortFields.RecordNumber] = c => c.RecordNumber,
        [CitationListSortFields.CitationNum] = c => c.CitationNum,
        [CitationListSortFields.Description] = c => c.Description,
        [CitationListSortFields.Issued] = c => c.IsIssued,
        // IssueDate orders by the instant: see the test of a row without it.
    };

    private static readonly Dictionary<string, Func<AuditLogEntryDto, object?>> AuditSortKeys = new()
    {
        [AuditLogSortFields.OccurredOnUtc] = e => e.OccurredOnUtc,
        [AuditLogSortFields.Severity] = e => e.Severity,
        [AuditLogSortFields.RecordType] = e => e.RecordType,
        [AuditLogSortFields.ActionType] = e => e.ActionType,
        // EventType is shown formatted, so the response does not carry the value it sorts by.
    };

    /// <summary>An arrest's or citation's times as the read model holds them: the #134 instant and offset, and the wall clock.</summary>
    private sealed record TimedRow(Guid Id, long RecordNumber, DateTime? Utc, short? Offset, DateTime Local)
    {
        /// <summary>What the list means to sort by: the instant, or the wall clock moved by the agency's offset.</summary>
        public DateTime Key(double shiftMinutes) =>
            DateTime.SpecifyKind(Utc ?? Local.AddMinutes(shiftMinutes), DateTimeKind.Unspecified);
    }

    private static string Number(short? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "NULL";

    private static List<long> ExpectedOrder(IEnumerable<TimedRow> rows, double shift, bool descending) =>
        (descending
            ? rows.OrderByDescending(r => r.Key(shift)).ThenByDescending(r => r.RecordNumber).ThenBy(r => r.Id)
            : rows.OrderBy(r => r.Key(shift)).ThenBy(r => r.RecordNumber).ThenBy(r => r.Id))
        .Select(r => r.RecordNumber).ToList();

    private static string Timestamp(DateTime? utc) =>
        utc is { } value ? $"'{value.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)}+00'" : "NULL";

    // ---------------------------------------------------------------------------------------------------------------
    // The text columns of the model
    // ---------------------------------------------------------------------------------------------------------------

    private sealed record CreateEndpoint(string Route, Type Request, Type Entity, Func<Dictionary<string, object?>> Body);

    private sealed record Column(string Name, int? MaxLength);

    /// <summary>
    /// Every string column of an entity, its complex types and owned types, by property name (ignoring case, so the
    /// request's <c>CfsNum</c> finds the model's <c>CFSNum</c>). Where two have the same name, the shorter limit.
    /// </summary>
    private static Dictionary<string, Column> StringColumns(IEntityType entity)
    {
        var columns = new Dictionary<string, Column>(StringComparer.OrdinalIgnoreCase);
        void Add(IEnumerable<IProperty> properties)
        {
            foreach (var property in properties.Where(p => p.ClrType == typeof(string)))
            {
                var max = property.GetMaxLength();
                if (!columns.TryGetValue(property.Name, out var known) || (max is not null && (known.MaxLength is null || max < known.MaxLength)))
                    columns[property.Name] = new Column(property.Name, max);
            }
        }
        void AddComplex(IEnumerable<IComplexProperty> complex)
        {
            foreach (var property in complex)
            {
                Add(property.ComplexType.GetProperties());
                AddComplex(property.ComplexType.GetComplexProperties());
            }
        }

        Add(entity.GetProperties());
        AddComplex(entity.GetComplexProperties());
        foreach (var owned in entity.GetNavigations().Where(n => n.TargetEntityType.IsOwned()))
            Add(owned.TargetEntityType.GetProperties());
        return columns;
    }

    private static string RouteKey(string route) =>
        string.Join('/', route.Split('/').Select(part => Guid.TryParse(part, out _) ? "{id}" : part));

    private static void Check(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
}
