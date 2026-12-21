using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.Printing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Persistence;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 7a: the "Attachments" section of the incident, arrest and case prints (D25) and the release workbench's notice
/// (D28). A print lists a record's files as an index (reference, type, title, kind, size, who added it and when, the full
/// SHA-256), never the files: removed ones are left out, a file withheld under a victim pseudonym (D12) is listed as withheld
/// to a printer without <c>records.pseudonym</c>, and an agency may leave the section out. The case print lists the case's own
/// files, then its incident's. A release copy never carries a file; its workbench says how many the incident holds of those
/// the preparer may see.
/// </summary>
public sealed class AttachmentPrintTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";
    private static readonly DateTime Adult = new(1980, 6, 1);
    private static readonly Guid OtherOfficer = Guid.NewGuid();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();
    private readonly CapturingAuditWriter _audit = new();

    public AttachmentPrintTests()
    {
        ActWith(Holder);
        UserNames[UserA] = "Pat Uploader";
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddSingleton<IAuditWriter>(_audit);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimInvolvement, Guid ArrestId, Guid CaseId);

    /// <summary>An incident with a victim, an arrest linked to it and its case, with no pseudonym yet.</summary>
    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-APR"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var arrestNumber = await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9),
            [recordNumber], NextIncidentNumber("AR-")));
        var arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        return new Report(incidentId, recordNumber, involvement, arrestId, caseId);
    }

    private Task<Guid> PseudonymAsync(Guid involvement) =>
        Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    /// <param name="length">Files of different lengths have different hashes.</param>
    private async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, string title, int length = 4_096, string? type = Photo)
    {
        var upload = await _uploads.BufferAsync(TestUploads.Jpeg(length));
        return await Send(new AddAttachmentCommand(ownerType, ownerId, upload, type, title));
    }

    private Task<RecordReport> PrintIncidentAsync(Report report, IReadOnlyList<string>? sections = null) =>
        Send(new PrintIncidentReportCommand(report.IncidentId, Sections: sections));

    private Task<RecordReport> PrintArrestAsync(Report report) => Send(new PrintArrestReportCommand(report.ArrestId));

    private Task<RecordReport> PrintCaseAsync(Report report) => Send(new PrintCaseReportCommand(CaseId: report.CaseId));

    /// <summary>The section's index and its hashes: the two tables it prints when the record has files.</summary>
    private static (ReportTable Index, ReportTable Hashes) Tables(RecordReport report)
    {
        var section = Assert.Single(report.Sections, s => s.Code == PrintSections.Attachments);
        Assert.Equal("Attachments", section.Title);
        var tables = section.Blocks.OfType<ReportTable>().ToList();
        Assert.Equal(2, tables.Count);
        Assert.Equal(["Reference", "Type", "Title", "Kind", "Size", "Added"], tables[0].Headers);
        Assert.Equal(["Reference", "SHA-256"], tables[1].Headers);
        return (tables[0], tables[1]);
    }

    private static IReadOnlyList<string?> Shown(AttachmentDto file, string reference) =>
        [reference, "Scene photograph", file.Title, "JPEG image", AttachmentIndex.Size(file.SizeBytes!.Value)];

    [Fact]
    public async Task The_incident_arrest_and_case_prints_index_their_files_by_reference_and_hash_and_leave_out_removed_ones()
    {
        var report = await ReportAsync();
        var onIncident = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Front door");
        var removed = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Wrong house entirely", 5_000);
        await Send(new RemoveAttachmentCommand(removed.Id, "Wrong record."));
        var onArrest = await AddAsync(AttachmentOwnerTypes.Arrest, report.ArrestId, "Booking sheet", 4_200);
        var onCase = await AddAsync(AttachmentOwnerTypes.Case, report.CaseId, "Canvass notes", 4_400);

        // The incident's own file, after the narratives; the removed one is not there, in any form.
        var incident = await PrintIncidentAsync(report);
        Assert.Equal(
            [PrintSections.Front, PrintSections.Persons, PrintSections.Offenses, PrintSections.Property, PrintSections.Narratives,
                PrintSections.Attachments, PrintSections.Links, PrintSections.Case],
            incident.Sections.Select(s => s.Code));
        var (index, hashes) = Tables(incident);
        var row = Assert.Single(index.Rows);
        Assert.Equal(Shown(onIncident, "INC-A1"), row.Take(5));
        Assert.StartsWith("Pat Uploader, ", row[5]);
        Assert.Matches(@"^[0-9a-f]{64}$", onIncident.Sha256!);
        Assert.Equal([["INC-A1", onIncident.Sha256]], hashes.Rows);
        Assert.Contains(AttachmentPrintSection.Lead, RecordPrintFlowTests.AllText(incident));
        var incidentText = string.Join("\n", RecordPrintFlowTests.AllText(incident));
        Assert.DoesNotContain("Wrong house", incidentText);
        Assert.DoesNotContain("INC-A2", incidentText);
        Assert.DoesNotContain(removed.Sha256!, incidentText);
        Assert.Empty(incident.NotIncluded);

        // The arrest's own, and no other record's, after its narratives.
        var arrest = await PrintArrestAsync(report);
        Assert.Equal([PrintSections.Front, .. PrintSections.Arrest], arrest.Sections.Select(s => s.Code));
        Assert.Equal(PrintSections.Attachments, arrest.Sections[^1].Code);
        var (arrestIndex, arrestHashes) = Tables(arrest);
        Assert.Equal(Shown(onArrest, "ARR-A1"), Assert.Single(arrestIndex.Rows).Take(5));
        Assert.Equal([["ARR-A1", onArrest.Sha256]], arrestHashes.Rows);

        // The case's own, then its incident's, kept apart by their references.
        var casePrint = await PrintCaseAsync(report);
        Assert.Equal([PrintSections.Front, .. PrintSections.CaseReport], casePrint.Sections.Select(s => s.Code));
        Assert.Equal(PrintSections.Attachments, casePrint.Sections[^1].Code);
        var (caseIndex, caseHashes) = Tables(casePrint);
        Assert.Equal([Shown(onCase, "CASE-A1"), Shown(onIncident, "INC-A1")], caseIndex.Rows.Select(r => r.Take(5).ToList()));
        Assert.Equal([["CASE-A1", onCase.Sha256], ["INC-A1", onIncident.Sha256]], caseHashes.Rows);
        Assert.Empty(casePrint.NotIncluded);

        // Each print is logged with the section it printed.
        await using var db = CreateDb();
        var logged = await db.RecordOutputs.IgnoreQueryFilters().Where(o => o.Kind == RecordOutputs.Print).Select(o => o.Sections).ToListAsync();
        Assert.Equal(3, logged.Count);
        Assert.All(logged, sections => Assert.Contains(PrintSections.Attachments, sections!.Split(',')));
    }

    [Fact]
    public async Task A_record_with_no_files_says_so()
    {
        var report = await ReportAsync();

        foreach (var printed in new[] { await PrintIncidentAsync(report), await PrintArrestAsync(report), await PrintCaseAsync(report) })
        {
            var section = Assert.Single(printed.Sections, s => s.Code == PrintSections.Attachments);
            Assert.Equal(AttachmentPrintSection.NoFiles, Assert.IsType<ReportNote>(Assert.Single(section.Blocks)).Text);
        }
    }

    [Fact]
    public async Task Under_a_pseudonym_each_print_lists_the_files_as_withheld_for_a_non_holder_and_in_full_for_a_holder()
    {
        var report = await ReportAsync();
        var onIncident = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Statement of Alma Pseudovictim");
        var onArrest = await AddAsync(AttachmentOwnerTypes.Arrest, report.ArrestId, "Booking sheet", 4_200);
        var onCase = await AddAsync(AttachmentOwnerTypes.Case, report.CaseId, "Canvass notes", 4_400);
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);

        // A user without records.pseudonym: each file by its reference, type and when it was added only (D12).
        ActWith(NonHolder);
        foreach (var (printed, files) in new[]
                 {
                     (await PrintIncidentAsync(report), new[] { (onIncident, "INC-A1") }),
                     (await PrintArrestAsync(report), new[] { (onArrest, "ARR-A1") }),
                     (await PrintCaseAsync(report), new[] { (onCase, "CASE-A1"), (onIncident, "INC-A1") }),
                 })
        {
            var (index, hashes) = Tables(printed);
            Assert.Equal(files.Select(f => f.Item2), index.Rows.Select(r => r[0]));
            Assert.All(index.Rows, r =>
            {
                Assert.Equal(("Scene photograph", AttachmentIndex.WithheldTitle, null, null), (r[1], r[2], r[3], r[4]));
                Assert.DoesNotContain("Pat Uploader", r[5]);
            });
            Assert.All(hashes.Rows, r => Assert.Equal(PseudonymSubstitution.WithheldCell, r[1]));
            var text = string.Join("\n", RecordPrintFlowTests.AllText(printed));
            foreach (var (file, _) in files)
            {
                Assert.DoesNotContain(file.Sha256!, text);
                Assert.DoesNotContain(file.Title!, text);
            }
        }
        Assert.DoesNotContain(_audit.Entries.Where(e => e.RequestName == nameof(PrintIncidentReportCommand)).SelectMany(e => e.Subjects),
            s => s.RecordType == AuditSubjects.VictimPseudonym);

        // A holder: every file in full, the victim's name in a title replaced by the pseudonym as in all the print's free text,
        // and the pseudonym named on the print's row as on the screen's.
        ActWith(Holder);
        _audit.Clear();
        var incident = await PrintIncidentAsync(report, [PrintSections.Attachments]);
        var (shownIndex, shownHashes) = Tables(incident);
        var shown = Assert.Single(shownIndex.Rows);
        Assert.Equal("INC-A1", shown[0]);
        Assert.DoesNotContain("Pseudovictim", shown[2]);
        Assert.Contains("A.B.", shown[2]);
        Assert.Equal([["INC-A1", onIncident.Sha256]], shownHashes.Rows);
        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId),
            Assert.Single(_audit.Entries, e => e.RequestName == nameof(PrintIncidentReportCommand)).Subjects);
        var (caseIndex, _) = Tables(await PrintCaseAsync(report));
        Assert.Equal(["Canvass notes", shown[2]], caseIndex.Rows.Select(r => r[2]));
        Assert.Equal("Booking sheet", Assert.Single(Tables(await PrintArrestAsync(report)).Index.Rows)[2]);
        foreach (var request in new[] { nameof(PrintArrestReportCommand), nameof(PrintCaseReportCommand) })
            Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId),
                Assert.Single(_audit.Entries, e => e.RequestName == request).Subjects);
    }

    [Fact]
    public async Task The_type_prints_as_the_agencys_label_a_retired_ones_too_and_a_file_with_none_says_so()
    {
        var report = await ReportAsync();
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.AttachmentType));
        await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Front door");
        await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Bruised arm", 4_200, "InjuryPhotograph");
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AttachmentTypeRequired, "Off"));
        await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Unsorted", 4_400, type: null);
        // The agency names its own types, and retires one a file already has.
        await using (var db = CreateDb())
        {
            var items = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.AttachmentType).ToListAsync();
            items.Single(p => p.Value == Photo).UpdateLabel("Crime scene photo");
            var injury = items.Single(p => p.Value == "InjuryPhotograph");
            injury.UpdateLabel("Injury photo (old)");
            injury.Deactivate();
            await db.SaveChangesAsync();
        }

        var (index, _) = Tables(await PrintIncidentAsync(report, [PrintSections.Attachments]));

        Assert.Equal(["Crime scene photo", "Injury photo (old)", AttachmentIndex.NoType], index.Rows.Select(r => r[1]));
    }

    [Fact]
    public async Task An_agency_may_leave_the_section_out_and_a_printer_without_records_read_gets_it_named_as_left_out()
    {
        var report = await ReportAsync();
        await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Front door");
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.IncidentPrintSectionsOff, PrintSections.Attachments));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ArrestPrintSectionsOff, PrintSections.Attachments));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CasePrintSectionsOff, PrintSections.Attachments));

        // Left out by default, on each print; still there when asked for.
        Assert.DoesNotContain((await PrintIncidentAsync(report)).Sections, s => s.Code == PrintSections.Attachments);
        Assert.DoesNotContain((await PrintArrestAsync(report)).Sections, s => s.Code == PrintSections.Attachments);
        Assert.DoesNotContain((await PrintCaseAsync(report)).Sections, s => s.Code == PrintSections.Attachments);
        Assert.Equal("INC-A1", Assert.Single(Tables(await PrintIncidentAsync(report, [PrintSections.Attachments])).Index.Rows)[0]);

        // The files' list needs records.read: without it the section is not printed, and the print says so, on each print.
        ActWith(Permissions.Agency.Where(p => p != Permissions.RecordsRead).ToHashSet());
        foreach (var printed in new[]
                 {
                     await PrintIncidentAsync(report, [PrintSections.Attachments, PrintSections.Offenses]),
                     await Send(new PrintArrestReportCommand(report.ArrestId, Sections: [PrintSections.Attachments])),
                     await Send(new PrintCaseReportCommand(CaseId: report.CaseId, Sections: [PrintSections.Attachments])),
                 })
        {
            Assert.DoesNotContain(printed.Sections, s => s.Code == PrintSections.Attachments);
            Assert.Contains("Attachments (no permission)", printed.NotIncluded);
        }
    }

    [Fact]
    public async Task A_juvenile_arrest_and_its_files_do_not_print_for_an_officer_who_cannot_see_it()
    {
        // UserA arrests a 14-year-old: the arrest is Juvenile, seen by UserA, who took part, and not by another officer.
        ActWith(Officer);
        var juvenile = await CreateNameAsync("YOUNG", "ALEX", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        var number = await Send(new CreateArrestCommand(juvenile, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [], NextIncidentNumber("AR-")));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Arrest, arrestId, "Booking sheet");
        Assert.Equal("ARR-A1", Assert.Single(Tables(await Send(new PrintArrestReportCommand(arrestId))).Index.Rows)[0]);

        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintArrestReportCommand(arrestId)));
        await using var check = CreateDb();
        Assert.False(await check.RecordOutputs.IgnoreQueryFilters().AnyAsync(o => o.ByUserId == OtherOfficer));
        Assert.Equal(64, file.Sha256!.Length);
    }

    [Fact]
    public async Task The_release_workbench_says_how_many_files_the_incident_holds_and_none_is_in_the_copy()
    {
        var report = await ReportAsync();
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [report.IncidentId]));
        var copyId = await Send(new CreateReleaseCopyCommand(request.Id, report.IncidentId, ReleaseCopies.Report));
        async Task<ReleaseCopyDto> WorkbenchAsync() => (await Send(new GetReleaseCopyQuery(copyId)))!;
        static string? Notice(ReleaseCopyDto copy) =>
            copy.Warnings.SingleOrDefault(w => w.Contains("attachment", StringComparison.OrdinalIgnoreCase) || w.StartsWith("Files ", StringComparison.Ordinal));

        // No files: nothing to say.
        var none = await WorkbenchAsync();
        Assert.Equal(0, none.AttachmentCount);
        Assert.Null(Notice(none));

        var first = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Front door");
        await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Back door");
        var removed = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Wrong house");
        await Send(new RemoveAttachmentCommand(removed.Id, "Wrong record."));
        // Another record's files are not the incident's.
        await AddAsync(AttachmentOwnerTypes.Case, report.CaseId, "Canvass notes");

        var two = await WorkbenchAsync();
        Assert.Equal(2, two.AttachmentCount);
        Assert.Equal("This incident has 2 attachments; they are not in the copy. A request that covers them is answered outside this copy.",
            Notice(two));
        // No element of the copy is a file, or says anything of one.
        var elements = two.Sections.SelectMany(s => s.Elements).ToList();
        Assert.DoesNotContain(elements, e => e.Key.Contains("attachment", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(elements, e => e.Value is { } v && (v.Contains("Front door") || v.Contains(first.Sha256!)));

        // A file withheld from the preparer under a pseudonym still counts: the list shows it is there.
        await PseudonymAsync(report.VictimInvolvement);
        await Send(new RemoveAttachmentCommand(first.Id, "Duplicate."));
        ActWith(NonHolder);
        var one = await WorkbenchAsync();
        Assert.Equal(1, one.AttachmentCount);
        Assert.Equal("This incident has 1 attachment; it is not in the copy. A request that covers it is answered outside this copy.",
            Notice(one));

        // A preparer who may not list the incident's files is told they are never in a copy, and not how many there are.
        ActWith(Permissions.Agency.Where(p => p != Permissions.RecordsRead).ToHashSet());
        var unseen = await WorkbenchAsync();
        Assert.Null(unseen.AttachmentCount);
        Assert.Equal(CopyRules.AttachmentNotice(null), Notice(unseen));
        Assert.DoesNotContain("1 attachment", Notice(unseen));

        // A report that can no longer be released at all (a juvenile arrested on it since) already says to answer
        // without a copy: no notice about the files beside that refusal.
        ActWith(Holder);
        var teen = await CreateNameAsync("Teenarrestee", "Kit", DateTime.UtcNow.Date.AddYears(-15));
        await Send(new CreateArrestCommand(teen, DateTime.UtcNow.Date.AddDays(-1).AddHours(11), [report.RecordNumber],
            NextIncidentNumber("AR-")));
        var refused = await WorkbenchAsync();
        Assert.Equal("release.juvenile", refused.Refusal);
        Assert.Null(Notice(refused));
    }
}
