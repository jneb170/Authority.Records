using Authority.Records.Testing;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// The record prints (1.7) through the real pipeline on SQLite: each print is permission-checked, reads its sections
/// through the record's own queries, names what the viewer may not see, carries the agency's header, marking and
/// output number, and is recorded in the output log and the audit trail before it is handed out.
/// </summary>
public sealed class RecordPrintFlowTests : MasterIndexHarness
{
    private static HashSet<string> Holding(params string[] permissions) => [.. permissions];

    [Fact]
    public async Task An_incident_print_is_logged_and_carries_the_output_number_and_marking()
    {
        UserNames[UserA] = "Pat Printer";
        var incidentId = await CreateIncidentAsync(open: false, number: "26-PRINT01");

        var report = await Send(new PrintIncidentReportCommand(incidentId, Recipient: "  District Attorney  "));

        Assert.Equal("Incident 26-PRINT01", report.RecordLabel);
        Assert.Equal("DRAFT", report.Watermark);
        var front = (ReportFields)report.Sections[0].Blocks[0];
        Assert.Contains(front.Fields, f => f.Label == "Supervisor review" && !string.IsNullOrEmpty(f.Value));
        Assert.Equal("Police records", report.Header.AgencyHeader);
        Assert.Equal("Pat Printer", report.Header.PrintedBy);
        Assert.Equal("District Attorney", report.Header.Recipient);
        Assert.StartsWith(ConfigurationKeys.PrintInternalCopyLine, report.Header.Marking);
        Assert.Matches(@"^P-\d{4}-000001$", report.Header.OutputNumber);
        Assert.Equal(PrintSections.Front, report.Sections[0].Code);
        Assert.Equal(
            // No family violence section: nobody answered it, and nothing on the report shows signs of any.
            [PrintSections.Front, .. PrintSections.Incident.Where(s => s != PrintSections.FamilyViolence)],
            report.Sections.Select(s => s.Code));
        Assert.Empty(report.NotIncluded);

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(RecordOutputs.IncidentReport, output.OutputType);
        Assert.Equal(RecordOutputs.Pdf, output.Format);
        Assert.Equal(incidentId, output.SubjectId);
        Assert.Equal("District Attorney", output.Recipient);
        Assert.Equal(AgencyA, output.AgencyId);
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Printed");
        Assert.Contains(incidentId.ToString(), audit.Payload);
        Assert.Contains(report.Header.OutputNumber, audit.Message);
    }

    [Fact]
    public async Task Only_the_sections_asked_for_are_printed_and_logged()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINT02");

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Narratives, PrintSections.Persons]));

        // In the report's order, whatever order they were asked in.
        Assert.Equal([PrintSections.Front, PrintSections.Persons, PrintSections.Narratives], report.Sections.Select(s => s.Code));
        Assert.Null(report.Watermark);
        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("front,persons,narratives", output.Sections);
    }

    [Fact]
    public async Task A_section_the_viewer_may_not_read_is_left_out_and_named()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINT03");
        ActWith(Holding(Permissions.RecordsPrint, Permissions.IncidentRead));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Persons, PrintSections.Case]));

        Assert.Equal([PrintSections.Front], report.Sections.Select(s => s.Code));
        Assert.Contains(report.NotIncluded, n => n.StartsWith(PrintSections.Label(PrintSections.Persons)) && n.Contains("no permission"));
        Assert.Contains(report.NotIncluded, n => n.StartsWith(PrintSections.Label(PrintSections.Case)));
        await using var db = CreateDb();
        Assert.Equal("front", (await db.RecordOutputs.IgnoreQueryFilters().SingleAsync()).Sections);
        ActWith(null);
    }

    [Fact]
    public async Task A_print_needs_the_print_permission_and_the_records_own_read_permission()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINT04");

        ActWith(Holding(Permissions.IncidentRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintIncidentReportCommand(incidentId)));
        ActWith(Holding(Permissions.RecordsPrint));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintIncidentReportCommand(incidentId)));
        ActWith(Holding(Permissions.RecordsPrint, Permissions.CaseRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintArrestReportCommand(Guid.NewGuid())));
        ActWith(null);

        await using var db = CreateDb();
        Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Another_agencys_incident_is_not_found_and_nothing_is_logged()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINT05");
        ActAs(UserB, AgencyB);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintIncidentReportCommand(incidentId)));

        Assert.Equal("Incident record not found.", error.Message);
        ActAs(UserA, AgencyA);
        await using var db = CreateDb();
        Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    /// <summary>Post-MVP item 12: the arrest print heads a narrative with its kind, and one with none as it always was.</summary>
    [Fact]
    public async Task An_arrest_print_heads_each_narrative_with_its_kind()
    {
        var nameId = await CreateNameAsync("Printkind", "Ada", new DateTime(1990, 6, 1));
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, new DateTime(2025, 7, 1, 10, 0, 0), "AR-PRINTKIND", null);
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }
        var kind = (await Send(new Modules.Records.Application.Picklists.Queries.GetPicklistItems.GetPicklistItemsQuery(PicklistTypes.NarrativeKind)))
            .Single(i => i.Value == NarrativeKinds.ArrestNarrative).Id;
        await Send(new Modules.Records.Application.Narratives.Commands.CreateNarrative.CreateNarrativeCommand(
            NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest", "Taken into custody.", KindId: kind));
        await Send(new Modules.Records.Application.Narratives.Commands.CreateNarrative.CreateNarrativeCommand(
            NarrativeOwnerTypes.Arrest, arrest.Id, "Transport", "Taken to the county jail."));

        var report = await Send(new PrintArrestReportCommand(arrest.Id, Sections: [PrintSections.Narratives]));

        Assert.Equal(
            ["Arrest narrative: Arrest", "Narrative: Transport"],
            report.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks.OfType<ReportText>().Select(t => t.Heading));
    }

    [Fact]
    public async Task An_arrest_of_a_juvenile_is_marked_by_the_linked_names_date_of_birth()
    {
        var nameId = await CreateNameAsync("Printyoung", "Ike", new DateTime(2010, 6, 1));
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, new DateTime(2025, 7, 1, 10, 0, 0), "AR-PRINT1", null);
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }

        var report = await Send(new PrintArrestReportCommand(arrest.Id));

        Assert.Equal("Arrest AR-PRINT1", report.RecordLabel);
        Assert.Equal("DRAFT", report.Watermark);
        Assert.True(report.Header.ContainsJuvenile);
        Assert.EndsWith("Contains juvenile information.", report.Header.Marking);
        Assert.Equal([PrintSections.Front, .. PrintSections.Arrest], report.Sections.Select(s => s.Code));
        Assert.Contains(report.Sections.Single(s => s.Code == PrintSections.Photo).Blocks, b => b is ReportNote { Text: "No photo." });
        await using var check = CreateDb();
        Assert.Equal(RecordOutputs.ArrestReport, (await check.RecordOutputs.IgnoreQueryFilters().SingleAsync()).OutputType);
    }

    private const string NotForThePublic = "Not for release to the public.";

    /// <summary>
    /// 3.3 D15: a print of a record under an order of nondisclosure is for use inside the agency, and says so with the law the order
    /// rests on, whether the record printed is the one under the order or one it shows. A reader the agency keeps such records from is
    /// told nothing by the print of a record they may see.
    /// </summary>
    [Fact]
    public async Task A_print_of_a_record_under_an_order_of_nondisclosure_says_it_is_not_for_the_public()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTND");
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var arrest = new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("Printorder", "Kay", new DateTime(1980, 6, 1)),
            new DateTime(2025, 7, 1, 10, 0, 0), "AR-PRINTND", incidentId);
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrest.Id, UserA));
            await db.SaveChangesAsync();
        }
        async Task<(string Incident, string Case, string Arrest)> MarkingsAsync() => (
            (await Send(new PrintIncidentReportCommand(incidentId))).Header.Marking,
            (await Send(new PrintCaseReportCommand(caseId))).Header.Marking,
            (await Send(new PrintArrestReportCommand(arrest.Id))).Header.Marking);

        var before = await MarkingsAsync();
        Assert.DoesNotContain("order", before.Incident + before.Case + before.Arrest, StringComparison.OrdinalIgnoreCase);

        // The arrest alone: its report and the case show it, so all three say so.
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrest.Id);
        var law = CourtOrderKinds.FindAny(CourtOrderKinds.TexasNondisclosure)!.Authority;
        var line = $"Under a court order restricting disclosure ({law}). {NotForThePublic}";
        var after = await MarkingsAsync();
        Assert.All(new[] { after.Incident, after.Case, after.Arrest }, m => Assert.EndsWith(line, m));
        Assert.All(new[] { after.Incident, after.Case, after.Arrest }, m => Assert.StartsWith(ConfigurationKeys.PrintInternalCopyLine, m));

        // Kept to the permission: the arrest is not on the report's print for a reader without it, and the print does not say why.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        ActWith(Holding(Permissions.RecordsPrint, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CaseRead));
        var kept = await Send(new PrintIncidentReportCommand(incidentId));
        Assert.DoesNotContain("order", kept.Header.Marking, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AR-PRINTND", string.Join("\n", AllText(kept)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new PrintArrestReportCommand(arrest.Id)));
    }

    [Fact]
    public async Task An_arrest_of_a_juvenile_is_marked_though_the_printer_cannot_read_names_or_incidents()
    {
        // The marking is decided from the linked name and the primary incident though the printer holds neither
        // name.read nor incident.read; nothing of either prints.
        var nameId = await CreateNameAsync("Printhidden", "Lou", new DateTime(2010, 6, 1));
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, new DateTime(2025, 7, 1, 10, 0, 0), "AR-PRINTHID", null);
        // Seventeen (an adult in Texas) at the arrest, sixteen when the incident occurred.
        var conductName = await CreateNameAsync("Printconduct", "Max", DateTime.Today.AddYears(-17).AddDays(-20));
        var incidentId = await CreateIncidentAsync(number: "26-PRINTHID");
        Arrest conduct;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            var context = new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            incident.UpdateDetails(incident.Details, DateTime.SpecifyKind(DateTime.Today.AddDays(-40), DateTimeKind.Utc), context);
            conduct = new Arrest(JurisdictionId, AgencyA, conductName, DateTime.Today.AddDays(-1).AddHours(9), "AR-PRINTHID2", incidentId);
            db.Arrests.AddRange(arrest, conduct);
            await db.SaveChangesAsync();
        }

        ActWith(Holding(Permissions.RecordsPrint, Permissions.ArrestRead));
        var report = await Send(new PrintArrestReportCommand(arrest.Id));
        var byConduct = await Send(new PrintArrestReportCommand(conduct.Id));
        ActWith(null);

        Assert.True(report.Header.ContainsJuvenile);
        Assert.EndsWith("Contains juvenile information.", report.Header.Marking);
        Assert.True(byConduct.Header.ContainsJuvenile);
        // The dates decided the marking; neither they nor the incident they came from are printed.
        foreach (var printed in new[] { report, byConduct }.Select(r => string.Join("\n", AllText(r))))
        {
            Assert.DoesNotContain("06/01/2010", printed);
            Assert.DoesNotContain("2010-06-01", printed);
            Assert.DoesNotContain("26-PRINTHID", printed);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_linked_arrest_is_marked_juvenile_by_any_incident_it_is_linked_to_on_another_incidents_print(bool earlierIsPrimary)
    {
        // Seventeen (an adult in Texas) at the arrest and at the printed incident, sixteen at an earlier one the arrest is also
        // linked to, its own primary incident or not: the conduct that makes the person a child is that incident's.
        var nameId = await CreateNameAsync("Printearlier", "Ned", DateTime.Today.AddYears(-17).AddDays(-20));
        var earlierId = await CreateIncidentAsync(number: "26-PRINTEARLY");
        var printedId = await CreateIncidentAsync(number: "26-PRINTLATER");
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, DateTime.Today.AddDays(-1).AddHours(9), "AR-PRINTEARLY", earlierIsPrimary ? earlierId : printedId);
        await using (var db = CreateDb())
        {
            var context = new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA);
            foreach (var (id, daysAgo) in new[] { (earlierId, 40), (printedId, 2) })
            {
                var incident = await db.Incidents.SingleAsync(i => i.Id == id);
                incident.AcquireLock(context, TimeSpan.FromMinutes(5));
                incident.UpdateDetails(incident.Details, DateTime.SpecifyKind(DateTime.Today.AddDays(-daysAgo), DateTimeKind.Utc), context);
            }
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }
        foreach (var id in new[] { printedId, earlierId })
            await Send(new Modules.Records.Application.Arrests.Commands.LinkArrestToIncident.LinkArrestToIncidentCommand(arrest.Id, id));

        var report = await Send(new PrintIncidentReportCommand(printedId, Sections: [PrintSections.Persons, PrintSections.Links]));

        Assert.True(report.Header.ContainsJuvenile);
        var links = (ReportTable)report.Sections.Single(x => x.Code == PrintSections.Links).Blocks[0];
        Assert.Equal("Printearlier, Ned (JUVENILE)", Assert.Single(links.Rows)[1]);
        var persons = report.Sections.Single(x => x.Code == PrintSections.Persons).Blocks.OfType<ReportTable>().ToList();
        var arrestee = Assert.Single(persons[^1].Rows);
        Assert.EndsWith("(JUVENILE)", arrestee[1]);
    }

    [Fact]
    public async Task A_case_prints_by_its_own_id_or_its_incidents_record_number()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINT06");
        await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(incidentId));
        Guid caseId;
        long incidentRecord;
        await using (var db = CreateDb())
        {
            caseId = await db.Cases.Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
            incidentRecord = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        }

        var byId = await Send(new PrintCaseReportCommand(CaseId: caseId));
        var byIncident = await Send(new PrintCaseReportCommand(IncidentRecordNumber: incidentRecord));

        Assert.Equal("Case on incident 26-PRINT06", byId.RecordLabel);
        Assert.Equal(byId.RecordLabel, byIncident.RecordLabel);
        Assert.Equal([PrintSections.Front, .. PrintSections.CaseReport], byId.Sections.Select(s => s.Code));
        Assert.NotEqual(byId.Header.OutputNumber, byIncident.Header.OutputNumber);
        await using var check = CreateDb();
        var outputs = await check.RecordOutputs.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(2, outputs.Count);
        Assert.All(outputs, o => Assert.Equal(caseId, o.SubjectId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCaseReportCommand(CaseId: Guid.NewGuid())));
    }

    [Fact]
    public async Task A_name_print_is_logged_and_prints_the_person_with_the_ssn_masked()
    {
        UserNames[UserA] = "Pat Printer";
        var nameId = await CreateNameAsync("Printname", "Joy", new DateTime(1980, 1, 1), dl: "D1234567", fbi: "FBI-77",
            ssn: "512-86-4321");
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();

        var report = await Send(new PrintNameReportCommand(nameId, Recipient: "Court"));

        Assert.Equal("Name record", report.Title);
        Assert.Equal($"Name {recordNumber}", report.RecordLabel);
        Assert.Null(report.Watermark);
        Assert.Matches(@"^P-\d{4}-\d{6}$", report.Header.OutputNumber);
        Assert.Contains(ConfigurationKeys.DefaultPrintMarking, report.Header.Marking);
        Assert.Equal("Pat Printer", report.Header.PrintedBy);
        Assert.Equal("Court", report.Header.Recipient);
        Assert.False(report.Header.ContainsJuvenile);
        Assert.Equal(
            [PrintSections.Front, PrintNameReportHandler.Physical, PrintNameReportHandler.Identification,
                PrintNameReportHandler.License, PrintNameReportHandler.RecordInfo],
            report.Sections.Select(s => s.Code));
        var fields = Fields(report);
        Assert.Equal("Printname", fields["Last name"]);
        Assert.Equal("Joy", fields["First name"]);
        Assert.Equal("01/01/1980", fields["Date of birth"]);
        Assert.Equal("***-**-4321", fields["SSN"]);
        Assert.Equal("FBI-77", fields["FBI number"]);
        Assert.Equal("D1234567", fields["Number"]);
        Assert.DoesNotContain(report.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>().SelectMany(b => b.Fields),
            f => f.Value?.Contains("512-86", StringComparison.Ordinal) == true || f.Value?.Contains("51286", StringComparison.Ordinal) == true);

        await using (var check = CreateDb())
        {
            var output = await check.RecordOutputs.IgnoreQueryFilters().SingleAsync();
            Assert.Equal(RecordOutputs.NamePrint, output.OutputType);
            Assert.Equal(RecordOutputs.Pdf, output.Format);
            Assert.Equal(nameId, output.SubjectId);
            Assert.Equal(recordNumber, output.SubjectRecordNumber);
            Assert.Equal("front,physical,identification,license,record", output.Sections);
            Assert.Equal("Court", output.Recipient);
        }

        // By its record number, as the classic page's address named it.
        var byNumber = await Send(new PrintNameReportCommand(RecordNumber: recordNumber));
        Assert.Equal($"Name {recordNumber}", byNumber.RecordLabel);

        ActWith(Holding(Permissions.NameRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintNameReportCommand(nameId)));
        ActWith(Holding(Permissions.RecordsPrint));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintNameReportCommand(nameId)));
        ActWith(null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintNameReportCommand(RecordNumber: recordNumber + 1000)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintNameReportCommand(Guid.NewGuid())));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new PrintNameReportCommand(nameId, recordNumber)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new PrintNameReportCommand(nameId, Sections: [PrintSections.Narratives])));
        await using (var check = CreateDb())
            Assert.Equal(2, await check.RecordOutputs.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_name_print_of_a_juvenile_is_marked_and_a_business_prints_its_name_only()
    {
        // Ten years before the run: a juvenile in every state, on whatever date the tests run.
        var child = await CreateNameAsync("Younger", "Kit", DateTime.UtcNow.Date.AddYears(-10));
        var business = await CreateNameAsync("Corner Store", null, nameType: NameTypes.Business);

        var childReport = await Send(new PrintNameReportCommand(child));
        var businessReport = await Send(new PrintNameReportCommand(business));

        Assert.True(childReport.Header.ContainsJuvenile);
        Assert.Contains("juvenile", childReport.Header.Marking, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Younger (JUVENILE)", Fields(childReport)["Last name"]);
        Assert.False(businessReport.Header.ContainsJuvenile);
        Assert.Equal([PrintSections.Front, PrintNameReportHandler.RecordInfo], businessReport.Sections.Select(s => s.Code));
        Assert.Equal("Corner Store", Fields(businessReport)["Business name"]);
    }

    [Fact]
    public async Task A_merged_name_prints_that_it_was_merged_without_naming_the_survivor_and_a_deceased_persons_age_is_at_death()
    {
        var retired = await CreateNameAsync("Mergedaway", "Lou", new DateTime(1970, 3, 4));
        var survivor = await CreateNameAsync("Survivorson", "Lou", new DateTime(1970, 3, 4));
        long survivorNumber;
        await using (var db = CreateDb())
            survivorNumber = await db.Names.Where(n => n.Id == survivor).Select(n => n.RecordNumber).SingleAsync();
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));
        // Died in 2000 at 30: the print gives the age at death, not the age the person would be now.
        var deceasedNumber = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            "Person", "Pastaway", "Ida", null, null, null, new DateTime(1970, 1, 1), null, null, null, null, null, null,
            null, null, null, null, null, false, new DateTime(2000, 6, 1)))).RecordNumber;

        var merged = await Send(new PrintNameReportCommand(retired));
        var deceased = await Send(new PrintNameReportCommand(RecordNumber: deceasedNumber));

        var note = Assert.Single(merged.Sections[0].Blocks.OfType<ReportNote>());
        Assert.Equal("This record was merged into another name and is kept read only.", note.Text);
        IdentifierLeakAssert.NotInText(string.Join("\n", merged.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>()
            .SelectMany(b => b.Fields).Select(f => f.Value)), survivorNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("30", Fields(deceased)["Age"]);
        Assert.Equal("06/01/2000", Fields(deceased)["Deceased"]);
        Assert.False(deceased.Header.ContainsJuvenile);
    }

    private static Dictionary<string, string?> Fields(RecordReport report) =>
        report.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>().SelectMany(b => b.Fields)
            .GroupBy(f => f.Label).ToDictionary(g => g.Key, g => g.First().Value);

    [Fact]
    public async Task The_citation_form_print_is_logged_and_refused_outside_Texas()
    {
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 3, 4, 14, 5, 0), "CT-PRINT1");
        await using (var db = CreateDb())
        {
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
        }
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Citations.Where(c => c.Id == citation.Id).Select(c => c.RecordNumber).SingleAsync();

        Assert.Matches(@"^P-\d{4}-\d{6}$", await Send(new RecordCitationFormPrintCommand(recordNumber)));

        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync();
            Assert.Equal(RecordOutputs.CitationForm, output.OutputType);
            Assert.Equal(citation.Id, output.SubjectId);
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RecordCitationFormPrintCommand(recordNumber)));
        await using var check = CreateDb();
        Assert.Single(await check.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_deleted_incident_is_not_printable()
    {
        // Only a draft can be deleted; the incident read model keeps it, flagged.
        var incidentId = await CreateIncidentAsync(open: false, number: "26-PRINTDEL");
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new Modules.Records.Application.Incidents.Commands.SoftDeleteIncident.SoftDeleteIncidentCommand(incidentId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintIncidentReportCommand(incidentId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintIncidentReportCommand(RecordNumber: recordNumber)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCaseReportCommand(IncidentRecordNumber: recordNumber)));
        await using var check = CreateDb();
        Assert.Empty(await check.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_voided_incident_prints_with_the_void_watermark()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTVOID");
        await Send(new Modules.Records.Application.Incidents.Commands.VoidIncident.VoidIncidentCommand(incidentId, "Duplicate report"));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: []));

        Assert.Equal("VOID", report.Watermark);
        Assert.Equal([PrintSections.Front], report.Sections.Select(s => s.Code));
    }

    [Fact]
    public async Task A_juvenile_on_the_report_is_marked_by_the_age_at_the_incident()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTJUV");
        var nameId = await CreateNameAsync("Printjuvenile", "Kit", DateTime.Today.AddYears(-12));
        var victim = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new Modules.Records.Application.Involvements.Commands.LinkNameInvolvement.LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, nameId, victim, DateTime.Today));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Persons]));

        Assert.True(report.Header.ContainsJuvenile);
        Assert.EndsWith("Contains juvenile information.", report.Header.Marking);
        var table = Assert.IsType<ReportTable>(report.Sections.Single(s => s.Code == PrintSections.Persons).Blocks[0]);
        var row = Assert.Single(table.Rows);
        Assert.Equal("Victim 1", row[0]);
        Assert.Contains("(JUVENILE)", row[1]);

        // Printed without the persons section the report names no one, so it is not marked.
        var front = await Send(new PrintIncidentReportCommand(incidentId, Sections: []));
        Assert.False(front.Header.ContainsJuvenile);
    }

    [Fact]
    public async Task A_section_printed_in_part_is_logged_as_printed_and_the_rest_named()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTPART");
        ActWith(Holding(Permissions.RecordsPrint, Permissions.IncidentRead, Permissions.ArrestRead));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Offenses, PrintSections.Links]));

        Assert.Contains("Charges (no permission)", report.NotIncluded);
        Assert.Contains("Citations (no permission)", report.NotIncluded);
        await using var db = CreateDb();
        Assert.Equal("front,offenses:nibrs,links:arrests", (await db.RecordOutputs.IgnoreQueryFilters().SingleAsync()).Sections);
        ActWith(null);
    }

    [Fact]
    public async Task The_agencys_default_sections_print_when_none_are_asked_for()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTDEF");
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.IncidentPrintSectionsOff, "persons,offenses,property,links,case"));
            await db.SaveChangesAsync();
        }

        var report = await Send(new PrintIncidentReportCommand(incidentId));

        // Attachments (roadmap 1.8 PR 7a) came after the setting was saved, so it prints until the agency leaves it out too.
        Assert.Equal([PrintSections.Front, PrintSections.Narratives, PrintSections.Attachments], report.Sections.Select(s => s.Code));
    }

    [Fact]
    public async Task The_DPS_code_column_prints_only_for_a_Texas_agency()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTDPS");
        // A Class C charge with no DPS code (PC 38.02's rows): its cell reads as the filing packet's, a dash.
        var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "FAILURE TO IDENTIFY", "All Other Offenses", "A", "Society", "90Z",
            OffenseLevel.ClassCMisdemeanor, true, "PC", "38.02(a)");
        await using (var db = CreateDb())
        {
            db.Charges.Add(charge);
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, incidentId, charge.Id, UserA));
            await db.SaveChangesAsync();
        }
        ReportTable Table(RecordReport r) => (ReportTable)r.Sections.Single(s => s.Code == PrintSections.Offenses).Blocks[0];
        IReadOnlyList<string> Headers(RecordReport r) => Table(r).Headers;

        var texas = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Offenses]));
        Assert.Contains("DPS code", Headers(texas));
        Assert.Equal("\u2014", Assert.Single(Table(texas).Rows)[3]);

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }
        Assert.DoesNotContain("DPS code", Headers(await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Offenses]))));
    }

    [Fact]
    public async Task Arrest_and_case_prints_check_their_own_permissions_and_agency()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PRINTAGY");
        await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(incidentId));
        var arrest = new Arrest(JurisdictionId, AgencyA, null, new DateTime(2025, 7, 1, 10, 0, 0), "AR-PRINTAGY", null);
        Guid caseId;
        long incidentNumber;
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            caseId = await db.Cases.Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        }

        ActWith(Holding(Permissions.RecordsPrint, Permissions.ArrestRead));
        var noPhoto = await Send(new PrintArrestReportCommand(arrest.Id, Sections: [PrintSections.Photo]));
        Assert.Contains(noPhoto.NotIncluded, n => n.StartsWith(PrintSections.Label(PrintSections.Photo)));
        Assert.DoesNotContain(noPhoto.Sections, s => s.Code == PrintSections.Photo);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintCaseReportCommand(CaseId: caseId)));
        ActWith(Holding(Permissions.ArrestRead, Permissions.CaseRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintArrestReportCommand(arrest.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintCaseReportCommand(CaseId: caseId)));
        // A case is part of its incident (roadmap 1.3): without incident.read neither path finds it.
        ActWith(Holding(Permissions.RecordsPrint, Permissions.CaseRead));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCaseReportCommand(CaseId: caseId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCaseReportCommand(IncidentRecordNumber: incidentNumber)));
        ActWith(null);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintArrestReportCommand(arrest.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCaseReportCommand(CaseId: caseId)));
        ActAs(UserA, AgencyA);

        await using var check = CreateDb();
        Assert.Single(await check.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task An_arrest_is_marked_juvenile_by_the_age_at_the_incident_though_an_adult_at_arrest()
    {
        // Seventeen (an adult in Texas) at the arrest, sixteen when the incident occurred.
        var nameId = await CreateNameAsync("Printconduct", "Lee", DateTime.Today.AddYears(-17).AddDays(-20));
        var incidentId = await CreateIncidentAsync(number: "26-PRINTCOND");
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, DateTime.Today.AddDays(-1).AddHours(9), "AR-PRINTCOND", incidentId);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            var context = new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA);
            incident.AcquireLock(context, TimeSpan.FromMinutes(5));
            incident.UpdateDetails(incident.Details, DateTime.SpecifyKind(DateTime.Today.AddDays(-40), DateTimeKind.Utc), context);
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }

        await Send(new Modules.Records.Application.Arrests.Commands.LinkArrestToIncident.LinkArrestToIncidentCommand(arrest.Id, incidentId));

        var arrestReport = await Send(new PrintArrestReportCommand(arrest.Id, Sections: []));
        var incidentReport = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Links]));

        Assert.True(arrestReport.Header.ContainsJuvenile);
        Assert.True(incidentReport.Header.ContainsJuvenile);
        var links = (ReportTable)incidentReport.Sections.Single(x => x.Code == PrintSections.Links).Blocks[0];
        Assert.Equal("Printconduct, Lee (JUVENILE)", Assert.Single(links.Rows)[1]);
    }
    // QA: incident 10005 printed "No citations recorded" for a Supervisor whose agency had switched citations off.
    // A section, or part of one, for a record type the printer cannot read is left out and named, never printed as none.
    [Fact]
    public async Task An_incident_print_leaves_out_linked_citations_the_printer_cannot_read_and_never_prints_none()
    {
        var (incidentId, _, _) = await IncidentWithLinkedArrestAndCitationAsync("26-PRINTNOCIT");
        ActWith(Holding([.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.CitationRead)]));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Links]));

        var links = report.Sections.Single(s => s.Code == PrintSections.Links);
        var arrests = Assert.IsType<ReportTable>(Assert.Single(links.Blocks));
        Assert.Equal("Arrest", arrests.Headers[0]);
        Assert.Single(arrests.Rows);
        Assert.DoesNotContain(AllText(report), t => t.Contains("citation", StringComparison.OrdinalIgnoreCase) && t.StartsWith("No "));
        Assert.Contains("Citations (no permission)", report.NotIncluded);
        await using var db = CreateDb();
        Assert.Equal("front,links:arrests", (await db.RecordOutputs.IgnoreQueryFilters().SingleAsync()).Sections);
        ActWith(null);
    }

    [Fact]
    public async Task An_incident_print_by_a_reader_of_neither_arrests_nor_citations_has_no_links_section()
    {
        var (incidentId, _, _) = await IncidentWithLinkedArrestAndCitationAsync("26-PRINTNOLINK");
        ActWith(Holding([.. RolePermissions.For(RoleNames.Supervisor)
            .Where(p => p is not (Permissions.CitationRead or Permissions.ArrestRead or Permissions.CaseRead))]));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Links, PrintSections.Case]));

        Assert.Equal([PrintSections.Front], report.Sections.Select(s => s.Code));
        Assert.Contains("Arrests (no permission)", report.NotIncluded);
        Assert.Contains("Citations (no permission)", report.NotIncluded);
        Assert.Contains(report.NotIncluded, n => n.StartsWith(PrintSections.Label(PrintSections.Case)));
        Assert.DoesNotContain(AllText(report), t => t.StartsWith("No ") && (t.Contains("arrest") || t.Contains("citation") || t.Contains("case")));
        ActWith(null);
    }

    [Fact]
    public async Task An_arrest_print_by_a_reader_who_cannot_read_incidents_leaves_out_the_incidents_and_the_primary_incident()
    {
        var (_, arrestId, _) = await IncidentWithLinkedArrestAndCitationAsync("26-PRINTNOINC");
        ActWith(Holding([.. RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead)]));

        var report = await Send(new PrintArrestReportCommand(arrestId, Sections: [PrintSections.Incidents]));

        Assert.Equal([PrintSections.Front], report.Sections.Select(s => s.Code));
        Assert.Contains(report.NotIncluded, n => n.StartsWith(PrintSections.Label(PrintSections.Incidents)) && n.Contains("no permission"));
        var front = report.Sections.Single().Blocks.OfType<ReportFields>().SelectMany(f => f.Fields);
        Assert.DoesNotContain(front, f => f.Label == "Primary incident" && !string.IsNullOrWhiteSpace(f.Value));
        Assert.DoesNotContain("26-PRINTNOINC", AllText(report));
        ActWith(null);

        // The same arrest, printed by a reader of incidents, names its incident: the arrangement above is real.
        var full = await Send(new PrintArrestReportCommand(arrestId, Sections: [PrintSections.Incidents]));
        Assert.Contains("26-PRINTNOINC", AllText(full));
    }

    /// <summary>An open incident with one arrest (its primary incident) and one citation linked to it.</summary>
    private async Task<(Guid Incident, Guid Arrest, Guid Citation)> IncidentWithLinkedArrestAndCitationAsync(string number)
    {
        var incidentId = await CreateIncidentAsync(number: number);
        var arrest = new Arrest(JurisdictionId, AgencyA, null, new DateTime(2026, 6, 1, 10, 0, 0), "AR-" + number, incidentId);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 6, 2), "CT-" + number);
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
        }
        await Send(new Modules.Records.Application.Arrests.Commands.LinkArrestToIncident.LinkArrestToIncidentCommand(arrest.Id, incidentId));
        await Send(new Modules.Records.Application.Citations.Commands.LinkCitationToIncident.LinkCitationToIncidentCommand(citation.Id, incidentId));

        // Printed in full by a reader of everything, the links section holds both, so a test that finds one missing
        // finds it withheld.
        var full = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Links]));
        var tables = full.Sections.Single(s => s.Code == PrintSections.Links).Blocks.OfType<ReportTable>().ToList();
        Assert.Equal(2, tables.Count);
        Assert.All(tables, t => Assert.Single(t.Rows));
        await using (var db = CreateDb())
        {
            db.RecordOutputs.RemoveRange(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
            await db.SaveChangesAsync();
        }
        return (incidentId, arrest.Id, citation.Id);
    }

    /// <summary>Every word the report prints: titles, labels, values, cells, the empty-table lines and notes.</summary>
    internal static List<string> AllText(RecordReport report) =>
    [
        .. report.Sections.Select(s => s.Title),
        .. report.Sections.SelectMany(s => s.Blocks).SelectMany(b => b switch
        {
            ReportFields f => f.Fields.SelectMany(x => new[] { x.Label, x.Value ?? "" }),
            ReportTable t => t.Rows.Count == 0
                ? [.. t.Headers, t.Empty ?? "None."]
                : t.Headers.Concat(t.Rows.SelectMany(r => r.Select(c => c ?? ""))),
            ReportText x => new[] { x.Heading, x.Meta ?? "", x.Body },
            ReportNote n => new[] { n.Text },
            _ => Array.Empty<string>(),
        }),
    ];
}
