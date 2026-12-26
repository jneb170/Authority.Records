using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentContent;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Persistence;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 4c, clearing (D13) and the protected name's files (D12 b). A holder of <c>records.pseudonym</c> whose grant
/// covers the report clears an incident's or a case's file that names and shows no protected victim, and from then on it is
/// shown to every reader until a pseudonym is recorded after the clearance or the clearance is withdrawn, with a reason, by a
/// holder covering the report. An arrest's file is never cleared (it can gain reports after the clearance), nor a name's: a
/// name that stands for a victim with a pseudonym in force has its files withheld, cleared or not.
/// </summary>
public sealed class AttachmentClearingTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";
    private static readonly DateTime Adult = new(1980, 6, 1);
    private static readonly Guid OtherUser = Guid.NewGuid();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();
    private static readonly IReadOnlyDictionary<string, PermissionScope> OwnOnly =
        new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();
    private readonly CapturingAuditWriter _audit = new();

    public AttachmentClearingTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddSingleton<IAuditWriter>(_audit);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimNameId, Guid VictimInvolvement);

    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-ACL"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return new Report(incidentId, recordNumber, victim, involvement);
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

    /// <summary>A clearing that has weighed every pseudonym recorded so far, of the file as it is now.</summary>
    private async Task ClearAsync(Guid attachmentId) =>
        await Send(new ClearAttachmentOfProtectedNamesCommand(attachmentId, DateTime.UtcNow, await VersionAsync(attachmentId)));

    private async Task<long> VersionAsync(Guid attachmentId)
    {
        await using var db = CreateDb();
        return await db.Attachments.IgnoreQueryFilters().Where(a => a.Id == attachmentId).Select(a => a.Version).SingleAsync();
    }

    private Task UnclearAsync(Guid attachmentId) =>
        Send(new UnclearAttachmentOfProtectedNamesCommand(attachmentId, "The second photo shows the victim's face."));

    private async Task<string> RefusedCodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    [Fact]
    public async Task A_cleared_incident_file_is_shown_to_every_reader_until_the_clearance_is_withdrawn()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);

        // The holder's list marks the file as one a clearance would show (what the screen offers the clearing by).
        var before = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        Assert.True(before.MayNameProtectedVictim);
        Assert.Null(before.ClearedAtUtc);

        _audit.Clear();
        await ClearAsync(file.Id);

        var cleared = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        Assert.False(cleared.MayNameProtectedVictim);
        Assert.NotNull(cleared.ClearedAtUtc);
        Assert.Equal(UserA, cleared.ClearedByUserId);
        // Named as the file's adder is, through the same user lookup.
        Assert.Equal(cleared.AddedByName, cleared.ClearedByName);
        // The holder looked at the file knowing the victim's name: the row says so (1.27).
        var row = Assert.Single(_audit.Entries, e => e.RequestName == nameof(ClearAttachmentOfProtectedNamesCommand));
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId), row.Subjects);

        ActWith(NonHolder);
        var shown = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        Assert.False(shown.Withheld);
        Assert.Equal(file.Title, shown.Title);
        await using (var content = await Send(new GetAttachmentContentQuery(file.Id)))
            Assert.Equal(file.SizeBytes, content.Length);
        // A reader without the permission neither clears nor withdraws.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => UnclearAsync(file.Id));

        ActWith(Holder);
        Assert.Equal("attachment.clear.cleared", await RefusedCodeAsync(() => ClearAsync(file.Id)));
        await UnclearAsync(file.Id);
        Assert.Equal("attachment.not-cleared", await RefusedCodeAsync(() => UnclearAsync(file.Id)));
        var withdrawn = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        Assert.Null(withdrawn.ClearedAtUtc);
        Assert.True(withdrawn.MayNameProtectedVictim);

        ActWith(NonHolder);
        Assert.True((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).Withheld);
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentQuery(file.Id)));

        // Both are changes in the file's agency's trail; the withdrawal carries its reason as a warning.
        await using var db = CreateDb();
        var changes = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.AggregateId == file.Id && r.Category == AuditCategories.Change).OrderBy(r => r.OccurredOnUtc).ToListAsync();
        Assert.Equal(["Added", "ClearedOfProtectedNames", "ClearanceWithdrawn"], changes.Select(r => r.ActionType));
        Assert.All(changes, r => Assert.Equal(AgencyA, r.AgencyId));
        Assert.Equal("Warning", changes[2].Severity);
        Assert.Contains("victim's face", changes[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clearing_weighs_the_pseudonyms_the_holder_saw_and_one_recorded_since_refuses_it()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var first = await PseudonymAsync(report.VictimInvolvement);
        var seen = (await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).PseudonymsRecordedUpToUtc;
        await using (var db = CreateDb())
            Assert.Equal(await db.VictimPseudonyms.Where(p => p.Id == first).Select(p => p.RecordedAtUtc).SingleAsync(), seen);

        // Another victim's pseudonym, recorded after the holder looked.
        var second = await CreateNameAsync("Secondvictim", "Bea", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, second,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await PseudonymAsync(involvement, "E.F.");

        Assert.Equal("attachment.clear.changed", await RefusedCodeAsync(() =>
            Send(new ClearAttachmentOfProtectedNamesCommand(file.Id, seen!.Value, file.Version))));
        var now = (await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).PseudonymsRecordedUpToUtc;
        Assert.True(now > seen);
        await Send(new ClearAttachmentOfProtectedNamesCommand(file.Id, now!.Value, file.Version));

        // Cleared, there is nothing to weigh, and a reader without the permission is never told the time.
        Assert.Null((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).PseudonymsRecordedUpToUtc);
    }

    [Fact]
    public async Task A_clearing_of_a_file_changed_since_the_holder_read_it_is_refused_and_clears_nothing()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        await PseudonymAsync(report.VictimInvolvement);
        var seen = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);

        // Retitled after the holder looked: the pseudonyms are the same, the file is not the one they confirm.
        await Send(new UpdateAttachmentDetailsCommand(file.Id, Photo, "Alma at the door", null, null, seen.Version));
        var stale = await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new ClearAttachmentOfProtectedNamesCommand(file.Id, seen.PseudonymsRecordedUpToUtc!.Value, seen.Version)));
        Assert.Equal(RecordVersionConflictException.ConflictCode, stale.Code);
        var now = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        Assert.True(now.MayNameProtectedVictim);
        Assert.Null(now.ClearedAtUtc);
        ActWith(NonHolder);
        Assert.True((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).Withheld);

        // Read again, it is cleared; without a version, nothing is.
        ActWith(Holder);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new ClearAttachmentOfProtectedNamesCommand(file.Id, now.PseudonymsRecordedUpToUtc!.Value, 0)));
        await Send(new ClearAttachmentOfProtectedNamesCommand(file.Id, now.PseudonymsRecordedUpToUtc!.Value, now.Version));
        Assert.NotNull((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).ClearedAtUtc);
    }

    [Fact]
    public async Task A_new_title_or_description_withdraws_the_clearance_and_a_new_type_does_not()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        await PseudonymAsync(report.VictimInvolvement);
        await ClearAsync(file.Id);

        // Anyone who may edit the file, the permission or not: the holder cleared it as it read then.
        ActWith(NonHolder);
        var cleared = await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        var retyped = await Send(new UpdateAttachmentDetailsCommand(file.Id, "DiagramOrSketch", cleared.Title!, null, null, cleared.Version));
        Assert.NotNull(retyped.ClearedAtUtc);
        await Send(new UpdateAttachmentDetailsCommand(file.Id, "DiagramOrSketch", "Alma at the door", null, null, retyped.Version));
        Assert.True((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).Withheld);

        await using var db = CreateDb();
        var withdrawn = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(r => r.AggregateId == file.Id && r.ActionType == "ClearanceWithdrawn");
        Assert.Contains(Attachment.ClearanceWithdrawnByEditReason, withdrawn.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cases_file_is_cleared_and_a_later_pseudonym_withholds_it_again()
    {
        var report = await ReportAsync();
        var caseId = await Send(new OpenCaseCommand(report.IncidentId));
        var file = await AddAsync(AttachmentOwnerTypes.Case, caseId, "Canvass notes");
        await PseudonymAsync(report.VictimInvolvement);

        await ClearAsync(file.Id);
        ActWith(NonHolder);
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Case, caseId)).Withheld);

        // A pseudonym for another victim, recorded after the clearance: the clearance did not look for that name.
        ActWith(Holder);
        var second = await CreateNameAsync("Secondvictim", "Bea", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, second,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await PseudonymAsync(involvement, "E.F.");
        Assert.True((await ListedAsync(AttachmentOwnerTypes.Case, caseId)).MayNameProtectedVictim);
        ActWith(NonHolder);
        Assert.True((await ListedAsync(AttachmentOwnerTypes.Case, caseId)).Withheld);

        // Cleared again, of both.
        ActWith(Holder);
        await ClearAsync(file.Id);
        ActWith(NonHolder);
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Case, caseId)).Withheld);
    }

    [Fact]
    public async Task Only_an_incidents_or_a_cases_file_under_a_pseudonym_and_not_removed_is_cleared()
    {
        var report = await ReportAsync();
        var plain = await ReportAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var arrestNumber = await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9),
            [report.RecordNumber], NextIncidentNumber("AR-")));
        var citationNumber = await Send(new CreateCitationCommand("Disorderly conduct", TestAgencyTime.Now.AddHours(-1), [report.RecordNumber]));
        Guid arrestId, citationId;
        await using (var db = CreateDb())
        {
            arrestId = await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == arrestNumber).Select(a => a.Id).SingleAsync();
            citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == citationNumber).Select(c => c.Id).SingleAsync();
        }
        var onArrest = await AddAsync(AttachmentOwnerTypes.Arrest, arrestId, "Booking photo");
        var onCitation = await AddAsync(AttachmentOwnerTypes.Citation, citationId, "Signed citation");
        var onName = await AddAsync(AttachmentOwnerTypes.Name, report.VictimNameId, "Injury photo");
        var onPlain = await AddAsync(AttachmentOwnerTypes.Incident, plain.IncidentId);
        var removed = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId, "Duplicate");
        await Send(new RemoveAttachmentCommand(removed.Id, "Added twice."));
        await PseudonymAsync(report.VictimInvolvement);

        foreach (var file in new[] { onArrest, onCitation, onName })
        {
            Assert.Equal(Attachment.ClearOwnerCode, await RefusedCodeAsync(() => ClearAsync(file.Id)));
            Assert.Equal(Attachment.ClearOwnerCode, await RefusedCodeAsync(() => UnclearAsync(file.Id)));
        }
        Assert.Equal("attachment.clear.nothing", await RefusedCodeAsync(() => ClearAsync(onPlain.Id)));
        Assert.Equal("attachment.removed", await RefusedCodeAsync(() => ClearAsync(removed.Id)));

        // Nothing was stamped.
        await using var check = CreateDb();
        Assert.Empty(await check.Attachments.IgnoreQueryFilters().Where(a => a.ClearedOfProtectedNamesAtUtc != null).ToListAsync());
    }

    [Fact]
    public async Task Clearing_needs_the_permission_at_a_scope_covering_the_report_and_so_does_withdrawing()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        await PseudonymAsync(report.VictimInvolvement);

        ActWith(NonHolder);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ClearAsync(file.Id));

        // Another user holding records.pseudonym on their own reports only: UserA wrote this one, so the file is withheld from
        // them, and the pipeline refuses the clearing before the file is read (its target is the file's report).
        ActAs(OtherUser, AgencyA);
        ActWith(Holder, OwnOnly);
        Assert.True((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).Withheld);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ClearAsync(file.Id));

        // Once cleared, every reader sees the file, but withdrawing still needs a grant covering the report.
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        await ClearAsync(file.Id);
        ActAs(OtherUser, AgencyA);
        ActWith(Holder, OwnOnly);
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).Withheld);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => UnclearAsync(file.Id));
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        Assert.NotNull((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).ClearedAtUtc);
    }

    [Fact]
    public async Task A_report_waiting_for_review_lets_its_files_be_cleared_though_nothing_else_about_them_changes()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, report.IncidentId);
        await PseudonymAsync(report.VictimInvolvement);
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == report.IncidentId)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.ReviewStatus, ReviewStatuses.Pending));

        Assert.Equal("incident.review.pending", await RefusedCodeAsync(() =>
            Send(new UpdateAttachmentDetailsCommand(file.Id, Photo, "Front door, pry marks", null, null, file.Version))));

        // Who may see the file changes, not the report (D13).
        await ClearAsync(file.Id);
        await UnclearAsync(file.Id);
        await ClearAsync(file.Id);
        Assert.NotNull((await ListedAsync(AttachmentOwnerTypes.Incident, report.IncidentId)).ClearedAtUtc);
    }

    [Fact]
    public async Task A_protected_victims_name_has_its_files_withheld_from_a_reader_whose_grant_does_not_cover_the_report()
    {
        var report = await ReportAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Name, report.VictimNameId, "Injury photo");
        var bystander = await CreateNameAsync("Bystander", "Carl", Adult);
        var other = await AddAsync(AttachmentOwnerTypes.Name, bystander, "Statement card");

        ActWith(NonHolder);
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Name, report.VictimNameId)).Withheld);

        ActWith(Holder);
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);

        // Left out, not listed as withheld, and no warning: either would mark the person as a protected victim (D12 b).
        ActWith(NonHolder);
        var list = await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, report.VictimNameId));
        Assert.Empty(list.Items);
        Assert.False(list.NewFilesWithheld);
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentQuery(file.Id)));
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentContentQuery(file.Id)));
        // Another name's files are untouched.
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Name, bystander)).Withheld);
        Assert.Equal(other.Title, (await Send(new GetAttachmentQuery(other.Id))).Title);

        // A holder whose grant does not reach the report: withheld too.
        ActAs(OtherUser, AgencyA);
        ActWith(Holder, OwnOnly);
        Assert.Empty((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, report.VictimNameId))).Items);

        // A holder covering it sees the file, marked, and the view names the pseudonym on its row.
        ActAs(UserA, AgencyA);
        ActWith(Holder);
        var shown = await ListedAsync(AttachmentOwnerTypes.Name, report.VictimNameId);
        Assert.False(shown.Withheld);
        Assert.True(shown.MayNameProtectedVictim);
        _audit.Clear();
        Assert.Equal(file.Title, (await Send(new GetAttachmentQuery(file.Id))).Title);
        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId),
            Assert.Single(_audit.Entries, e => e.RequestName == nameof(GetAttachmentQuery)).Subjects);
    }

    [Fact]
    public async Task A_victims_name_merged_into_another_record_protects_the_survivors_files()
    {
        // The pseudonym is on the victim's first record; a later record of the same person survives the merge (1.14 D12).
        var report = await ReportAsync();
        await PseudonymAsync(report.VictimInvolvement);
        var survivor = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var file = await AddAsync(AttachmentOwnerTypes.Name, survivor, "Injury photo");
        ActWith(NonHolder);
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Name, survivor)).Withheld);

        ActWith(Holder);
        await Send(new MergeNamesCommand(survivor, report.VictimNameId, [], "Same person: date of birth and address"));
        var shown = await ListedAsync(AttachmentOwnerTypes.Name, survivor);
        Assert.False(shown.Withheld);
        Assert.True(shown.MayNameProtectedVictim);

        ActWith(NonHolder);
        Assert.Empty((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, survivor))).Items);
        await Assert.ThrowsAsync<AttachmentWithheldException>(() => Send(new GetAttachmentQuery(file.Id)));
    }

    [Fact]
    public async Task The_reference_a_file_had_on_a_protected_victims_name_is_told_only_to_an_agency_wide_holder()
    {
        // The victim's name has two files. Another record is merged into it by mistake, and the merge undone: its file comes
        // back having been "NAME-A3" there, which says two files are on a name whose list shows none.
        var report = await ReportAsync();
        await AddAsync(AttachmentOwnerTypes.Name, report.VictimNameId, "Injury photo");
        await AddAsync(AttachmentOwnerTypes.Name, report.VictimNameId, "Second injury photo");
        await PseudonymAsync(report.VictimInvolvement);
        var other = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var file = await AddAsync(AttachmentOwnerTypes.Name, other, "Statement card");
        var merged = await Send(new MergeNamesCommand(report.VictimNameId, other, [], "Same person"));
        await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        async Task AssertToldAsync(string? previousReference)
        {
            var listed = await ListedAsync(AttachmentOwnerTypes.Name, other);
            Assert.Equal((file.Id, "NAME-A1", previousReference), (listed.Id, listed.Reference, listed.PreviousReference));
            Assert.False(listed.Withheld);
            Assert.Equal(previousReference, (await Send(new GetAttachmentQuery(file.Id))).PreviousReference);
            Assert.Equal(previousReference, (await Send(new UpdateAttachmentDetailsCommand(
                file.Id, Photo, listed.Title + ".", null, null, listed.Version))).PreviousReference);
        }

        await AssertToldAsync("NAME-A3");

        ActWith(NonHolder);
        Assert.Empty((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, report.VictimNameId))).Items);
        await AssertToldAsync(null);

        // A holder whose grant does not reach the victim's report has her files left out too, so is told no more.
        ActAs(OtherUser, AgencyA);
        ActWith(Holder, OwnOnly);
        Assert.Empty((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, report.VictimNameId))).Items);
        await AssertToldAsync(null);
    }

    [Fact]
    public async Task The_merge_preview_counts_a_protected_victims_name_files_and_is_refused_to_a_reviewer_who_may_not_see_them()
    {
        var report = await ReportAsync();
        await AddAsync(AttachmentOwnerTypes.Name, report.VictimNameId, "Injury photo");
        await PseudonymAsync(report.VictimInvolvement);
        var other = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        long victimNumber, otherNumber;
        await using (var db = CreateDb())
        {
            victimNumber = await db.Names.Where(n => n.Id == report.VictimNameId).Select(n => n.RecordNumber).SingleAsync();
            otherNumber = await db.Names.Where(n => n.Id == other).Select(n => n.RecordNumber).SingleAsync();
        }

        async Task<int> CountedAsync()
        {
            var preview = (await Send(new GetNameMergePreviewQuery(victimNumber, otherNumber)))!;
            return new[] { preview.First, preview.Second }.Single(s => s.NameId == report.VictimNameId).Attachments;
        }

        Assert.Equal(1, await CountedAsync());
        // No count at all, which would tell the victim's name from another (PseudonymMergeTests).
        ActWith(NonHolder);
        Assert.Equal("name.merge.pseudonym", (await Assert.ThrowsAsync<DomainException>(CountedAsync)).Code);
    }

    [Fact]
    public async Task Two_names_of_one_merge_chain_asked_together_each_carry_the_earlier_ones_pseudonyms()
    {
        var report = await ReportAsync();
        var pseudonymId = await PseudonymAsync(report.VictimInvolvement);
        var survivor = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        await Send(new MergeNamesCommand(survivor, report.VictimNameId, [], "Same person"));

        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var protecting = await ScreenPseudonyms.PseudonymsProtectingAsync(db, [report.VictimNameId, survivor], CancellationToken.None);

        Assert.Equal([(pseudonymId, report.IncidentId)], protecting[report.VictimNameId]);
        Assert.Equal([(pseudonymId, report.IncidentId)], protecting[survivor]);
    }

    [Fact]
    public async Task Where_the_agencys_screens_show_true_names_a_victims_name_files_are_shown()
    {
        var report = await ReportAsync();
        await AddAsync(AttachmentOwnerTypes.Name, report.VictimNameId, "Injury photo");
        await PseudonymAsync(report.VictimInvolvement);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        ActWith(NonHolder);
        Assert.False((await ListedAsync(AttachmentOwnerTypes.Name, report.VictimNameId)).Withheld);

        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, "On"));
        ActWith(NonHolder);
        Assert.Empty((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Name, report.VictimNameId))).Items);
    }
}
