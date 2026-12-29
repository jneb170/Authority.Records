using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Victim pseudonyms on the internal prints and exports (roadmap 1.19 PR 6, decision D26; Texas: Code Crim. Proc. arts.
/// 58.103(d)(1), 58.153(c)(1), 58.253(c)(1)): every copy that leaves the system shows only the pseudonym, wherever it ties
/// the victim to the incident, in every role, and in free text; the victim's date of birth, address and phone are
/// withheld; a withdrawn pseudonym substitutes nothing; another incident's victim is untouched.
/// </summary>
public sealed class PseudonymPrintTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);

    public PseudonymPrintTests() => ActWith(new HashSet<string>(Permissions.Agency));

    private ICurrentUserContext CurrentUser() => Provider.CreateScope().ServiceProvider.GetRequiredService<ICurrentUserContext>();

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimInvolvement, Guid VictimNameId, Guid SuspectNameId);

    /// <summary>An incident with a victim (Alma Pseudovictim, with a phone) and a suspect (Dale Suspectson).</summary>
    private async Task<Report> ReportAsync(string? description = null)
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PSD"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult, phone: "512-555-0147");
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        long recordNumber;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            recordNumber = incident.RecordNumber;
            if (description is not null)
            {
                db.Entry(incident).Property("Description").CurrentValue = description;
                await db.SaveChangesAsync();
            }
        }
        if (description is not null)
            await Send(new RebuildReadModelsCommand()); // the incident's reads use its projection
        return new Report(incidentId, recordNumber, involvement, victim, suspect);
    }

    private Task<Guid> PseudonymAsync(Report report, string pseudonym = "A.B.") =>
        Send(new RecordVictimPseudonymCommand(report.VictimInvolvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    private static string Printed(RecordReport report) => string.Join("\n", RecordPrintFlowTests.AllText(report));

    private static string Text(CsvExport export) => Encoding.UTF8.GetString(export.Content, 3, export.Content.Length - 3);

    private static IReadOnlyList<string?> PersonRow(RecordReport report, string role) =>
        Assert.IsType<ReportTable>(report.Sections.Single(s => s.Code == PrintSections.Persons).Blocks[0]).Rows
            .Single(r => r[0]!.StartsWith(role, StringComparison.Ordinal));

    [Fact]
    public async Task The_incident_print_shows_the_pseudonym_in_place_of_the_victim_everywhere_and_the_true_name_nowhere()
    {
        var report = await ReportAsync("Alma Pseudovictim reported that a man followed her home. Call her at 512-555-0147.");
        await PseudonymAsync(report);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement of Pseudovictim",
            "Officers spoke to ALMA PSEUDOVICTIM at the scene. Pseudovictim said Dale Suspectson left on foot. Ms. Pseudovictim’s phone is (512) 555-0147."));

        var printed = await Send(new PrintIncidentReportCommand(report.IncidentId));
        var text = Printed(printed);

        Assert.DoesNotContain("Pseudovictim", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Alma", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("555-0147", text);
        var victim = PersonRow(printed, "Victim");
        Assert.Equal("A.B. (pseudonym)", victim[1]);
        // Date of birth, address and phone withheld; age (none here: the incident has no occurred date), sex and race stay.
        Assert.Equal(PseudonymSubstitution.WithheldCell, victim[2]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, victim[6]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, victim[7]);
        Assert.NotEqual(PseudonymSubstitution.WithheldCell, victim[3]);
        // Everyone else is printed as before.
        Assert.StartsWith("Suspectson, Dale", PersonRow(printed, "Suspect")[1]);
        Assert.Contains("Dale Suspectson", text);

        var narrative = Assert.IsType<ReportText>(Assert.Single(printed.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks));
        Assert.Equal("Narrative: Statement of [A.B.]", narrative.Heading);
        Assert.Equal($"Officers spoke to [A.B.] at the scene. [A.B.] said Dale Suspectson left on foot. Ms. [A.B.]’s phone is {PseudonymText.Withheld}.", narrative.Body);
        var description = printed.Sections[0].Blocks.OfType<ReportText>().Single();
        Assert.Equal($"[A.B.] reported that a man followed her home. Call her at {PseudonymText.Withheld}.", description.Body);

        // The notice, first on the front page: the fixed line, then the Texas default naming chapter 58.
        var note = Assert.IsType<ReportNote>(printed.Sections[0].Blocks[0]);
        Assert.StartsWith(ConfigurationKeys.PseudonymPrintLine, note.Text);
        Assert.Contains("Code of Criminal Procedure chapter 58", note.Text);
    }

    [Fact]
    public async Task A_print_with_no_pseudonym_in_force_names_the_victim_and_carries_no_notice()
    {
        var report = await ReportAsync();
        var id = await PseudonymAsync(report);
        await Send(new WithdrawVictimPseudonymCommand(id, null, "Recorded on the wrong person."));

        var printed = await Send(new PrintIncidentReportCommand(report.IncidentId));

        Assert.StartsWith("Pseudovictim, Alma", PersonRow(printed, "Victim")[1]);
        Assert.DoesNotContain(printed.Sections[0].Blocks, b => b is ReportNote);
        Assert.DoesNotContain(ConfigurationKeys.PseudonymPrintLine, Printed(printed));
    }

    [Fact]
    public async Task A_pseudonym_on_one_incident_leaves_the_same_persons_other_incident_alone()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        var other = await CreateIncidentAsync(number: "26-PSDOTHER");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, report.VictimNameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        var printed = await Send(new PrintIncidentReportCommand(other));

        Assert.StartsWith("Pseudovictim, Alma", PersonRow(printed, "Witness")[1]);
        Assert.DoesNotContain(ConfigurationKeys.PseudonymPrintLine, Printed(printed));
    }

    [Fact]
    public async Task A_printer_who_cannot_read_names_still_gets_the_pseudonym()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);

        ActWith(new HashSet<string>(Permissions.Agency.Where(p => p != Permissions.NameRead)));
        var printed = await Send(new PrintIncidentReportCommand(report.IncidentId));

        Assert.DoesNotContain("Pseudovictim", Printed(printed));
        Assert.Equal("A.B. (pseudonym)", PersonRow(printed, "Victim")[1]);
    }

    [Fact]
    public async Task The_pseudonym_follows_the_victim_through_a_merge_onto_a_linked_arrest_and_the_retired_names_spelling()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        // The victim was also entered as "Alma Pseudo-Victim" and that record merged into the one on the report; the
        // retired record is the person on a linked arrest (a dual arrest), and the arrest's narrative spells it that way.
        var retired = await CreateNameAsync("Pseudo-Victim", "Alma", Adult);
        await Send(new CreateArrestCommand(retired, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSD1"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == retired).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", "Pseudo-Victim was arrested with Suspectson."));
        var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "99990001", "ASSAULT", "PC", "22.01", OffenseLevel.ClassAMisdemeanor, 1, new DateOnly(2010, 1, 1));
        var line = new ArrestChargeLink(JurisdictionId, arrestId, charge.Id, UserA, 1);
        await using (var db = CreateDb())
        {
            db.AddRange(charge, line);
            await db.SaveChangesAsync();
        }
        await Send(new SaveArrestTrackingCommand(arrestId, null, "B-118", "123456789X", null, [new(line.Id, ["A001"])]));
        await Send(new Modules.Records.Application.Arrests.Custody.SaveArrestCustodyCommand(arrestId, null, ArrestCustodyAnswers.Hospital,
            PlaceName: "Medical City, as Alma Pseudo-Victim", MagistrateAt: new(DateTime.UtcNow.Date.AddDays(-1).AddHours(10)),
            MagistrateName: "R. Ortiz, by video with Pseudo-Victim", ForeignNational: true, CountryId: await RoleAsync(PicklistTypes.Country, "MX")));
        await Send(new MergeNamesCommand(report.VictimNameId, retired, [], "Same person"));

        var incidentPrint = Printed(await Send(new PrintIncidentReportCommand(report.IncidentId)));
        var arrestPrint = await Send(new PrintArrestReportCommand(arrestId));

        Assert.DoesNotContain("Pseudo", incidentPrint.Replace("pseudonym", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
        var person = arrestPrint.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);
        Assert.Equal("A.B. (pseudonym)", person["Person"]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, person["Date of birth"]);
        // The jail and the state know her by these numbers (post-MVP item 5).
        Assert.Equal((PseudonymSubstitution.WithheldCell, PseudonymSubstitution.WithheldCell), (person["Booking number"], person["Tracking number (TRN)"]));
        // So would her country help to say who she is.
        Assert.Equal((PseudonymSubstitution.WithheldCell, "Held at a hospital"), (person["Country"], person["Where the person went"]));
        Assert.Equal(("Medical City, as [A.B.]", "R. Ortiz, by video with [A.B.]"), (person["Hospital or agency"], person["Magistrate"]));
        Assert.DoesNotContain("Mexico", Printed(arrestPrint));
        Assert.DoesNotContain("123456789X", Printed(arrestPrint));
        Assert.DoesNotContain("A001", Printed(arrestPrint));
        var narrative = Assert.IsType<ReportText>(Assert.Single(arrestPrint.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks));
        Assert.Equal("[A.B.] was arrested with Suspectson.", narrative.Body);
        Assert.IsType<ReportNote>(arrestPrint.Sections[0].Blocks[0]);
    }

    [Fact]
    public async Task The_arrest_print_replaces_the_victims_name_in_its_narrative_but_names_the_arrested_suspect()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        await Send(new CreateArrestCommand(report.SuspectNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSD2"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == report.SuspectNameId).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest",
            "Alma Pseudovictim identified the suspect."));

        var printed = await Send(new PrintArrestReportCommand(arrestId));

        var person = printed.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).Single(f => f.Label == "Person");
        Assert.StartsWith("Suspectson, Dale", person.Value);
        var narrative = Assert.IsType<ReportText>(Assert.Single(printed.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks));
        Assert.Equal("[A.B.] identified the suspect.", narrative.Body);
        Assert.DoesNotContain("Pseudovictim", Printed(printed));
    }

    [Fact]
    public async Task A_printer_who_cannot_see_the_incident_gets_the_name_withheld_but_not_the_pseudonym()
    {
        // A dual arrest: the victim is the arrested person on an arrest linked to the incident.
        var report = await ReportAsync();
        await PseudonymAsync(report);
        await Send(new CreateArrestCommand(report.VictimNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSD4"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == report.VictimNameId).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", "Alma Pseudovictim was arrested."));

        ActWith(new HashSet<string>(Permissions.Agency.Where(p => p != Permissions.IncidentRead)));
        var printed = await Send(new PrintArrestReportCommand(arrestId));
        var arrests = Text(await Send(new ExportArrestListCommand(new GetArrestsPageQuery())));

        var text = Printed(printed);
        Assert.DoesNotContain("Pseudovictim", text);
        Assert.DoesNotContain("A.B.", text);
        Assert.DoesNotContain("pseudonym", text, StringComparison.OrdinalIgnoreCase);
        var person = printed.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);
        Assert.Equal(PrintPseudonyms.NameWithheld, person["Person"]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, person["Date of birth"]);
        var narrative = Assert.IsType<ReportText>(Assert.Single(printed.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks));
        Assert.Equal("[Name withheld] was arrested.", narrative.Body);
        Assert.DoesNotContain(printed.Sections[0].Blocks, b => b is ReportNote);
        Assert.Contains(PrintPseudonyms.NameWithheld, arrests);
        Assert.DoesNotContain("A.B.", arrests);
        Assert.DoesNotContain("Pseudovictim", arrests);
    }

    [Fact]
    public async Task The_case_print_replaces_the_victims_name_in_the_cases_summary()
    {
        var report = await ReportAsync("Stalking of Alma Pseudovictim.");
        await PseudonymAsync(report);
        await Send(new OpenCaseCommand(report.IncidentId));
        await Send(new RebuildReadModelsCommand());

        var printed = await Send(new PrintCaseReportCommand(IncidentRecordNumber: report.RecordNumber));

        var summary = printed.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).Single(f => f.Label == "Summary");
        Assert.Equal("Stalking of [A.B.].", summary.Value);
        Assert.DoesNotContain("Pseudovictim", Printed(printed));
        Assert.IsType<ReportNote>(printed.Sections[0].Blocks[0]);
    }

    [Fact]
    public async Task The_incident_arrest_and_case_exports_give_the_pseudonym_not_the_name()
    {
        var report = await ReportAsync("Alma Pseudovictim was followed home.");
        await PseudonymAsync(report);
        // A dual arrest: the victim is the person on a linked arrest too.
        await Send(new CreateArrestCommand(report.VictimNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSD3"));
        await Send(new OpenCaseCommand(report.IncidentId));
        await Send(new RebuildReadModelsCommand());
        // Another incident, with the same words but no pseudonym, keeps them.
        var plain = await ReportAsync("Alma Pseudovictim was followed home.");

        var incidents = Text(await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery())));
        var arrests = Text(await Send(new ExportArrestListCommand(new GetArrestsPageQuery())));
        var cases = Text(await Send(new ExportCaseListCommand(new GetCasesQuery(CaseQueue.Open))));

        var line = incidents.Split("\r\n").Single(l => l.Contains(report.RecordNumber.ToString(), StringComparison.Ordinal) && l.Contains("26-PSD"));
        Assert.Contains("[A.B.] was followed home.", line);
        Assert.Contains(incidents.Split("\r\n"), l => l.Contains(plain.RecordNumber.ToString(), StringComparison.Ordinal) && l.Contains("Alma Pseudovictim"));
        Assert.Contains("A.B. (pseudonym)", arrests);
        Assert.DoesNotContain("Pseudovictim", arrests);
        Assert.Contains("[A.B.] was followed home.", cases);
        Assert.DoesNotContain("Pseudovictim", cases);
    }

    [Fact]
    public async Task A_suspect_who_shares_the_victims_surname_keeps_it_in_his_full_name_while_it_is_withheld_alone()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PSDFAM1");
        var victim = await CreateNameAsync("Smithfield", "Mary", Adult);
        var suspect = await CreateNameAsync("Smithfield", "John", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new RecordVictimPseudonymCommand(involvement, "M.S.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report",
            "John Smithfield struck Mary Smithfield. Mary ran; Smithfield followed. Smithfield, John was arrested."));

        var printed = await Send(new PrintIncidentReportCommand(incidentId));

        var narrative = Assert.IsType<ReportText>(Assert.Single(printed.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks));
        // Roadmap 1.27, the owner's ruling on #508: the surname alone is withheld, never given the pseudonym (which would
        // put his acts on her), and stays inside John's full name in either order.
        Assert.Equal($"John Smithfield struck [M.S.]. [M.S.] ran; {PseudonymText.Withheld} followed. Smithfield, John was arrested.", narrative.Body);
        Assert.StartsWith("Smithfield, John", PersonRow(printed, "Suspect")[1]);
    }

    [Fact]
    public async Task The_citation_export_and_the_daily_activity_report_replace_the_victims_name()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        var citation = new Citation(JurisdictionId, AgencyA, "Harassment of Alma Pseudovictim", new DateTime(2026, 11, 2, 14, 5, 0), "CT-PSD1");
        var unlinked = new Citation(JurisdictionId, AgencyA, "Alma Pseudovictim, parking", new DateTime(2026, 11, 2, 15, 5, 0), "CT-PSD2");
        await using (var db = CreateDb())
        {
            db.Citations.AddRange(citation, unlinked);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, report.IncidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
        }
        await Send(new CreateArrestCommand(report.VictimNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSD5"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == report.VictimNameId).Select(a => a.Id).SingleAsync();

        var citations = Text(await Send(new ExportCitationListCommand(new Modules.Records.Application.Citations.Queries.GetCitationsPage.GetCitationsPageQuery())));

        Assert.Contains("Harassment of [A.B.]", citations);
        // A citation on no incident with a pseudonym is left as written.
        Assert.Contains("\"Alma Pseudovictim, parking\"", citations);

        var day = new DailyActivityDto(new DateOnly(2026, 11, 2), null, null, DateTime.UtcNow, false, null,
            [new DailyArrestRow(arrestId, 1, "AR-26-PSD5", new DateOnly(2026, 11, 2), null, "Pseudovictim, Alma", null, "Open", false)],
            [new DailyCitationRow(citation.Id, 2, "CT-PSD1", new DateOnly(2026, 11, 2), null, citation.Description),
             new DailyCitationRow(unlinked.Id, 3, "CT-PSD2", new DateOnly(2026, 11, 2), null, unlinked.Description)],
            null, null, [], [], []);
        DailyActivityDto given;
        await using (var db = CreateDb())
            given = await DailyActivityPseudonyms.ApplyAsync(db, CurrentUser(), day, CancellationToken.None);

        Assert.Equal("A.B. (pseudonym)", Assert.Single(given.Arrests!).Arrestee);
        Assert.Equal(["Harassment of [A.B.]", "Alma Pseudovictim, parking"], given.Citations!.Select(c => c.Description));

    }

    [Fact]
    public async Task The_daily_activity_report_withholds_an_incidents_address_that_is_its_pseudonymous_victims_home()
    {
        var report = await ReportAsync();
        var home = await CreateLocationAsync("Larkspur Ln", "Austin");
        await using (var db = CreateDb())
        {
            var victim = await db.Names.SingleAsync(n => n.Id == report.VictimNameId);
            db.Entry(victim).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            await db.SaveChangesAsync();
        }
        await PseudonymAsync(report);
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-PSO"));

        static DailyIncidentRow Row(Guid incidentId, long recordNumber, string address) =>
            new(incidentId, recordNumber, "26-" + recordNumber, DateTime.UtcNow, DateTime.UtcNow, new DateOnly(2026, 11, 2),
                null, false, [], address, null, "Open", "Approved");
        var day = new DailyActivityDto(new DateOnly(2026, 11, 2), null, null, DateTime.UtcNow, false,
            [Row(report.IncidentId, 1, "100 Larkspur Ln., Austin"), Row(report.IncidentId, 1, "200 Elm St, Austin"),
             Row(other, 2, "100 Larkspur Ln, Austin")],
            [], [], null, null, [], [], []);
        DailyActivityDto given;
        await using (var db = CreateDb())
            given = await DailyActivityPseudonyms.ApplyAsync(db, CurrentUser(), day, CancellationToken.None);

        // The victim's home (found through their name record's address, though the report writes its street line with a full stop) is withheld
        // on the incident whose victim has the pseudonym, and another address there is kept; another incident at the home,
        // with no pseudonym in force, keeps it.
        Assert.Equal([PseudonymSubstitution.WithheldCell, "200 Elm St, Austin", "100 Larkspur Ln, Austin"],
            given.Incidents!.Select(i => i.Address));
    }

    private async Task<List<Guid>> ArrestIdsAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Arrests.Where(a => a.NameId == nameId).Select(a => a.Id).ToListAsync();
    }

    [Fact]
    public async Task The_daily_activity_file_exported_through_the_report_output_command_replaces_the_victims_name()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report);
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-1));
        var citation = new Citation(JurisdictionId, AgencyA, "Harassment of Alma Pseudovictim",
            yesterday.ToDateTime(new TimeOnly(14, 5)), "CT-PSD7");
        await using (var db = CreateDb())
        {
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, report.IncidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
        }
        await Send(new CreateArrestCommand(report.VictimNameId, yesterday.ToDateTime(new TimeOnly(9, 0)), [report.RecordNumber], "AR-26-PSD7"));

        // Past Draft and issued, as a record the reports count is.
        await using (var db = CreateDb())
        {
            foreach (var arrest in await db.Arrests.Where(a => a.NameId == report.VictimNameId).ToListAsync())
                db.Entry(arrest).Property(a => a.Status).CurrentValue = RecordStatus.Open;
            db.Entry(await db.Citations.SingleAsync(c => c.Id == citation.Id)).Property(nameof(Citation.IsIssued)).CurrentValue = true;
            await db.SaveChangesAsync();
        }
        foreach (var arrestId in await ArrestIdsAsync(report.VictimNameId))
        {
            await using var db = CreateDb();
            await ReportFactBuilder.BuildArrestAsync(db, arrestId, default);
        }
        await using (var db = CreateDb())
            await ReportFactBuilder.BuildCitationAsync(db, citation.Id, default);
        // One pass of the facts worker, as the host runs it (as the system), then the facts marked ready.
        var (user, agency, permissions) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            await ReportFactsWork.RunAsync(db, JurisdictionId, DateTime.UtcNow, false, default);
        }
        finally
        {
            ActAs(user, agency);
            ActWith(permissions);
        }

        await using (var db = CreateDb())
        {
            // Every record's facts are built and nothing is queued: what a report needs.
            await db.ReportFactsQueue.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.ReportFactsStates.IgnoreQueryFilters().ExecuteDeleteAsync();
            var state = new ReportFactsState(JurisdictionId, AgencyA, DateTime.UtcNow, ReportFactBuilder.Version);
            state.CompleteFirstFill(DateTime.UtcNow);
            db.ReportFactsStates.Add(state);
            await db.SaveChangesAsync();
        }
        var export = await Send(new ExportReportResultCommand(
            new ReportReference(StandardKey: StandardReports.DailyActivity), ReportFileFormat.Csv, Window: new DailyActivityWindow(Date: yesterday)));
        var csv = Encoding.UTF8.GetString(export.Content!);

        Assert.Contains("AR-26-PSD7", csv);
        Assert.Contains("A.B. (pseudonym)", csv);
        Assert.Contains("Harassment of [A.B.]", csv);
        Assert.DoesNotContain("Pseudovictim", csv);
    }

    [Fact]
    public async Task A_case_print_replaces_the_victims_name_in_the_incident_summary_and_prints_the_note()
    {
        var report = await ReportAsync("Alma Pseudovictim was followed home.");
        await PseudonymAsync(report);
        await Send(new OpenCaseCommand(report.IncidentId));
        Guid caseId;
        await using (var db = CreateDb())
            caseId = await db.Cases.Where(c => c.IncidentId == report.IncidentId).Select(c => c.Id).SingleAsync();

        var printed = Printed(await Send(new PrintCaseReportCommand(CaseId: caseId)));

        Assert.Contains("[A.B.] was followed home.", printed);
        Assert.DoesNotContain("Pseudovictim", printed);
        Assert.Contains(ConfigurationKeys.PseudonymPrintLine, printed);
    }

    [Fact]
    public async Task A_withdrawn_pseudonym_leaves_the_export_as_written()
    {
        var report = await ReportAsync("Alma Pseudovictim was followed home.");
        var id = await PseudonymAsync(report);
        await Send(new WithdrawVictimPseudonymCommand(id, null, "Recorded on the wrong person."));

        var incidents = Text(await Send(new ExportIncidentListCommand(new GetIncidentsPageQuery())));

        Assert.Contains("Alma Pseudovictim was followed home.", incidents);
        Assert.DoesNotContain("[A.B.]", incidents);
    }

    [Fact]
    public async Task A_blank_notice_prints_the_fixed_line_alone()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymPrintNotice, ""));
        var report = await ReportAsync();
        await PseudonymAsync(report);

        var note = Assert.IsType<ReportNote>((await Send(new PrintIncidentReportCommand(report.IncidentId))).Sections[0].Blocks[0]);

        Assert.Equal(ConfigurationKeys.PseudonymPrintLine, note.Text);
    }

    [Fact]
    public async Task The_victims_home_their_household_members_address_and_phone_and_their_date_of_birth_in_text_are_withheld()
    {
        var home = await CreateLocationAsync("Larkspur Ln", "Austin");
        var incidentId = await CreateIncidentAsync(number: "26-PSDHOME");
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult, phone: "512-555-0147");
        var partner = await CreateNameAsync("Partnerly", "Rex", new DateTime(1977, 3, 9), phone: "(512) 555-0147");
        await using (var db = CreateDb())
        {
            foreach (var name in await db.Names.Where(n => n.Id == victim || n.Id == partner).ToListAsync())
                db.Entry(name).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(incident).Property(nameof(Incident.LocationId)).CurrentValue = home;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, partner,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report",
            "V1 Alma Pseudovictim W/F DOB 06/01/1980 (also 1980-06-01) lives at 100 Larkspur Ln."));

        var printed = await Send(new PrintIncidentReportCommand(incidentId));
        var text = Printed(printed);

        Assert.DoesNotContain("Larkspur", text);
        Assert.DoesNotContain("555-0147", text);
        Assert.DoesNotContain("06/01/1980", text);
        Assert.DoesNotContain("1980-06-01", text);
        var front = printed.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);
        Assert.Equal(PseudonymSubstitution.WithheldCell, front["Location"]);
        var suspect = PersonRow(printed, "Suspect");
        Assert.StartsWith("Partnerly, Rex", suspect[1]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, suspect[6]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, suspect[7]);
    }

    /// <summary>An incident with a victim under a pseudonym who lives at <paramref name="home"/>, at the place <paramref name="scene"/>.</summary>
    private async Task<Guid> ReportAtAsync(LocationContent home, LocationContent scene)
    {
        var places = new[] { home, scene }.Select(c => new LocationFactory().Create(JurisdictionId, c)).ToList();
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PSP"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        await using (var db = CreateDb())
        {
            db.Locations.AddRange(places);
            db.Entry(await db.Names.SingleAsync(n => n.Id == victim)).Property(nameof(Name.PrimaryLocationId)).CurrentValue = places[0].Id;
            db.Entry(await db.Incidents.SingleAsync(i => i.Id == incidentId)).Property(nameof(Incident.LocationId)).CurrentValue = places[1].Id;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        return incidentId;
    }

    private static string? LocationOf(RecordReport printed) =>
        printed.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).Single(f => f.Label == "Location").Value;

    /// <summary>Roadmap 1.12: the same house recorded a second time as a named place, or the other way round, is still the victim's home.</summary>
    [Theory]
    [InlineData(null, "Larkspur Apartments", null)]
    [InlineData("Larkspur Apartments", null, null)]
    [InlineData("Larkspur Apartments", null, "100 Larkspur Ln, Austin, TX 78701")]
    public async Task The_victims_home_is_withheld_whichever_record_of_it_has_the_places_name(string? homeName, string? sceneName, string? oneLine)
    {
        LocationContent Home(string? name, string? address) => new()
        {
            Kind = name is null ? LocationKinds.Address : LocationKinds.NamedPlace, PlaceNames = name is null ? [] : [name], City = "Austin",
            // With its street in its one-line address alone, where it has one.
            StreetNumber = address is null ? "100" : null, StreetAddress = address is null ? "Larkspur Ln" : "", Address = address,
        };
        var incidentId = await ReportAtAsync(Home(homeName, oneLine), Home(sceneName, null));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", "V1 went back to 100 Larkspur Ln."));

        var printed = await Send(new PrintIncidentReportCommand(incidentId));

        Assert.Equal(PseudonymSubstitution.WithheldCell, LocationOf(printed));
        Assert.DoesNotContain("Larkspur", Printed(printed));
    }

    /// <summary>A home with a street is found by its point too: in a narrative, and as the incident's location where that is known by the point alone.</summary>
    [Fact]
    public async Task The_point_of_a_victims_street_address_is_withheld()
    {
        var incidentId = await ReportAtAsync(
            new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur Ln", City = "Austin", Latitude = 30.2672, Longitude = -97.7431 },
            new LocationContent { Kind = LocationKinds.CoordinatesOnly, Latitude = 30.2672, Longitude = -97.7431 });
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", "The drone hovered at 30.2672 N, 97.7431 W for an hour."));

        var printed = await Send(new PrintIncidentReportCommand(incidentId));

        Assert.Equal(PseudonymSubstitution.WithheldCell, LocationOf(printed));
        Assert.DoesNotContain("97.7431", Printed(printed));
        Assert.Contains("for an hour", Printed(printed));
    }

    /// <summary>Roadmap 1.12: a place's description is text somebody typed, which can name the victim as a narrative can.</summary>
    [Fact]
    public async Task A_victims_name_in_a_places_description_prints_as_the_pseudonym()
    {
        var incidentId = await ReportAtAsync(
            new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur Ln", City = "Austin" },
            new LocationContent { Kind = LocationKinds.DescribedPlace, PlaceDescription = "Trailer behind Alma Pseudovictim's shop", City = "Austin" });

        var printed = await Send(new PrintIncidentReportCommand(incidentId));

        Assert.Equal("Trailer behind [A.B.]'s shop, Austin", LocationOf(printed));
        Assert.DoesNotContain("Pseudovictim", Printed(printed));

        // Another report at the same place, which protects nobody.
        var other = await CreateIncidentAsync(open: true, NextIncidentNumber("26-PSO"));
        await using var db = CreateDb();
        var place = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.LocationId).SingleAsync();
        await db.Incidents.Where(i => i.Id == other).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, place));
        DailyIncidentRow Row(Guid id) => new(id, 1, "26-1", DateTime.UtcNow, DateTime.UtcNow, new DateOnly(2026, 11, 2),
            null, false, [], "Trailer behind Alma Pseudovictim's shop, Austin", null, "Open", "Approved");
        async Task<List<string?>> FileAsync() => (await DailyActivityPseudonyms.ApplyAsync(db, CurrentUser(),
            new DailyActivityDto(new DateOnly(2026, 11, 2), null, null, DateTime.UtcNow, false, [Row(incidentId), Row(other)], [], [], null, null, [], [], []),
            CancellationToken.None)).Incidents!.Select(i => i.Address).ToList();
        Assert.Equal(["Trailer behind [A.B.]'s shop, Austin", "Trailer behind Alma Pseudovictim's shop, Austin"], await FileAsync());
        // Who may not see the name reads it there no more than on the screen (roadmap 1.12), whose line leaves such a description out.
        ActWith(new HashSet<string>(Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym)));
        Assert.Equal(["Trailer behind [A.B.]'s shop, Austin", "Described place, Austin"], await FileAsync());
    }

    /// <summary>
    /// The scene of a report is a place described by somebody whom another report protects. Its line then begins with the street, where a word that is also
    /// the name of the printed report's own victim stays, as it does behind a description that is printed.
    /// </summary>
    [Fact]
    public async Task A_street_that_stands_for_a_hidden_description_keeps_a_word_that_is_also_the_victims()
    {
        var protects = await ReportAtAsync(
            new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur Ln", City = "Austin" },
            new LocationContent
            {
                Kind = LocationKinds.DescribedPlace, PlaceDescription = "Trailer behind Pseudovictim's shop", StreetNumber = "12", StreetAddress = "Marigold St", City = "Austin",
            });
        var printed = await CreateIncidentAsync(open: true, NextIncidentNumber("26-PSO"));
        await using (var db = CreateDb())
        {
            var place = await db.Incidents.Where(i => i.Id == protects).Select(i => i.LocationId).SingleAsync();
            await db.Incidents.Where(i => i.Id == printed).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, place));
        }
        await Send(new RebuildReadModelsCommand());
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, printed, await CreateNameAsync("Marigold", "Rhea", Adult),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "C.D.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        Assert.Equal("Trailer behind Pseudovictim's shop, 12 Marigold St, Austin", LocationOf(await Send(new PrintIncidentReportCommand(printed))));
        ActWith(new HashSet<string>(Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym)));

        Assert.Equal("12 Marigold St, Austin", LocationOf(await Send(new PrintIncidentReportCommand(printed))));
    }

    /// <summary>Roadmap 1.12: in the street and the city behind a place's name, a word that is also the victim's name is the street's or the city's.</summary>
    [Fact]
    public async Task A_street_or_city_behind_a_places_name_keeps_a_word_that_is_also_the_victims()
    {
        var incidentId = await ReportAtAsync(
            new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur Ln", City = "Austin" },
            new LocationContent
            {
                Kind = LocationKinds.NamedPlace, PlaceNames = ["Alma's Garage"], StreetNumber = "1200", StreetAddress = "Pseudovictim St", City = "Alma",
            });

        Assert.Equal("[A.B.]'s Garage, 1200 Pseudovictim St, Alma", LocationOf(await Send(new PrintIncidentReportCommand(incidentId))));
    }

    /// <summary>
    /// Roadmap 1.12: the home is an address whose street type is a picklist's, and the scene a second record of it: with the type in
    /// its street, or a named place that gives its street in its one-line address alone, which the print leaves out.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_victims_home_is_withheld_when_only_one_record_of_it_has_its_street_type_or_its_street_line(bool named)
    {
        var lane = await RoleAsync(PicklistTypes.StreetType, "Ln");
        var incidentId = await ReportAtAsync(
            new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur", StreetTypeId = lane, City = "Austin" },
            named
                ? new LocationContent { Kind = LocationKinds.NamedPlace, PlaceNames = ["Quiet Pines"], Address = "100 Larkspur Ln, Austin, TX 78701", City = "Austin" }
                : new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur Ln", City = "Austin" });

        Assert.Equal(PseudonymSubstitution.WithheldCell, LocationOf(await Send(new PrintIncidentReportCommand(incidentId))));
    }

    /// <summary>
    /// Roadmap 1.12: another person's address can name the victim in any part of it. A street or a city that only shares a word with
    /// the name stays: a pseudonym in its place would tell the word.
    /// </summary>
    [Theory]
    [InlineData("Trailer behind Alma Pseudovictim's shop, Austin", "Trailer behind [A.B.]'s shop, Austin")]
    [InlineData("2 miles south, behind Alma Pseudovictim's barn, Austin", "2 miles south, behind [A.B.]'s barn, Austin")]
    [InlineData("Oak St, trailer behind Pseudovictim, Austin", "Oak St, trailer behind [A.B.], Austin")]
    [InlineData("Behind Alma's Place, Austin", "Behind [A.B.]'s Place, Austin")]
    [InlineData("12 Alma Pseudovictim Ln, Austin", "12 [A.B.] Ln, Austin")]
    [InlineData("12 Pseudovictim Ln, Alma, TX", "12 Pseudovictim Ln, Alma, TX")]
    [InlineData("12 Pseudovictim Ln #4, Austin, TX 78701, USA", "12 Pseudovictim Ln #4, Austin, TX 78701, USA")]
    [InlineData("4521 Ranch Road 620 N, Alma, TX", "4521 Ranch Road 620 N, Alma, TX")]
    [InlineData("Trailer behind the barn, Alma, TX", "Trailer behind the barn, Alma, TX")]
    [InlineData("Alma & 5th, Austin", "Alma & 5th, Austin")]
    [InlineData("4521 Larkspur Ln, Austin", "4521 Larkspur Ln, Austin")]
    [InlineData("98-100 Larkspur Ln, Austin", "98-[Withheld], Austin")]
    [InlineData("100 Larkspur Ln #4, Austin", PseudonymSubstitution.WithheldCell)]
    [InlineData("Shady Pines, 100 Larkspur Lane, Austin", "Shady Pines, [Withheld], Austin")]
    public async Task Another_persons_address_names_the_victim_nowhere(string written, string printed)
    {
        var home = new LocationContent { StreetNumber = "100", StreetAddress = "Larkspur Ln", City = "Austin" };
        var incidentId = await ReportAtAsync(home, new LocationContent { StreetNumber = "7", StreetAddress = "Marigold Ct", City = "Austin" });
        var witness = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, await CreateNameAsync("Kinsdottir", "Bea", Adult),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await using (var db = CreateDb())
        {
            var involvement = await db.NameInvolvements.SingleAsync(x => x.Id == witness);
            db.Entry(involvement.Snapshot!).Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = written;
            await db.SaveChangesAsync();
        }

        var text = Printed(await Send(new PrintIncidentReportCommand(incidentId)));

        Assert.Contains(printed, text);
        if (written != printed)
            Assert.DoesNotContain(written, text);
    }

    /// <summary>Roadmap 1.12: a home whose description holds a comma is found by its record, which the day's rows do not carry.</summary>
    [Fact]
    public async Task The_daily_activity_report_withholds_a_home_known_by_its_description()
    {
        var home = new LocationContent { Kind = LocationKinds.DescribedPlace, PlaceDescription = "Blue trailer, second on the left", City = "Austin" };
        var incidentId = await ReportAtAsync(home, home);

        var row = new DailyIncidentRow(incidentId, 1, "26-1", DateTime.UtcNow, DateTime.UtcNow, new DateOnly(2026, 11, 2),
            null, false, [], "Blue trailer, second on the left, Austin", null, "Open", "Approved");
        await using var db = CreateDb();
        var given = await DailyActivityPseudonyms.ApplyAsync(db, CurrentUser(),
            new DailyActivityDto(new DateOnly(2026, 11, 2), null, null, DateTime.UtcNow, false, [row], [], [], null, null, [], [], []), CancellationToken.None);

        Assert.Equal(PseudonymSubstitution.WithheldCell, Assert.Single(given.Incidents!).Address);
    }

    [Fact]
    public async Task A_compound_surname_by_its_parts_and_a_duplicate_name_record_of_the_victim_are_replaced()
    {
        var incidentId = await CreateIncidentAsync(number: "26-PSDDUP");
        var victim = await CreateNameAsync("Garcia Lopez", "Maria", Adult);
        var duplicate = await CreateNameAsync("Garcia Lopez", "Maria", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await Send(new RecordVictimPseudonymCommand(involvement, "M.G.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", "Maria Garcia Lopez reported it."));

        var printed = await Send(new PrintIncidentReportCommand(incidentId));

        // The duplicate record (entered past the duplicate check) is the victim by name: its row is replaced too.
        var witness = PersonRow(printed, "Witness");
        Assert.Equal("M.G. (pseudonym)", witness[1]);
        Assert.Equal(PseudonymSubstitution.WithheldCell, witness[2]);
        Assert.DoesNotContain("Garcia", Printed(printed));
    }

    [Fact]
    public async Task A_compound_surnames_words_alone_are_replaced_when_nobody_else_carries_them()
    {
        var report = await ReportAsync();
        var victim = await CreateNameAsync("Garcia Lopez", "Maria", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "M.G.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "Ms. Garcia said Lopez is her name too."));

        var narrative = Assert.IsType<ReportText>(Assert.Single(
            (await Send(new PrintIncidentReportCommand(report.IncidentId))).Sections.Single(s => s.Code == PrintSections.Narratives).Blocks));

        Assert.Equal("Ms. [M.G.] said [M.G.] is her name too.", narrative.Body);
    }

    /// <summary>An incident with the given people in their roles, the first a victim with <paramref name="pseudonym"/>, and one narrative.</summary>
    private async Task<(Guid IncidentId, long RecordNumber, IReadOnlyList<Guid> Involvements)> PeopleAsync(
        string pseudonym, string narrative, params (Guid NameId, string Role)[] people)
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PSP"));
        var involvements = new List<Guid>();
        foreach (var (nameId, role) in people)
            involvements.Add(await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
                await RoleAsync(PicklistTypes.NameInvolvementRole, role))));
        await Send(new RecordVictimPseudonymCommand(involvements[0], pseudonym, VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", narrative));
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return (incidentId, recordNumber, involvements);
    }

    private async Task<string> NarrativeAsync(Guid incidentId) =>
        Assert.IsType<ReportText>(Assert.Single((await Send(new PrintIncidentReportCommand(incidentId)))
            .Sections.Single(s => s.Code == PrintSections.Narratives).Blocks)).Body;

    [Fact]
    public async Task The_victims_date_of_birth_withholds_only_itself_not_times_days_or_years()
    {
        var (incidentId, _, _) = await PeopleAsync("A.B.", "Units arrived at 06:30 on 12/01/2026. Unit 01 assisted; built in 1980. DOB 6/1/80.",
            (await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1)), "Victim"));

        Assert.Equal($"Units arrived at 06:30 on 12/01/2026. Unit 01 assisted; built in 1980. DOB {PseudonymText.Withheld}.", await NarrativeAsync(incidentId));
    }

    [Fact]
    public async Task A_duplicate_record_of_the_victim_does_not_keep_her_name_words_in_the_text()
    {
        var born = new DateTime(1980, 6, 1);
        var (incidentId, _, _) = await PeopleAsync("M.G.", "Maria Garcia Lopez reported it. Ms. Garcia said Maria ran.",
            (await CreateNameAsync("Garcia Lopez", "Maria", born), "Victim"), (await CreateNameAsync("Garcia Lopez", "Maria", born), "Witness"));

        Assert.Equal("[M.G.] reported it. Ms. [M.G.] said [M.G.] ran.", await NarrativeAsync(incidentId));
    }

    [Fact]
    public async Task Surname_first_full_names_are_replaced_while_others_sharing_each_part_keep_theirs()
    {
        var (incidentId, _, _) = await PeopleAsync("M.G.", "V1 GARCIA, MARIA stated that S1 GARCIA, JUAN struck her. W1 LOPEZ, MARIA saw it.",
            (await CreateNameAsync("Garcia", "Maria", Adult), "Victim"),
            (await CreateNameAsync("Garcia", "Juan", new DateTime(1978, 2, 3)), "Suspect"),
            (await CreateNameAsync("Lopez", "Maria", new DateTime(1955, 2, 3)), "Witness"));

        Assert.Equal("V1 [M.G.] stated that S1 GARCIA, JUAN struck her. W1 LOPEZ, MARIA saw it.", await NarrativeAsync(incidentId));
    }

    [Fact]
    public async Task A_hyphenated_victim_surname_leaves_a_suspects_matching_surname_alone()
    {
        var (incidentId, _, _) = await PeopleAsync("M.S.", "John Smithson struck Mary Smithson-Jones. Jones ran.",
            (await CreateNameAsync("Smithson-Jones", "Mary", Adult), "Victim"),
            (await CreateNameAsync("Smithson", "John", new DateTime(1978, 2, 3)), "Suspect"));

        Assert.Equal("John Smithson struck [M.S.]. [M.S.] ran.", await NarrativeAsync(incidentId));
    }

    [Fact]
    public async Task Particles_suffixes_and_initials_of_the_victims_name_leave_ordinary_words_alone()
    {
        var victim = await CreateNameAsync("Van Der Berg", "Alma", Adult);
        var (incidentId, _, involvements) = await PeopleAsync("A.B.", "A white van parked near the Van Buren building. Officer J. Doe and a Class III weapon. Alma Van Der Berg left; Berg returned.",
            (victim, "Victim"));

        Assert.Equal("A white van parked near the Van Buren building. Officer J. Doe and a Class III weapon. [A.B.] left; [A.B.] returned.",
            await NarrativeAsync(incidentId));
    }

    [Fact]
    public async Task Someone_unlinked_from_the_report_does_not_keep_the_victims_surname_in_the_text()
    {
        var (incidentId, _, involvements) = await PeopleAsync("A.B.", "Ms. Pseudovictim said a man followed her.",
            (await CreateNameAsync("Pseudovictim", "Alma", Adult), "Victim"),
            (await CreateNameAsync("Pseudovictim", "Pedro", new DateTime(1950, 2, 3)), "Witness"));
        await Send(new UnlinkInvolvementCommand("Name", involvements[1]));

        Assert.Equal("Ms. [A.B.] said a man followed her.", await NarrativeAsync(incidentId));
    }

    [Fact]
    public async Task A_namesake_born_on_another_day_is_printed_as_himself()
    {
        var father = await CreateNameAsync("Smithers", "John", new DateTime(1960, 2, 3));
        var (incidentId, recordNumber, _) = await PeopleAsync("J.S.", "Officers responded.",
            (await CreateNameAsync("Smithers", "John", new DateTime(1990, 6, 1)), "Victim"), (father, "Suspect"));
        await Send(new CreateArrestCommand(father, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [recordNumber], "AR-26-PSD6"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == father).Select(a => a.Id).SingleAsync();

        var incidentPrint = await Send(new PrintIncidentReportCommand(incidentId));
        var arrestPrint = await Send(new PrintArrestReportCommand(arrestId));

        Assert.Equal("J.S. (pseudonym)", PersonRow(incidentPrint, "Victim")[1]);
        Assert.StartsWith("Smithers, John", PersonRow(incidentPrint, "Suspect")[1]);
        Assert.Equal("02/03/1960", PersonRow(incidentPrint, "Suspect")[2]);
        var person = arrestPrint.Sections[0].Blocks.OfType<ReportFields>().SelectMany(f => f.Fields).ToDictionary(f => f.Label, f => f.Value);
        Assert.StartsWith("Smithers, John", person["Person"]);
    }

    [Fact]
    public async Task Outside_Texas_the_notice_names_no_Texas_law()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var report = await ReportAsync();
        await Send(new RecordVictimPseudonymCommand(report.VictimInvolvement, "A.B.", VictimPseudonyms.StateLaw, "Okla. Stat. tit. 21, § 142A-3",
            new DateOnly(2026, 11, 20)));

        var printed = await Send(new PrintIncidentReportCommand(report.IncidentId));

        var note = Assert.IsType<ReportNote>(printed.Sections[0].Blocks[0]);
        Assert.StartsWith(ConfigurationKeys.PseudonymPrintLine, note.Text);
        Assert.DoesNotContain("Code of Criminal Procedure", note.Text);
        Assert.Equal("A.B. (pseudonym)", PersonRow(printed, "Victim")[1]);
    }

    [Fact]
    public async Task The_agencys_own_notice_follows_the_fixed_line()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymPrintNotice, " Ask Records before sharing. "));
        var report = await ReportAsync();
        await PseudonymAsync(report);

        var note = Assert.IsType<ReportNote>((await Send(new PrintIncidentReportCommand(report.IncidentId))).Sections[0].Blocks[0]);

        Assert.Equal($"{ConfigurationKeys.PseudonymPrintLine} Ask Records before sharing.", note.Text);
    }
}
