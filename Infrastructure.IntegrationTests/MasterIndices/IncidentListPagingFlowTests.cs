using System.Reflection;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The paged Incidents list queries (issue #130) through the real pipeline on SQLite: one page
/// and the total, every incident on exactly one page, filters before paging, archived reports
/// left out unless asked for (issue #123), deleted drafts only in their own view (issue #122),
/// and agency scoping.
/// </summary>
public sealed class IncidentListPagingFlowTests : MasterIndexHarness
{
    private static readonly DefaultLifecyclePolicy<Incident> Policy = new(new DefaultClosePolicy<Incident>());

    private async Task ArchiveAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        var context = new UserModificationContext(UserA);
        incident.Close(context, Policy, force: true);
        incident.Archive(context, Policy);
        await db.SaveChangesAsync();
    }

    private async Task DeleteAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.SoftDelete(UserA);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task IncidentsPage_PagesOnlyTheActingAgencysIncidents_WithoutOverlap()
    {
        var ours = new List<Guid>();
        for (var i = 0; i < 5; i++)
            ours.Add(await CreateIncidentAsync(number: $"26-10{i}"));
        ActAs(UserB, AgencyB);
        await CreateIncidentAsync(number: "26-999");
        ActAs(UserA, AgencyA);

        var first = await Send(new GetIncidentsPageQuery(
            SortField: IncidentListSortFields.RecordNumber, PageNumber: 1, PageSize: 2));
        Assert.Equal(5, first.Page.TotalCount);
        Assert.Equal(3, first.Page.TotalPages);
        Assert.Equal(2, first.Page.Items.Count);

        var all = first.Page.Items.ToList();
        for (var page = 2; page <= first.Page.TotalPages; page++)
        {
            all.AddRange((await Send(new GetIncidentsPageQuery(
                SortField: IncidentListSortFields.RecordNumber, PageNumber: page, PageSize: 2))).Page.Items);
        }

        Assert.Equal(ours.OrderBy(x => x), all.Select(i => i.Id).OrderBy(x => x));
        Assert.Equal(all.Select(i => i.RecordNumber).OrderByDescending(x => x), all.Select(i => i.RecordNumber));

        // A page past the end comes back as the last page.
        var past = await Send(new GetIncidentsPageQuery(PageNumber: 9, PageSize: 2));
        Assert.Equal(3, past.Page.PageNumber);
        Assert.Single(past.Page.Items);
    }

    [Fact]
    public async Task IncidentsPage_AppliesFiltersBeforePaging_AndSortsInTheDatabase()
    {
        await CreateIncidentAsync(open: false, number: "26-000300");
        await CreateIncidentAsync(open: true, number: "26-000301");
        await CreateIncidentAsync(open: true, number: "25-000302");

        var byNumber = await Send(new GetIncidentsPageQuery(
            new IncidentListFilter(IncidentNumContains: "26-"),
            SortField: IncidentListSortFields.IncidentNum, SortDescending: false));
        Assert.Equal(["26-000300", "26-000301"], byNumber.Page.Items.Select(i => i.Details.IncidentNum));

        var drafts = await Send(new GetIncidentsPageQuery(new IncidentListFilter(StatusContains: "DRAFT")));
        Assert.Equal("26-000300", drafts.Page.Items.Single().Details.IncidentNum);

        var today = DateTime.UtcNow.Date;
        var createdToday = await Send(new GetIncidentsPageQuery(new IncidentListFilter(CreatedFrom: today, CreatedTo: today)));
        Assert.Equal(3, createdToday.Page.TotalCount);
        var createdLater = await Send(new GetIncidentsPageQuery(new IncidentListFilter(CreatedFrom: today.AddDays(2))));
        Assert.Equal(0, createdLater.Page.TotalCount);
        Assert.Empty(createdLater.Page.Items);
    }

    [Fact]
    public async Task IncidentsPage_LeavesArchivedReportsOut_UntilTheStatusFilterAsksForThem()
    {
        var kept = await CreateIncidentAsync(number: "26-000400");
        var archived = await CreateIncidentAsync(number: "26-000401");
        await ArchiveAsync(archived);

        var working = await Send(new GetIncidentsPageQuery());
        Assert.Equal(kept, working.Page.Items.Single().Id);
        Assert.Equal(1, working.HiddenArchivedCount);

        // The hidden count follows the other filters.
        var otherNumber = await Send(new GetIncidentsPageQuery(new IncidentListFilter(IncidentNumContains: "000400")));
        Assert.Equal(0, otherNumber.HiddenArchivedCount);

        var asked = await Send(new GetIncidentsPageQuery(new IncidentListFilter(StatusContains: "arc")));
        Assert.Equal(archived, asked.Page.Items.Single().Id);
        Assert.Equal(nameof(RecordStatus.Archived), asked.Page.Items.Single().Status);
        Assert.Equal(0, asked.HiddenArchivedCount);
    }

    [Fact]
    public async Task DeletedIncidentsPage_ListsOnlyDeletedDrafts_AndTheCurrentListLeavesThemOut()
    {
        var current = await CreateIncidentAsync(open: false, number: "26-000500");
        var deleted = await CreateIncidentAsync(open: false, number: "26-000501");
        await DeleteAsync(deleted);

        var currentPage = await Send(new GetIncidentsPageQuery());
        Assert.Equal(current, currentPage.Page.Items.Single().Id);

        var deletedPage = await Send(new GetDeletedIncidentsPageQuery());
        var row = Assert.Single(deletedPage.Page.Items);
        Assert.Equal(deleted, row.Id);
        Assert.True(row.IsDeleted);
    }

    [Fact]
    public void DeletedIncidentsPage_IsLimitedToTheRolesThatCanRestore()
    {
        var permission = typeof(GetDeletedIncidentsPageQuery).GetCustomAttribute<RequiresPermissionAttribute>()!.Permission;
        Assert.Equal(Permissions.IncidentDelete, permission);
        Assert.Equal([RoleNames.Admin, RoleNames.Supervisor, RoleNames.RecordsSupervisor], RolePermissions.RolesWith(permission));
    }

    [Fact]
    public async Task IncidentsPage_RejectsAnUnknownSortColumn_AndAnOversizedPage()
    {
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetIncidentsPageQuery(SortField: "location")));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetDeletedIncidentsPageQuery(PageSize: 500)));
    }
}
