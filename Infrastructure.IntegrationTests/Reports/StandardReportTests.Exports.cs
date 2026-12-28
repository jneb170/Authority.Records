using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// Report outputs through 1.7 (roadmap 1.21 PR 5, D12, D15, D32): a standard report's figures and the daily activity report
/// as a PDF and a CSV, over the same hand-countable fixture as the runs. A file holds exactly the run's figures or the
/// day's records the reader may open; a daily CSV withholds a juvenile's rows whatever the exporter holds, and its PDF marks
/// them; each file needs its own permission, is refused over the agency's row cap, and is logged.
/// </summary>
public sealed partial class StandardReportTests
{
    private static ExportReportResultCommand Export(string key, ReportFileFormat format, ReportParameters? parameters) =>
        new(new ReportReference(key), format, parameters);

    private static ExportReportResultCommand ExportDay(DateOnly date, ReportFileFormat format) =>
        new(new ReportReference(StandardReports.DailyActivity), format, Window: new DailyActivityWindow(date));

    private static string[] Lines(ReportExport export) =>
        Encoding.UTF8.GetString(export.Content!).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    private async Task<RecordOutput> OnlyOutputAsync()
    {
        await using var db = CreateDb();
        return await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
    }

    [Fact]
    public async Task A_reports_csv_holds_the_runs_figures_one_per_line_and_is_logged_as_figures()
    {
        await FixtureAsync();
        ActWith(Supervisor);
        var parameters = Spring with { Comparison = ReportComparison.SamePeriodLastYear };
        var run = await RunAsync(StandardReports.Offenses, parameters);

        var export = await Send(Export(StandardReports.Offenses, ReportFileFormat.Csv, parameters));

        Assert.Null(export.Document);
        // Figures, never records (D32): the file names none.
        Assert.Empty(export.Records);
        var lines = Lines(export);
        Assert.Equal("FBI category,Period,Measure,Unit,Value,Same period last year,Change from last year (%)", lines[0]);
        // Three categories and the total, by March, April and the total: twelve figures, as the run.
        var figures = run.Rows.Append(run.Total!).Sum(r => r.Cells.Count);
        Assert.Equal(12, figures);
        Assert.Equal(figures, export.RowCount);
        Assert.Contains("Violent crime,March 2026,Offenses,Offense,1,0,", lines);
        // The holder counts the juvenile-restricted incident's assault, as on screen (aggregate files follow visibility).
        Assert.Contains("Other Group A offenses,Total,Offenses,Offense,2,0,", lines);
        Assert.Contains("Property crime (arson included),March 2026,Offenses,Offense,1,1,", lines);
        Assert.Contains("Total,Total,Offenses,Offense,5,1,", lines);

        // The file ends with what ran and how it counts, then the output number and the agency's marking (1.7).
        var trailer = lines.Skip(1 + figures).ToList();
        Assert.Equal("Offenses by period and area", trailer[0]);
        Assert.Contains("Period: 03/01/2026 to 04/30/2026", trailer);
        Assert.Contains(ReportLabels.InternalLine, trailer);
        Assert.Contains(trailer, l => l.StartsWith("\"How this is counted, Offenses: Counts offenses.", StringComparison.Ordinal));
        Assert.Contains($"Output {export.OutputNumber}. {ConfigurationKeys.PrintInternalCopyLine}", trailer[^1]);

        var output = await OnlyOutputAsync();
        Assert.Equal((RecordOutputs.Export, RecordOutputs.ReportResult, RecordOutputs.Csv, RecordOutputs.Completed),
            (output.Kind, output.OutputType, output.Format, output.Outcome));
        Assert.Equal((12, 0), (output.RowCount, output.WithheldCount));
        Assert.Equal(export.OutputNumber, output.DisplayNumber);
        Assert.Equal("Offenses by period and area v1; 2026-03-01 to 2026-04-30; rows FBI category; columns Period by month; "
            + "dated by when it occurred; compared with the same period last year", output.FilterDescription);
    }

    [Fact]
    public async Task A_reports_pdf_prints_the_runs_table_with_its_comparisons_and_how_it_counts()
    {
        await FixtureAsync();
        ActWith(Officer);
        var parameters = Spring with { Comparison = ReportComparison.SamePeriodLastYear };

        var export = await Send(Export(StandardReports.Offenses, ReportFileFormat.Pdf, parameters));

        Assert.Null(export.Content);
        Assert.Empty(export.Records);
        var document = export.Document!;
        Assert.Equal("Offenses by period and area", document.Title);
        Assert.Equal(export.OutputNumber, document.Header.OutputNumber);
        Assert.StartsWith(ConfigurationKeys.PrintInternalCopyLine, document.Header.Marking);
        Assert.False(document.Header.ContainsJuvenile);
        Assert.Equal(ReportLabels.InternalLine, document.Captions[0]);
        Assert.Contains(new ReportDocumentField("Compared with", "the same period last year (03/01/2025 to 04/30/2025)"), document.About);
        Assert.Contains(document.About, f => f.Label == "Records counted" && f.Value == "3");
        Assert.Contains(ReportOutputLayout.ChangeNote, document.Notes);
        Assert.Contains(document.Notes, n => n.StartsWith("Date estimated: 1 ", StringComparison.Ordinal));
        Assert.Equal("Offenses", Assert.Single(document.HowCounted).Measure);
        Assert.False(document.Landscape);

        var table = Assert.Single(document.Tables);
        Assert.Null(table.Title);
        Assert.Equal(["FBI category", "March 2026", "April 2026", "Total"], table.Headers);
        Assert.Equal(["Violent crime", "1\nLast year: 0", "1\nLast year: 0", "2\nLast year: 0"], table.Rows[0].Cells);
        // The officer does not count the juvenile-restricted incident: the file is what the screen shows (D10).
        Assert.Equal(["Total", "3\nLast year: 1", "1\nLast year: 0", "4\nLast year: 1"], table.Rows[^1].Cells);
        Assert.True(table.Rows[^1].Total);

        var output = await OnlyOutputAsync();
        Assert.Equal((RecordOutputs.ReportResult, RecordOutputs.Pdf, 4), (output.OutputType, output.Format, output.RowCount));
    }

    [Fact]
    public async Task A_wide_result_prints_across_the_page_in_parts_and_a_result_with_several_measures_prints_a_table_each()
    {
        await FixtureAsync();
        ActWith(Supervisor);
        var byWeek = Spring with { Grouping = ReportPeriodGrouping.Week, Split = ReportDimensions.AttemptedCompleted };

        var document = (await Send(Export(StandardReports.Offenses, ReportFileFormat.Pdf, byWeek))).Document!;

        Assert.True(document.Landscape);
        // Nine weeks touch March and April; with the total, ten columns: two parts of at most eight, for each of the two measures.
        Assert.Equal(4, document.Tables.Count);
        Assert.Equal(["Offenses completed (1 of 2)", "Offenses completed (2 of 2)", "Offenses attempted (1 of 2)", "Offenses attempted (2 of 2)"],
            document.Tables.Select(t => t.Title));
        Assert.All(document.Tables, t => Assert.Equal("FBI category", t.Headers[0]));
        Assert.Equal(ReportOutputLayout.MaxPrintedColumns + 1, document.Tables[0].Headers.Count);
        Assert.Equal("Total", document.Tables[1].Headers[^1]);
        Assert.Equal(2, document.HowCounted.Count);
    }

    [Fact]
    public async Task A_file_needs_its_own_permission_and_is_refused_before_anything_is_logged()
    {
        await FixtureAsync();

        // An officer prints, but does not export (1.7's records.export): refused, naming the permission (D32).
        ActWith(Officer);
        var csv = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            Send(Export(StandardReports.Offenses, ReportFileFormat.Csv, Spring)));
        Assert.Equal(Permissions.RecordsExport, csv.Permission);
        await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(ExportDay(new DateOnly(2026, 3, 5), ReportFileFormat.Csv)));

        ActWith(Without(Supervisor, Permissions.RecordsPrint));
        var pdf = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            Send(Export(StandardReports.Offenses, ReportFileFormat.Pdf, Spring)));
        Assert.Equal(Permissions.RecordsPrint, pdf.Permission);

        // The report's own reads still apply: no arrests, no arrests by charge in any file.
        ActWith(Without(Supervisor, Permissions.ArrestRead));
        await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            Send(Export(StandardReports.ArrestsByCharge, ReportFileFormat.Csv, Spring)));

        await using var db = CreateDb();
        Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_file_over_the_agencys_row_cap_is_refused_and_the_refusal_logged()
    {
        await FixtureAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ExportMaxRows, "100"));
            await db.SaveChangesAsync();
        }
        ActWith(Supervisor);
        var byDay = Spring with { Grouping = ReportPeriodGrouping.Day };

        // 61 days and the total, by three categories and the total: 248 figures, over the 100 the agency allows.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Export(StandardReports.Offenses, ReportFileFormat.Csv, byDay)));
        Assert.Contains("248 rows, more than the 100", refused.Message);
        var output = await OnlyOutputAsync();
        Assert.Equal((RecordOutputs.Refused, RecordOutputs.ReportResult, 248), (output.Outcome, output.OutputType, output.RowCount));

        // The cap counts the rows a file holds: the same figures print as four rows, in parts.
        var pdf = await Send(Export(StandardReports.Offenses, ReportFileFormat.Pdf, byDay));
        Assert.Equal(4, pdf.RowCount);
    }

    [Fact]
    public async Task The_daily_activity_csv_withholds_a_juvenile_restricted_incident_whatever_the_exporter_holds_and_counts_it()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var march10 = new DateOnly(2026, 3, 10);
        // The holder of restricted.juvenile sees the restricted incident on screen.
        Assert.Equal([f.I5], (await Send(new GetDailyActivityQuery(march10))).Incidents!.Select(i => i.IncidentId));

        var csv = await Send(ExportDay(march10, ReportFileFormat.Csv));

        Assert.Equal((0, 1), (csv.RowCount, csv.WithheldCount));
        Assert.Empty(csv.Records);
        var lines = Lines(csv);
        Assert.Equal("Type,Record,Number,Date,Time (agency),Occurred (agency time),Entered (agency time),\"Offenses, charge or description\",Person,Address,Unit,Status,Review status,Disposition", lines[0]);
        Assert.DoesNotContain(lines, l => l.StartsWith("Incident,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("\"1 row of a juvenile's record withheld from this file", StringComparison.Ordinal));
        var output = await OnlyOutputAsync();
        Assert.Equal((RecordOutputs.DailyActivity, RecordOutputs.Csv, 0, 1), (output.OutputType, output.Format, output.RowCount, output.WithheldCount));
        Assert.Equal("Daily activity v1; 2026-03-10", output.FilterDescription);

        // Its PDF lists it, marked, and the marking says the page holds juvenile information (D15).
        var pdf = await Send(ExportDay(march10, ReportFileFormat.Pdf));
        var incidents = pdf.Document!.Tables.Single(t => t.Title == "Incidents approved");
        Assert.EndsWith("(JUVENILE)", Assert.Single(incidents.Rows).Cells[0]);
        Assert.True(pdf.Document.Header.ContainsJuvenile);
        Assert.EndsWith("Contains juvenile information.", pdf.Document.Header.Marking);
        Assert.Equal([f.I5], pdf.Records.Select(r => r.RecordId));
    }

    /// <summary>A custodian of records has a sealed record on the screen. The file has no row of it and does not say that one was left out (roadmap 1.20; 3.3 B9).</summary>
    [Fact]
    public async Task The_daily_activity_file_has_no_row_of_a_sealed_record_the_custodians_either_and_says_nothing_of_it()
    {
        var f = await FixtureAsync();
        ActWith(new HashSet<string>(Supervisor) { Permissions.RestrictedSealed });
        var march5 = new DateOnly(2026, 3, 5);
        Assert.Equal((1, 0), ((await Send(ExportDay(march5, ReportFileFormat.Csv))) is var before ? (before.RowCount, before.WithheldCount) : default));
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(f.A1, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        Assert.Equal(f.A1, Assert.Single((await Send(new GetDailyActivityQuery(march5))).Arrests!).ArrestId);
        foreach (var format in new[] { ReportFileFormat.Csv, ReportFileFormat.Pdf })
        {
            var file = await Send(ExportDay(march5, format));
            Assert.Equal((0, 0), (file.RowCount, file.WithheldCount));
            Assert.DoesNotContain(file.Records, r => r.RecordId == f.A1);
        }
        var csv = Lines(await Send(ExportDay(march5, ReportFileFormat.Csv)));
        Assert.DoesNotContain(csv, l => l.StartsWith("Arrest,", StringComparison.Ordinal) || l.Contains("ealed", StringComparison.Ordinal) || l.Contains("withheld", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_daily_activity_csv_lists_an_adults_arrest_and_withholds_a_juveniles_by_age_with_no_restriction()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);

        var march5 = await Send(ExportDay(new DateOnly(2026, 3, 5), ReportFileFormat.Csv));
        Assert.Equal((1, 0), (march5.RowCount, march5.WithheldCount));
        Assert.Equal([f.A1], march5.Records.Select(r => r.RecordId));
        Assert.Contains(Lines(march5), l => l.StartsWith("Arrest,", StringComparison.Ordinal) && l.Contains("ROBBERY", StringComparison.Ordinal));

        // The juvenile arrest of 10 May, its restriction lifted: an officer now sees it, and the file still withholds it, by
        // the date of birth on the arrest and on the name record (1.7's test, D12).
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordType == RestrictableRecordTypes.Arrest).ExecuteDeleteAsync();
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsExport });
        var may10 = new DateOnly(2026, 5, 10);
        var young = Assert.Single((await Send(new GetDailyActivityQuery(may10))).Arrests!);
        Assert.False(young.Juvenile);

        var csv = await Send(ExportDay(may10, ReportFileFormat.Csv));
        Assert.Equal((0, 1), (csv.RowCount, csv.WithheldCount));
        Assert.DoesNotContain(Lines(csv), l => l.StartsWith("Arrest,", StringComparison.Ordinal));

        var pdf = await Send(ExportDay(may10, ReportFileFormat.Pdf));
        var arrests = pdf.Document!.Tables.Single(t => t.Title == "Arrests made");
        Assert.EndsWith("(JUVENILE)", Assert.Single(arrests.Rows).Cells[2]);
        Assert.True(pdf.Document.Header.ContainsJuvenile);

        // Any known date of birth decides: the name record now says an adult, and the arrest's own copy of the person, taken
        // when the arrest was made, still says 15. The row is still withheld.
        await using (var db = CreateDb())
        {
            var name = await db.Names.SingleAsync(n => n.LastOrBusinessName == "YOUNG" && n.FirstName == "PERSON");
            db.Entry(name).Property(n => n.DateOfBirth).CurrentValue = new DateTime(1990, 1, 1);
            await db.SaveChangesAsync();
        }
        // The change re-stamps the arrest's Juvenile restriction from that copy (1.3); lifted again, the officer sees the row
        // once more, and only the copy's date can withhold it.
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordType == RestrictableRecordTypes.Arrest).ExecuteDeleteAsync();
        Assert.Single((await Send(new GetDailyActivityQuery(may10))).Arrests!);
        Assert.Equal((0, 1), ((await Send(ExportDay(may10, ReportFileFormat.Csv))) is var again ? (again.RowCount, again.WithheldCount) : default));
    }

    [Fact]
    public async Task The_daily_activity_csv_withholds_and_its_pdf_marks_an_arrest_whose_nibrs_arrestee_age_is_a_juveniles()
    {
        // PR 7b: the shared juvenile test reads the age entered on the arrest's NIBRS arrestee segment (DE 47). A person with
        // no date of birth, entered as 15: 1.3 restricts nothing, and the daily files treat the arrest as a juvenile's.
        await FixtureAsync();
        var unknownBirth = await CreateNameAsync("ARRESTED", "NODOB");
        var byAge = await ArrestAsync(unknownBirth);
        var june20 = new DateOnly(2026, 6, 20);
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.Id == byAge);
            db.Entry(arrest).Property(a => a.NibrsAge).CurrentValue = "15";
            await db.ArrestFacts.IgnoreQueryFilters().Where(a => a.ArrestId == byAge).ExecuteDeleteAsync();
            db.ArrestFacts.Add(Arrest<ArrestFact>(byAge, arrest.RecordNumber, june20, null, unknownBirth, null, null) with { AgeBand = ReportAgeBands.From10To17 });
            await db.SaveChangesAsync();
        }
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsExport });
        Assert.Equal([byAge], (await Send(new GetDailyActivityQuery(june20))).Arrests!.Select(a => a.ArrestId));

        var csv = await Send(ExportDay(june20, ReportFileFormat.Csv));
        Assert.Equal((0, 1), (csv.RowCount, csv.WithheldCount));
        Assert.Contains(Lines(csv), l => l.Contains("by any known date of birth or the age entered on the record", StringComparison.Ordinal));

        var pdf = await Send(ExportDay(june20, ReportFileFormat.Pdf));
        Assert.EndsWith("(JUVENILE)", Assert.Single(pdf.Document!.Tables.Single(t => t.Title == "Arrests made").Rows).Cells[2]);
        Assert.True(pdf.Document.Header.ContainsJuvenile);
    }

    [Fact]
    public async Task The_daily_activity_csv_withholds_an_arrest_restricted_as_juvenile_whatever_its_persons_date_of_birth()
    {
        var f = await FixtureAsync();
        // The arrest of 2 April is of a person born in 1990; restricted as juvenile all the same (a court's or an agency's
        // decision the age cannot overrule), it is withheld from the file and marked in print.
        Guid arrestOfApril2;
        await using (var db = CreateDb())
        {
            arrestOfApril2 = await db.ArrestFacts.Where(a => a.ArrestDate == new DateOnly(2026, 4, 2)).Select(a => a.ArrestId).SingleAsync();
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrestOfApril2, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest,
                RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActWith(Supervisor);
        var april2 = new DateOnly(2026, 4, 2);
        Assert.Equal([arrestOfApril2], (await Send(new GetDailyActivityQuery(april2))).Arrests!.Select(a => a.ArrestId));

        var csv = await Send(ExportDay(april2, ReportFileFormat.Csv));
        Assert.Equal((0, 1), (csv.RowCount, csv.WithheldCount));

        var pdf = await Send(ExportDay(april2, ReportFileFormat.Pdf));
        Assert.EndsWith("(JUVENILE)", Assert.Single(pdf.Document!.Tables.Single(t => t.Title == "Arrests made").Rows).Cells[2]);
        Assert.NotEqual(f.A1, arrestOfApril2);
    }

    [Fact]
    public async Task The_daily_activity_csv_withholds_a_juveniles_citation_a_restricted_citation_and_a_restricted_incidents_case()
    {
        var f = await FixtureAsync();
        var june15 = new DateOnly(2026, 6, 15);
        var child = await CreateNameAsync("CITED", "CHILD", DateTime.UtcNow.Date.AddYears(-14));
        var adult = await CreateNameAsync("CITED", "ADULT", new DateTime(1980, 1, 1));
        // The child's citation has no copy of the person, so the name record's date of birth decides (1.7's test).
        var childs = await IssuedCitationAsync(child, "CT-J", f.I1);
        var restricted = await IssuedCitationAsync(adult, "CT-R", f.I1);
        var adults = await IssuedCitationAsync(adult, "CT-A", f.I1);
        // A case on the juvenile-restricted incident: it follows its incident's restriction (1.3).
        ActWith(Supervisor);
        var caseOnI5 = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(f.I5));
        await using (var db = CreateDb())
        {
            Guid[] ours = [childs, restricted, adults];
            await db.CitationFacts.IgnoreQueryFilters().Where(c => ours.Contains(c.CitationId)).ExecuteDeleteAsync();
            await db.CaseFacts.IgnoreQueryFilters().Where(c => c.CaseId == caseOnI5).ExecuteDeleteAsync();
            var numbers = await db.Citations.Where(c => ours.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.RecordNumber);
            db.CitationFacts.AddRange(ours.Select(id => Citation<CitationFact>(id, numbers[id], june15, null)));
            var i5 = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == f.I5).Select(i => i.RecordNumber).SingleAsync();
            // Opened and closed the same day: two rows of the report, one record.
            db.CaseFacts.Add(Case(caseOnI5, f.I5, i5, CaseStatus.Closed, opened: june15) with
            {
                ClosedDate = june15, ClosedDay = june15.DayNumber, Disposition = CaseDispositions.ClearedByArrest,
            });
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(restricted, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation,
                RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var day = await Send(new GetDailyActivityQuery(june15));
        Assert.Equal(3, day.Citations!.Count);
        Assert.Equal([caseOnI5, caseOnI5], day.Cases!.Select(c => c.CaseId));

        var csv = await Send(ExportDay(june15, ReportFileFormat.Csv));
        Assert.Equal((1, 4), (csv.RowCount, csv.WithheldCount));
        Assert.Equal([adults], csv.Records.Select(r => r.RecordId));
        var lines = Lines(csv);
        Assert.Single(lines, l => l.StartsWith("Citation,", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("Case ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("\"4 rows of a juvenile's record withheld from this file", StringComparison.Ordinal));

        // The PDF marks exactly the rows the CSV withholds.
        var pdf = await Send(ExportDay(june15, ReportFileFormat.Pdf));
        var citations = pdf.Document!.Tables.Single(t => t.Title == "Citations issued").Rows.Select(r => r.Cells[0]!).ToList();
        Assert.Equal(2, citations.Count(c => c.EndsWith("(JUVENILE)", StringComparison.Ordinal)));
        Assert.Single(citations, c => c.StartsWith("CT-A", StringComparison.Ordinal) && !c.EndsWith("(JUVENILE)", StringComparison.Ordinal));
        var cases = pdf.Document.Tables.Single(t => t.Title == "Cases opened and closed").Rows;
        Assert.Equal(2, cases.Count);
        Assert.All(cases, r => Assert.EndsWith("(JUVENILE)", r.Cells[0]));
        // Three citations and the case, which is named once though it is on two rows (1.4 D5).
        Assert.Equal(4, pdf.Records.Count);
        Assert.Single(pdf.Records, r => r.RecordId == caseOnI5);
    }

    [Fact]
    public async Task The_daily_activity_csv_withholds_an_arrest_of_a_person_who_was_a_juvenile_when_the_offense_occurred()
    {
        await FixtureAsync();
        // Born 1 July 2009: 16 when the incident occurred on 15 June 2026, and 17, an adult under the agency's (Texas's)
        // adult criminal age, at the arrest on 20 August. Juvenile status follows the age at the conduct (1.7's test).
        var person = await CreateNameAsync("LATE", "ARREST", new DateTime(2009, 7, 1));
        var incident = await CreateIncidentAsync();
        await using (var db = CreateDb())
        {
            var row = await db.Incidents.SingleAsync(i => i.Id == incident);
            db.Entry(row).Property(i => i.OccurredOn).CurrentValue = new DateTime(2026, 6, 15, 17, 0, 0, DateTimeKind.Utc);
            await db.SaveChangesAsync();
        }
        var number = await Send(new CreateArrestCommand(person, new DateTime(2026, 8, 20, 10, 0, 0), [], "AR-LATE", PrimaryIncidentId: incident));
        var august20 = new DateOnly(2026, 8, 20);
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
            await db.ArrestFacts.IgnoreQueryFilters().Where(a => a.ArrestId == arrest).ExecuteDeleteAsync();
            db.ArrestFacts.Add(Arrest<ArrestFact>(arrest, number, august20, null, person, null, null));
            // Whatever the restriction stamper decided, only the age at the conduct is left to withhold the row.
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordId == arrest).ExecuteDeleteAsync();
            // The fixture's cases are dated back from today (one opened 120 days ago fell on 20 August when this ran on
            // 18 December 2026): none may share the day, so the file holds this arrest's row only.
            await db.CaseFacts.IgnoreQueryFilters()
                .Where(f => f.OpenedDate == august20 || f.ClosedDate == august20).ExecuteDeleteAsync();
            await db.SaveChangesAsync();
        }
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsExport });
        Assert.Single((await Send(new GetDailyActivityQuery(august20))).Arrests!);

        var csv = await Send(ExportDay(august20, ReportFileFormat.Csv));

        Assert.Equal((0, 1), (csv.RowCount, csv.WithheldCount));
    }

    [Fact]
    public async Task The_daily_activity_pdf_leaves_out_what_the_reader_cannot_read_and_names_it()
    {
        await FixtureAsync();
        ActWith(Without(Without(Officer, Permissions.ArrestRead), Permissions.LocationRead));

        var pdf = await Send(ExportDay(new DateOnly(2026, 3, 16), ReportFileFormat.Pdf));

        var document = pdf.Document!;
        Assert.DoesNotContain(document.Tables, t => t.Title == "Arrests made");
        Assert.Contains("Arrests (needs arrest.read)", document.NotIncluded);
        Assert.Contains($"Addresses (needs {Permissions.LocationRead})", document.NotIncluded);
        var incidents = document.Tables.Single(t => t.Title == "Incidents approved");
        Assert.DoesNotContain("Address", incidents.Headers);
        Assert.Equal("120 Robbery; 13B Simple Assault", incidents.Rows.Single().Cells[4]);
        Assert.Contains(new ReportDocumentField("Date", "03/16/2026"), document.About);
        Assert.Contains(document.Notes, n => n.StartsWith("Drafts not yet submitted: ", StringComparison.Ordinal));
        Assert.Equal(ReportMeasures.Get(ReportMeasures.IncidentsApproved).Title, Assert.Single(document.HowCounted).Measure);

        // The CSV leaves the address column out too, and names it, as it names the arrests it cannot hold.
        ActWith(new HashSet<string>(Without(Without(Officer, Permissions.ArrestRead), Permissions.LocationRead)) { Permissions.RecordsExport });
        var csv = Lines(await Send(ExportDay(new DateOnly(2026, 3, 16), ReportFileFormat.Csv)));
        Assert.DoesNotContain("Address", csv[0]);
        Assert.Single(csv, l => l.StartsWith("Incident,", StringComparison.Ordinal));
        Assert.DoesNotContain(csv, l => l.StartsWith("Arrest,", StringComparison.Ordinal));
        Assert.Contains(csv, l => l.Contains("Arrests (needs arrest.read)", StringComparison.Ordinal)
            && l.Contains($"Addresses (needs {Permissions.LocationRead})", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_export_names_units_in_print_but_never_an_identifier_in_the_log()
    {
        await FixtureAsync();
        Guid patrol;
        await using (var db = CreateDb())
            patrol = await db.OrgUnits.Where(u => u.Name == "Patrol").Select(u => u.Id).SingleAsync();
        ActWith(Supervisor);
        var parameters = Spring with { OwningUnitIds = [patrol], Areas = ["78701"], Codes = ["120"] };

        var pdf = await Send(Export(StandardReports.Offenses, ReportFileFormat.Pdf, parameters));

        Assert.Contains(new ReportDocumentField("Units", "Patrol (each with the units beneath it)"), pdf.Document!.About);
        Assert.Contains(new ReportDocumentField("Areas", "78701"), pdf.Document.About);
        Assert.Contains(new ReportDocumentField("Codes", "120"), pdf.Document.About);
        var output = await OnlyOutputAsync();
        Assert.EndsWith("; areas 78701; 1 unit and those beneath; codes 120", output.FilterDescription);
        Assert.DoesNotContain(patrol.ToString(), output.FilterDescription!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_export_takes_a_standard_reports_parameters_or_a_daily_window_never_both()
    {
        await FixtureAsync();
        ActWith(Supervisor);
        var daily = new ReportReference(StandardReports.DailyActivity);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ExportReportResultCommand(daily, ReportFileFormat.Csv, Spring)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ExportReportResultCommand(new ReportReference(StandardReports.Offenses), ReportFileFormat.Csv)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ExportReportResultCommand(new ReportReference(StandardReports.Offenses), ReportFileFormat.Csv, Spring, new DailyActivityWindow(March1))));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ExportReportResultCommand(new ReportReference("no-such-report"), ReportFileFormat.Csv, Spring)));
        // The window's own rules: at most 24 hours, refused under the daily report's own field names.
        var window = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ExportReportResultCommand(daily, ReportFileFormat.Pdf, Window: new DailyActivityWindow(null,
                new DateTime(2026, 3, 5, 6, 0, 0), new DateTime(2026, 3, 6, 7, 0, 0)))));
        Assert.Contains(window.Errors, e => e.PropertyName == "To");
        // A report's choices are checked as its run checks them.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Export(StandardReports.Offenses, ReportFileFormat.Csv, Spring with { Codes = ["999"] })));

        await using var db = CreateDb();
        Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }
}
