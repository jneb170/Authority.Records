using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.RecordNumbering;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.RecordNumbering;

/// <summary>
/// The clerk's list of numbers that two or more records share (roadmap 3.10): every one of them with its records, and nothing of a record the clerk may not open, not
/// even that there is one.
/// </summary>
public sealed class DuplicateNumberListTests : MasterIndexHarness
{
    private static readonly DateTime When = new(2026, 7, 14, 22, 40, 0);
    private static readonly Guid Clerk = Guid.NewGuid();

    [Fact]
    public async Task Each_shared_number_is_listed_with_the_records_that_have_it_the_first_leading()
    {
        var arrests = await ArrestsAsync(" 26-1", "26-1", "26-2");
        var citations = await CitationsAsync("26-1", "26-1", "CT-9", "ct-9", "CT-8");
        await SyncAsync();
        ActAsClerk();

        var page = (await Send(new GetDuplicateNumbersQuery())).Page;

        Assert.Equal(["Arrest", "Citation", "Citation"], page.Items.Select(n => n.RecordType));
        Assert.Equal([arrests[0], arrests[1]], page.Items[0].Records.Select(r => r.Id));
        Assert.Equal([citations[0], citations[1]], page.Items[1].Records.Select(r => r.Id));
        Assert.Equal([citations[2], citations[3]], page.Items[2].Records.Select(r => r.Id));
        Assert.Equal((" 26-1", new DateOnly(2026, 7, 14), "Draft"), (page.Items[0].Records[0].Number, page.Items[0].Records[0].On, page.Items[0].Records[0].Status));
        Assert.Equal(["CT-9", "ct-9"], page.Items[2].Records.Select(r => r.Number));
        Assert.Equal("Draft", page.Items[2].Records[0].Status);
        Assert.Equal(3, page.TotalCount);
        Assert.Equal([2, 2, 2], page.Items.Select(n => n.RecordCount));
        // A page counts numbers, and never splits one.
        var second = (await Send(new GetDuplicateNumbersQuery(2, 2))).Page;
        Assert.Equal((3, 2, citations[2]), (second.TotalCount, second.PageNumber, Assert.Single(second.Items).Records[0].Id));
    }

    [Fact]
    public async Task A_record_the_clerk_may_not_open_is_not_there_nor_a_number_only_it_shares()
    {
        var arrests = await ArrestsAsync("26-1", "26-1", "26-2", "26-2", "26-2", "26-3", "26-3");
        await using (var db = CreateDb())
        {
            foreach (var hidden in new[] { arrests[0], arrests[2] })
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(hidden, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest,
                    RecordRestrictions.Sensitive, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        await Send(new SoftDeleteArrestCommand(arrests[5]));
        await SyncAsync();
        ActAsClerk();

        var page = (await Send(new GetDuplicateNumbersQuery())).Page;

        Assert.Equal(1, page.TotalCount);
        Assert.Equal([arrests[3], arrests[4]], Assert.Single(page.Items).Records.Select(r => r.Id));
        // The audit row names the records it listed, and no other.
        Assert.Equal([arrests[3], arrests[4]], (await Send(new GetDuplicateNumbersQuery())).GetAuditSubjects().Select(s => s.RecordId!.Value));
    }

    [Fact]
    public async Task A_role_that_corrects_only_its_own_records_lists_only_those()
    {
        await ArrestsAsync("26-1", "26-1");
        await SyncAsync();
        ActAs(Clerk, AgencyA);
        // They read the whole agency's records and may correct their own, which these are not.
        HashSet<string> held =
            [Permissions.IncidentCorrectNumber, Permissions.RecordsRead, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead];
        ActWith(held);
        Assert.Single((await Send(new GetDuplicateNumbersQuery())).Page.Items);
        ActWith(held, new Dictionary<string, PermissionScope> { [Permissions.IncidentCorrectNumber] = PermissionScope.Own });
        Assert.Empty((await Send(new GetDuplicateNumbersQuery())).Page.Items);
    }

    [Fact]
    public async Task Of_a_number_that_very_many_have_the_first_records_are_shown_with_how_many_there_are()
    {
        var citations = await CitationsAsync([.. Enumerable.Repeat("NONE", GetDuplicateNumbersHandler.MostRecords + 2)]);
        await SyncAsync();
        ActAsClerk();

        var shared = Assert.Single((await Send(new GetDuplicateNumbersQuery())).Page.Items);

        Assert.Equal(citations.Length, shared.RecordCount);
        Assert.Equal(citations.Take(GetDuplicateNumbersHandler.MostRecords), shared.Records.Select(r => r.Id));
        // The longest page names no more records than its audit row holds.
        Assert.True(ListPaging.MaxPageSize * GetDuplicateNumbersHandler.MostRecords <= AuditBehavior<object, object>.MaxListSubjects);
    }

    [Fact]
    public async Task Another_agencys_shared_numbers_are_that_agencys()
    {
        ActAs(UserB, AgencyB);
        await ArrestsAsync("26-1", "26-1");
        await SyncAsync();
        ActAsClerk();

        Assert.Empty((await Send(new GetDuplicateNumbersQuery())).Page.Items);
    }

    [Fact]
    public async Task Only_who_may_correct_a_reports_number_reads_the_list()
    {
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Officer);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetDuplicateNumbersQuery()));
    }

    private void ActAsClerk()
    {
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Records);
    }

    private async Task<Guid[]> ArrestsAsync(params string[] numbers)
    {
        var name = await CreateNameAsync("DOYLE", "SAM");
        await using var db = CreateDb();
        var arrests = numbers.Select((_, i) => new ArrestFactory().Create(JurisdictionId, Acting.AgencyId, name, When.AddMinutes(i), $"A{i}", null)).ToArray();
        foreach (var arrest in arrests)
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }
        // As nothing refused before there was a list.
        for (var i = 0; i < numbers.Length; i++)
        {
            var (id, number) = (arrests[i].Id, numbers[i]);
            await db.Arrests.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, number));
            await db.ArrestReadModels.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArrestNum, number));
        }
        return [.. arrests.Select(a => a.Id)];
    }

    private async Task<Guid[]> CitationsAsync(params string[] numbers)
    {
        await using var db = CreateDb();
        var citations = numbers.Select((_, i) => new Citation(JurisdictionId, Acting.AgencyId, "Speeding", When.AddMinutes(i), $"C{i}")).ToArray();
        foreach (var citation in citations)
        {
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
        }
        for (var i = 0; i < numbers.Length; i++)
        {
            var (id, number) = (citations[i].Id, numbers[i]);
            await db.Citations.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.CitationNum, number));
            await db.CitationReadModels.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.CitationNum, number));
        }
        return [.. citations.Select(c => c.Id)];
    }

    private async Task SyncAsync()
    {
        await using var db = CreateDb();
        await RecordNumberList.SyncAsync(db, CancellationToken.None);
    }
}
