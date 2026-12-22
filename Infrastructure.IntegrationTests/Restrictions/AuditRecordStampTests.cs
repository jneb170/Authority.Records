using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Commands.AssignCaseTask;
using Modules.Records.Application.Cases.Commands.CancelCaseTask;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.StrikeCaseActivity;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, PR 4c: each audit row names, when it is written, the restrictable record it is about
/// (<c>RestrictedRecordId</c>): its subject, the owner its payload names, the record a part of it was on, or the record a
/// number named. The audit viewer withholds the row's text from a reader who may not see that record, so a row about a
/// narrative keeps the report it was written on after the narrative leaves it, where reading the row's parts again would
/// find no report at all.
/// </summary>
public sealed class AuditRecordStampTests : MasterIndexHarness
{
    private static readonly Guid Supervisor = Guid.NewGuid();

    /// <summary>
    /// Anyone may be given a case task here: the harness's directory lists nobody. Files are kept in memory (roadmap 1.8).
    /// </summary>
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ICaseAssigneeDirectory>(new AnyoneCanHoldCases());
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    private sealed class AnyoneCanHoldCases : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role));
    }

    private async Task<(Guid IncidentId, Guid NarrativeId)> ReportWithNarrativeAsync(string title)
    {
        As(UserA, RoleNames.Officer);
        var incidentId = await CreateIncidentAsync();
        var number = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, title, "Text."));
        await using var db = CreateDb();
        var narrativeId = await db.Narratives.IgnoreQueryFilters().Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
        return (incidentId, narrativeId);
    }

    [Fact]
    public async Task Rows_about_a_record_a_part_of_it_or_its_number_name_the_record_and_others_name_none()
    {
        var (incidentId, narrativeId) = await ReportWithNarrativeAsync("Canvass");
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        As(UserA, RoleNames.Officer);
        Assert.NotNull(await Send(new GetIncidentByRecordNumberQuery(incidentNumber)));
        await using (var db = CreateDb())
        {
            db.OrgUnits.Add(OrgUnit.Create(JurisdictionId, AgencyA, "Patrol " + Guid.NewGuid().ToString("N")[..6], null, OrgUnitKind.Unit, null, null));
            await db.SaveChangesAsync();
        }

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        // The report's own rows, and the narrative's: its creation (whose payload names no report) and its link.
        var aboutReport = rows.Where(r => r.AggregateId == incidentId).ToList();
        Assert.NotEmpty(aboutReport);
        Assert.All(aboutReport, r => Assert.Equal(incidentId, r.RestrictedRecordId));
        var aboutNarrative = rows.Where(r => r.AggregateId == narrativeId && r.RecordType == "Narrative").ToList();
        Assert.Contains(aboutNarrative, r => !r.Payload.Contains(incidentId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.All(aboutNarrative, r => Assert.Equal(incidentId, r.RestrictedRecordId));

        // The view by number: resolved in the row's agency.
        var byNumber = rows.Where(r => r.RecordType == "Incident" && r.RecordNumber == incidentNumber && r.AggregateId == Guid.Empty).ToList();
        Assert.All(byNumber, r => Assert.Equal(incidentId, r.RestrictedRecordId));

        // A unit is about no record.
        Assert.All(rows.Where(r => r.RecordType == "Unit"), r => Assert.Null(r.RestrictedRecordId));
    }

    [Fact]
    public async Task A_row_about_a_narrative_is_withheld_after_the_narrative_leaves_the_restricted_report_it_was_written_on()
    {
        var (incidentId, narrativeId) = await ReportWithNarrativeAsync("Informant Jones");
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Informant."));

        async Task<IReadOnlyList<AuditLogEntryDto>> NarrativeRowsAsAdminAsync()
        {
            // The administrator reads the audit trail and holds no restricted.sensitive.
            As(Guid.NewGuid(), RoleNames.Admin);
            var result = await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)));
            return result.Items.Where(r => r.AggregateId == narrativeId).ToList();
        }

        var before = await NarrativeRowsAsAdminAsync();
        Assert.NotEmpty(before);
        Assert.All(before, r => Assert.True(r.RecordRestricted, r.ActionType));

        // The narrative leaves the report (its link is gone): nothing the row names now leads to the report.
        await using (var db = CreateDb())
            await db.NarrativeLinks.IgnoreQueryFilters().Where(l => l.NarrativeId == narrativeId).ExecuteDeleteAsync();

        var after = await NarrativeRowsAsAdminAsync();
        Assert.Equal(before.Count, after.Count);
        Assert.All(after, r =>
        {
            Assert.True(r.RecordRestricted, r.ActionType);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.DoesNotContain("Jones", r.Payload);
        });

        // Its message finds nothing for the administrator either, and reads in full for a reader who may see the report (the
        // search reads the message only since roadmap 1.4 PR 6b2).
        As(Guid.NewGuid(), RoleNames.Command);
        var inFull = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .First(r => r.AggregateId == narrativeId && !r.RecordRestricted);
        GetJurisdictionAuditLogsQuery ByMessage() => new(new AuditLogSearchRequest(
            SearchText: inFull.Message, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200));
        Assert.Contains((await Send(ByMessage())).Items, r => r.Id == inFull.Id);
        As(Guid.NewGuid(), RoleNames.Admin);
        Assert.DoesNotContain((await Send(ByMessage())).Items, r => r.AggregateId == narrativeId);
    }

    [Fact]
    public async Task A_photos_upload_row_names_the_arrest_it_was_uploaded_to_and_stays_withheld_once_the_photo_leaves_it()
    {
        As(UserA, RoleNames.Officer);
        var nameId = await CreateNameAsync("ADULT", "LEE" + Guid.NewGuid().ToString("N")[..5], DateTime.UtcNow.Date.AddYears(-40));
        var today = DateTime.UtcNow.Date;
        var number = await Send(new CreateArrestCommand(nameId, new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-1),
            [], NextIncidentNumber("AR-")));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrestId, RestrictionCategories.Sensitive, "Informant."));

        // The photo and its link are one save, so the photo's own row (its file name) is stamped with the arrest.
        As(UserA, RoleNames.Officer);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];
        var mugshotId = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, arrestId, "informant-jones.png", "image/png", png, MakePrimary: true));
        await using (var db = CreateDb())
            Assert.Equal(arrestId, (await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(r => r.AggregateId == mugshotId && r.RecordType == "Mugshot" && r.ActionType == "Created")).RestrictedRecordId);

        As(UserA, RoleNames.Officer);
        await Send(new UnlinkMugshotFromOwnerCommand(mugshotId, MugshotOwnerTypes.Arrest, arrestId));

        As(Guid.NewGuid(), RoleNames.Admin);
        var created = Assert.Single((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items,
            r => r.AggregateId == mugshotId && r.RecordType == "Mugshot" && r.ActionType == "Created");
        Assert.True(created.RecordRestricted);
        Assert.DoesNotContain("informant-jones", created.Payload);
    }

    [Fact]
    public async Task A_refused_change_to_a_case_task_or_activity_names_it_and_is_withheld_as_a_refused_view_of_its_report_is()
    {
        // The owner's ruling on #500: a refused change names its record, from the request alone. A task's or an activity
        // entry's command carries only its own id, so its row names the task or the entry; the stamp ties the row to the
        // report, so an audit reader who may not see the restricted report sees who tried what and when, and nothing more.
        var (incidentId, _) = await ReportWithNarrativeAsync("Canvass");
        ActWith(null);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Canvass the street.", UserA,
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7)));
        var activityId = await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", TestAgencyTime.Now.AddHours(-1), "Spoke to the caller."));
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Informant."));

        // A detective who may work cases but not see the report: each is not found, as any record out of reach is.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.CaseWork });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CancelCaseTaskCommand(taskId, "Done by phone")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new StrikeCaseActivityCommand(activityId, "Wrong case")));

        await using (var db = CreateDb())
        {
            var refused = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.RequestName == nameof(CancelCaseTaskCommand) || r.RequestName == nameof(StrikeCaseActivityCommand))
                .ToListAsync();
            Assert.Equal(2, refused.Count);
            Assert.All(refused, r =>
            {
                Assert.Equal(AuditOutcomes.NotFound, r.Outcome);
                Assert.Equal(incidentId, r.RestrictedRecordId);
                Assert.Null(r.RecordNumber);
            });
            Assert.Contains(refused, r => r.RecordType == AuditSubjects.CaseTask && r.AggregateId == taskId);
            Assert.Contains(refused, r => r.RecordType == AuditSubjects.CaseActivity && r.AggregateId == activityId);
        }

        // An administrator without restricted.sensitive keeps who, when, the type and the action, not the row's text.
        As(Guid.NewGuid(), RoleNames.Admin);
        var withheld = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => (r.AggregateId == taskId || r.AggregateId == activityId) && r.ActionType == nameof(AuditKind.Change)).ToList();
        Assert.Equal(2, withheld.Count);
        Assert.All(withheld, r =>
        {
            Assert.True(r.RecordRestricted);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.Equal(string.Empty, r.Payload);
        });
        As(Guid.NewGuid(), RoleNames.Command);
        Assert.Contains((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items,
            r => r.AggregateId == taskId && !r.RecordRestricted && r.Message == "Not found: change to casetask (CancelCaseTask).");
    }

    /// <summary>
    /// Roadmap 1.20, D29 (PR 4c): a case can be held for a court order while its report stays, and what is in it is then as hidden as
    /// the case.
    /// </summary>
    [Fact]
    public async Task What_is_in_a_case_held_for_a_court_order_is_withheld_but_from_those_who_carry_orders_out()
    {
        var (incidentId, _) = await ReportWithNarrativeAsync("Canvass");
        ActWith(null);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var taskId = await Send(new AssignCaseTaskCommand(caseId, "WitnessInterview", "Canvass the street.", UserA,
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7)));
        var activityId = await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", TestAgencyTime.Now.AddHours(-1), "Spoke to the caller."));
        await using var uploads = new TestUploads();
        var fileId = (await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, caseId, await uploads.BufferAsync(TestUploads.Jpeg()),
            "ScenePhotograph", "Front door"))).Id;
        Guid[] parts = [caseId, taskId, activityId, fileId];
        async Task<List<AuditLogEntryDto>> RowsAsync(IReadOnlySet<string> permissions)
        {
            ActAs(Guid.NewGuid(), AgencyA);
            ActWith(permissions);
            return (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
                .Where(r => parts.Contains(r.AggregateId)).ToList();
        }
        var admin = RolePermissions.For(RoleNames.Admin);
        var before = await RowsAsync(admin);
        Assert.Equal(parts.Order(), before.Select(r => r.AggregateId).Distinct().Order());
        Assert.All(before, r => Assert.False(r.RecordRestricted));

        await HoldForCourtOrderAsync(CourtOrders.CaseRecord, caseId);

        var withheld = await RowsAsync(admin);
        Assert.Equal(before.Count, withheld.Count);
        Assert.All(withheld, r => Assert.True(r.RecordRestricted && r.Payload.Length == 0, $"{r.RecordType} {r.ActionType}"));
        Assert.All(await RowsAsync(new HashSet<string>(admin) { Permissions.CourtOrderCarryOut }), r => Assert.False(r.RecordRestricted));
    }

    [Fact]
    public async Task A_refused_create_naming_a_restricted_report_by_number_is_withheld_as_a_refused_view_of_it_is()
    {
        // A refused citation names the incidents it was to be linked to, by the numbers sent (#500): the row is resolved by
        // number in its agency when written, so a reader who may not see the report keeps who, when and the number only.
        var (incidentId, _) = await ReportWithNarrativeAsync("Canvass");
        long number;
        await using (var db = CreateDb())
            number = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Informant."));

        // Refused for want of the permission: the row still names what was sent.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.CitationRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), [number])));

        await using (var db = CreateDb())
        {
            var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(r => r.RequestName == nameof(CreateCitationCommand));
            Assert.Equal(AuditOutcomes.Denied, row.Outcome);
            Assert.Equal((AuditSubjects.Incident, number, Guid.Empty), (row.RecordType, row.RecordNumber!.Value, row.AggregateId));
            Assert.Equal(incidentId, row.RestrictedRecordId);
        }

        As(Guid.NewGuid(), RoleNames.Admin);
        var withheld = Assert.Single((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items,
            r => r.EventType == nameof(CreateCitationCommand));
        Assert.True(withheld.RecordRestricted);
        Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, withheld.Message);
        As(Guid.NewGuid(), RoleNames.Command);
        Assert.False(Assert.Single((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items,
            r => r.EventType == nameof(CreateCitationCommand)).RecordRestricted);
    }

    [Fact]
    public async Task A_row_about_a_case_a_person_or_a_narrative_or_naming_an_owner_in_its_payload_is_stamped_with_the_report()
    {
        var (incidentId, narrativeId) = await ReportWithNarrativeAsync("Canvass");
        As(UserA, RoleNames.Officer);
        var nameId = await CreateNameAsync("WITNESS", "PAT" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-40));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        ActWith(null);
        await Send(new OpenCaseCommand(incidentId));
        Guid caseId, involvementId;
        await using (var db = CreateDb())
        {
            caseId = await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incidentId).Select(c => c.Id).SingleAsync();
            involvementId = await db.NameInvolvements.IgnoreQueryFilters().Where(i => i.OwnerId == incidentId).Select(i => i.Id).SingleAsync();
        }

        // A field contact (roadmap 1.17), saved directly: no request writes one before 1.17 PR 4a.
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]), UserA,
            TestFieldContacts.Unidentified(30, 40));
        await using (var db = CreateDb())
        {
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
        }

        // Rows that name only the part, and rows whose payload names the report in either letter case, past an owner that
        // is not a report, or not at all.
        AuditLogReadModel Row(string recordType, Guid aggregateId, string payload) => AuditLogReadModel.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Test", "Information", DateTime.UtcNow, JurisdictionId, aggregateId, 0, recordType, "Tested",
            UserA, "A row.", payload, agencyId: AgencyA);
        AuditLogReadModel ByNumber(string recordType, long number, Guid agencyId) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = nameof(AuditKind.View), ActionType = nameof(AuditKind.View), EventType = "AuditRecordStampTests",
            Outcome = AuditOutcomes.NotFound, Severity = "Information", OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = JurisdictionId, AgencyId = agencyId, Source = AuditSources.Web, Message = "Looked one up.",
            Payload = "{}", Subjects = [AuditSubject.ByNumber(recordType, number)],
        }, userDisplayName: null);
        var rows = new Dictionary<string, (AuditLogReadModel Row, Guid? Expected)>
        {
            ["contact row"] = (Row("FieldContact", contact.Id, "{}"), contact.Id),
            ["fieldContactId"] = (Row("Name", nameId, $$"""{"OwnerType":"Name","OwnerId":"{{nameId}}","fieldContactId":"{{contact.Id}}"}"""), contact.Id),
            ["contact number"] = (ByNumber("FieldContact", contact.RecordNumber, AgencyA), contact.Id),
            ["contact number, another agency"] = (ByNumber("FieldContact", contact.RecordNumber, AgencyB), null),
            ["contact number, another type"] = (ByNumber("Citation", contact.RecordNumber, AgencyA), null),
            ["case"] = (Row("Case", caseId, "{}"), incidentId),
            ["person"] = (Row("Involvement", involvementId, "{}"), incidentId),
            ["narrative"] = (Row("Narrative", narrativeId, "{}"), incidentId),
            ["owner"] = (Row("Name", nameId, $$"""{"ownerType":"Incident","ownerId":"{{incidentId}}"}"""), incidentId),
            ["incidentId"] = (Row("Name", nameId, $$"""{"OwnerType":"Name","OwnerId":"{{nameId}}","IncidentId":"{{incidentId}}"}"""), incidentId),
            ["no report"] = (Row("Name", nameId, $$"""{"OwnerType":"Name","OwnerId":"{{nameId}}"}"""), null),
            ["not an object"] = (Row("Name", nameId, $$"""["{{incidentId}}"]"""), null),
            ["not json"] = (Row("Name", nameId, "{ not json"), null),
            // A row typed as a record takes the one its payload names as its own over its aggregate (a link's, an output's).
            ["report row"] = (Row("Incident", incidentId, "{}"), incidentId),
            ["link row"] = (Row("Incident", Guid.NewGuid(), $$"""{"IncidentId":"{{incidentId}}","ReportAsArrestee":true}"""), incidentId),
            ["output row"] = (Row("Incident", Guid.NewGuid(), $$"""{"SubjectRecordType":"Incident","SubjectId":"{{incidentId}}"}"""), incidentId),
        };
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(rows.Values.Select(r => r.Row));
            await db.SaveChangesAsync();
        }

        await using var after = CreateDb();
        var ids = rows.Values.Select(r => r.Row.Id).ToList();
        var stamped = await after.AuditLogReadModels.IgnoreQueryFilters().Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.RestrictedRecordId);
        foreach (var (name, (row, expected)) in rows)
            Assert.True(expected == stamped[row.Id], $"{name}: expected {expected}, stamped {stamped[row.Id]}");
    }

    [Fact]
    public async Task An_attachments_rows_are_stamped_with_its_report_a_cases_with_the_cases_incident_and_withheld_with_it()
    {
        // Roadmap 1.8, D34: a file on a report, and a file on the report's case, each with its change rows and the view of its
        // details, which name only the file.
        As(UserA, RoleNames.Officer);
        var incidentId = await CreateIncidentAsync();
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await using var uploads = new TestUploads();
        var onReport = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Informant Jones at the door"));
        var onCase = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, caseId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Informant Jones, second visit"));
        await Send(new GetAttachmentQuery(onReport.Id));
        await Send(new GetAttachmentQuery(onCase.Id));

        await using (var db = CreateDb())
        {
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.AggregateId == onReport.Id || r.AggregateId == onCase.Id).ToListAsync();
            Assert.Equal(4, rows.Count);
            Assert.All(rows, r => Assert.Equal(incidentId, r.RestrictedRecordId));
        }

        // The report is restricted afterwards: the administrator, who holds no restricted.sensitive, reads none of the rows'
        // text, and a reader who may see the report reads it all.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Informant."));

        As(Guid.NewGuid(), RoleNames.Admin);
        var withheld = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.AggregateId == onReport.Id || r.AggregateId == onCase.Id).ToList();
        Assert.Equal(4, withheld.Count);
        Assert.All(withheld, r =>
        {
            Assert.True(r.RecordRestricted, r.ActionType);
            Assert.Equal(AuditLogQueryExecutor.RestrictedMessage, r.Message);
            Assert.DoesNotContain("Jones", r.Payload);
        });

        As(Guid.NewGuid(), RoleNames.Command);
        var shown = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.AggregateId == onReport.Id || r.AggregateId == onCase.Id).ToList();
        Assert.Equal(4, shown.Count);
        Assert.All(shown, r => Assert.False(r.RecordRestricted, r.ActionType));
    }

    [Fact]
    public async Task An_attachments_rows_without_a_stamp_are_decided_by_its_record_and_another_agencys_case_file_is_closed()
    {
        // Roadmap 1.8, D34: a row written before stamping names only the file, so the viewer finds the record from the file: a
        // report's, a case's through the case's incident; another agency's case cannot be decided in the reader's agency.
        As(UserA, RoleNames.Officer);
        var incidentId = await CreateIncidentAsync();
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await using var uploads = new TestUploads();
        var onReport = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Informant Jones at the door"));
        var onCase = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, caseId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Informant Jones, second visit"));
        ActAs(UserB, AgencyB);
        ActWith(null);
        var otherCaseId = await Send(new OpenCaseCommand(await CreateIncidentAsync()));
        var otherAgencys = await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, otherCaseId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Informant Smith"));
        Guid[] ours = [onReport.Id, onCase.Id];
        Guid[] all = [.. ours, otherAgencys.Id];
        await using (var db = CreateDb())
            Assert.Equal(3, await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => all.Contains(r.AggregateId))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RestrictedRecordId, (Guid?)null)));

        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Informant."));

        // The agency's viewer finds the report from each of its files' rows: withheld from the administrator, shown to a reader
        // who may see the report. Another agency's rows are not in it.
        As(Guid.NewGuid(), RoleNames.Admin);
        var asAdmin = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => all.Contains(r.AggregateId)).ToList();
        Assert.Equal(ours.Order(), asAdmin.Select(r => r.AggregateId).Order());
        Assert.All(asAdmin, r =>
        {
            Assert.True(r.RecordRestricted, r.ActionType);
            Assert.DoesNotContain("Informant", r.Payload);
        });
        As(Guid.NewGuid(), RoleNames.Command);
        var asCommand = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => all.Contains(r.AggregateId)).ToList();
        Assert.Equal(ours.Order(), asCommand.Select(r => r.AggregateId).Order());
        Assert.All(asCommand, r => Assert.False(r.RecordRestricted, r.ActionType));

        // The super-user's viewer, which has no agency, cannot decide a case's file by the case: the other agency's, on a
        // report under no restriction, is closed all the same, and so is this agency's.
        Guid[] caseFiles = [onCase.Id, otherAgencys.Id];
        ActInRole(RoleNames.Super);
        ActAs(UserB, Guid.Empty);
        var asSuper = (await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(
                FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)))).Items
            .Where(r => all.Contains(r.AggregateId)).ToList();
        Assert.Equal(all.Order(), asSuper.Select(r => r.AggregateId).Order());
        Assert.All(asSuper.Where(r => caseFiles.Contains(r.AggregateId)), r =>
        {
            Assert.True(r.RecordRestricted, r.ActionType);
            Assert.DoesNotContain("Informant", r.Payload);
        });
    }
}
