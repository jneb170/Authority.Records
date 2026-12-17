using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentContent;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Persistence;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 4b, the pseudonym rule for files (D12 a with A1; Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1),
/// 58.253(c)(1)): where the agency's screens show pseudonyms, every file of a report with a victim pseudonym in force (the
/// incident's own, a linked arrest's, its case's) is withheld from a user without <c>records.pseudonym</c> at a scope that
/// covers the incident: listed by its sequence, type and date only, and refused on every other path. A citation's are never
/// withheld. Decided at read time, so a pseudonym recorded after the upload withholds at once, a withdrawn one stops, and a
/// file cleared after the last pseudonym (D13, set directly until PR 4c) is shown. A holder's view names the pseudonym on its
/// audit row.
/// </summary>
public sealed class AttachmentPseudonymTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";
    private static readonly DateTime Adult = new(1980, 6, 1);
    private static readonly Guid OtherUser = Guid.NewGuid();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();
    private readonly CapturingAuditWriter _audit = new();

    public AttachmentPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddSingleton<IAuditWriter>(_audit);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimInvolvement);

    /// <summary>An incident with a victim, recorded by a holder of <c>records.pseudonym</c>, with no pseudonym yet.</summary>
    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-APS"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return new Report(incidentId, recordNumber, involvement);
    }

    private Task<Guid> PseudonymAsync(Guid involvement, string pseudonym = "A.B.") =>
        Send(new RecordVictimPseudonymCommand(involvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    private async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, string title = "Front door")
    {
        var upload = await _uploads.BufferAsync(TestUploads.Jpeg());
        return await Send(new AddAttachmentCommand(ownerType, ownerId, upload, Photo, title));
    }

    private async Task<AttachmentDto> ListedAsync(string ownerType, Guid ownerId) =>
        Assert.Single((await Send(new GetAttachmentsByOwnerQuery(ownerType, ownerId))).Items);

    private static void AssertWithheld(AttachmentDto file, AttachmentDto stored)
    {
        Assert.True(file.Withheld);
        // Its sequence, type and date, enough to say a file is there and to ask for it (D12).
        Assert.Equal((stored.Id, stored.Sequence, stored.Reference, stored.TypeCode, stored.AddedAtUtc),
            (file.Id, file.Sequence, file.Reference, file.TypeCode, file.AddedAtUtc));
        // Nothing typed, nothing of the file, nothing of who added it.
        Assert.All(new object?[]
        {
            file.Title, file.Description, file.OriginalFileName, file.FileKind, file.ContentType, file.SizeBytes, file.Sha256,
            file.TakenAtUtc, file.ScanStatus, file.AddedByUserId, file.AddedByName, file.RemovedAtUtc, file.RemovedReason,
        }, Assert.Null);
        Assert.Equal(0, file.Version);
    }

    private static void AssertShown(AttachmentDto file, AttachmentDto stored)
    {
        Assert.False(file.Withheld);
        Assert.Equal((stored.Title, stored.OriginalFileName, stored.Sha256), (file.Title, file.OriginalFileName, file.Sha256));
    }

    /// <summary>Every request about one file, other than the list, is refused as withheld, and the store is never opened.</summary>
    private async Task AssertRefusedAsync(AttachmentDto file)
    {
        var opened = _store.Opened.Count;
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentQuery(file.Id)));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentContentQuery(file.Id)));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new DownloadAttachmentCommand(file.Id)));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() =>
            Send(new UpdateAttachmentDetailsCommand(file.Id, Photo, "New title", null, null, file.Version)));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new RemoveAttachmentCommand(file.Id, "Wrong record.")));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new RestoreAttachmentCommand(file.Id)));
        Assert.Equal(opened, _store.Opened.Count);
    }

    private async Task<Guid> ArrestIdAsync(long arrestNumber)
    {
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> CitationIdAsync(long citationNumber)
    {
        await using var db = CreateDb();
        return await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == citationNumber).Select(c => c.Id).SingleAsync();
    }

    [Fact]
    public async Task A_pseudonym_recorded_after_the_upload_withholds_the_files_of_the_report_its_arrest_and_its_case_but_not_its_citation()
    {
        var report = await ReportAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var arrestId = await ArrestIdAsync(await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9),
            [report.RecordNumber], NextIncidentNumber("AR-"))));
        var caseId = await Send(new OpenCaseCommand(report.IncidentId));
        var citationId = await CitationIdAsync(await Send(new CreateCitationCommand("Disorderly conduct", TestAgencyTime.Now.AddHours(-1),
            [report.RecordNumber])));
        var onIncident = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var onArrest = await AddAsync(AttachmentOwnerTypes.Arrest, arrestId, "Booking photo");
        var onCase = await AddAsync(AttachmentOwnerTypes.Case, caseId, "Canvass notes");
        var onCitation = await AddAsync(AttachmentOwnerTypes.Citation, citationId, "Signed citation");

        // Before the pseudonym, a user without the permission sees every file.
        ActWith(NonHolder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), onIncident);

        ActWith(Holder);
        await PseudonymAsync(report.VictimInvolvement);

        // At once, with nothing stamped on the files.
        ActWith(NonHolder);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), onIncident);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Arrest, arrestId), onArrest);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Case, caseId), onCase);
        foreach (var file in new[] { onIncident, onArrest, onCase })
            await AssertRefusedAsync(file);
        // A citation's screens keep the true name, and so do its files (the owner's ruling of 6 December 2026).
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Citation, citationId), onCitation);
        Assert.Equal(onCitation.Title, (await Send(new GetAttachmentQuery(onCitation.Id))).Title);
        await using (var content = await Send(new GetAttachmentContentQuery(onCitation.Id)))
            Assert.Equal(onCitation.SizeBytes, content.Length);

        // A refusal is a Denied row, naming the file and nothing the user may not see.
        var denied = _audit.Entries.Where(e => e.RequestName == nameof(GetAttachmentQuery) && e.Outcome == AuditOutcomes.Denied).ToList();
        Assert.Equal(3, denied.Count);
        Assert.All(denied, row => Assert.DoesNotContain(row.Subjects, s => s.RecordType == AuditSubjects.VictimPseudonym));
        var deniedDownloads = _audit.Entries.Where(e => e.RequestName == nameof(DownloadAttachmentCommand)).ToList();
        Assert.Equal(3, deniedDownloads.Count);
        Assert.All(deniedDownloads, row => Assert.Equal(AuditOutcomes.Denied, row.Outcome));

        // Nothing was logged as handed out, and the holder still sees all of it.
        await using (var db = CreateDb())
            Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
        ActWith(Holder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), onIncident);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Arrest, arrestId), onArrest);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Case, caseId), onCase);
    }

    [Fact]
    public async Task The_list_warns_before_the_first_file_that_a_new_one_would_be_withheld_except_on_a_citation()
    {
        // D12's warning for the upload dialog, on records that hold no file yet.
        var report = await ReportAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var arrestId = await ArrestIdAsync(await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9),
            [report.RecordNumber], NextIncidentNumber("AR-"))));
        var caseId = await Send(new OpenCaseCommand(report.IncidentId));
        var citationId = await CitationIdAsync(await Send(new CreateCitationCommand("Disorderly conduct", TestAgencyTime.Now.AddHours(-1),
            [report.RecordNumber])));
        (string Type, Guid Id)[] covered =
            [(AttachmentOwnerTypes.Incident, report.IncidentId), (AttachmentOwnerTypes.Arrest, arrestId), (AttachmentOwnerTypes.Case, caseId)];
        (string Type, Guid Id) citation = (AttachmentOwnerTypes.Citation, citationId);

        ActWith(NonHolder);
        foreach (var (type, id) in covered.Append(citation))
            Assert.False((await Send(new GetAttachmentsByOwnerQuery(type, id))).NewFilesWithheld);

        ActWith(Holder);
        await PseudonymAsync(report.VictimInvolvement);

        ActWith(NonHolder);
        foreach (var (type, id) in covered)
        {
            var list = await Send(new GetAttachmentsByOwnerQuery(type, id));
            Assert.Empty(list.Items);
            Assert.True(list.NewFilesWithheld, $"No warning on the {type}.");
        }
        // A citation keeps the true name, so its files are never withheld.
        Assert.False((await Send(new GetAttachmentsByOwnerQuery(citation.Type, citation.Id))).NewFilesWithheld);

        // A holder of records.pseudonym is not warned.
        ActWith(Holder);
        foreach (var (type, id) in covered.Append(citation))
            Assert.False((await Send(new GetAttachmentsByOwnerQuery(type, id))).NewFilesWithheld);
    }

    [Fact]
    public async Task An_arrests_files_follow_every_incident_it_is_linked_to_and_a_holder_must_cover_each()
    {
        // R1, written by UserA, with a pseudonym; R2, written by another user, with none yet. The arrest's primary report
        // is R2; it is linked to R1 too.
        var r1 = await ReportAsync();
        await PseudonymAsync(r1.VictimInvolvement);
        ActAs(OtherUser, AgencyA);
        var r2 = await ReportAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var arrestId = await ArrestIdAsync(await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9),
            [r2.RecordNumber, r1.RecordNumber], NextIncidentNumber("AR-"), PrimaryIncidentId: r2.IncidentId)));
        var onArrest = await AddAsync(AttachmentOwnerTypes.Arrest, arrestId, "Booking photo");
        var onR2 = await AddAsync(AttachmentOwnerTypes.Incident, r2.IncidentId);

        // Through the link alone.
        ActWith(NonHolder);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Arrest, arrestId), onArrest);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, r2.IncidentId), onR2);

        // With a pseudonym on R2 as well, the other user, holding records.pseudonym on their own reports only, sees R2's
        // files but not the arrest's: their grant does not reach R1.
        ActWith(Holder);
        await PseudonymAsync(r2.VictimInvolvement, "G.H.");
        ActWith(Holder, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, r2.IncidentId), onR2);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Arrest, arrestId), onArrest);

        // Across the agency, both.
        ActWith(Holder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Arrest, arrestId), onArrest);
    }

    [Fact]
    public async Task The_rule_withholds_a_file_when_it_cannot_read_what_decides()
    {
        // A case's file, with no pseudonym anywhere: shown, decided in the case's agency.
        var report = await ReportAsync();
        var caseId = await Send(new OpenCaseCommand(report.IncidentId));
        var added = await AddAsync(AttachmentOwnerTypes.Case, caseId, "Canvass notes");
        Attachment file;
        await using (var db = CreateDb())
            file = await db.Attachments.AsNoTracking().SingleAsync(a => a.Id == added.Id);
        Assert.False(await WithholdsAsync(file));

        // Decided in another agency, whose reads cannot see the case: withheld, not shown (a read to decide fails closed).
        ActAs(UserB, AgencyB);
        Assert.True(await WithholdsAsync(file));
        // With no active agency nothing can be read: withheld.
        ActAs(UserA, Guid.Empty);
        Assert.True(await WithholdsAsync(file));
    }

    private async Task<bool> WithholdsAsync(Attachment file)
    {
        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = scope.ServiceProvider.GetRequiredService<ICurrentUserContext>();
        var withholding = await AttachmentWithholding.ForOwnersAsync(db, user, [(file.OwnerType, file.OwnerId)], CancellationToken.None);
        return withholding.Withholds(file);
    }

    [Fact]
    public async Task A_withdrawn_pseudonym_stops_withholding_and_a_new_one_withholds_again()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);
        ActWith(NonHolder);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);

        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(pseudonymId, null, "The victim withdrew the request."));
        ActWith(NonHolder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
        Assert.Equal(file.Title, (await Send(new GetAttachmentQuery(file.Id))).Title);

        ActWith(Holder);
        await PseudonymAsync(report.VictimInvolvement, "C.D.");
        ActWith(NonHolder);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
    }

    [Fact]
    public async Task A_file_cleared_after_the_last_pseudonym_is_shown_until_another_is_recorded()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);

        // Cleared at the moment the pseudonym was recorded (PR 4c's clearing, written directly until then): it counts (D13).
        await using (var db = CreateDb())
        {
            var recordedAt = await db.VictimPseudonyms.IgnoreQueryFilters().Where(p => p.Id == pseudonymId).Select(p => p.RecordedAtUtc).SingleAsync();
            await db.Attachments.IgnoreQueryFilters().Where(a => a.Id == file.Id).ExecuteUpdateAsync(set => set
                .SetProperty(a => a.ClearedOfProtectedNamesAtUtc, recordedAt)
                .SetProperty(a => a.ClearedOfProtectedNamesByUserId, UserA));
        }
        ActWith(NonHolder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
        await using (var content = await Send(new GetAttachmentContentQuery(file.Id)))
            Assert.Equal(file.SizeBytes, content.Length);

        // A pseudonym for another victim, recorded after the clearance, withholds it again: the clearance did not look for it.
        ActWith(Holder);
        var second = await CreateNameAsync("Secondvictim", "Bea", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, second,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await PseudonymAsync(involvement, "E.F.");
        ActWith(NonHolder);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
    }

    [Fact]
    public async Task Where_the_agencys_screens_show_true_names_no_file_is_withheld()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        await PseudonymAsync(report.VictimInvolvement);
        // Outside Texas the screens show true names until the agency turns pseudonyms on (1.27).
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        ActWith(NonHolder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);

        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, "On"));
        ActWith(NonHolder);
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
    }

    [Fact]
    public async Task A_holder_whose_grant_does_not_reach_the_incident_has_its_files_withheld()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        await PseudonymAsync(report.VictimInvolvement);

        // Another user, who holds records.pseudonym only on their own records: UserA wrote this one.
        ActAs(OtherUser, AgencyA);
        ActWith(Holder, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        AssertWithheld(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentContentQuery(file.Id)));

        // Across the agency, they see it.
        ActWith(Holder);
        AssertShown(await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId), file);
    }

    [Fact]
    public async Task A_user_without_the_permission_may_add_a_file_to_such_a_report_and_gets_back_only_what_a_list_shows()
    {
        var report = await ReportAsync();
        await PseudonymAsync(report.VictimInvolvement);

        ActWith(NonHolder);
        var stored = _store.Files.Count;
        var added = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Statement of Alma Pseudovictim");

        Assert.True(added.Withheld);
        Assert.Null(added.Title);
        Assert.Null(added.OriginalFileName);
        Assert.Equal(stored + 1, _store.Files.Count);
        ActWith(Holder);
        Assert.Equal("Statement of Alma Pseudovictim", (await Send(new GetAttachmentQuery(added.Id))).Title);
    }

    [Fact]
    public async Task A_holders_add_edit_list_view_content_and_download_each_name_the_pseudonym_on_their_row()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);
        var named = AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId);
        _audit.Clear();

        await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Back door");
        await Send(new UpdateAttachmentDetailsCommand(file.Id, Photo, "Front door, east side", null, null, file.Version));
        await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Incident, report.IncidentId));
        await Send(new GetAttachmentQuery(file.Id));
        await using (await Send(new GetAttachmentContentQuery(file.Id))) { }
        await using (await Send(new DownloadAttachmentCommand(file.Id))) { }

        foreach (var request in new[]
                 {
                     nameof(AddAttachmentCommand), nameof(UpdateAttachmentDetailsCommand), nameof(GetAttachmentsByOwnerQuery),
                     nameof(GetAttachmentQuery),
                     nameof(GetAttachmentContentQuery), nameof(DownloadAttachmentCommand),
                 })
        {
            var row = Assert.Single(_audit.Entries, e => e.RequestName == request);
            Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
            Assert.Contains(named, row.Subjects);
        }

        // A user who sees the file because no pseudonym is in force names none.
        var other = await ReportAsync();
        var plain = await AddAsync(AttachmentOwnerTypes.Incident, other.IncidentId);
        _audit.Clear();
        await Send(new GetAttachmentQuery(plain.Id));
        Assert.DoesNotContain(Assert.Single(_audit.Entries).Subjects, s => s.RecordType == AuditSubjects.VictimPseudonym);
    }
}
