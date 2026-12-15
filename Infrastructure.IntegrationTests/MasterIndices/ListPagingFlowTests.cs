using FluentValidation;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The paged Names and Arrests list queries (issue #130) through the real pipeline on SQLite:
/// a page and the total count come back, every row lands on exactly one page in a deterministic
/// order, the filters still apply, and the arrest list stays inside the acting agency.
/// </summary>
public sealed class ListPagingFlowTests : MasterIndexHarness
{
    private async Task<Guid> CreateArrestAsync(Guid? nameId, DateTime arrestedAt, string number, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, agencyId ?? AgencyA, nameId, arrestedAt, number, null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<List<T>> ReadAllPagesAsync<T>(Func<int, Task<PagedResult<T>>> readPage)
    {
        var all = new List<T>();
        var first = await readPage(1);
        all.AddRange(first.Items);
        for (var page = 2; page <= first.TotalPages; page++)
            all.AddRange((await readPage(page)).Items);
        return all;
    }

    // ---- Names ----

    [Fact]
    public async Task NamesPage_ReturnsOnePageAndTheTotal_AndEveryNameLandsOnExactlyOnePage()
    {
        var created = new List<Guid>();
        for (var i = 0; i < 7; i++)
            created.Add(await CreateNameAsync($"Pagetest{(char)('A' + i)}", "Pat", new DateTime(1980 + i, 1, 15)));

        var first = await Send(new GetNamesPageQuery(PageNumber: 1, PageSize: 3));

        Assert.Equal(7, first.TotalCount);
        Assert.Equal(3, first.Items.Count);
        Assert.Equal(3, first.TotalPages);
        Assert.Equal(1, first.FirstItemNumber);
        Assert.Equal(3, first.LastItemNumber);

        var all = await ReadAllPagesAsync(p => Send(new GetNamesPageQuery(PageNumber: p, PageSize: 3)));
        Assert.Equal(7, all.Count);
        Assert.Equal(created.OrderBy(x => x), all.Select(n => n.Id).OrderBy(x => x));

        // Default order is newest record number first.
        Assert.Equal(all.Select(n => n.RecordNumber).OrderByDescending(x => x), all.Select(n => n.RecordNumber));
    }

    [Fact]
    public async Task NamesPage_SortsInTheDatabase_AndBreaksTiesByRecordNumber()
    {
        // Three names share a last name, so the sort needs its tie-breaker to place them.
        await CreateNameAsync("Sametie", "Zed", new DateTime(1990, 5, 1));
        await CreateNameAsync("Sametie", "Amy", new DateTime(1991, 5, 1));
        await CreateNameAsync("Sametie", "Amy", new DateTime(1992, 5, 1));
        await CreateNameAsync("Aardvark", "Bo", new DateTime(1970, 5, 1));

        var all = await ReadAllPagesAsync(p => Send(new GetNamesPageQuery(
            SortField: NameListSortFields.LastName, SortDescending: false, PageNumber: p, PageSize: 2)));

        Assert.Equal(["Aardvark", "Sametie", "Sametie", "Sametie"], all.Select(n => n.LastOrBusinessName));
        Assert.Equal(["Bo", "Amy", "Amy", "Zed"], all.Select(n => n.FirstName));
        var amys = all.Where(n => n.FirstName == "Amy").Select(n => n.RecordNumber).ToList();
        Assert.True(amys[0] < amys[1], "equal names fall back to record number order");

        var byAge = await Send(new GetNamesPageQuery(
            SortField: NameListSortFields.Age, SortDescending: true, PageNumber: 1, PageSize: 1));
        Assert.Equal("Aardvark", byAge.Items.Single().LastOrBusinessName); // oldest first
    }

    [Fact]
    public async Task NamesPage_FindsALicenceNumber_WhateverTheCaseTyped()
    {
        await CreateNameAsync("Licensed", "Pat", dl: "AB12345X");
        await CreateNameAsync("Unlicensed", "Sam", dl: "ZZ99999");

        foreach (var typed in new[] { "AB12345X", "ab12345x", " Ab12345x " })
        {
            var page = await Send(new GetNamesPageQuery(Criteria: new NameSearchCriteria(DriversLicenseNumber: typed)));
            var found = Assert.Single(page.Items);
            Assert.Equal("Licensed", found.LastOrBusinessName);
        }
    }

    [Fact]
    public async Task NamesPage_AppliesTheSearchFilters_BeforePaging()
    {
        for (var i = 0; i < 5; i++)
            await CreateNameAsync($"Filterkeep{i}", "Kim", new DateTime(1985, 1, 1 + i));
        await CreateNameAsync("Otherperson", "Lee", new DateTime(1985, 2, 1));
        await CreateNameAsync("Business Filterkeep LLC", null, nameType: "Business");

        var criteria = new NameSearchCriteria(NameType: "Person", NameContains: "filterKEEP");
        var page = await Send(new GetNamesPageQuery(Criteria: criteria, PageNumber: 2, PageSize: 2));

        Assert.Equal(5, page.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.All(page.Items, n => Assert.StartsWith("Filterkeep", n.LastOrBusinessName));

        var byDob = await Send(new GetNamesPageQuery(
            Criteria: new NameSearchCriteria(DateOfBirthFrom: new DateTime(1985, 1, 2), DateOfBirthTo: new DateTime(1985, 1, 3))));
        Assert.Equal(2, byDob.TotalCount);
    }

    [Fact]
    public async Task NamesPage_PastTheLastPage_ReturnsTheLastPage()
    {
        for (var i = 0; i < 3; i++)
            await CreateNameAsync($"Lastpage{i}", "Sam", new DateTime(1975, 3, 1 + i));

        var page = await Send(new GetNamesPageQuery(PageNumber: 9, PageSize: 2));

        Assert.Equal(2, page.PageNumber);
        Assert.Single(page.Items);
        Assert.Equal(3, page.TotalCount);

        var empty = await Send(new GetNamesPageQuery(
            Criteria: new NameSearchCriteria(NameContains: "nobody-has-this-name"), PageNumber: 4));
        Assert.Equal(0, empty.TotalCount);
        Assert.Empty(empty.Items);
        Assert.Equal(1, empty.PageNumber);
        Assert.Equal(0, empty.FirstItemNumber);
    }

    [Theory]
    [InlineData(0, 50, NameListSortFields.RecordNumber)]
    [InlineData(1, 0, NameListSortFields.RecordNumber)]
    [InlineData(1, ListPaging.MaxPageSize + 1, NameListSortFields.RecordNumber)]
    [InlineData(1, 50, "ssn")]
    public async Task NamesPage_RejectsBadPagingOrAnUnknownSortColumn(int page, int size, string sort)
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new GetNamesPageQuery(SortField: sort, PageNumber: page, PageSize: size)));
    }

    // ---- Arrests ----

    [Fact]
    public async Task ArrestsPage_PagesOnlyTheActingAgencysArrests()
    {
        var name = await CreateNameAsync("Agencyscope", "Ari", new DateTime(1988, 8, 8));
        var ours = new List<Guid>();
        for (var i = 0; i < 5; i++)
            ours.Add(await CreateArrestAsync(name, DateTime.UtcNow.AddDays(-i), $"AR-A{i}"));
        ActAs(UserB, AgencyB); // another agency's officer books two of their own
        await CreateArrestAsync(name, DateTime.UtcNow, "AR-B0", AgencyB);
        await CreateArrestAsync(name, DateTime.UtcNow, "AR-B1", AgencyB);
        ActAs(UserA, AgencyA);

        var first = await Send(new GetArrestsPageQuery(PageNumber: 1, PageSize: 2));
        Assert.Equal(5, first.TotalCount);
        Assert.Equal(2, first.Items.Count);
        Assert.Equal("Agencyscope, Ari", first.Items[0].SuspectName);

        var all = await ReadAllPagesAsync(p => Send(new GetArrestsPageQuery(PageNumber: p, PageSize: 2)));
        Assert.Equal(ours.OrderBy(x => x), all.Select(a => a.Id).OrderBy(x => x));
        Assert.Equal(all.Select(a => a.RecordNumber).OrderByDescending(x => x), all.Select(a => a.RecordNumber));

        ActAs(UserB, AgencyB);
        var theirs = await Send(new GetArrestsPageQuery());
        Assert.Equal(2, theirs.TotalCount);
        Assert.All(theirs.Items, a => Assert.Equal(AgencyB, a.AgencyId));
    }

    [Fact]
    public async Task ArrestsPage_FiltersAndSortsBySuspectThroughTheNameIndex()
    {
        var zane = await CreateNameAsync("Zimmer", "Zane", new DateTime(1981, 1, 1));
        var abby = await CreateNameAsync("Abbott", "Abby", new DateTime(1982, 1, 1));
        await CreateArrestAsync(zane, DateTime.UtcNow.AddDays(-1), "AR-Z1");
        await CreateArrestAsync(abby, DateTime.UtcNow.AddDays(-2), "AR-A1");
        await CreateArrestAsync(abby, DateTime.UtcNow.AddDays(-3), "AR-A2");
        await CreateArrestAsync(null, DateTime.UtcNow.AddDays(-4), "AR-NONAME");

        var bySuspect = await Send(new GetArrestsPageQuery(SortField: ArrestListSortFields.Suspect, SortDescending: false));
        Assert.Equal(4, bySuspect.TotalCount); // the arrest with no name keeps its row
        Assert.Equal([null, "Abbott, Abby", "Abbott, Abby", "Zimmer, Zane"], bySuspect.Items.Select(a => a.SuspectName));

        var abbott = await Send(new GetArrestsPageQuery(SuspectContains: "abbott, ab"));
        Assert.Equal(2, abbott.TotalCount);
        Assert.All(abbott.Items, a => Assert.Equal("Abbott, Abby", a.SuspectName));

        var byFirst = await Send(new GetArrestsPageQuery(SuspectContains: "ZANE"));
        Assert.Equal("AR-Z1", byFirst.Items.Single().ArrestNum);
    }

    [Fact]
    public async Task ArrestsPage_DateRangeCoversWholeDays_AndStatusMatchesPartially()
    {
        var name = await CreateNameAsync("Daterange", "Dee", new DateTime(1979, 9, 9));
        await CreateArrestAsync(name, new DateTime(2026, 3, 1, 23, 30, 0), "AR-D1");
        await CreateArrestAsync(name, new DateTime(2026, 3, 2, 0, 15, 0), "AR-D2");
        await CreateArrestAsync(name, new DateTime(2026, 3, 3, 12, 0, 0), "AR-D3");

        var onTheFirst = await Send(new GetArrestsPageQuery(
            ArrestedFrom: new DateTime(2026, 3, 1), ArrestedTo: new DateTime(2026, 3, 1)));
        Assert.Equal("AR-D1", onTheFirst.Items.Single().ArrestNum);

        var firstTwoDays = await Send(new GetArrestsPageQuery(
            ArrestedFrom: new DateTime(2026, 3, 1), ArrestedTo: new DateTime(2026, 3, 2),
            SortField: ArrestListSortFields.ArrestedAt, SortDescending: false));
        Assert.Equal(["AR-D1", "AR-D2"], firstTwoDays.Items.Select(a => a.ArrestNum));

        var drafts = await Send(new GetArrestsPageQuery(StatusContains: "dra"));
        Assert.Equal(3, drafts.TotalCount);
        var none = await Send(new GetArrestsPageQuery(StatusContains: "closed"));
        Assert.Equal(0, none.TotalCount);
    }

    [Fact]
    public async Task ArrestsPage_RejectsAnUnknownSortColumn()
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            Send(new GetArrestsPageQuery(SortField: "nameid")));
    }
}
