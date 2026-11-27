using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The paged Citations list query (issue #130) through the real pipeline on SQLite: one page and
/// the total, every citation on exactly one page, filters before paging, and agency scoping.
/// </summary>
public sealed class CitationListPagingFlowTests : MasterIndexHarness
{
    private async Task<Guid> CreateCitationAsync(string description, DateTime issueDate, string number, Guid? agencyId = null, bool issued = false)
    {
        Guid id;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, agencyId ?? AgencyA, description, issueDate, number);
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
            id = citation.Id;
        }

        if (issued)
        {
            await using var db = CreateDb();
            var citation = await db.Citations.SingleAsync(c => c.Id == id);
            var context = new UserModificationContext(UserA);
            // The list only needs an Issued citation; give it a court and the facts #124 requires to issue, under the
            // citation's lock, which issuing needs (1.25 slice C).
            citation.AcquireLock(context, TimeSpan.FromMinutes(15));
            citation.UpdateDetails(citation.Description, citation.IssueDate, Guid.NewGuid(), citation.CitationNum, citation.DefendantNameId, context);
            citation.Issue(context, new CitationIssueFacts(
                HasDefendantName: true, HasDefendantAddress: true, HasOffense: true, HasOffenseLocation: true,
                HasOfficerName: true, HasCourtAddress: true,
                CourtAppearanceDateTime: citation.IssueDate.Date.AddDays(30).AddHours(9),
                HasViolationStatute: true, HasOfficerIdentifier: true, HasOfficerUnit: true,
                HasDefendantDateOfBirth: true, HasDriversLicense: true, HasVehiclePlate: true,
                HasDefendantSignature: true), CitationIssuePolicy.Default);
            await db.SaveChangesAsync();
        }

        return id;
    }

    [Fact]
    public async Task CitationsPage_PagesOnlyTheActingAgencysCitations_WithoutOverlap()
    {
        var ours = new List<Guid>();
        for (var i = 0; i < 5; i++)
            ours.Add(await CreateCitationAsync($"Speeding {i}", new DateTime(2026, 4, 1 + i), $"CT-A{i}"));
        ActAs(UserB, AgencyB);
        await CreateCitationAsync("Other agency", new DateTime(2026, 4, 1), "CT-B0", AgencyB);
        ActAs(UserA, AgencyA);

        var first = await Send(new GetCitationsPageQuery(PageNumber: 1, PageSize: 2));
        Assert.Equal(5, first.TotalCount);
        Assert.Equal(3, first.TotalPages);
        Assert.Equal(2, first.Items.Count);

        var all = first.Items.ToList();
        for (var page = 2; page <= first.TotalPages; page++)
            all.AddRange((await Send(new GetCitationsPageQuery(PageNumber: page, PageSize: 2))).Items);

        Assert.Equal(ours.OrderBy(x => x), all.Select(c => c.Id).OrderBy(x => x));
        Assert.Equal(all.Select(c => c.RecordNumber).OrderByDescending(x => x), all.Select(c => c.RecordNumber));
    }

    [Fact]
    public async Task CitationsPage_AppliesFiltersBeforePaging_AndSortsInTheDatabase()
    {
        await CreateCitationAsync("Speeding 45 in a 30", new DateTime(2026, 5, 1, 22, 0, 0), "CT-1");
        await CreateCitationAsync("Ran red light", new DateTime(2026, 5, 2, 8, 0, 0), "CT-2", issued: true);
        await CreateCitationAsync("SPEEDING school zone", new DateTime(2026, 5, 3, 9, 0, 0), "CT-3", issued: true);

        var speeding = await Send(new GetCitationsPageQuery(DescriptionContains: "speeding",
            SortField: CitationListSortFields.IssueDate, SortDescending: false));
        Assert.Equal(["CT-1", "CT-3"], speeding.Items.Select(c => c.CitationNum));

        var firstDay = await Send(new GetCitationsPageQuery(IssuedFrom: new DateTime(2026, 5, 1), IssuedTo: new DateTime(2026, 5, 1)));
        Assert.Equal("CT-1", firstDay.Items.Single().CitationNum);

        var issued = await Send(new GetCitationsPageQuery(IsIssued: true, SortField: CitationListSortFields.CitationNum, SortDescending: false));
        Assert.Equal(["CT-2", "CT-3"], issued.Items.Select(c => c.CitationNum));

        var pending = await Send(new GetCitationsPageQuery(IsIssued: false));
        Assert.Equal("CT-1", pending.Items.Single().CitationNum);
    }

    [Fact]
    public async Task CitationsPage_RejectsAnUnknownSortColumn() =>
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetCitationsPageQuery(SortField: "defendant")));
}
