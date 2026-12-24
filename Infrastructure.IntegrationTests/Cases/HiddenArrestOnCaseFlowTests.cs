using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Cases.Queries.GetCasesPage;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// What a report and its case tell of an arrest or a citation on the report that the reader may not open (roadmap 1.3, D17; roadmap 1.20,
/// before PR 7b; 3.3 D25). The times on the case, its place in the "To file" queue and the queue's counts are worked out from the arrests the
/// reader may open. A sealed arrest or citation is left out for everybody: of the report's counts, of the case's times and of the check that
/// holds a report open.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    /// <summary>A supervisor who took no part in any report, case or arrest, so that nobody's part opens one to them.</summary>
    private static readonly Guid QueueReader = Guid.NewGuid();

    private void AsQueueReader(params string[] withheld)
    {
        ActAs(QueueReader, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        _actor.Withheld = [.. withheld];
    }

    /// <summary>Reads every arrest that carries no mark: neither the restricted permissions nor the custodian's.</summary>
    private void AsUnprivilegedQueueReader() =>
        AsQueueReader(Permissions.RestrictedSensitive, Permissions.RestrictedJuvenile, Permissions.RestrictedInternal, Permissions.RestrictedSealed);

    private void AsCustodian() => ActAsWithPermissions(QueueReader, AgencyA, Permissions.All, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);

    /// <summary>Writes the record's mark in a save of its own, as the stamper or a court order's line does; <see cref="RecordRestrictions.None"/> takes it off.</summary>
    private async Task MarkAsync(string recordType, Guid recordId, RecordRestrictions marks)
    {
        await using var db = CreateDb();
        if (await db.Set<RestrictedRecord>().SingleOrDefaultAsync(r => r.RecordId == recordId) is not { } mark)
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(recordId, JurisdictionId, AgencyA, recordType, marks, DateTime.UtcNow));
        else if (marks == RecordRestrictions.None)
            db.Set<RestrictedRecord>().Remove(mark);
        else
            mark.Set(marks, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    private int _arrested;

    /// <summary>An arrest of a new person on the report, made so many hours ago.</summary>
    private async Task<(Guid Id, Guid NameId, DateTime AtUtc)> ArrestOnReportAsync(Guid incidentId, int hoursAgo)
    {
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await using var db = CreateDb();
        var name = new Name(JurisdictionId, AgencyA, NameTypes.Person, "ARRESTED", $"PERSON{++_arrested}", null, null, null,
            new DateTime(1985, 1, 1).AddDays(_arrested), null, null, 70, 180, null, null, null, null, null, null, null, true, null);
        db.Names.Add(name);
        // The agency's wall-clock time (Central by default), as an arrest is entered.
        var atUtc = DateTime.UtcNow.AddHours(-hoursAgo);
        var arrestedAt = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(atUtc, AgencyTimeZone.FromConfigValue(null)), DateTimeKind.Unspecified);
        var arrest = new Arrest(JurisdictionId, AgencyA, name.Id, arrestedAt, _numbers.Next("A26-"), incidentId);
        db.Arrests.Add(arrest);
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrest.Id, ReportingOfficer));
        await db.SaveChangesAsync();
        return (arrest.Id, name.Id, atUtc);
    }

    private async Task<Guid[]> QueueAsync(CaseQueue queue = CaseQueue.Filing) => [.. (await Send(new GetCasesQuery(queue))).Select(c => c.Id)];

    private async Task<(int ToFile, int? Overdue)> FilingCountsAsync()
    {
        var counts = await Send(new GetCaseQueueCountsQuery());
        return (counts.ToFile, counts.ToFileInCustodyOverdue);
    }

    /// <summary>The case's row, the same in the list of every case, and on the case's own page.</summary>
    private async Task<CaseListItemDto> CaseRowAsync(Guid caseId, long incidentNumber)
    {
        var listed = Assert.Single(await Send(new GetCasesQuery(CaseQueue.All)), c => c.Id == caseId);
        var page = (await Send(new GetCaseByIncidentQuery(incidentNumber)))!.Summary;
        Assert.Equal(
            (listed.UnfiledArrestAtUtc, listed.FilingInCustodySinceUtc, listed.DaysInCustodyUnfiled, listed.IsInCustodyFilingOverdue),
            (page.UnfiledArrestAtUtc, page.FilingInCustodySinceUtc, page.DaysInCustodyUnfiled, page.IsInCustodyFilingOverdue));
        return listed;
    }

    [Theory]
    [InlineData(RecordRestrictions.Sensitive, Permissions.RestrictedSensitive)]
    [InlineData(RecordRestrictions.Juvenile, Permissions.RestrictedJuvenile)]
    public async Task A_case_gives_no_time_of_an_arrest_the_reader_may_not_open(RecordRestrictions mark, string permission)
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var hidden = await ArrestOnReportAsync(incident.Id, hoursAgo: 50);
        await MarkAsync(RestrictableRecordTypes.Arrest, hidden.Id, mark);

        // It is the one arrest to file: the case is in no queue of theirs, and says no time.
        AsUnprivilegedQueueReader();
        Assert.Null(await Send(new GetArrestByIdQuery(hidden.Id)));
        Assert.Empty(await QueueAsync());
        Assert.Equal((0, 0), await FilingCountsAsync());
        var row = await CaseRowAsync(caseId, incident.RecordNumber);
        Assert.Equal(((DateTime?)null, false, (bool?)false), (row.UnfiledArrestAtUtc, row.ToFile, row.IsInCustodyFilingOverdue));

        // Whoever may open such records is told, as before.
        AsQueueReader();
        _actor.Permissions = RolePermissions.For(RoleNames.InvestigationsSupervisor).Union(RolePermissions.For(RoleNames.Supervisor)).Append(permission).ToHashSet();
        Assert.Equal([caseId], await QueueAsync());
        Assert.Equal(1, (await FilingCountsAsync()).ToFile);
        Assert.Equal(hidden.AtUtc, (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc);

        // A later one they may open is the one they are told of.
        var open = await ArrestOnReportAsync(incident.Id, hoursAgo: 5);
        await MarkAsync(RestrictableRecordTypes.Arrest, hidden.Id, mark); // the save above works the report's marks out again, from the ledger
        AsUnprivilegedQueueReader();
        Assert.Equal([caseId], await QueueAsync());
        Assert.Equal(1, (await FilingCountsAsync()).ToFile);
        Assert.Equal(open.AtUtc, (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc);
    }

    [Fact]
    public async Task The_order_and_the_pages_of_To_file_tell_nothing_of_an_arrest_the_reader_may_not_open()
    {
        var (first, firstCase) = await AssignedToDetectiveAAsync();
        var (second, secondCase) = await AssignedToDetectiveAAsync();
        var (third, thirdCase) = await AssignedToDetectiveAAsync();
        // The first case is the most urgent by an arrest that is hidden, and the least by the other. The third is there by a hidden one alone.
        var hidden = await ArrestOnReportAsync(first.Id, hoursAgo: 60);
        await ArrestOnReportAsync(first.Id, hoursAgo: 5);
        await ArrestOnReportAsync(second.Id, hoursAgo: 30);
        var alone = await ArrestOnReportAsync(third.Id, hoursAgo: 40);
        await MarkAsync(RestrictableRecordTypes.Arrest, hidden.Id, RecordRestrictions.Sensitive);
        await MarkAsync(RestrictableRecordTypes.Arrest, alone.Id, RecordRestrictions.Sensitive);

        AsUnprivilegedQueueReader();
        Assert.Equal([secondCase, firstCase], await QueueAsync());
        Assert.Equal(2, (await FilingCountsAsync()).ToFile);
        var pages = new[] { await Send(new GetCasesPageQuery(CaseQueue.Filing, PageNumber: 1, PageSize: 1)), await Send(new GetCasesPageQuery(CaseQueue.Filing, PageNumber: 2, PageSize: 1)) };
        Assert.All(pages, p => Assert.Equal(2, p.TotalCount));
        Assert.Equal([secondCase, firstCase], pages.Select(p => Assert.Single(p.Items).Id));
        // A number they were given still comes first, as in every queue.
        Assert.Equal(firstCase, Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing, Search: first.IncidentNum))).Id);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Filing, Search: third.IncidentNum)));

        AsCustodian();
        Assert.Equal([firstCase, thirdCase, secondCase], await QueueAsync());
    }

    [Fact]
    public async Task A_draft_filing_gives_no_time_in_custody_from_an_arrest_the_reader_may_not_open()
    {
        var s = await FilingSetupAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseFilingInCustodyDays, "1"));
            await db.SaveChangesAsync();
        }
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await StartFilingAsync(s);
        await MarkAsync(RestrictableRecordTypes.Arrest, s.ArrestId, RecordRestrictions.Sensitive);

        AsUnprivilegedQueueReader();
        // The draft is the case's own, so the case is still to file, and nobody on it is overdue.
        Assert.Equal((1, 0), await FilingCountsAsync());
        var row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal((1, (DateTime?)null, (int?)null, (bool?)false),
            (row.FilingDraftCount, row.FilingInCustodySinceUtc, row.DaysInCustodyUnfiled, row.IsInCustodyFilingOverdue));
        Assert.Null((await CaseRowAsync(s.CaseId, s.Incident.RecordNumber)).FilingInCustodySinceUtc);

        AsCustodian();
        Assert.Equal((1, 1), await FilingCountsAsync());
        row = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Filing)));
        Assert.Equal((2, (bool?)true), (row.DaysInCustodyUnfiled, row.IsInCustodyFilingOverdue));
    }

    [Fact]
    public async Task A_sealed_arrest_or_citation_is_in_no_count_and_no_clock_until_the_seal_is_lifted()
    {
        var (incident, caseId) = await AssignedToDetectiveAAsync();
        var (_, citationId) = await LinkDraftArrestAndCitationAsync(incident);
        var arrest = await ArrestOnReportAsync(incident.Id, hoursAgo: 50);

        async Task AssertToldAsync(int arrests, int citations, DateTime? unfiled)
        {
            foreach (var act in new[] { AsUnprivilegedQueueReader, AsCustodian })
            {
                act();
                await AssertLinkedCountsAsync(incident, arrests, citations);
                Assert.Equal(unfiled, (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc);
            }
        }
        AsUnprivilegedQueueReader();
        var another = (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc;
        Assert.Equal(arrest.AtUtc, another);
        await AssertToldAsync(2, 1, arrest.AtUtc);

        // Left out for the custodian of records too: the row is one for everybody.
        await MarkAsync(RestrictableRecordTypes.Arrest, arrest.Id, RecordRestrictions.Sealed);
        await MarkAsync(RestrictableRecordTypes.Citation, citationId, RecordRestrictions.Sealed);
        AsCustodian();
        var left = (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc;
        Assert.True(left > arrest.AtUtc);
        await AssertToldAsync(1, 0, left);

        // Neither what happens on the report since nor the rebuild counts them again.
        await Publish(new Modules.Records.Domain.DomainEvents.ArrestSoftDeletedDomainEvent(arrest.Id, Sergeant));
        await AssertToldAsync(1, 0, left);
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        await AssertToldAsync(1, 0, left);

        // With the seal lifted, beside another mark or with none left, they count again.
        await MarkAsync(RestrictableRecordTypes.Citation, citationId, RecordRestrictions.None);
        await MarkAsync(RestrictableRecordTypes.Arrest, arrest.Id, RecordRestrictions.Sensitive);
        AsCustodian();
        await AssertLinkedCountsAsync(incident, 2, 1);
        Assert.Equal(arrest.AtUtc, (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc);
        AsUnprivilegedQueueReader();
        await AssertLinkedCountsAsync(incident, 2, 1);
        Assert.Equal(left, (await CaseRowAsync(caseId, incident.RecordNumber)).UnfiledArrestAtUtc);
    }

    [Fact]
    public async Task The_reports_in_order_of_arrests_are_not_placed_by_a_sealed_one()
    {
        var one = await CreateOpenIncidentAsync();
        var two = await CreateOpenIncidentAsync();
        await ArrestOnReportAsync(one.Id, hoursAgo: 10);
        var arrests = new[] { await ArrestOnReportAsync(two.Id, hoursAgo: 10), await ArrestOnReportAsync(two.Id, hoursAgo: 11) };

        async Task<Guid[]> OrderedAsync() =>
            [.. (await Send(new GetIncidentsPageQuery(SortField: IncidentListSortFields.Arrests))).Page.Items.Where(i => i.ArrestCount > 0).Select(i => i.Id)];
        AsUnprivilegedQueueReader();
        Assert.Equal([two.Id, one.Id], await OrderedAsync());
        foreach (var arrest in arrests)
            await MarkAsync(RestrictableRecordTypes.Arrest, arrest.Id, RecordRestrictions.Sealed);
        AsUnprivilegedQueueReader();
        Assert.Equal([one.Id], await OrderedAsync());
    }

    [Fact]
    public async Task A_sealed_arrest_or_citation_neither_holds_a_report_open_nor_changes_a_refusal()
    {
        var incident = await CreateOpenIncidentAsync();
        var (arrestId, citationId) = await LinkDraftArrestAndCitationAsync(incident);

        // Not sealed, they hold it open: for a mark the closer does not qualify for, in words that name no type.
        await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Sensitive);
        AsUnprivilegedQueueReader();
        Assert.Equal(Modules.Records.Domain.DomainInvariants.IncidentClose.WithheldLinkedRecords.Code,
            (await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id)))).Code);

        // The arrest sealed: the refusal is the one for the citation alone, as if there were no arrest.
        await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Sensitive | RecordRestrictions.Sealed);
        AsUnprivilegedQueueReader();
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id)));
        Assert.Contains("citation", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("arrest", refused.Message, StringComparison.OrdinalIgnoreCase);
        AsCustodian();
        Assert.Equal(refused.Message, (await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id)))).Message);

        // Both sealed: nothing is left that is unfinished.
        await MarkAsync(RestrictableRecordTypes.Citation, citationId, RecordRestrictions.Sealed);
        AsUnprivilegedQueueReader();
        await Send(new CloseIncidentCommand(incident.Id));
        await using var db = CreateDb();
        Assert.Equal(RecordStatus.Closed, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident.Id).Select(i => i.Status).SingleAsync());
    }
}
