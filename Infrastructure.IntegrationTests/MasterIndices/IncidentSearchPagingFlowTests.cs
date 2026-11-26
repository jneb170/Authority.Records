using System.Reflection;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The incident search (the search modal and <c>GET /api/v1/incidents/search</c>) through the real pipeline on
/// SQLite: one capped page and the total, every match on exactly one page newest first, an empty term listing the
/// newest incidents, the same fields matched as before, and the agency, jurisdiction and soft-delete scoping.
/// </summary>
public sealed class IncidentSearchPagingFlowTests : MasterIndexHarness
{
    private static readonly DefaultLifecyclePolicy<Incident> Policy = new(new DefaultClosePolicy<Incident>());

    private async Task<Incident> CreateAsync(
        string number, string description = "Search test incident", string cfs = "", string local = "", Guid? jurisdictionId = null)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId ?? JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails { IncidentNum = number, Description = description, CFSNum = cfs, LocalNum = local },
        });

        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident;
    }

    private async Task<List<Modules.Records.Application.DTOs.IncidentDto>> ReadEveryPageAsync(string? term, int pageSize)
    {
        var first = await Send(new SearchIncidentsQuery(term, PageNumber: 1, PageSize: pageSize));
        var all = first.Page.Items.ToList();
        for (var page = 2; page <= first.Page.TotalPages; page++)
            all.AddRange((await Send(new SearchIncidentsQuery(term, page, pageSize))).Page.Items);
        return all;
    }

    [Fact]
    public async Task Search_ReturnsOnePageAndTheTotal_AndEveryMatchLandsOnExactlyOnePage_NewestFirst()
    {
        var matches = new List<Guid>();
        for (var i = 0; i < 5; i++)
            matches.Add((await CreateAsync($"26-PAGE-{i}")).Id);
        await CreateAsync("26-OTHER-1");

        var first = await Send(new SearchIncidentsQuery("PAGE", PageNumber: 1, PageSize: 2));

        Assert.Equal(5, first.Page.TotalCount);
        Assert.Equal(3, first.Page.TotalPages);
        Assert.Equal(2, first.Page.Items.Count);
        Assert.Equal(1, first.Page.PageNumber);
        Assert.Equal(2, first.Page.PageSize);
        Assert.Equal(0, first.HiddenArchivedCount);

        var all = await ReadEveryPageAsync("PAGE", pageSize: 2);
        Assert.Equal(matches.OrderBy(x => x), all.Select(i => i.Id).OrderBy(x => x));
        Assert.Equal(all.Select(i => i.RecordNumber).OrderByDescending(x => x), all.Select(i => i.RecordNumber));

        // A page past the end comes back as the last page, as on the Incidents list.
        var past = await Send(new SearchIncidentsQuery("PAGE", PageNumber: 9, PageSize: 2));
        Assert.Equal(3, past.Page.PageNumber);
        Assert.Single(past.Page.Items);
    }

    [Fact]
    public async Task Search_WithoutAPageSize_ReturnsTheListsDefaultPage_NotEveryMatch()
    {
        for (var i = 0; i < ListPaging.DefaultPageSize + 3; i++)
            await CreateAsync($"26-BULK-{i:D3}");

        var page = await Send(new SearchIncidentsQuery("BULK"));

        Assert.Equal(ListPaging.DefaultPageSize + 3, page.Page.TotalCount);
        Assert.Equal(ListPaging.DefaultPageSize, page.Page.Items.Count);
        Assert.Equal(2, page.Page.TotalPages);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Search_WithAnEmptyTerm_ReturnsTheFirstPageOfTheNewestIncidents(string? term)
    {
        var oldest = await CreateAsync("26-EMPTY-1");
        var middle = await CreateAsync("26-EMPTY-2");
        var newest = await CreateAsync("26-EMPTY-3");

        var page = await Send(new SearchIncidentsQuery(term, PageSize: 2));

        Assert.Equal(3, page.Page.TotalCount);
        Assert.Equal([newest.Id, middle.Id], page.Page.Items.Select(i => i.Id));
        Assert.DoesNotContain(page.Page.Items, i => i.Id == oldest.Id);
    }

    [Fact]
    public async Task Search_MatchesRecordNumber_IncidentNumber_Description_CfsAndLocalNumber()
    {
        var byNumber = await CreateAsync("26-MATCH-NUM");
        var byDescription = await CreateAsync("26-A", description: "Bicycle taken from rack");
        var byCfs = await CreateAsync("26-B", cfs: "CFS-UNIQUE-42");
        var byLocal = await CreateAsync("26-C", local: "LOC-UNIQUE-7");

        Assert.Equal(byNumber.Id, (await Send(new SearchIncidentsQuery("MATCH-NUM"))).Page.Items.Single().Id);
        Assert.Equal(byDescription.Id, (await Send(new SearchIncidentsQuery("  Bicycle  "))).Page.Items.Single().Id);
        Assert.Equal(byCfs.Id, (await Send(new SearchIncidentsQuery("UNIQUE-42"))).Page.Items.Single().Id);
        Assert.Equal(byLocal.Id, (await Send(new SearchIncidentsQuery("UNIQUE-7"))).Page.Items.Single().Id);

        await using var db = CreateDb();
        var recordNumber = (await db.Incidents.SingleAsync(i => i.Id == byLocal.Id)).RecordNumber;
        Assert.Contains((await Send(new SearchIncidentsQuery(recordNumber.ToString()))).Page.Items, i => i.Id == byLocal.Id);
    }

    [Fact]
    public async Task Search_LeavesOutDeletedIncidents_OtherAgencies_AndOtherJurisdictions_ButKeepsArchived()
    {
        var kept = await CreateAsync("26-SCOPE-1");
        var deleted = await CreateAsync("26-SCOPE-2");
        var archived = await CreateAsync("26-SCOPE-3");
        await CreateAsync("26-SCOPE-4", jurisdictionId: Guid.NewGuid());
        await using (var db = CreateDb())
        {
            var context = new UserModificationContext(UserA);
            (await db.Incidents.SingleAsync(i => i.Id == deleted.Id)).SoftDelete(UserA);
            var toArchive = await db.Incidents.SingleAsync(i => i.Id == archived.Id);
            toArchive.Open(context, Policy);
            toArchive.Close(context, Policy, force: true);
            toArchive.Archive(context, Policy);
            await db.SaveChangesAsync();
        }

        ActAs(UserB, AgencyB);
        var otherAgency = await CreateIncidentAsync(number: "26-SCOPE-5");
        Assert.Equal(otherAgency, (await Send(new SearchIncidentsQuery("SCOPE"))).Page.Items.Single().Id);
        ActAs(UserA, AgencyA);

        var page = await Send(new SearchIncidentsQuery("SCOPE"));

        Assert.Equal(2, page.Page.TotalCount);
        Assert.Equal([archived.Id, kept.Id], page.Page.Items.Select(i => i.Id));
        Assert.Equal(0, page.HiddenArchivedCount);
    }

    [Theory]
    [InlineData(1, ListPaging.MaxPageSize + 1)]
    [InlineData(1, 0)]
    [InlineData(0, ListPaging.DefaultPageSize)]
    public async Task Search_RefusesAPageOutsideTheListsLimits(int pageNumber, int pageSize)
    {
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SearchIncidentsQuery("x", pageNumber, pageSize)));
    }

    [Fact]
    public async Task Search_AcceptsTheLargestPageTheListAllows()
    {
        await CreateAsync("26-MAX-1");
        var page = await Send(new SearchIncidentsQuery("MAX", PageSize: ListPaging.MaxPageSize));
        Assert.Equal(ListPaging.MaxPageSize, page.Page.PageSize);
        Assert.Single(page.Page.Items);
    }

    [Fact]
    public void Search_NeedsIncidentRead()
    {
        var permission = typeof(SearchIncidentsQuery).GetCustomAttribute<RequiresPermissionAttribute>()!.Permission;
        Assert.Equal(Permissions.IncidentRead, permission);
    }
}
