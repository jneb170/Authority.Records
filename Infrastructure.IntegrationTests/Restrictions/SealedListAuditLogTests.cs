using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// What the audit log tells whoever is no custodian of records of a list, an export or a read of the log itself that had to do with a sealed
/// record (roadmap 1.20; 3.3 D25).
/// </summary>
public sealed class SealedListAuditLogTests : AuditLogOfRecordsHarness
{
    private async Task<(Guid Id, long Number)> ReportAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var id = await CreateIncidentAsync();
        await using var db = CreateDb();
        return (id, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == id).Select(i => i.RecordNumber).SingleAsync());
    }

    private async Task SaveAsync(params AuditLogReadModel[] rows)
    {
        await using var db = CreateDb();
        db.AuditLogReadModels.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task<List<AuditEntrySubjectReadModel>> LinesAsync(Guid rowId)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.Id == rowId).SelectMany(r => r.Subjects).OrderBy(s => s.Ordinal).ToListAsync();
    }

    /// <summary>
    /// The list is filed under the newest report, which stays open. The one read before the seal keeps its text for everybody, and once the
    /// seal is lifted so does the other.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_list_that_had_a_record_on_it_after_it_was_sealed_reads_as_a_sealed_records(bool seesNames)
    {
        await PseudonymInForceAsync();
        var closed = await ReportAsync();
        var open = await ReportAsync();
        async Task<AuditLogEntryDto> ListedAsync(int pageSize)
        {
            AsCustodian();
            Assert.Equal(3, (await Send(new GetIncidentsPageQuery(PageSize: pageSize))).Page.TotalCount);
            var row = (await RowsAsync()).First(r => r.EventType == nameof(GetIncidentsPageQuery));
            Assert.Equal((AuditSubjects.Incident, open.Number, "Listed (GetIncidentsPage): 3 results."), (row.RecordType, row.RecordNumber, row.Message));
            return row;
        }
        var before = await ListedAsync(25);
        await SealAsync(AuditSubjects.Incident, closed.Id);
        var after = await ListedAsync(50); // the same list again, seconds later, would write no row of its own
        Assert.NotEqual(before.Id, after.Id);
        Assert.Equal([AuditSubjects.Incident, AuditSubjects.Incident, AuditSubjects.Incident], (await LinesAsync(before.Id)).Select(s => s.RecordType));
        Assert.Equal((AuditSubjects.SealedRecord, closed.Id, null, 3),
            (await LinesAsync(after.Id)).Skip(3).Select(s => (s.RecordType, s.RecordId!.Value, s.RecordNumber, s.Ordinal)).Single());

        void AsReader() => AsReaderWithout(seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym]);
        AsReader();
        var shown = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.Equal((before.Message, before.Payload, before.RecordNumber, false),
            (shown[before.Id].Message, shown[before.Id].Payload, shown[before.Id].RecordNumber, shown[before.Id].RecordRestricted));
        AssertSealed(after, shown[after.Id]);

        // Found by who and when, and by nothing the page leaves out of it.
        Assert.Contains(await RowsAsync(new(UserId: Custodian)), r => r.Id == after.Id);
        foreach (var asked in (AuditLogSearchRequest[])
                 [
                     new(RecordType: AuditSubjects.Incident), new(ActionType: after.ActionType), new(CorrelationId: after.CorrelationId), new(SearchText: "3 results"),
                     new(SortField: AuditLogSortFields.RecordType), new(SortField: AuditLogSortFields.ActionType), new(SortField: AuditLogSortFields.EventType),
                     new(RecordNumber: open.Number), new(RecordNumber: open.Number, SubjectRecordType: AuditSubjects.Incident),
                     new(RecordNumber: closed.Number), new(RecordNumber: closed.Number, SubjectRecordType: AuditSubjects.Incident),
                 ])
        {
            var rows = await RowsAsync(asked);
            Assert.DoesNotContain(rows, r => r.Id == after.Id);
            if (asked.CorrelationId is null)
                Assert.Equal(asked.RecordNumber != closed.Number, rows.Any(r => r.Id == before.Id));
        }

        await SealAsync(AuditSubjects.Incident, closed.Id, sealedNow: false);
        var lifted = (await RowsAsync()).Single(r => r.Id == after.Id);
        Assert.Equal((after.Message, after.Payload, after.RecordNumber, false), (lifted.Message, lifted.Payload, lifted.RecordNumber, lifted.RecordRestricted));
    }

    /// <summary>A list's row is filed under the first record on it, with its number and type: where that is the sealed one, the row is one about it, whenever it was written.</summary>
    [Fact]
    public async Task A_list_filed_under_a_record_reads_as_a_sealed_records_even_from_before_the_seal()
    {
        await ReportAsync();
        var closed = await ReportAsync();
        AsCustodian();
        await Send(new GetIncidentsPageQuery());
        var before = (await RowsAsync()).First(r => r.EventType == nameof(GetIncidentsPageQuery));
        Assert.Equal((AuditSubjects.Incident, closed.Number), (before.RecordType, before.RecordNumber));
        await SealAsync(AuditSubjects.Incident, closed.Id);

        AsReaderWithout(Permissions.RestrictedSealed);
        AssertSealed(before, (await RowsAsync()).Single(r => r.Id == before.Id));
        foreach (var asked in (AuditLogSearchRequest[])[new(RecordType: AuditSubjects.Incident), new(ActionType: before.ActionType), new(RecordNumber: closed.Number)])
            Assert.DoesNotContain(await RowsAsync(asked), r => r.Id == before.Id);
    }

    /// <summary>
    /// A list export leaves a sealed record out, for the custodian too (3.3 B9): nothing of it is opened, and no row of that export reads as a
    /// sealed record's. Nor do the rows of one made before the seal, which say how many records it had twice: on its own row, and on the row
    /// of the entry in the output log that the same request wrote.
    /// </summary>
    [Fact]
    public async Task An_export_made_after_the_seal_leaves_the_record_out_and_no_row_of_it_reads_as_a_sealed_records()
    {
        var closed = await ReportAsync();
        await ReportAsync();
        async Task<List<AuditLogEntryDto>> ExportedAsync(string rows)
        {
            AsCustodian();
            await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()));
            var row = (await RowsAsync(new(Category: AuditCategories.Export))).First(r => r.EventType == nameof(ExportIncidentListCommand));
            var all = (await RowsAsync(new(CorrelationId: row.CorrelationId))).ToList();
            // No opening of a sealed record beside it: the export read none.
            Assert.Equal([nameof(ExportIncidentListCommand)], all.Where(r => r.Category != AuditCategories.Change).Select(r => r.EventType));
            Assert.Single(all, r => r.Category == AuditCategories.Change && r.Message.Contains(rows, StringComparison.Ordinal));
            return all;
        }
        var before = await ExportedAsync("2 rows");
        await SealAsync(AuditSubjects.Incident, closed.Id);
        var after = await ExportedAsync("1 row");
        Assert.NotEqual(before[0].CorrelationId, after[0].CorrelationId);

        AsReaderWithout(Permissions.RestrictedSealed);
        var shown = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(before.Concat(after), r => Assert.Equal((r.Message, r.Payload, false), (shown[r.Id].Message, shown[r.Id].Payload, shown[r.Id].RecordRestricted)));
        foreach (var export in new[] { before, after })
            Assert.Equal(export.Count, (await RowsAsync(new(CorrelationId: export[0].CorrelationId))).Count);
    }

    /// <summary>Whatever a list has of a sealed record marks it: the record by its number alone, a case or a citation of one, the first line or the only one.</summary>
    [Fact]
    public async Task A_list_is_marked_by_every_record_and_part_on_it_and_by_none_that_is_not_sealed()
    {
        var open = await ReportAsync();
        var records = await OfOneNumberAsync();
        var report = records[AuditSubjects.Incident];
        Guid caseId;
        await using (var db = CreateDb())
        {
            var opened = CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == report.Id), UserA, DateTime.UtcNow);
            db.Add(opened);
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(records[AuditSubjects.Citation].Id, JurisdictionId, AgencyA, AuditSubjects.Citation,
                RecordRestrictions.Sensitive, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
            caseId = opened.Id;
        }
        await SealAsync(AuditSubjects.Incident, report.Id);
        await SealAsync(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Id);

        var first = new AuditSubject(AuditSubjects.Incident, open.Id, open.Number);
        AuditLogReadModel Listed(params AuditSubject[] on) => Logged(AuditKind.List, nameof(AuditKind.List), "Listed", on);
        var ofCase = AuditSubject.ById(AuditSubjects.Case, caseId);
        var byNumber = AuditSubject.ByNumber(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Number);
        var marked = new Dictionary<AuditLogReadModel, Guid[]>
        {
            [Listed(first, ofCase)] = [report.Id],
            [Listed(ofCase)] = [report.Id],
            [Listed(first, byNumber, ofCase)] = [report.Id, records[AuditSubjects.Arrest].Id],
            [Listed(byNumber)] = [records[AuditSubjects.Arrest].Id],
            [Listed(first, AuditSubject.ById(AuditSubjects.Citation, records[AuditSubjects.Citation].Id))] = [],
            [Listed(AuditSubject.ByNumber(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Number + 1000))] = [],
            [Listed()] = [],
            // A view, a print or a change is its record's, whatever else it names.
            [Logged(AuditKind.View, nameof(AuditKind.View), "Viewed", first, ofCase)] = [],
        };
        await SaveAsync([.. marked.Keys]);
        AsReaderWithout(Permissions.RestrictedSealed);
        var shown = (await RowsAsync(new(UserId: Custodian))).ToDictionary(r => r.Id);
        foreach (var (row, by) in marked)
        {
            var lines = await LinesAsync(row.Id);
            Assert.Equal(by.Order(), lines.Where(s => s.RecordType == AuditSubjects.SealedRecord).Select(s => s.RecordId!.Value).Order());
            Assert.Equal(lines.Count, lines.Select(s => s.Ordinal).Distinct().Count());
            Assert.Equal(by.Length > 0, shown[row.Id].RecordType == AuditLogQueryExecutor.SealedRecordType);
        }

        // Of two sealed records on a list, one is enough.
        var ofBoth = marked.Single(m => m.Value.Length == 2).Key.Id;
        await SealAsync(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Id, sealedNow: false);
        Assert.Equal(AuditLogQueryExecutor.SealedRecordType, (await RowsAsync()).Single(r => r.Id == ofBoth).RecordType);
        await SealAsync(AuditSubjects.Incident, report.Id, sealedNow: false);
        Assert.Equal((AuditSubjects.Incident, open.Number), (await RowsAsync()).Where(r => r.Id == ofBoth).Select(r => (r.RecordType, r.RecordNumber!.Value)).Single());
    }

    /// <summary>
    /// A NIBRS file is handed out as it was made (D24): who downloads one again reads their own row as they would any, and is not told by it that
    /// a report in the file was sealed since. Somebody else, who reads the log, is told that and not which file.
    /// </summary>
    [Fact]
    public async Task What_the_reader_listed_or_downloaded_themselves_does_not_tell_them_that_a_record_in_it_is_sealed()
    {
        var (open, closed) = (await ReportAsync(), await ReportAsync());
        await SealAsync(AuditSubjects.Incident, closed.Id);
        AuditLogReadModel Of(AuditKind kind, Guid user, Guid request, params AuditSubject[] on) =>
            AuditLogReadModel.CreateAccess(Entry(kind, kind.ToString(), "Downloaded", on) with { UserId = user, CorrelationId = request }, "Somebody");
        AuditSubject[] both = [new(AuditSubjects.Incident, open.Id, open.Number), new(AuditSubjects.Incident, closed.Id, closed.Number)];
        var (mine, theirs) = (Guid.NewGuid(), Guid.NewGuid());
        AuditLogReadModel[] own = [Of(AuditKind.Export, Reader, mine, both), Of(AuditKind.Change, Reader, mine)];
        AuditLogReadModel[] others = [Of(AuditKind.Export, Custodian, theirs, both), Of(AuditKind.Change, Custodian, theirs)];
        await SaveAsync([.. own, .. others]);

        AsReaderWithout(Permissions.RestrictedSealed);
        var shown = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(own, r => Assert.Equal(("Searched.", r.RecordType, false), (shown[r.Id].Message, shown[r.Id].RecordType, shown[r.Id].RecordRestricted)));
        Assert.All(others, r => Assert.Equal(AuditLogQueryExecutor.SealedRecordType, shown[r.Id].RecordType));
        foreach (var by in (AuditLogSearchRequest[])[new(ActionType: nameof(AuditKind.Export)), new(RecordNumber: open.Number), new(CorrelationId: mine), new(SearchText: "Searched.")])
        {
            var rows = (await RowsAsync(by)).Select(r => r.Id).ToList();
            Assert.Contains(own[0].Id, rows);
            Assert.All(others, r => Assert.DoesNotContain(r.Id, rows));
        }
        // By the sealed one's number neither is found: it would say that the number is on that file.
        Assert.DoesNotContain(await RowsAsync(new(RecordNumber: closed.Number)), r => own.Concat(others).Any(o => o.Id == r.Id));
    }

    /// <summary>
    /// A file with a restricted record in it leaves a second row, that one was opened. For a sealed one that row alone would tell whoever took the
    /// file out: they are not given it, and what is said of the others in the file does not tell of it. To another reader both are a sealed record's.
    /// </summary>
    [Fact]
    public async Task Whoever_took_out_a_file_is_not_told_by_its_second_row_that_a_record_in_it_is_sealed()
    {
        var (withheldFromPublic, closed) = (await ReportAsync(), await ReportAsync());
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(withheldFromPublic.Id, JurisdictionId, AgencyA, AuditSubjects.Incident,
                RecordRestrictions.Nondisclosed, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        await SealAsync(AuditSubjects.Incident, closed.Id);
        AuditSubject[] both = [new(AuditSubjects.Incident, withheldFromPublic.Id, withheldFromPublic.Number), new(AuditSubjects.Incident, closed.Id, closed.Number)];
        async Task<Guid> TakeOutAsync(AuditSubject[] held)
        {
            var request = Guid.NewGuid();
            AsReaderWithout(Permissions.RestrictedSealed);
            await using var scope = Provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IRestrictedRecordAccessLog>().RecordOpenedAsync(
                new("GetFile", AuditKind.Export, JurisdictionId, AgencyA, Reader, AuditSources.Web, "203.0.113.9", "s-1", request), held, CancellationToken.None);
            await SaveAsync(AuditLogReadModel.CreateAccess(
                Entry(AuditKind.Export, nameof(AuditKind.Export), "GetFile", held) with { UserId = Reader, CorrelationId = request }, "Reader"));
            return request;
        }
        var (withSealed, without) = (await TakeOutAsync(both), await TakeOutAsync(both[..1]));

        async Task<List<(string, string, string, long?, bool)>> OfAsync(Guid request) =>
            [.. (await RowsAsync(new(CorrelationId: request))).Select(r => (r.EventType, r.RecordType, r.Message, r.RecordNumber, r.RecordRestricted)).Order()];
        AsReaderWithout(Permissions.RestrictedSealed);
        Assert.Equal(2, (await OfAsync(without)).Count);
        Assert.Equal(await OfAsync(without), await OfAsync(withSealed));
        Assert.DoesNotContain(await RowsAsync(new(UserId: Reader)), r => r.RecordType == AuditLogQueryExecutor.SealedRecordType || r.Message.Contains("Sealed", StringComparison.Ordinal));

        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Equal(3, (await RowsAsync()).Count(r => r.UserId == Reader && r.RecordType == AuditLogQueryExecutor.SealedRecordType));
        Assert.Empty(await OfAsync(withSealed));
        ActAs(Custodian, AgencyA);
        AsCustodian();
        Assert.Equal(3, (await OfAsync(withSealed)).Count);
    }

    /// <summary>
    /// The list twin of <see cref="SearchedRecordAuditLogTests.A_search_that_showed_a_victims_name_says_nothing_of_the_report_their_pseudonym_is_on"/>:
    /// the row notes the pseudonym because the list showed the true name, and that report was not on the list.
    /// </summary>
    [Fact]
    public async Task A_list_that_showed_a_victims_name_is_not_marked_by_the_sealed_report_their_pseudonym_is_on()
    {
        var (victim, report) = await PseudonymInForceAsync();
        var open = await CreateIncidentAsync();
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, open, victim, suspect));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, open, await CreateNameAsync("MARLOW", "IRIS"), suspect));
        await SealAsync(AuditSubjects.Incident, report);

        // Who lists the names opens no sealed record: to them the two people are alike.
        ActAs(UserB, AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet());
        foreach (var name in new[] { "HOLLAND", "MARLOW" })
        {
            Assert.Single((await Send(new GetNamesPageQuery(new NameSearchCriteria(NameContains: name)))).Items);
            await Send(new ExportNameListCommand(new GetNamesPageQuery(new NameSearchCriteria(NameContains: name))));
        }
        AsReaderWithout(Permissions.RestrictedSealed);
        foreach (var asked in (AuditLogSearchRequest[])[new(UserId: UserB), new(UserId: UserB, RecordType: AuditSubjects.Name)])
        {
            var rows = (await RowsAsync(asked)).Where(r => r.Category is AuditCategories.List or AuditCategories.Export).ToList();
            Assert.Equal(4, rows.Count);
            foreach (var act in rows.GroupBy(r => r.EventType))
                Assert.Single(act.Select(r => (r.RecordType, r.Message, r.RecordRestricted)).Distinct());
            Assert.All(rows, r => Assert.False(r.RecordRestricted));
            var lines = new List<string>();
            foreach (var row in rows)
                lines.AddRange((await LinesAsync(row.Id)).Select(l => l.RecordType));
            Assert.Equal(2, lines.Count(t => t == AuditSubjects.VictimPseudonym));
            Assert.DoesNotContain(AuditSubjects.SealedRecord, lines);
        }
    }

    /// <summary>The mark is not a record of the list: the report's number does not find the list that had its case, for the custodian either.</summary>
    [Fact]
    public async Task A_list_is_found_by_the_numbers_it_had_and_not_by_a_mark()
    {
        var (open, closed) = (await ReportAsync(), await ReportAsync());
        Guid caseId;
        await using (var db = CreateDb())
        {
            var opened = CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == closed.Id), UserA, DateTime.UtcNow);
            db.Add(opened);
            await db.SaveChangesAsync();
            caseId = opened.Id;
        }
        await SealAsync(AuditSubjects.Incident, closed.Id);
        var first = new AuditSubject(AuditSubjects.Incident, open.Id, open.Number);
        var ofCase = Logged(AuditKind.List, nameof(AuditKind.List), "Listed", first, AuditSubject.ById(AuditSubjects.Case, caseId));
        var ofReport = Logged(AuditKind.List, nameof(AuditKind.List), "Listed", first, new AuditSubject(AuditSubjects.Incident, closed.Id, closed.Number));
        await SaveAsync(ofCase, ofReport);

        AsCustodian();
        var found = (await RowsAsync(new(RecordNumber: closed.Number))).Select(r => r.Id).ToList();
        Assert.Contains(ofReport.Id, found);
        Assert.DoesNotContain(ofCase.Id, found);
    }

    /// <summary>
    /// A row that names a case alone, and no report, reads in the super-user's viewer as every agency's cases do, a sealed report's like an open one's, and
    /// so no filter may leave out the one and not the other: that would tell which report is sealed. In the agency's log the page itself says it.
    /// </summary>
    [Fact]
    public async Task A_sealed_reports_case_reads_as_any_case_to_a_super_user_whatever_they_filter_by()
    {
        var (open, closed) = (await ReportAsync(), await ReportAsync());
        async Task<AuditLogReadModel> ReadAsync(Guid incidentId)
        {
            await using var db = CreateDb();
            var opened = CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == incidentId), UserA, DateTime.UtcNow);
            db.Add(opened);
            await db.SaveChangesAsync();
            return Logged(AuditKind.View, nameof(AuditKind.View), "Viewed", AuditSubject.ById(AuditSubjects.Case, opened.Id));
        }
        var (ofOpen, ofClosed) = (await ReadAsync(open.Id), await ReadAsync(closed.Id));
        await SealAsync(AuditSubjects.Incident, closed.Id);
        await SaveAsync(ofOpen, ofClosed);
        // As written before rows were stamped with their report, which says it to everybody.
        await using (var db = CreateDb())
            Assert.Equal(2, await db.AuditLogReadModels.Where(r => (r.Id == ofOpen.Id || r.Id == ofClosed.Id) && r.RestrictedRecordId != null)
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.RestrictedRecordId, (Guid?)null)));

        ActAs(Reader, Guid.Empty);
        ActInRole(RoleNames.Super);
        foreach (var asked in (AuditLogSearchRequest[])[new(), new(RecordType: AuditSubjects.Case), new(Category: AuditCategories.Of(AuditKind.View))])
        {
            var rows = (await Send(new GetSuperAuditLogsQuery(Asked(asked)))).Items.ToDictionary(r => r.Id);
            Assert.All(new[] { ofOpen, ofClosed }, r => Assert.Equal(
                (AuditSubjects.Case, AuditLogQueryExecutor.RestrictedMessage, string.Empty, true),
                (rows[r.Id].RecordType, rows[r.Id].Message, rows[r.Id].Payload, rows[r.Id].RecordRestricted)));
        }

        AsReaderWithout(Permissions.RestrictedSealed);
        Assert.Equal(AuditLogQueryExecutor.SealedRecordType, (await RowsAsync()).Single(r => r.Id == ofClosed.Id).RecordType);
        var ofCases = (await RowsAsync(new(RecordType: AuditSubjects.Case))).Select(r => r.Id).ToList();
        Assert.Contains(ofOpen.Id, ofCases);
        Assert.DoesNotContain(ofClosed.Id, ofCases);
    }

    /// <summary>
    /// Whoever reads the log by a sealed record's number leaves the number on their row. It is masked like any other row about the record, whenever
    /// it was written; what the reader typed themselves is not, or typing one number after another would tell which are sealed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_read_of_the_log_by_a_sealed_records_number_reads_as_a_sealed_records_but_to_who_made_it(bool withType)
    {
        var records = await OfOneNumberAsync();
        var (type, closed) = (AuditSubjects.Arrest, records[AuditSubjects.Arrest]);
        var asked = new AuditLogSearchRequest(RecordNumber: closed.Number, SubjectRecordType: withType ? type : null);
        async Task<AuditLogEntryDto> ReadByAsync(AuditLogSearchRequest by)
        {
            await RowsAsync(by);
            var mine = (await RowsAsync(new(Category: AuditCategories.AuditRead))).First();
            Assert.Contains($"\"RecordNumber\":{by.RecordNumber}", mine.Payload.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            return mine;
        }
        AsCustodian();
        var before = await ReadByAsync(asked);
        await SealAsync(type, closed.Id);
        var after = await ReadByAsync(asked);
        var ofOpen = await ReadByAsync(new(RecordNumber: closed.Number + 1000));
        var ofAnotherType = await ReadByAsync(new(RecordNumber: closed.Number, SubjectRecordType: AuditSubjects.Vehicle));
        // One that was refused, or that the browser gave up on, keeps what was asked under what went wrong.
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetJurisdictionAuditLogsQuery(asked with { SearchText = "without dates" })));
        var refused = (await RowsAsync(new(Category: AuditCategories.AuditRead, Outcome: AuditOutcomes.Rejected))).Single();
        Assert.Contains("\"Criteria\":{\"Request\"", refused.Payload.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        // In another agency the number is no report's, arrest's or citation's.
        var elsewhere = AuditLogReadModel.CreateAccess(
            Entry(AuditKind.View, nameof(AuditKind.View), nameof(GetJurisdictionAuditLogsQuery)) with
            {
                Category = AuditCategories.AuditRead, AgencyId = AgencyB, Payload = after.Payload,
            }, "Custodian");
        await SaveAsync(elsewhere);

        AsReaderWithout(Permissions.RestrictedSealed);
        var own = await ReadByAsync(asked);
        var shown = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(new[] { before, after, refused }, r => AssertSealed(r, shown[r.Id]));
        Assert.All(new[] { ofOpen, ofAnotherType, own }, r => Assert.Equal((r.Message, r.Payload, r.EventType, false),
            (shown[r.Id].Message, shown[r.Id].Payload, shown[r.Id].EventType, shown[r.Id].RecordRestricted)));

        foreach (var by in (AuditLogSearchRequest[])
                 [
                     new(ActionType: after.ActionType), new(SearchText: "GetJurisdictionAuditLogs"),
                     new(SortField: AuditLogSortFields.EventType), new(CorrelationId: after.CorrelationId),
                 ])
        {
            var rows = (await RowsAsync(by)).Select(r => r.Id).ToList();
            Assert.All(new[] { before, after, refused }, r => Assert.DoesNotContain(r.Id, rows));
            Assert.Equal(by.CorrelationId is null, rows.Contains(own.Id));
        }

        // The super-user's viewer reads every agency's rows, and is no custodian of any.
        ActAs(Guid.NewGuid(), Guid.Empty);
        ActInRole(RoleNames.Super);
        var all = (await Send(new GetSuperAuditLogsQuery(Asked()))).Items.ToDictionary(r => r.Id);
        Assert.All(new[] { before, after, refused, own }, r => Assert.Equal(AuditLogQueryExecutor.SealedRecordType, all[r.Id].RecordType));
        // Without a type the number is that of the name on the sealed arrest too: the agencies share the index, and nothing but the arrest closes it.
        Assert.Equal(withType ? (after.Payload, false) : (string.Empty, true), (all[elsewhere.Id].Payload, all[elsewhere.Id].RecordRestricted));
    }

    /// <summary>
    /// A platform administrator's row is of no agency, and names a record by its number alone. It is decided by that number and never stamped with the
    /// record, in the agency's log and in the super-user's. The reader's own stay as they are: masked, they would tell which of the numbers they typed are sealed.
    /// </summary>
    [Fact]
    public async Task A_row_of_no_agency_that_names_a_sealed_records_number_reads_as_a_sealed_records()
    {
        var records = await OfOneNumberAsync();
        var closed = records[AuditSubjects.Citation];
        AuditLogReadModel Viewed(string type, long number) => AuditLogReadModel.CreateAccess(
            Entry(AuditKind.View, nameof(AuditKind.View), "Viewed", AuditSubject.ByNumber(type, number)) with { AgencyId = null }, "Custodian");
        var ofClosed = Viewed(AuditSubjects.Citation, closed.Number);
        var ofOpen = Viewed(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Number);
        var ofNone = Viewed(AuditSubjects.Citation, closed.Number + 1000);
        // What the reader typed themselves, one number after another: the sealed one, one restricted for another reason, and one nothing has.
        AuditLogReadModel Typed(string type, long number) => AuditLogReadModel.CreateAccess(
            Entry(AuditKind.View, nameof(AuditKind.View), "Viewed", AuditSubject.ByNumber(type, number)) with { AgencyId = null, UserId = Reader }, "Reader");
        AuditLogReadModel[] typed =
        [
            Typed(AuditSubjects.Citation, closed.Number), Typed(AuditSubjects.Incident, records[AuditSubjects.Incident].Number),
            Typed(AuditSubjects.Citation, closed.Number + 1000),
        ];
        await SealAsync(AuditSubjects.Citation, closed.Id);
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(records[AuditSubjects.Incident].Id, JurisdictionId, AgencyA, AuditSubjects.Incident,
                RecordRestrictions.Internal, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        await SaveAsync([ofClosed, ofOpen, ofNone, .. typed]);

        foreach (var asSuper in new[] { false, true })
        {
            async Task<IReadOnlyList<AuditLogEntryDto>> ReadAsync(AuditLogSearchRequest? by = null) =>
                asSuper ? (await Send(new GetSuperAuditLogsQuery(Asked(by)))).Items : await RowsAsync(by);
            if (asSuper)
            {
                ActAs(Reader, Guid.Empty);
                ActInRole(RoleNames.Super);
            }
            else
            {
                AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedInternal);
            }
            var shown = (await ReadAsync()).ToDictionary(r => r.Id);
            Assert.All(typed, r => Assert.Equal((r.RecordType, r.RecordNumber, "Searched.", false),
                (shown[r.Id].RecordType, shown[r.Id].RecordNumber, shown[r.Id].Message, shown[r.Id].RecordRestricted)));
            Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedMessage, null, string.Empty),
                (shown[ofClosed.Id].RecordType, shown[ofClosed.Id].Message, shown[ofClosed.Id].RecordNumber, shown[ofClosed.Id].Payload));
            Assert.Equal((AuditSubjects.Arrest, "Searched.", false), (shown[ofOpen.Id].RecordType, shown[ofOpen.Id].Message, shown[ofOpen.Id].RecordRestricted));
            Assert.Equal((AuditSubjects.Citation, "Searched.", false), (shown[ofNone.Id].RecordType, shown[ofNone.Id].Message, shown[ofNone.Id].RecordRestricted));
            foreach (var by in (AuditLogSearchRequest[])
                     [new(RecordType: AuditSubjects.Citation), new(RecordNumber: closed.Number, SubjectRecordType: AuditSubjects.Citation), new(SearchText: "Searched.")])
            {
                var rows = (await ReadAsync(by)).Select(r => r.Id).ToList();
                Assert.DoesNotContain(ofClosed.Id, rows);
                Assert.Equal(by.RecordNumber is null, rows.Contains(typed[2].Id));
                Assert.Contains(typed[0].Id, rows);
                Assert.Equal(by.RecordNumber is null, rows.Contains(ofNone.Id));
            }
        }
    }
}
