using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// What somebody reads in the audit log of what they did themselves about a record that a court sealed (roadmap 1.20; 3.3 D25): nothing that they
/// would not read of a number no record has.
/// </summary>
public sealed class OwnSealedRecordAuditLogTests : AuditLogOfRecordsHarness
{
    private static readonly Guid Another = Guid.NewGuid();

    private static readonly string[] Refusing = [IRestrictedRecordAccessLog.Opened, IRestrictedRecordAccessLog.Refused];

    private void AsAnother() { AsReaderWithout(Permissions.RestrictedSealed); ActAs(Another, AgencyA); }

    private async Task<AuditLogQueryResult> PageAsync(AuditLogSearchRequest asked) => await Send(new GetJurisdictionAuditLogsQuery(Asked(asked)));

    private async Task MarkAsync(Guid recordId, RecordRestrictions also)
    {
        await using var db = CreateDb();
        var mark = await db.Set<RestrictedRecord>().SingleAsync(r => r.RecordId == recordId);
        mark.Set(mark.Flags | also, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    private async Task OpenAsync(string type, long number)
    {
        object? found = type switch
        {
            AuditSubjects.Incident => await Send(new GetIncidentByRecordNumberQuery(number)),
            AuditSubjects.Arrest => await Send(new GetArrestByRecordNumberQuery(number)),
            _ => await Send(new GetCitationByRecordNumberQuery(number)),
        };
        Assert.Null(found);
    }

    private async Task OpenAsync(string type, Guid id)
    {
        object? found = type switch
        {
            AuditSubjects.Incident => await Send(new GetIncidentByIdQuery(id)),
            AuditSubjects.Arrest => await Send(new GetArrestByIdQuery(id)),
            _ => await Send(new GetCitationByIdQuery(id)),
        };
        Assert.Null(found);
    }

    /// <summary>A row as it reads, whichever record was asked for and when.</summary>
    private string Reads(AuditLogEntryDto row, (Guid Id, long Number) asked)
    {
        Assert.Equal((Reader, JurisdictionId), (row.UserId, row.JurisdictionId));
        return JsonSerializer.Serialize(row with
            {
                Id = Guid.Empty, UserId = null, JurisdictionId = null, OccurredOnUtc = default, CorrelationId = row.CorrelationId is null ? null : Guid.Empty,
            })
            .Replace(asked.Id.ToString(), "their id", StringComparison.OrdinalIgnoreCase)
            .Replace(asked.Number.ToString(CultureInfo.InvariantCulture), "their number", StringComparison.Ordinal);
    }

    /// <summary>
    /// The reader opens the sealed record and one that does not exist, each by number and by id, and tries to delete each where it is a report. The
    /// two read alike, are found by the same filters, and leave the same count. Whoever may open sealed records reads all of it.
    /// </summary>
    private async Task AssertReadsAsNoRecordAsync(string type, (Guid Id, long Number) closed, params string[] lacking)
    {
        AsReaderWithout([Permissions.RestrictedSealed, .. lacking]);
        var none = (Id: Guid.NewGuid(), Number: closed.Number + 4000);
        var deletes = type == AuditSubjects.Incident && !lacking.Contains(Permissions.IncidentDelete);
        async Task<List<AuditLogEntryDto>> AskAsync((Guid Id, long Number) asked)
        {
            var before = (await RowsAsync(new(UserId: Reader))).Select(r => r.Id).ToHashSet();
            await OpenAsync(type, asked.Number);
            await OpenAsync(type, asked.Id);
            if (deletes)
                Assert.NotNull(await Record.ExceptionAsync(() => Send(new SoftDeleteIncidentCommand(asked.Id))));
            await DrainRefusalChecksAsync();
            var page = await PageAsync(new(UserId: Reader));
            Assert.Equal(page.Items.Count, page.TotalCount);
            return page.Items.Where(r => !before.Contains(r.Id) && r.Category != AuditCategories.AuditRead).OrderBy(r => r.EventType, StringComparer.Ordinal).ToList();
        }
        var ofNone = await AskAsync(none);
        var types = await PageAsync(new());
        var ofClosed = await AskAsync(closed);

        Assert.Equal(deletes ? 3 : 2, ofNone.Count);
        Assert.Equal(ofNone.Select(r => Reads(r, none)), ofClosed.Select(r => Reads(r, closed)));
        Assert.All(ofClosed, r => Assert.Equal((type, false, false, false, null), (r.RecordType, r.RecordRestricted, r.RecordDeleted, r.VictimPseudonymWithheld, r.NavigationUrl)));
        var now = await PageAsync(new());
        Assert.Equal((types.AvailableRecordTypes, types.AvailableActionTypes, types.AvailableSeverities), (now.AvailableRecordTypes, now.AvailableActionTypes, now.AvailableSeverities),
            (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3));

        foreach (var asking in (Func<(Guid Id, long Number), AuditLogEntryDto, AuditLogSearchRequest>[])
                 [
                     (_, _) => new(RecordType: type), (_, r) => new(ActionType: r.ActionType), (_, r) => new(Category: r.Category), (_, r) => new(Outcome: r.Outcome),
                     (_, r) => new(CorrelationId: r.CorrelationId), (_, r) => new(SearchText: r.EventType), (a, _) => new(SearchText: a.Id.ToString()),
                     (a, _) => new(SearchText: a.Number.ToString(CultureInfo.InvariantCulture)),
                     (a, _) => new(RecordNumber: a.Number), (a, _) => new(RecordNumber: a.Number, SubjectRecordType: type),
                     (a, _) => new(RecordNumber: a.Number, SubjectRecordType: AuditSubjects.FieldContact),
                     (_, _) => new(SortField: AuditLogSortFields.RecordType), (_, _) => new(SortField: AuditLogSortFields.ActionType), (_, _) => new(SortField: AuditLogSortFields.EventType),
                 ])
        {
            foreach (var (noneRow, closedRow) in ofNone.Zip(ofClosed))
            {
                async Task<List<string>> FoundAsync((Guid Id, long Number) asked, AuditLogEntryDto row, List<AuditLogEntryDto> theirs) =>
                    (await RowsAsync(asking(asked, row))).Where(r => theirs.Exists(t => t.Id == r.Id)).Select(r => Reads(r, asked)).Order(StringComparer.Ordinal).ToList();
                Assert.Equal(await FoundAsync(none, noneRow, ofNone), await FoundAsync(closed, closedRow, ofClosed));
            }
        }
        Assert.Single(await RowsAsync(new(RecordNumber: closed.Number, Category: nameof(AuditKind.View))));

        AsCustodian();
        var full = (await RowsAsync(new(UserId: Reader))).ToDictionary(r => r.Id);
        Assert.All(ofClosed, r => Assert.Equal((r.RecordNumber, type), (full[r.Id].RecordNumber, full[r.Id].RecordType)));
        var refused = full.Values.Where(r => r.EventType == IRestrictedRecordAccessLog.Refused).ToList();
        Assert.NotEmpty(refused);
        AsAnother();
        var shown = (await RowsAsync(new(UserId: Reader))).ToDictionary(r => r.Id);
        Assert.All(ofClosed.Concat(refused), r => AssertSealed(full[r.Id], shown[r.Id]));
        Assert.All(ofNone, r => Assert.Equal((r.Message, r.RecordNumber), (shown[r.Id].Message, shown[r.Id].RecordNumber)));
    }

    [Theory]
    [InlineData(AuditSubjects.Incident, true)]
    [InlineData(AuditSubjects.Incident, false)]
    [InlineData(AuditSubjects.Arrest, true)]
    [InlineData(AuditSubjects.Arrest, false)]
    [InlineData(AuditSubjects.Citation, true)]
    [InlineData(AuditSubjects.Citation, false)]
    public async Task Opening_a_sealed_record_reads_to_who_tried_as_opening_a_number_nothing_has(string type, bool seesNames)
    {
        await PseudonymInForceAsync();
        var closed = (await OfOneNumberAsync())[type];
        await SealAsync(type, closed.Id);
        await AssertReadsAsNoRecordAsync(type, closed, seesNames ? [] : [Permissions.RecordsPseudonym]);
    }

    /// <summary>The seal is not all that a row may be withheld for. Another reason, said of the row, would say as well that there is such a record.</summary>
    [Theory]
    [InlineData("sensitive", true)]
    [InlineData("sensitive", false)]
    [InlineData("pseudonym", true)]
    [InlineData("pseudonym", false)]
    [InlineData("deleted", true)]
    [InlineData("deleted", false)]
    public async Task So_it_does_where_the_record_is_withheld_for_another_reason_as_well(string reason, bool seesNames)
    {
        var (_, report) = await PseudonymInForceAsync();
        if (reason != "pseudonym")
            report = await CreateIncidentAsync(open: reason != "deleted");
        if (reason == "deleted")
            await Send(new SoftDeleteIncidentCommand(report));
        await using var db = CreateDb();
        var number = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == report).Select(i => i.RecordNumber).SingleAsync();
        await SealAsync(AuditSubjects.Incident, report);
        if (reason == "sensitive")
            await MarkAsync(report, RecordRestrictions.Sensitive);

        List<string> lacking = [];
        if (reason == "sensitive")
            lacking.Add(Permissions.RestrictedSensitive);
        if (reason == "deleted")
            lacking.Add(Permissions.IncidentDelete);
        if (!seesNames)
            lacking.Add(Permissions.RecordsPseudonym);
        await AssertReadsAsNoRecordAsync(AuditSubjects.Incident, (report, number), [.. lacking]);
    }

    /// <summary>A part of a sealed report is asked for by an id of its own, and its row is known for the report's by its stamp or by the page.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opening_a_part_of_a_sealed_report_reads_to_who_tried_as_opening_an_id_nothing_has(bool seesNames)
    {
        var (_, report) = await PseudonymInForceAsync();
        var file = await Send(new OpenCaseCommand(report));
        var written = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report, "Report", "The suspect was found at the scene."));
        await using var db = CreateDb();
        var narrative = await db.Narratives.IgnoreQueryFilters().Where(n => n.RecordNumber == written).Select(n => n.Id).SingleAsync();
        await SealAsync(AuditSubjects.Incident, report);

        void AsReader() => AsReaderWithout(seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym]);
        AsReader();
        foreach (var (part, openAsync) in (List<(Guid, Func<Guid, Task<object?>>)>)
                 [
                     (file, async id => await Send(new GetCaseByIdQuery(id))),
                     (narrative, async id => await Send(new GetNarrativeByIdQuery(id))),
                 ])
        {
            async Task<(Guid Row, string Reads)> AskAsync(Guid id)
            {
                Assert.Null(await openAsync(id));
                await DrainRefusalChecksAsync();
                var row = Assert.Single(await RowsAsync(new(UserId: Reader)), r => r.AggregateId == id);
                Assert.False(row.RecordRestricted);
                return (row.Id, Reads(row, (id, long.MaxValue))); // No number was typed.
            }

            var (_, ofNone) = await AskAsync(Guid.NewGuid());
            var (row, ofPart) = await AskAsync(part);
            Assert.Equal(ofNone, ofPart);
            AsCustodian();
            var full = Assert.Single(await RowsAsync(new(UserId: Reader)), r => r.Id == row);
            AsAnother();
            AssertSealed(full, Assert.Single(await RowsAsync(new(UserId: Reader)), r => r.Id == row));
            AsReader();
        }
    }

    /// <summary>
    /// What the reader did before the seal, when the record was open to them. What they asked for stays as they were answered, without a link to a
    /// record that is none to them now. What they changed of it is not shown to them, and is once the seal is lifted.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_somebody_asked_for_before_the_seal_stays_as_they_were_answered(bool seesNames)
    {
        await PseudonymInForceAsync();
        void AsReader() => AsReaderWithout(seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym]);
        var records = await OfOneNumberAsync();
        AsReader();
        var closed = await CreateIncidentAsync(number: Number + "8");
        await using var context = CreateDb();
        var number = await context.Incidents.IgnoreQueryFilters().Where(i => i.Id == closed).Select(i => i.RecordNumber).SingleAsync();

        await Send(new GetIncidentsPageQuery());
        await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery()));
        await Send(new SearchAllQuery(Number + "8"));
        await Send(new SearchAllQuery(Number));
        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(number)));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(closed)));
        await Send(new PrintIncidentReportCommand(Id: closed));
        await Send(new GetArrestByIdQuery(records[AuditSubjects.Arrest].Id));
        Assert.NotEmpty(await RowsAsync(new(RecordNumber: number)));

        async Task<Dictionary<Guid, AuditLogEntryDto>> TheirsAsync(AuditLogSearchRequest? asked = null) =>
            (await RowsAsync((asked ?? new()) with { UserId = Reader })).ToDictionary(r => r.Id);
        var before = await TheirsAsync();
        AsCustodian();
        var full = await TheirsAsync();
        Assert.Empty(before.Keys.Except(full.Keys));
        var changed = full.Values.Where(r => r.AggregateId == closed && r.Category == AuditCategories.Change && !r.EventType.Contains("Output", StringComparison.Ordinal))
            .Select(r => r.Id).ToHashSet();
        Assert.NotEmpty(changed);
        // The output log's rows of the print and of the export, beside the requests' own.
        Assert.Equal(2, full.Values.Count(r => r.Category == AuditCategories.Change && r.EventType.Contains("Output", StringComparison.Ordinal)));

        await SealAsync(AuditSubjects.Incident, closed);
        AsReader();
        var shown = await TheirsAsync();
        Assert.Empty(before.Keys.Except(changed).Except(shown.Keys));
        Assert.DoesNotContain(shown.Keys, changed.Contains);
        var filedUnderIt = full.Values.Where(r => r.AggregateId == closed || r.RecordNumber == number).Select(r => r.Id).Except(changed).ToHashSet();
        foreach (var kind in (string[])[AuditCategories.List, AuditCategories.Export, AuditCategories.Search, nameof(AuditKind.View), nameof(AuditKind.Print)])
            Assert.Contains(filedUnderIt, id => full[id].Category == kind);
        // The page looks up the number of a record that a row names by its id: of this one, as of an id no record has, there is none to show.
        var typed = await context.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.UserId == Reader).ToDictionaryAsync(r => r.Id, r => r.RecordNumber);
        foreach (var (id, row) in before.Where(r => !changed.Contains(r.Key)))
            Assert.Equal(filedUnderIt.Contains(id) ? row with { NavigationUrl = null, RecordNumber = row.RecordNumber is null ? null : typed[id] } : row, shown[id]);

        foreach (var row in filedUnderIt.Select(id => before[id]))
        {
            foreach (var asked in (AuditLogSearchRequest[])[new(RecordType: row.RecordType), new(ActionType: row.ActionType), new(Category: row.Category)])
                Assert.Contains(row.Id, (await TheirsAsync(asked)).Keys);
            if (row.CorrelationId is { } request)
                Assert.Contains(row.Id, (await TheirsAsync(new(CorrelationId: request))).Keys);
        }

        // To anybody else they are a sealed record's, each that is filed under it and each search that found it.
        AsAnother();
        var toAnother = await TheirsAsync();
        var found = await context.AuditLogReadModels.IgnoreQueryFilters()
            .Where(r => r.UserId == Reader && r.Category == AuditCategories.Search && r.Subjects.Any(s => s.RecordId == closed)).Select(r => r.Id).ToListAsync();
        Assert.Contains(found, id => !filedUnderIt.Contains(id));
        Assert.All(filedUnderIt.Union(changed).Union(found), id => AssertSealed(full[id], toAnother[id]));
        AsCustodian();
        Assert.All(await TheirsAsync(), r => Assert.False(r.Value.RecordRestricted));

        await SealAsync(AuditSubjects.Incident, closed, sealedNow: false);
        AsReader();
        var lifted = await TheirsAsync();
        Assert.All(before, r => Assert.Equal(r.Value, lifted[r.Key]));
    }

    /// <summary>The rows only a restricted record gets are left out of the log for who wrote them, and stay there for everybody else.</summary>
    [Fact]
    public async Task A_refusal_of_a_record_restricted_for_another_reason_stays_until_the_record_is_sealed()
    {
        var closed = (await OfOneNumberAsync())[AuditSubjects.Arrest];
        await SealAsync(AuditSubjects.Arrest, closed.Id);
        await MarkAsync(closed.Id, RecordRestrictions.Sensitive);
        await SealAsync(AuditSubjects.Arrest, closed.Id, sealedNow: false);
        AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedSensitive);
        await OpenAsync(AuditSubjects.Arrest, closed.Number);
        await DrainRefusalChecksAsync();
        async Task<List<AuditLogEntryDto>> RefusedAsync() => (await RowsAsync(new(UserId: Reader))).Where(r => Refusing.Contains(r.EventType)).ToList();
        var refused = Assert.Single(await RefusedAsync());
        Assert.True(refused.RecordRestricted);

        await SealAsync(AuditSubjects.Arrest, closed.Id);
        Assert.Empty(await RefusedAsync());
        // Nor one from before rows were stamped with their record, which names it alone.
        await using (var db = CreateDb())
        {
            await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters().Where(s => s.AuditEntryId == refused.Id).ExecuteDeleteAsync();
            await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.Id == refused.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.RestrictedRecordId, (Guid?)null).SetProperty(r => r.AggregateId, closed.Id));
        }
        Assert.Empty(await RefusedAsync());
        AsAnother();
        Assert.Equal(refused.Id, Assert.Single(await RowsAsync(new(UserId: Reader)), r => r.EventType == AuditLogQueryExecutor.SealedRecordType && r.Id == refused.Id).Id);
        AsCustodian();
        Assert.Equal((refused.Id, closed.Number), Assert.Single((await RefusedAsync()).Select(r => (r.Id, r.RecordNumber!.Value))));
    }

    /// <summary>
    /// A platform administrator reads every agency's log, and there the rows they wrote as somebody of an agency, before. Another agency's record
    /// cannot be looked up by its number from there: a sealed one's is known by its row's stamp alone, and must not stand out for it.
    /// </summary>
    [Fact]
    public async Task A_platform_administrators_own_view_of_a_sealed_record_reads_as_of_no_record()
    {
        var closed = (await OfOneNumberAsync())[AuditSubjects.Citation];
        await SealAsync(AuditSubjects.Citation, closed.Id);
        AsAnother();
        ActAs(Reader, AgencyA);
        var none = (Id: Guid.NewGuid(), Number: closed.Number + 4000);
        foreach (var asked in new[] { closed, none })
        {
            await OpenAsync(AuditSubjects.Citation, asked.Id);
            await OpenAsync(AuditSubjects.Citation, asked.Number);
        }
        await DrainRefusalChecksAsync();
        ActAs(Reader, Guid.Empty);
        ActInRole(RoleNames.Super);
        var rows = (await Send(new GetSuperAuditLogsQuery(Asked(new(UserId: Reader))))).Items.Where(r => r.Category != AuditCategories.AuditRead).ToList();
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.Equal((AuditSubjects.Citation, null, false), (r.RecordType, r.NavigationUrl, r.RecordRestricted)));
        List<string> OfAsked((Guid Id, long Number) asked) =>
            rows.Where(r => r.RecordNumber == asked.Number || r.AggregateId == asked.Id).Select(r => Reads(r, asked)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(2, OfAsked(none).Count);
        Assert.Equal(OfAsked(none), OfAsked(closed));
    }

    /// <summary>
    /// That viewer links whatever record a row names, with no regard to who may open it: from before the seal, a view and a list that were
    /// answered had a link and a number looked up, and have neither now.
    /// </summary>
    [Fact]
    public async Task A_platform_administrators_own_view_from_before_the_seal_has_no_link_to_the_record()
    {
        AsReaderWithout(Permissions.RestrictedSealed);
        var closed = await CreateIncidentAsync();
        Assert.NotNull(await Send(new GetIncidentByIdQuery(closed)));
        await Send(new GetIncidentsPageQuery());
        async Task<List<AuditLogEntryDto>> TheirsAsync()
        {
            ActAs(Reader, Guid.Empty);
            ActInRole(RoleNames.Super);
            return (await Send(new GetSuperAuditLogsQuery(Asked(new(UserId: Reader))))).Items
                .Where(r => r.AggregateId == closed && r.Category is nameof(AuditKind.View) or AuditCategories.List).OrderBy(r => r.Category).ToList();
        }

        var before = await TheirsAsync();
        Assert.Equal(2, before.Count);
        Assert.All(before, r => Assert.NotNull(r.NavigationUrl));
        await SealAsync(AuditSubjects.Incident, closed);
        await using var db = CreateDb();
        var typed = await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.AggregateId == closed).ToDictionaryAsync(r => r.Id, r => r.RecordNumber);
        Assert.Contains(before, r => r.RecordNumber != typed[r.Id]);
        Assert.Equal(before.Select(r => r with { NavigationUrl = null, RecordNumber = typed[r.Id] }), await TheirsAsync());
    }
}
