using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Saved;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// A custom report's files (roadmap 1.28, spec PR 7b; D12, D32): its figures as a PDF and a CSV, which name no record, and its
/// list of records as a CSV and a PDF, which name every record they hold and withhold, whatever the exporter holds, every
/// row of a juvenile's record and of a child victim, counted. Over the builder's hand-countable fixture.
/// </summary>
public sealed partial class ReportBuilderTests
{
    private static ReportDefinition OffensesListed => new()
    {
        Source = C.Offenses, Output = ReportOutput.Rows, RowFields = [C.OffenseCode, C.Zip],
    };

    private static ExportReportResultCommand ExportOf(ReportDefinition definition, ReportFileFormat format, ReportParameters parameters) =>
        new(new ReportReference(Definition: definition), format, parameters);

    private static string[] CsvLines(ReportExport export) =>
        Encoding.UTF8.GetString(export.Content!).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    private async Task<IReadOnlyList<RecordOutput>> OutputsAsync()
    {
        await using var db = CreateDb();
        return await db.RecordOutputs.IgnoreQueryFilters().OrderBy(o => o.Number).ToListAsync();
    }

    private async Task<long> IncidentNumberAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == id).Select(i => i.RecordNumber).SingleAsync();
    }

    // ---- Figures (D32: aggregate, naming no record) ------------------------------------------------------------------

    [Fact]
    public async Task A_definitions_csv_holds_its_figures_one_per_line_names_no_record_and_logs_what_ran()
    {
        await FixtureAsync();
        ActWith(Analyst);
        var run = await Send(new RunReportDefinitionQuery(OffensesByCategory, Spring));

        var export = await Send(ExportOf(OffensesByCategory, ReportFileFormat.Csv, Spring));

        Assert.Null(export.Document);
        Assert.Empty(export.Records);
        var lines = CsvLines(export);
        Assert.Equal("FBI category,Period,Measure,Unit,Value", lines[0]);
        var figures = run.Rows.Append(run.Total!).Sum(r => r.Cells.Count);
        Assert.Equal(figures, export.RowCount);
        Assert.Contains("Violent crime,March 2026,Offenses,Offense,1", lines);
        // The analyst does not count the juvenile-restricted incident's assault: the file is what the screen shows (D10).
        Assert.Contains("Total,Total,Offenses,Offense,4", lines);
        Assert.Contains("Total,Total,Incidents with a Group A offense,Incident,3", lines);

        var trailer = lines.Skip(1 + figures).ToList();
        Assert.Equal("Custom report: Offenses", trailer[0]);
        Assert.Contains("Report: Custom report (not saved)", trailer);
        Assert.Contains("Source: Offenses (one row per incident and NIBRS offense code)", trailer);
        Assert.Contains("Rows: FBI category", trailer);
        Assert.Contains("\"Columns: Period, by month\"", trailer);
        Assert.Contains("Dated by: Occurred", trailer);
        Assert.Contains(ReportLabels.InternalLine, trailer);
        Assert.Contains(trailer, l => l.StartsWith("\"How this is counted, Offenses: Counts offenses.", StringComparison.Ordinal));
        Assert.Contains($"Output {export.OutputNumber}. {ConfigurationKeys.PrintInternalCopyLine}", trailer[^1]);

        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.Export, RecordOutputs.ReportResult, RecordOutputs.Csv, figures, 0),
            (output.Kind, output.OutputType, output.Format, output.RowCount, output.WithheldCount));
        Assert.Equal("custom report (not saved); 2026-03-01 to 2026-04-30; source offenses; rows fbi-category; columns period by month; "
            + "measures offenses,incidents.distinct; dated by occurred", output.FilterDescription);
    }

    [Fact]
    public async Task A_saved_reports_pdf_prints_its_table_under_its_name_with_its_filters_by_name_for_whoever_it_is_shared_with()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var definition = OffensesByCategory with
        {
            Filters = [new ReportFilter(C.OwningUnit, [f.Division.ToString("D")]), new ReportFilter(C.OffenseCode, ["120", "220"])],
        };
        var saved = await Send(new SaveReportCommand(null, null, "Patrol burglaries and robberies", null, definition));
        var shared = await Send(new ShareReportCommand(saved.Id, saved.Version, ReportSharing.Agency, []));

        // A colleague it is shared with prints it on reports.run and records.print alone, under their own visibility.
        ActAs(f.PatrolOfficer, AgencyA);
        ActWith(Officer);
        var version = (await Send(new RunSavedReportQuery(saved.Id, Spring))).Metadata.DefinitionVersion;
        var export = await Send(new ExportReportResultCommand(new ReportReference(SavedReportId: saved.Id), ReportFileFormat.Pdf, Spring));

        Assert.Empty(export.Records);
        var document = export.Document!;
        Assert.Equal("Patrol burglaries and robberies", document.Title);
        Assert.Contains(new ReportDocumentField("Report", $"Patrol burglaries and robberies (saved report, version {version})"), document.About);
        Assert.Contains(new ReportDocumentField("Filter: Owning unit", "Field Operations (with the units beneath it)"), document.About);
        Assert.Contains(new ReportDocumentField("Filter: Offense", "120 Robbery; 220 Burglary/Breaking & Entering"), document.About);
        Assert.Contains(new ReportDocumentField("Records counted", "2"), document.About);
        Assert.Equal(ReportLabels.InternalLine, document.Captions[0]);
        Assert.Equal(["Offenses", "Incidents with a Group A offense"], document.Tables.Select(t => t.Title));
        Assert.All(document.Tables, t => Assert.Equal(["FBI category", "March 2026", "April 2026", "Total"], t.Headers));
        Assert.Equal(["Offenses", "Incidents with a Group A offense"], document.HowCounted.Select(h => h.Measure));

        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.ReportResult, RecordOutputs.Pdf), (output.OutputType, output.Format));
        // The log names the report and counts the unit it filters on, never its id (1.7: no identifier).
        Assert.StartsWith($"saved report \"Patrol burglaries and robberies\" v{version}; 2026-03-01 to 2026-04-30; source offenses;", output.FilterDescription);
        Assert.Contains("owning-unit 1 value; offense-code 120,220", output.FilterDescription);
        Assert.DoesNotContain(f.Division.ToString(), output.FilterDescription!, StringComparison.OrdinalIgnoreCase);

        // Somebody it is not shared with does not find it: no file, nothing logged.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        await Send(new ShareReportCommand(saved.Id, shared.Version, ReportSharing.Private, []));
        ActAs(f.PatrolOfficer, AgencyA);
        ActWith(Officer);
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new ExportReportResultCommand(new ReportReference(SavedReportId: saved.Id), ReportFileFormat.Pdf, Spring)));
        Assert.Equal("Saved report not found.", missing.Message);
        Assert.Single(await OutputsAsync());
    }

    // ---- A list of records (D12, D32) -------------------------------------------------------------------------------

    [Fact]
    public async Task A_list_withholds_the_offense_rows_of_a_juvenile_restricted_incident_from_its_csv_and_pdf_whatever_the_exporter_holds()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        // The holder of restricted.juvenile lists the restricted incident's assault on screen.
        var page = await Send(new GetReportRowsQuery(new ReportReference(Definition: OffensesListed), Spring));
        Assert.Equal(5, page.TotalCount);
        Assert.Equal(f.I5, page.Items[0].RecordId);

        var csv = await Send(ExportOf(OffensesListed, ReportFileFormat.Csv, Spring));

        Assert.Equal((4, 1), (csv.RowCount, csv.WithheldCount));
        // Every record the file holds is named on its access row (D32), each once; the withheld incident is not.
        Assert.Equal([f.I1, f.I2, f.I3], csv.Records.Select(r => r.RecordId));
        var lines = CsvLines(csv);
        Assert.Equal("Record type,Record,Number,Date (occurred),Offense,ZIP code", lines[0]);
        var i1 = await IncidentNumberAsync(f.I1);
        Assert.Equal($"Incident,{i1},{f.Number1},2026-03-15,120 Robbery,78701", lines[1]);
        var i5 = await IncidentNumberAsync(f.I5);
        Assert.DoesNotContain(lines, l => l.StartsWith($"Incident,{i5},", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("\"1 row of a juvenile's record withheld from this file: a record restricted as juvenile", StringComparison.Ordinal));
        Assert.Contains("Rows listed: 4", lines);
        Assert.Contains(lines, l => l.StartsWith("\"How this is counted, Each row: One row per incident and NIBRS offense code", StringComparison.Ordinal));

        var pdf = await Send(ExportOf(OffensesListed, ReportFileFormat.Pdf, Spring));
        Assert.Equal((4, 1), (pdf.RowCount, pdf.WithheldCount));
        Assert.Equal([f.I1, f.I2, f.I3], pdf.Records.Select(r => r.RecordId));
        var table = Assert.Single(pdf.Document!.Tables);
        Assert.Equal(["Incident", "Occurred", "Offense", "ZIP code"], table.Headers);
        Assert.Equal(4, table.Rows.Count);
        Assert.Equal([f.Number1, "03/15/2026", "120 Robbery", "78701"], table.Rows[0].Cells);
        // Withheld, not marked: the PDF holds no juvenile's row (D12).
        Assert.False(pdf.Document.Header.ContainsJuvenile);
        Assert.Contains(pdf.Document.Notes, n => n.StartsWith("1 row of a juvenile's record withheld", StringComparison.Ordinal));

        var outputs = await OutputsAsync();
        Assert.Equal(2, outputs.Count);
        Assert.All(outputs, o => Assert.Equal((RecordOutputs.Export, RecordOutputs.ReportRecords, 4, 1), (o.Kind, o.OutputType, o.RowCount, o.WithheldCount)));
        Assert.Equal([RecordOutputs.Csv, RecordOutputs.Pdf], outputs.Select(o => o.Format));
        Assert.Equal("custom report (not saved); 2026-03-01 to 2026-04-30; source offenses; list of offense-code,zip; dated by occurred",
            outputs[0].FilterDescription);
    }

    [Fact]
    public async Task A_list_of_victims_withholds_a_child_by_the_age_on_the_victim_segment_or_by_a_date_of_birth_under_the_child_victim_age()
    {
        await FixtureAsync();
        ActWith(Supervisor);
        // An incident with victims of one assault: an adult; a child of 15 by the age entered on the victim segment; a
        // person of 17 by their name record's date of birth (an adult offender in Texas, at 17, but a child victim until 18:
        // D12 takes the larger age); and a person whose age is unknown, which says nothing.
        var incident = await CreateIncidentAsync(open: false);
        // Born 1 June 2008: 17 at the assault in March 2026, and 18 since June, so only the age at the event withholds them.
        var seventeen = await CreateNameAsync("VICTIM", "SEVENTEEN", new DateTime(2008, 6, 1));
        await Send(new SaveIncidentOffenseCommand(incident, null, "13B", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20", Weapons = [new NibrsWeapon("40")],
        }));
        async Task<Guid> VictimAsync(string? age, Guid? name = null) => await Send(new SaveIncidentVictimCommand(incident, null, new IncidentVictimDetails
        {
            VictimType = "I", OffenseCodes = ["13B"], Age = age, NameId = name, Sex = "F", Race = "W", Injuries = ["N"],
        }));
        var adult = await VictimAsync("40");
        var child = await VictimAsync("15");
        var byBirth = await VictimAsync(null, seventeen);
        var unknown = await VictimAsync("00");
        // A fifth, known only by the age estimated on their involvement in the incident (16 to 20): a child by its youngest.
        var estimatedName = await CreateNameAsync("VICTIM", "ESTIMATED");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, estimatedName, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await using (var db = CreateDb())
        {
            var involvement = await db.NameInvolvements.SingleAsync(x => x.OwnerId == incident && x.NameId == estimatedName);
            db.Entry(involvement).Property(x => x.EstimatedAgeLow).CurrentValue = 16;
            db.Entry(involvement).Property(x => x.EstimatedAgeHigh).CurrentValue = 20;
            await db.SaveChangesAsync();
        }
        var estimated = await VictimAsync(null, estimatedName);
        // A sixth, entered as 15 to 20: the facts band them by the middle (17, a child), and the file withholds a person who
        // may have been a child.
        var ranged = await VictimAsync("1520");
        // A seventh, whose name record has since lost its date of birth: the incident's own copy of the person, taken when they
        // were linked, still says 15.
        var copiedName = await CreateNameAsync("VICTIM", "COPIED", DateTime.UtcNow.Date.AddYears(-15));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, copiedName, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await using (var db = CreateDb())
        {
            var name = await db.Names.SingleAsync(n => n.Id == copiedName);
            db.Entry(name).Property(n => n.DateOfBirth).CurrentValue = null;
            await db.SaveChangesAsync();
            var copy = await db.NameInvolvements.Where(x => x.OwnerId == incident && x.NameId == copiedName).Select(x => x.Snapshot!.DateOfBirth).SingleAsync();
            Assert.NotNull(copy);
        }
        var copied = await VictimAsync(null, copiedName);
        await using (var db = CreateDb())
        {
            var record = await db.Incidents.SingleAsync(i => i.Id == incident);
            record.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }
        var number = await IncidentNumberAsync(incident);
        await using (var db = CreateDb())
        {
            await db.VictimFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            var march20 = new DateOnly(2026, 3, 20);
            db.VictimFacts.AddRange(new[] { adult, child, byBirth, unknown, estimated, ranged, copied }.Select(v => new VictimFact
            {
                IncidentId = incident, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
                OccurredDate = march20, OccurredYear = 2026, OccurredMonth = 3, OccurredDay = march20.DayNumber, OccurredHour = 12,
                EnteredDate = march20, EnteredYear = 2026, EnteredMonth = 3, EnteredDay = march20.DayNumber,
                ApprovedDate = march20, ApprovedYear = 2026, ApprovedMonth = 3, ApprovedDay = march20.DayNumber,
                VictimId = v, OffenseCode = "13B", FbiCategory = NibrsOffenseGroups.CategoryOf("13B"), CrimeAgainst = "Person",
                VictimType = "I", AgeBand = v == adult ? ReportAgeBands.From35To44 : ReportAgeBands.Unknown, Sex = "F", Race = "W",
                RelationshipCategory = "unknown",
            }));
            await db.SaveChangesAsync();
        }
        var victims = new ReportDefinition { Source = C.Victims, Output = ReportOutput.Rows, RowFields = [C.OffenseCode, C.Sex] };
        Assert.Equal(7, (await Send(new GetReportRowsQuery(new ReportReference(Definition: victims), Spring))).TotalCount);

        var csv = await Send(ExportOf(victims, ReportFileFormat.Csv, Spring));

        Assert.Equal((2, 5), (csv.RowCount, csv.WithheldCount));
        Assert.Equal([incident], csv.Records.Select(r => r.RecordId));
        Assert.Contains(CsvLines(csv), l => l.StartsWith("\"5 rows of a child victim or a juvenile's record withheld from this file: a victim under 18", StringComparison.Ordinal));
        var pdf = await Send(ExportOf(victims, ReportFileFormat.Pdf, Spring));
        Assert.Equal((2, 5), (pdf.RowCount, pdf.WithheldCount));

        // Once the incident is restricted as juvenile, every victim row of it is withheld, the adults' too (D12).
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        Assert.Equal(7, (await Send(new GetReportRowsQuery(new ReportReference(Definition: victims), Spring))).TotalCount);
        var restricted = await Send(ExportOf(victims, ReportFileFormat.Csv, Spring));
        Assert.Equal((0, 7), (restricted.RowCount, restricted.WithheldCount));
        Assert.Empty(restricted.Records);

        // The person of 17 is an adult as an offender: the same person arrested would not be withheld as a juvenile.
        Assert.False(ExportJuveniles.ReportedAgeUnder("17", 17));
        Assert.True(ExportJuveniles.ReportedAgeUnder("17", 18));
    }

    /// <summary>A custodian of records lists a sealed record on the screen. The file has no row of it, and neither its count nor its text says one was left out (3.3 B9).</summary>
    [Fact]
    public async Task A_list_in_a_file_has_no_row_of_a_sealed_record_its_custodians_either()
    {
        await FixtureAsync();
        ActWith(new HashSet<string>(Analyst) { Permissions.RestrictedSealed });
        var before = await Send(ExportOf(OffensesListed, ReportFileFormat.Csv, Spring));
        var sealedIncident = before.Records[0].RecordId!.Value;
        var onScreen = (await Send(new GetReportRowsQuery(new ReportReference(Definition: OffensesListed), Spring))).Items;
        var ofIt = onScreen.Count(r => r.RecordId == sealedIncident);
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(sealedIncident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        Assert.Equal(ofIt, (await Send(new GetReportRowsQuery(new ReportReference(Definition: OffensesListed), Spring))).Items.Count(r => r.RecordId == sealedIncident));
        foreach (var format in new[] { ReportFileFormat.Csv, ReportFileFormat.Pdf })
        {
            var file = await Send(ExportOf(OffensesListed, format, Spring));
            Assert.Equal((before.RowCount - ofIt, before.WithheldCount), (file.RowCount, file.WithheldCount));
            Assert.Equal(before.Records.Skip(1).Select(r => r.RecordId), file.Records.Select(r => r.RecordId));
        }
        Assert.DoesNotContain(CsvLines(await Send(ExportOf(OffensesListed, ReportFileFormat.Csv, Spring))), l => l.Contains("ealed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_list_of_arrests_withholds_a_juveniles_arrest_by_date_of_birth_or_its_nibrs_age_with_no_restriction_and_one_restricted_as_juvenile()
    {
        await FixtureAsync();
        // A child of 14 arrested: 1.3 restricts the arrest; lifted here, only the date of birth can withhold its row.
        var child = await CreateNameAsync("ARRESTED", "CHILD", DateTime.UtcNow.Date.AddYears(-14));
        var childs = await ArrestAsync(child);
        await using (var db = CreateDb())
        {
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordId == childs).ExecuteDeleteAsync();
            await db.ArrestFacts.IgnoreQueryFilters().Where(a => a.ArrestId == childs).ExecuteDeleteAsync();
            var number = await db.Arrests.Where(a => a.Id == childs).Select(a => a.RecordNumber).SingleAsync();
            db.ArrestFacts.Add(Arrest<ArrestFact>(childs, number, new DateOnly(2026, 4, 10), null, child, null, null));
            await db.SaveChangesAsync();
        }
        // A person with no date of birth whose age at the arrest was entered on its NIBRS arrestee segment (DE 47) as 15: 1.3
        // restricts nothing, the facts band them 10 to 17, and the file withholds the row by that age.
        var unknownBirth = await CreateNameAsync("ARRESTED", "NODOB");
        var byAge = await ArrestAsync(unknownBirth);
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.Id == byAge);
            db.Entry(arrest).Property(a => a.NibrsAge).CurrentValue = "15";
            await db.ArrestFacts.IgnoreQueryFilters().Where(a => a.ArrestId == byAge).ExecuteDeleteAsync();
            db.ArrestFacts.Add(Arrest<ArrestFact>(byAge, arrest.RecordNumber, new DateOnly(2026, 4, 12), null, unknownBirth, null, null) with { AgeBand = ReportAgeBands.From10To17 });
            await db.SaveChangesAsync();
        }
        var marchToMay = new ReportParameters { From = new DateOnly(2026, 3, 1), To = new DateOnly(2026, 5, 31) };
        var arrests = new ReportDefinition { Source = C.Arrests, Output = ReportOutput.Rows, RowFields = [C.MostSeriousCharge] };

        // An exporter who may not open the restricted arrest (who neither holds restricted.juvenile nor took part in it) lists
        // four on screen; the file still withholds the child's and the one aged 15 by its NIBRS segment.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Analyst);
        var onScreen = await Send(new GetReportRowsQuery(new ReportReference(Definition: arrests), marchToMay));
        Assert.Equal(4, onScreen.TotalCount);
        var csv = await Send(ExportOf(arrests, ReportFileFormat.Csv, marchToMay));
        Assert.Equal((2, 2), (csv.RowCount, csv.WithheldCount));
        Assert.DoesNotContain(childs, csv.Records.Select(r => r.RecordId));
        Assert.DoesNotContain(byAge, csv.Records.Select(r => r.RecordId));

        // A holder of restricted.juvenile lists all five, the restricted adult's arrest of 10 May included: three withheld.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        Assert.Equal(5, (await Send(new GetReportRowsQuery(new ReportReference(Definition: arrests), marchToMay))).TotalCount);
        var holder = await Send(new ExportReportResultCommand(new ReportReference(Definition: arrests), ReportFileFormat.Pdf, marchToMay));
        Assert.Equal((2, 3), (holder.RowCount, holder.WithheldCount));
        Assert.Equal(2, holder.Records.Count);
        Assert.All(holder.Records, r => Assert.Equal("Arrest", r.RecordType));
    }

    [Fact]
    public async Task A_list_of_citations_or_violations_withholds_a_juveniles_by_date_of_birth_or_nibrs_age_and_a_restricted_one()
    {
        var f = await FixtureAsync();
        var child = await CreateNameAsync("CITED", "CHILD", DateTime.UtcNow.Date.AddYears(-14));
        var adult = await CreateNameAsync("CITED", "ADULT", new DateTime(1980, 1, 1));
        var childs = await IssuedCitationAsync(child, "CT-J", f.I1);
        var restricted = await IssuedCitationAsync(adult, "CT-R", f.I1);
        var adults = await IssuedCitationAsync(adult, "CT-A", f.I1);
        // A defendant with no date of birth, entered as 16 on the citation's NIBRS arrestee segment.
        var byAge = await IssuedCitationAsync(await CreateNameAsync("CITED", "NODOB"), "CT-N", f.I1);
        await using (var db = CreateDb())
        {
            Guid[] ours = [childs, restricted, adults, byAge];
            var cited = await db.Citations.SingleAsync(c => c.Id == byAge);
            db.Entry(cited).Property(c => c.NibrsAge).CurrentValue = "16";
            // The child's citation was restricted by 1.3 when it was issued; lifted here, only the date of birth withholds it.
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => ours.Contains(r.RecordId)).ExecuteDeleteAsync();
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(restricted, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation, RecordRestrictions.Juvenile, DateTime.UtcNow));
            await db.CitationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ViolationFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            var numbers = await db.Citations.Where(c => ours.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.RecordNumber);
            var march20 = new DateOnly(2026, 3, 20);
            foreach (var id in ours)
            {
                db.CitationFacts.Add(CitationRow<CitationFact>(id, numbers[id], march20));
                db.ViolationFacts.Add(CitationRow<ViolationFact>(id, numbers[id], march20) with { ChargeId = Guid.NewGuid(), Level = "MC" });
            }
            await db.SaveChangesAsync();
        }
        ActWith(Supervisor);
        foreach (var source in new[] { C.Citations, C.Violations })
        {
            var list = new ReportDefinition { Source = source, Output = ReportOutput.Rows, RowFields = [C.Court] };
            Assert.Equal(4, (await Send(new GetReportRowsQuery(new ReportReference(Definition: list), Spring))).TotalCount);

            var csv = await Send(ExportOf(list, ReportFileFormat.Csv, Spring));
            Assert.Equal((1, 3), (csv.RowCount, csv.WithheldCount));
            Assert.Equal([adults], csv.Records.Select(r => r.RecordId));
            var pdf = await Send(ExportOf(list, ReportFileFormat.Pdf, Spring));
            Assert.Equal((1, 3), (pdf.RowCount, pdf.WithheldCount));
            Assert.Equal("Citation", pdf.Document!.Tables.Single().Headers[0]);
        }
    }

    [Fact]
    public async Task The_juvenile_tests_withhold_a_row_whose_record_or_victim_they_cannot_read()
    {
        // A protective check fails closed (D12): a row whose record cannot be read to decide is withheld. The facts could
        // name such a record only between a change and the worker's next pass (a victim removed from the incident).
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var zone = AgencyTimeZone.FromConfigValue(null);
        var day = new DateOnly(2026, 3, 15);
        await using (var db = CreateDb())
        {
            var unknownArrest = Guid.NewGuid();
            var unknownCitation = Guid.NewGuid();
            var removedVictim = Guid.NewGuid();
            Assert.Equal([unknownArrest], await ExportJuveniles.ArrestsAsync(db, [(unknownArrest, day)], new HashSet<Guid>(), zone, 17, default));
            Assert.Equal([unknownCitation], await ExportJuveniles.CitationsAsync(db, [(unknownCitation, day)], new HashSet<Guid>(), 17, default));
            Assert.Equal([removedVictim], await ExportJuveniles.ChildVictimsAsync(db, [(removedVictim, f.I1, day)], zone, 18, default));
        }

        // Through a file: a victim row of an incident whose victim segment is gone is withheld and counted.
        var number = await IncidentNumberAsync(f.I1);
        await using (var db = CreateDb())
        {
            await db.VictimFacts.IgnoreQueryFilters().ExecuteDeleteAsync();
            db.VictimFacts.Add(new VictimFact
            {
                IncidentId = f.I1, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
                OccurredDate = day, OccurredYear = 2026, OccurredMonth = 3, OccurredDay = day.DayNumber, OccurredHour = 12,
                EnteredDate = day, EnteredYear = 2026, EnteredMonth = 3, EnteredDay = day.DayNumber,
                ApprovedDate = day, ApprovedYear = 2026, ApprovedMonth = 3, ApprovedDay = day.DayNumber,
                VictimId = Guid.NewGuid(), OffenseCode = "120", FbiCategory = NibrsOffenseGroups.CategoryOf("120"), CrimeAgainst = "Property",
                VictimType = "I", AgeBand = ReportAgeBands.From35To44, RelationshipCategory = "unknown",
            });
            await db.SaveChangesAsync();
        }
        var victims = new ReportDefinition { Source = C.Victims, Output = ReportOutput.Rows, RowFields = [C.OffenseCode] };
        Assert.Equal(1, (await Send(new GetReportRowsQuery(new ReportReference(Definition: victims), Spring))).TotalCount);
        var csv = await Send(ExportOf(victims, ReportFileFormat.Csv, Spring));
        Assert.Equal((0, 1), (csv.RowCount, csv.WithheldCount));
        Assert.Empty(csv.Records);
    }

    private T CitationRow<T>(Guid id, long number, DateOnly date) where T : CitationFactColumns, new() => new()
    {
        CitationId = id, JurisdictionId = JurisdictionId, AgencyId = AgencyA, RecordNumber = number, Status = nameof(RecordStatus.Open),
        IssueDate = date, IssueYear = date.Year, IssueMonth = date.Month, IssueDay = date.DayNumber, IssueHour = 9,
        IssuedAtUtc = date.ToDateTime(new TimeOnly(15, 0), DateTimeKind.Utc), AgeBand = ReportAgeBands.From35To44,
    };

    private async Task<Guid> IssuedCitationAsync(Guid person, string number, Guid incidentId)
    {
        await using var db = CreateDb();
        var issuedAt = new DateTime(2026, 3, 3, 9, 0, 0);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", issuedAt, number, null);
        var context = new UserModificationContext(UserA);
        citation.UpdateDetails("Speeding", issuedAt, Guid.NewGuid(), number, person, context, null);
        citation.AcquireLock(context, TimeSpan.FromMinutes(15));
        citation.Issue(context, new CitationIssueFacts(
            HasDefendantName: true, HasDefendantAddress: true, HasOffense: true, HasOffenseLocation: true,
            HasOfficerName: true, HasCourtAddress: true,
            CourtAppearanceDateTime: issuedAt.Date.AddDays(30).AddHours(9),
            HasViolationStatute: true, HasOfficerIdentifier: true, HasOfficerUnit: true,
            HasDefendantDateOfBirth: true, HasDriversLicense: true, HasVehiclePlate: true,
            HasDefendantSignature: true), CitationIssuePolicy.Default);
        citation.ReleaseLock(context);
        db.Citations.Add(citation);
        db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incidentId, citation.Id, UserA));
        await db.SaveChangesAsync();
        return citation.Id;
    }

    [Fact]
    public async Task A_list_of_cases_withholds_a_case_whose_incident_is_restricted_as_juvenile()
    {
        var f = await FixtureAsync();
        ActWith(Supervisor);
        var caseOnI5 = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(f.I5));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
        await using (var db = CreateDb())
        {
            await db.CaseFacts.IgnoreQueryFilters().Where(c => c.CaseId == caseOnI5).ExecuteDeleteAsync();
            db.CaseFacts.Add(Case(caseOnI5, f.I5, await IncidentNumberAsync(f.I5), CaseStatus.Active, today.AddDays(-5)));
            await db.SaveChangesAsync();
        }
        var cases = new ReportDefinition { Source = C.Cases, Output = ReportOutput.Rows, RowFields = [C.CaseState] };
        var lastFourMonths = new ReportParameters { From = today.AddDays(-120), To = today };
        Assert.Equal(4, (await Send(new GetReportRowsQuery(new ReportReference(Definition: cases), lastFourMonths))).TotalCount);

        var csv = await Send(ExportOf(cases, ReportFileFormat.Csv, lastFourMonths));

        Assert.Equal((3, 1), (csv.RowCount, csv.WithheldCount));
        Assert.All(csv.Records, r => Assert.Equal("Case", r.RecordType));
        Assert.DoesNotContain(caseOnI5, csv.Records.Select(r => r.RecordId));
        Assert.Equal("Record type,Record,Number,Date (opened),Status", CsvLines(csv)[0]);
    }

    [Fact]
    public async Task A_list_over_the_agencys_row_cap_is_refused_counting_the_rows_it_would_withhold_and_the_refusal_is_logged()
    {
        await FixtureAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ExportMaxRows, "100"));
            var a1 = await db.ArrestFacts.Where(a => a.ArrestDate == new DateOnly(2026, 3, 5)).Select(a => new { a.ArrestId, a.RecordNumber }).SingleAsync();
            db.ArrestChargeFacts.AddRange(Enumerable.Range(0, 98).Select(_ =>
                Arrest<ArrestChargeFact>(a1.ArrestId, a1.RecordNumber, new DateOnly(2026, 3, 5), null, null, "F2", "120") with { ChargeId = Guid.NewGuid() }));
            await db.SaveChangesAsync();
        }
        ActWith(Analyst);
        var charges = new ReportDefinition { Source = C.ArrestCharges, Output = ReportOutput.Rows, RowFields = [C.ChargeLevel] };

        // 101 charges in the period: the fixture's three and these 98, over the 100 the agency allows.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(ExportOf(charges, ReportFileFormat.Csv, Spring)));
        Assert.Contains("101 rows, more than the 100", refused.Message);
        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.Refused, RecordOutputs.ReportRecords, RecordOutputs.Csv, 101), (output.Outcome, output.OutputType, output.Format, output.RowCount));
    }

    // ---- Who may export what (D27, D32) ------------------------------------------------------------------------------

    [Fact]
    public async Task A_list_needs_records_export_as_a_pdf_too_and_a_definition_not_saved_needs_reports_build_both_refused_before_anything_is_logged()
    {
        await FixtureAsync();

        // Figures print on records.print; a list of records is records in bulk, so its PDF needs records.export (D32).
        ActWith(Without(Analyst, Permissions.RecordsExport));
        var listPdf = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(ExportOf(OffensesListed, ReportFileFormat.Pdf, Spring)));
        Assert.Equal(Permissions.RecordsExport, listPdf.Permission);
        var figuresCsv = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(ExportOf(OffensesByCategory, ReportFileFormat.Csv, Spring)));
        Assert.Equal(Permissions.RecordsExport, figuresCsv.Permission);
        Assert.Empty(await OutputsAsync());
        Assert.NotNull((await Send(ExportOf(OffensesByCategory, ReportFileFormat.Pdf, Spring))).Document);

        ActWith(Without(Analyst, Permissions.RecordsPrint));
        var figuresPdf = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(ExportOf(OffensesByCategory, ReportFileFormat.Pdf, Spring)));
        Assert.Equal(Permissions.RecordsPrint, figuresPdf.Permission);

        // Exporting a definition one is composing is building it (D27), as running it is.
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsExport });
        var building = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() => Send(ExportOf(OffensesByCategory, ReportFileFormat.Csv, Spring)));
        Assert.Equal(Permissions.ReportsBuild, building.Permission);
        // A field the exporter may not use is refused, naming it, as the run refuses it (D25).
        ActWith(Without(Analyst, Permissions.LocationRead));
        var location = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
            Send(ExportOf(OffensesByCategory with { Rows = [C.Zip] }, ReportFileFormat.Csv, Spring)));
        Assert.Equal(Permissions.LocationRead, location.Permission);

        Assert.Single(await OutputsAsync());
    }

    [Fact]
    public async Task A_shared_reports_file_never_holds_a_filters_values_its_exporter_may_not_use_and_names_none_in_the_log()
    {
        // Fixes F1: a saved report's read withholds an officer filter's values from a reader without reports.officer. Its
        // file must not hand them over either: the export is refused, naming the permission, before anything is written
        // or logged (D25), whether the report is a table or a list, for a sharee and for an administrator.
        await FixtureAsync();
        ActWith(Supervisor);
        var byOfficer = await Send(new SaveReportCommand(null, null, "One officer's citations", null, new ReportDefinition
        {
            Source = C.Citations, Columns = SavedReports.PeriodDimension, Measures = [M.Citations],
            Filters = [new ReportFilter(C.Officer, ["badge:4471"])],
        }));
        var listed = await Send(new SaveReportCommand(null, null, "One officer's citations listed", null, new ReportDefinition
        {
            Source = C.Citations, Output = ReportOutput.Rows, RowFields = [C.Court], Filters = [new ReportFilter(C.Officer, ["badge:4471"])],
        }));
        await Send(new ShareReportCommand(byOfficer.Id, byOfficer.Version, ReportSharing.Agency, []));
        await Send(new ShareReportCommand(listed.Id, listed.Version, ReportSharing.Agency, []));

        ActAs(Guid.NewGuid(), AgencyA);
        foreach (var reader in new[] { new HashSet<string>(Officer) { Permissions.RecordsExport }, new HashSet<string>(RolePermissions.For(RoleNames.Admin)) })
        {
            Assert.DoesNotContain(Permissions.ReportsOfficer, reader);
            ActWith(reader);
            foreach (var (id, format) in new[] { (byOfficer.Id, ReportFileFormat.Pdf), (byOfficer.Id, ReportFileFormat.Csv), (listed.Id, ReportFileFormat.Csv), (listed.Id, ReportFileFormat.Pdf) })
            {
                var refused = await Assert.ThrowsAsync<ReportNeedsPermissionException>(() =>
                    Send(new ExportReportResultCommand(new ReportReference(SavedReportId: id), format, Spring)));
                Assert.Equal(Permissions.ReportsOfficer, refused.Permission);
                Assert.DoesNotContain("4471", refused.Message);
            }
        }
        Assert.Empty(await OutputsAsync());

        // A holder of reports.officer gets the file; it prints the badge it filters on, and the log counts it, never names it.
        ActAs(UserA, AgencyA);
        ActWith(Supervisor);
        var file = await Send(new ExportReportResultCommand(new ReportReference(SavedReportId: byOfficer.Id), ReportFileFormat.Pdf, Spring));
        Assert.Contains(new ReportDocumentField("Filter: Officer on the citation (D16)", "Badge 4471"), file.Document!.About);
        Assert.Contains("Citation counts are not a quota or a measure of officer performance.", file.Document.Captions);
        var output = Assert.Single(await OutputsAsync());
        Assert.Contains("officer 1 value", output.FilterDescription);
        Assert.DoesNotContain("4471", output.FilterDescription!);

        // An officer filtered on by their name record, on no citation in the period, is said to be so, not to be missing.
        var byName = OffensesByCategory with
        {
            Source = C.Citations, Rows = [], Measures = [M.Citations], Filters = [new ReportFilter(C.Officer, ["name:" + Guid.NewGuid().ToString("D")])],
        };
        var none = await Send(ExportOf(byName, ReportFileFormat.Pdf, Spring));
        Assert.Contains(new ReportDocumentField("Filter: Officer on the citation (D16)", "An officer on no citation in this period"), none.Document!.About);
    }

    [Fact]
    public async Task A_custom_reports_export_takes_its_period_and_comparison_only_and_names_one_report()
    {
        await FixtureAsync();
        ActWith(Analyst);

        async Task<string[]> RefusedAsync(ExportReportResultCommand command) =>
            (await Assert.ThrowsAsync<ValidationException>(() => Send(command))).Errors.Select(e => e.PropertyName).Distinct().ToArray();

        Assert.Contains("Parameters.Rows", await RefusedAsync(ExportOf(OffensesByCategory, ReportFileFormat.Csv, Spring with { Rows = "fbi-category" })));
        Assert.Contains("Parameters", await RefusedAsync(new ExportReportResultCommand(new ReportReference(Definition: OffensesByCategory), ReportFileFormat.Csv)));
        Assert.Contains("Date", await RefusedAsync(new ExportReportResultCommand(new ReportReference(Definition: OffensesByCategory), ReportFileFormat.Csv,
            Spring, new DailyActivityWindow(new DateOnly(2026, 3, 5)))));
        Assert.Contains("Report", await RefusedAsync(new ExportReportResultCommand(
            new ReportReference(StandardReports.Offenses, Definition: OffensesByCategory), ReportFileFormat.Csv, Spring)));
        Assert.Contains("Report.Definition.Source", await RefusedAsync(ExportOf(OffensesByCategory with { Source = "people" }, ReportFileFormat.Csv, Spring)));
        Assert.Empty(await OutputsAsync());
    }
}
