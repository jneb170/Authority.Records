using System.Security.Cryptography;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 4a end to end through the real pipeline on SQLite: a file added to a record is stored under its key and
/// listed in sequence order, its label changes with the version read, it is removed with a reason and restored; a record's
/// rules decide when its files may change (a finished incident's go on its case, an arrest past draft needs its lock); the
/// agency's kinds, size and count are kept; a failed save leaves no file; a race for the record's next sequence is tried once
/// more, then refused.
/// </summary>
public sealed class AttachmentFlowTests : MasterIndexHarness, IAsyncLifetime
{
    /// <summary>One of the <c>AttachmentType</c> list's defaults, taken while the agency has no items of its own (A11).</summary>
    private const string Photo = "ScenePhotograph";

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();

    /// <summary>When set, the acting user is a demo account (A4), with the demo's file space at 1 MB.</summary>
    private bool _demo;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        var user = services.Last(d => d.ServiceType == typeof(ICurrentUserContext));
        services.AddScoped<ICurrentUserContext>(sp =>
        {
            var inner = (ICurrentUserContext)user.ImplementationFactory!(sp);
            return _demo ? new DemoAccount(inner) : inner;
        });
        services.Configure<DemoRateLimitOptions>(o => o.MaxAttachmentTotalMegabytes = 1);
    }

    private sealed class DemoAccount(ICurrentUserContext inner) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => inner.IsInRole(roleName);
        public bool HasPermission(string permission) => inner.HasPermission(permission);
        public PermissionScope? ScopeOf(string permission) => inner.ScopeOf(permission);
        public bool IsDemoUser => true;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    // ---- The lifecycle ----

    [Fact]
    public async Task A_file_added_to_an_open_incident_is_stored_listed_and_shown()
    {
        var incidentId = await CreateIncidentAsync();
        var bytes = TestUploads.Jpeg();
        var taken = new DateTime(2026, 12, 1, 14, 30, 0, DateTimeKind.Utc);

        var added = await AddAsync(incidentId, title: "Front door", bytes: bytes, description: "From the street.", takenAtUtc: taken);

        Assert.Equal((AttachmentOwnerTypes.Incident, incidentId, 1, "INC-A1"), (added.OwnerType, added.OwnerId, added.Sequence, added.Reference));
        Assert.Equal(("Front door", "From the street.", taken), (added.Title, added.Description, added.TakenAtUtc));
        Assert.Equal((RecordFileKinds.Image, "image/jpeg", (long)bytes.Length), (added.FileKind, added.ContentType, added.SizeBytes));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), added.Sha256);
        Assert.Equal(("photo.jpg", UserA, false), (added.OriginalFileName, added.AddedByUserId, added.IsRemoved));
        Assert.Equal(AttachmentScanStatuses.NotScanned, added.ScanStatus);

        // The file is stored under the row's key, byte for byte.
        await using (var db = CreateDb())
        {
            var key = await db.Attachments.Where(a => a.Id == added.Id).Select(a => a.StorageKey).SingleAsync();
            Assert.Equal(bytes, Assert.Single(_store.Files, f => f.Key == key).Value);
        }

        var listed = Assert.Single((await Send(new GetAttachmentsByOwnerQuery(AttachmentOwnerTypes.Incident, incidentId))).Items);
        Assert.Equal(added, listed);
        Assert.Equal(added, await Send(new GetAttachmentQuery(added.Id)));
    }

    [Fact]
    public async Task A_reference_is_never_reused_and_a_removed_file_is_listed_only_when_asked_for()
    {
        var incidentId = await CreateIncidentAsync();
        var first = await AddAsync(incidentId, "Front door");
        var second = await AddAsync(incidentId, "Back door");

        await Send(new RemoveAttachmentCommand(second.Id, "Wrong report: belongs on the burglary."));
        var third = await AddAsync(incidentId, "Side gate");

        Assert.Equal(["INC-A1", "INC-A2", "INC-A3"], new[] { first, second, third }.Select(a => a.Reference));
        Assert.Equal(["INC-A1", "INC-A3"], (await ListAsync(incidentId)).Select(a => a.Reference));

        var withRemoved = await ListAsync(incidentId, includeRemoved: true);
        Assert.Equal(["INC-A1", "INC-A2", "INC-A3"], withRemoved.Select(a => a.Reference));
        var removed = withRemoved[1];
        Assert.True(removed.IsRemoved);
        Assert.Equal(("Wrong report: belongs on the burglary.", UserA), (removed.RemovedReason, removed.RemovedByUserId));
        Assert.NotNull(removed.RemovedAtUtc);

        await Send(new RestoreAttachmentCommand(second.Id));
        Assert.Equal(["INC-A1", "INC-A2", "INC-A3"], (await ListAsync(incidentId)).Select(a => a.Reference));
        var restored = await Send(new GetAttachmentQuery(second.Id));
        Assert.False(restored.IsRemoved);
        Assert.Null(restored.RemovedReason);
    }

    [Fact]
    public async Task A_label_changes_from_the_version_read_and_a_stale_version_is_refused()
    {
        var incidentId = await CreateIncidentAsync();
        var added = await AddAsync(incidentId, "Front door");

        var changed = await Send(new UpdateAttachmentDetailsCommand(
            added.Id, "ScenePhotograph", "Front door, pry marks", "Close-up of the strike plate.", null, added.Version));

        Assert.Equal(("ScenePhotograph", "Front door, pry marks", "Close-up of the strike plate."), (changed.TypeCode, changed.Title, changed.Description));
        Assert.True(changed.Version > added.Version);
        // The file never changes.
        Assert.Equal((added.Sha256, added.SizeBytes, added.OriginalFileName), (changed.Sha256, changed.SizeBytes, changed.OriginalFileName));

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateAttachmentDetailsCommand(
            added.Id, Photo, "Stale", null, null, added.Version)));
        Assert.Equal("Front door, pry marks", (await Send(new GetAttachmentQuery(added.Id))).Title);
    }

    [Fact]
    public async Task A_removed_file_cannot_be_relabelled_until_it_is_restored()
    {
        var incidentId = await CreateIncidentAsync();
        var added = await AddAsync(incidentId, "Front door");
        await Send(new RemoveAttachmentCommand(added.Id, "Added in error."));
        var removed = await Send(new GetAttachmentQuery(added.Id));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateAttachmentDetailsCommand(
            added.Id, Photo, "New title", null, null, removed.Version)));
        Assert.Equal("attachment.removed", refused.Code);
        Assert.Equal("attachment.removed", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RemoveAttachmentCommand(added.Id, "Twice over.")))).Code);
    }

    // ---- The record's rules (D6, D8, A9) ----

    [Fact]
    public async Task A_closed_incident_takes_no_change_to_its_files_and_later_material_goes_on_its_case()
    {
        // The report's required fields are #123's, tested elsewhere.
        await SetAsync(ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None);
        var incidentId = await CreateIncidentAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var onReport = await AddAsync(incidentId, "Front door");
        await Send(new CloseIncidentCommand(incidentId, Force: true));

        Assert.Equal("incident.attachment.closed", (await Assert.ThrowsAsync<DomainException>(() => AddAsync(incidentId, "Later photo"))).Code);
        Assert.Equal("incident.attachment.closed", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RemoveAttachmentCommand(onReport.Id, "Added in error.")))).Code);
        Assert.Equal("incident.attachment.closed", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateAttachmentDetailsCommand(onReport.Id, Photo, "New title", null, null, onReport.Version)))).Code);

        var onCase = await AddAsync(caseId, "Later photo", ownerType: AttachmentOwnerTypes.Case);
        Assert.Equal("CASE-A1", onCase.Reference);
        Assert.Single(await ListAsync(caseId, ownerType: AttachmentOwnerTypes.Case));
    }

    [Fact]
    public async Task An_arrest_past_its_draft_takes_a_file_only_under_its_lock()
    {
        var nameId = await CreateNameAsync("DOE", "JOHN");
        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, nameId, DateTime.UtcNow.AddHours(-3), NextIncidentNumber("AR-"));
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }
        // Free on a draft no one holds.
        var removed = await AddAsync(arrestId, "Booking photo", ownerType: AttachmentOwnerTypes.Arrest);
        Assert.Equal("ARR-A1", removed.Reference);
        await Send(new RemoveAttachmentCommand(removed.Id, "Wrong arrest."));

        await using (var db = CreateDb())
        {
            (await db.Arrests.SingleAsync(a => a.Id == arrestId)).Open(
                new UserModificationContext(UserA), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
            await db.SaveChangesAsync();
        }
        Assert.Equal("record.lock.required", (await Assert.ThrowsAsync<DomainException>(() =>
            AddAsync(arrestId, "Property sheet", ownerType: AttachmentOwnerTypes.Arrest))).Code);
        Assert.Equal("record.lock.required", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RestoreAttachmentCommand(removed.Id)))).Code);

        await Send(new AcquireArrestLockCommand(arrestId));
        Assert.Equal("ARR-A2", (await AddAsync(arrestId, "Property sheet", ownerType: AttachmentOwnerTypes.Arrest)).Reference);
        await Send(new RestoreAttachmentCommand(removed.Id));
        Assert.False((await Send(new GetAttachmentQuery(removed.Id))).IsRemoved);
    }

    [Theory]
    [InlineData(AttachmentOwnerTypes.Arrest, RecordStatus.Closed, "arrest.attachment.closed")]
    [InlineData(AttachmentOwnerTypes.Arrest, RecordStatus.Archived, "arrest.attachment.archived")]
    [InlineData(AttachmentOwnerTypes.Arrest, RecordStatus.Voided, "arrest.attachment.voided")]
    [InlineData(AttachmentOwnerTypes.Arrest, null, "arrest.attachment.deleted")]
    [InlineData(AttachmentOwnerTypes.Citation, RecordStatus.Closed, "citation.attachment.closed")]
    [InlineData(AttachmentOwnerTypes.Citation, RecordStatus.Archived, "citation.attachment.archived")]
    [InlineData(AttachmentOwnerTypes.Citation, RecordStatus.Voided, "citation.attachment.voided")]
    [InlineData(AttachmentOwnerTypes.Citation, null, "citation.attachment.deleted")]
    public async Task A_finished_or_deleted_arrest_or_citation_takes_no_change_to_its_files(string ownerType, RecordStatus? status, string code)
    {
        var ownerId = await CreateDraftAsync(ownerType);
        // Free on a draft no one holds.
        var added = await AddAsync(ownerId, "Booking photo", ownerType: ownerType);
        Assert.Equal($"{AttachmentOwnerTypes.PrefixOf(ownerType)}-A1", added.Reference);
        var removed = await AddAsync(ownerId, "Wrong photo", ownerType: ownerType);
        await Send(new RemoveAttachmentCommand(removed.Id, "Added in error."));

        await using (var db = CreateDb())
        {
            // Straight to the table: how a report reaches each state is its own flow's, tested there.
            if (ownerType == AttachmentOwnerTypes.Arrest)
                await db.Arrests.Where(a => a.Id == ownerId).ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, a => status ?? a.Status).SetProperty(a => a.IsDeleted, status == null));
            else
                await db.Citations.Where(c => c.Id == ownerId).ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Status, c => status ?? c.Status).SetProperty(c => c.IsDeleted, status == null));
        }

        // The admin here may see a deleted report, so the refusal is the record's state, not "not found".
        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => AddAsync(ownerId, "Later photo", ownerType: ownerType))).Code);
        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateAttachmentDetailsCommand(added.Id, Photo, "New title", null, null, added.Version)))).Code);
        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveAttachmentCommand(added.Id, "Added in error.")))).Code);
        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Send(new RestoreAttachmentCommand(removed.Id)))).Code);
        Assert.Equal(2, _store.Files.Count);
    }

    [Fact]
    public async Task A_cases_files_change_for_its_investigator_or_a_supervisor_and_once_closed_for_a_supervisor_only()
    {
        var incidentId = await CreateIncidentAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await using (var db = CreateDb())
        {
            (await db.Cases.SingleAsync(c => c.Id == caseId)).Assign(UserB, unitId: null, reason: null, UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        var removed = await AddAsync(caseId, "Wrong case", ownerType: AttachmentOwnerTypes.Case);
        await Send(new RemoveAttachmentCommand(removed.Id, "Added in error."));
        var reader = new HashSet<string>
        {
            Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.RecordsDelete, Permissions.IncidentRead, Permissions.CaseRead,
        };
        var worker = new HashSet<string>(reader) { Permissions.CaseWork };
        var supervisor = new HashSet<string>(reader) { Permissions.CaseSupervise };
        Task<AttachmentDto> AddToCase(string title) => AddAsync(caseId, title, ownerType: AttachmentOwnerTypes.Case);

        // Working cases is not enough: only the case's own investigator works it.
        ActWith(worker);
        Assert.Contains("investigator or a supervisor", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AddToCase("Lead sheet"))).Message);
        Assert.Contains("investigator or a supervisor", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RestoreAttachmentCommand(removed.Id)))).Message);

        // Its investigator, holding case.work at a scope that reaches the case they are assigned to.
        ActAs(UserB, AgencyA);
        ActWith(worker, new Dictionary<string, PermissionScope> { [Permissions.CaseWork] = PermissionScope.Assigned });
        var byInvestigator = await AddToCase("Lead sheet");
        Assert.Equal("CASE-A2", byInvestigator.Reference);
        // The same investigator whose case.work reaches only the records they wrote does not reach this case.
        ActWith(worker, new Dictionary<string, PermissionScope> { [Permissions.CaseWork] = PermissionScope.Own });
        Assert.Contains("investigator or a supervisor", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new UpdateAttachmentDetailsCommand(byInvestigator.Id, Photo, "Lead sheet, page 2", null, null, byInvestigator.Version)))).Message);

        // A supervisor of a case their case.supervise does not reach (they wrote nothing on it) is no supervisor of it.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(supervisor, new Dictionary<string, PermissionScope> { [Permissions.CaseSupervise] = PermissionScope.Own });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AddToCase("Supervisor's note"));

        // Closed: its investigator no longer, a supervisor still.
        await using (var db = CreateDb())
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed));
        ActAs(UserB, AgencyA);
        ActWith(worker);
        Assert.Contains("closed", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AddToCase("Late lead"))).Message);
        Assert.Contains("closed", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RestoreAttachmentCommand(removed.Id)))).Message);
        ActAs(UserA, AgencyA);
        ActWith(supervisor);
        Assert.Equal("CASE-A3", (await AddToCase("Supervisor's note")).Reference);
        await Send(new RestoreAttachmentCommand(removed.Id));
        Assert.False((await Send(new GetAttachmentQuery(removed.Id))).IsRemoved);
    }

    [Fact]
    public async Task Without_the_owner_types_write_permission_no_file_changes()
    {
        var incidentId = await CreateIncidentAsync();
        var added = await AddAsync(incidentId, "Front door");
        var removed = await AddAsync(incidentId, "Wrong photo");
        await Send(new RemoveAttachmentCommand(removed.Id, "Added in error."));

        ActWith(new HashSet<string> { Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.RecordsDelete, Permissions.IncidentRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AddAsync(incidentId, "Back door"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new UpdateAttachmentDetailsCommand(added.Id, Photo, "New title", null, null, added.Version)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RemoveAttachmentCommand(added.Id, "Added in error.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RestoreAttachmentCommand(removed.Id)));
        // Reading needs no more than the record's read permission.
        Assert.Single(await ListAsync(incidentId));
    }

    [Fact]
    public async Task An_unknown_owner_type_takes_no_file_and_lists_none()
    {
        var nameId = await CreateNameAsync("DOE", "JANE");

        var refused = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(nameId, "Photo", ownerType: "Warrant"));
        Assert.Contains(refused.Errors, e => e.ErrorMessage == AttachmentOwnerRules.UnsupportedOwnerMessage);
        Assert.Empty(_store.Files);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new GetAttachmentsByOwnerQuery("Warrant", nameId)));
    }

    // ---- The agency's limits ----

    [Fact]
    public async Task A_kind_the_agency_does_not_take_is_refused_and_nothing_is_stored()
    {
        await SetAsync(ConfigurationKeys.AttachmentFileKinds, RecordFileKinds.Image);
        var incidentId = await CreateIncidentAsync();

        var refused = await Assert.ThrowsAsync<ValidationException>(() =>
            AddAsync(incidentId, "Consent form", bytes: TestUploads.Pdf(), fileName: "consent.pdf"));

        Assert.Contains(refused.Errors, e => e.ErrorMessage.Contains("does not take"));
        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task A_file_over_the_agencys_size_is_too_large()
    {
        await SetAsync(ConfigurationKeys.AttachmentMaxFileMegabytes, "1");
        var incidentId = await CreateIncidentAsync();

        var refused = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incidentId, "Big photo", bytes: TestUploads.Jpeg(1024 * 1024 + 1)));

        Assert.Contains(refused.Errors, e => e.ErrorCode == AddAttachmentValidator.TooLargeCode);
        Assert.Empty(_store.Files);
        Assert.Equal(1, (await AddAsync(incidentId, "Just fits", bytes: TestUploads.Jpeg(1024 * 1024))).Sequence);
    }

    [Fact]
    public async Task A_demo_accounts_upload_past_the_demos_file_space_is_refused_and_stores_nothing()
    {
        var incidentId = await CreateIncidentAsync();
        // Not a demo account: no demo limit.
        await AddAsync(incidentId, "Front door", bytes: TestUploads.Jpeg(900 * 1024));

        _demo = true;
        var refused = await Assert.ThrowsAsync<DemoLimitExceededException>(() =>
            AddAsync(incidentId, "Back door", bytes: TestUploads.Jpeg(200 * 1024)));
        Assert.Equal(AttachmentDemoSpace.FullMessage, refused.Message);
        Assert.Single(_store.Files);
        // What room is left is taken.
        Assert.Equal(2, (await AddAsync(incidentId, "Side gate", bytes: TestUploads.Jpeg(100 * 1024))).Sequence);
    }

    [Fact]
    public async Task A_record_holds_no_more_files_than_the_agency_allows_and_a_restore_counts()
    {
        await SetAsync(ConfigurationKeys.AttachmentMaxPerRecord, ConfigurationKeys.MinAttachmentMaxPerRecord.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var incidentId = await CreateIncidentAsync();
        var first = await AddAsync(incidentId, "Front door");
        for (var i = 1; i < ConfigurationKeys.MinAttachmentMaxPerRecord; i++)
            await AddAsync(incidentId, $"Photo {i}");

        Assert.Equal(AttachmentRefusalCodes.LimitReached, (await Assert.ThrowsAsync<DomainException>(() => AddAsync(incidentId, "Back door"))).Code);

        await Send(new RemoveAttachmentCommand(first.Id, "Added in error."));
        await AddAsync(incidentId, "Back door");
        Assert.Equal(AttachmentRefusalCodes.LimitReached, (await Assert.ThrowsAsync<DomainException>(() => Send(new RestoreAttachmentCommand(first.Id)))).Code);
    }

    [Fact]
    public async Task A_type_must_come_from_the_list_and_is_required_unless_the_agency_says_otherwise()
    {
        var incidentId = await CreateIncidentAsync();

        var unknown = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incidentId, "Front door", typeCode: "NoSuchType"));
        Assert.Contains(unknown.Errors, e => e.PropertyName == nameof(AddAttachmentCommand.TypeCode));
        var untyped = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(incidentId, "Front door", typeCode: null));
        Assert.Contains(untyped.Errors, e => e.PropertyName == nameof(AddAttachmentCommand.TypeCode));

        await SetAsync(ConfigurationKeys.AttachmentTypeRequired, AttachmentSettingValues.Off);
        Assert.Null((await AddAsync(incidentId, "Front door", typeCode: null)).TypeCode);
    }

    [Fact]
    public async Task An_edit_may_keep_a_retired_type_only_on_a_file_the_user_may_see()
    {
        var incidentId = await CreateIncidentAsync();
        var added = await AddAsync(incidentId, "Front door");
        // The agency's own list, on which the file's type is retired and another is active.
        await using (var db = CreateDb())
        {
            db.PicklistItems.AddRange(
                Inactive(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.AttachmentType, Photo, "Scene photograph", 1)),
                new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.AttachmentType, "Diagram", "Diagram", 2),
                Inactive(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.AttachmentType, "Sketch", "Sketch", 3)));
            await db.SaveChangesAsync();
        }

        // Its own type is kept; another retired one is refused.
        var kept = await Send(new UpdateAttachmentDetailsCommand(added.Id, Photo, "Front door, pry marks", null, null, added.Version));
        Assert.Equal(Photo, kept.TypeCode);
        Assert.Contains((await Assert.ThrowsAsync<ValidationException>(() =>
                Send(new UpdateAttachmentDetailsCommand(added.Id, "Sketch", "Front door", null, null, kept.Version)))).Errors,
            e => e.ErrorMessage == "Choose a type from the list.");

        // A user who may not see the report is answered about the type as for any file, so the answer says nothing of this one.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.IncidentRead, Permissions.IncidentWrite },
            new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.Contains((await Assert.ThrowsAsync<ValidationException>(() =>
                Send(new UpdateAttachmentDetailsCommand(added.Id, Photo, "Front door", null, null, kept.Version)))).Errors,
            e => e.ErrorMessage == "Choose a type from the list.");

        static PicklistItem Inactive(PicklistItem item)
        {
            item.Deactivate();
            return item;
        }
    }

    // ---- Saving ----

    [Fact]
    public async Task A_save_that_fails_deletes_the_stored_file()
    {
        var incidentId = await CreateIncidentAsync();
        // Another row takes the new attachment's id before its save: not a race for the sequence, so nothing is tried again.
        _store.BeforePut = async key => await InsertFileAsync(incidentId, sequence: 99, id: Guid.ParseExact(key[^32..], "N"));

        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(incidentId, "Front door"));

        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task A_race_for_the_next_sequence_is_tried_once_more_with_the_file_moved()
    {
        var incidentId = await CreateIncidentAsync();
        _store.BeforePut = async _ =>
        {
            _store.BeforePut = null;
            await InsertFileAsync(incidentId, sequence: 1);
        };

        var added = await AddAsync(incidentId, "Front door");

        Assert.Equal("INC-A2", added.Reference);
        await using var db = CreateDb();
        var key = await db.Attachments.Where(a => a.Id == added.Id).Select(a => a.StorageKey).SingleAsync();
        Assert.Equal(key, Assert.Single(_store.Files).Key);
    }

    [Fact]
    public async Task A_second_lost_race_is_refused_and_leaves_no_file()
    {
        var incidentId = await CreateIncidentAsync();
        _store.BeforePut = async _ => await InsertFileAsync(incidentId, sequence: 1);
        _store.BeforeMove = async _ => await InsertFileAsync(incidentId, sequence: 2);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => AddAsync(incidentId, "Front door"));

        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task A_race_won_by_the_records_last_free_place_is_counted_again_and_leaves_no_file()
    {
        await SetAsync(ConfigurationKeys.AttachmentMaxPerRecord, ConfigurationKeys.MinAttachmentMaxPerRecord.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var incidentId = await CreateIncidentAsync();
        for (var i = 1; i < ConfigurationKeys.MinAttachmentMaxPerRecord; i++)
            await AddAsync(incidentId, $"Photo {i}");
        var stored = _store.Files.Keys.ToHashSet();
        // The other upload takes the record's last place, and the sequence this one read, before this one saves.
        _store.BeforePut = async _ =>
        {
            _store.BeforePut = null;
            await InsertFileAsync(incidentId, sequence: ConfigurationKeys.MinAttachmentMaxPerRecord);
        };

        Assert.Equal(AttachmentRefusalCodes.LimitReached, (await Assert.ThrowsAsync<DomainException>(() => AddAsync(incidentId, "Back door"))).Code);

        Assert.Equal(stored, _store.Files.Keys.ToHashSet());
        await using var db = CreateDb();
        Assert.Equal(ConfigurationKeys.MinAttachmentMaxPerRecord, await db.Attachments.CountAsync(a => a.OwnerId == incidentId));
    }

    // ---- Audit (D21, D22) ----

    [Fact]
    public async Task Each_request_writes_its_rows_and_no_byte_reaches_any_and_a_file_name_only_the_values()
    {
        var incidentId = await CreateIncidentAsync();
        var added = await AddAsync(incidentId, "Front door", fileName: "Doe_Jane_statement.jpg");
        var changed = await Send(new UpdateAttachmentDetailsCommand(added.Id, Photo, "Front door, pry marks", null, null, added.Version));
        await ListAsync(incidentId);
        await Send(new GetAttachmentQuery(added.Id));
        await Send(new RemoveAttachmentCommand(added.Id, "Added in error."));
        await Send(new RestoreAttachmentCommand(added.Id));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        // The changes are their events' rows, each naming the file by its reference on the record.
        var changes = rows.Where(r => r.RecordType == "Attachment" && r.Category == AuditCategories.Change).OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(["Added", "DetailsChanged", "Removed", "Restored"], changes.Select(r => r.ActionType));
        Assert.All(changes, r => Assert.Equal(added.Id, r.AggregateId));
        Assert.Equal("Attachment INC-A1 added (Image).", changes[0].Message);

        // The list names the record and each file it showed; the details view names the file.
        var list = Assert.Single(rows, r => r.RequestName == nameof(GetAttachmentsByOwnerQuery));
        Assert.Equal((nameof(AuditKind.List), AuditOutcomes.Succeeded), (list.Category, list.Outcome));
        var listed = await db.Set<AuditEntrySubjectReadModel>().Where(x => x.AuditEntryId == list.Id).ToListAsync();
        Assert.Contains(listed, x => x.RecordType == "Incident" && x.RecordId == incidentId);
        Assert.Contains(listed, x => x.RecordType == "Attachment" && x.RecordId == added.Id);
        var view = Assert.Single(rows, r => r.RequestName == nameof(GetAttachmentQuery));
        Assert.Equal(("Attachment", added.Id), (view.RecordType, view.AggregateId));

        // The file's name is where a protected name is most likely typed, and a byte of the file is no audit's business.
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain("Doe_Jane", r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Doe_Jane", AuditLogValues.WithoutValues(r.Payload), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("JFIF", r.Payload, StringComparison.Ordinal);
        });
        // The name is among the values of its adding and its removal, which take opening the record and seeing any protected name.
        Assert.All([changes[0], changes[2]], r => Assert.Contains("Doe_Jane", r.Payload, StringComparison.Ordinal));
        Assert.NotEqual(added.Version, changed.Version);
    }

    [Fact]
    public async Task A_title_with_an_ssn_shaped_run_is_tokenized_in_its_change_row()
    {
        var incidentId = await CreateIncidentAsync();

        var added = await AddAsync(incidentId, "Card of 123-45-6789");

        await using var db = CreateDb();
        var row = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.AggregateId == added.Id && r.ActionType == "Added").ToListAsync());
        IdentifierLeakAssert.NotInJson(row.Payload, IdentifierLeakAssert.SsnFragments("123-45-6789"));
        Assert.Contains("[SSN", row.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_upload_names_the_record_it_was_for_a_property_item_as_one()
    {
        var itemId = Guid.NewGuid();

        // An item the index does not hold: not found, as one the user may not see.
        await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync(itemId, "Serial plate", ownerType: AttachmentOwnerTypes.Property));
        Assert.Empty(_store.Files);

        await using var db = CreateDb();
        var row = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.RequestName == nameof(AddAttachmentCommand)).ToListAsync());
        Assert.Equal(("PropertyItem", itemId), (row.RecordType, row.AggregateId));
        Assert.NotEqual(AuditOutcomes.Succeeded, row.Outcome);
    }

    // ---- Helpers ----

    private async Task<AttachmentDto> AddAsync(
        Guid ownerId, string title, byte[]? bytes = null, string fileName = "photo.jpg", string ownerType = AttachmentOwnerTypes.Incident,
        string? typeCode = Photo, string? description = null, DateTime? takenAtUtc = null)
    {
        var upload = await _uploads.BufferAsync(bytes ?? TestUploads.Jpeg(), fileName);
        return await Send(new AddAttachmentCommand(ownerType, ownerId, upload, typeCode, title, description, takenAtUtc));
    }

    private async Task<IReadOnlyList<AttachmentDto>> ListAsync(Guid ownerId, bool includeRemoved = false, string ownerType = AttachmentOwnerTypes.Incident) =>
        (await Send(new GetAttachmentsByOwnerQuery(ownerType, ownerId, includeRemoved))).Items;

    /// <summary>A draft arrest (of a new name) or citation of agency A, which no one holds.</summary>
    private async Task<Guid> CreateDraftAsync(string ownerType)
    {
        var nameId = ownerType == AttachmentOwnerTypes.Arrest ? await CreateNameAsync("DOE", "JOHN") : Guid.Empty;
        await using var db = CreateDb();
        if (ownerType == AttachmentOwnerTypes.Arrest)
        {
            var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, nameId, DateTime.UtcNow.AddHours(-3), NextIncidentNumber("AR-"));
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
            return arrest.Id;
        }
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 5, 1), NextIncidentNumber("CT-"));
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    /// <summary>Another upload's row, saved straight to the table, as a concurrent request would.</summary>
    private async Task InsertFileAsync(Guid incidentId, int sequence, Guid? id = null)
    {
        var file = new AttachmentFactory().Create(JurisdictionId, AgencyA, AttachmentOwnerTypes.Incident, incidentId, sequence,
            new AttachmentDetails(null, "Other upload", null, null),
            new AttachmentFile("other.jpg", "image/jpeg", 2_048, new string('b', 64)), AttachmentScanStatuses.NotScanned, UserB);
        if (id is { } given)
            typeof(Modules.Records.Domain.Common.Primitives.Entity).GetProperty(nameof(Attachment.Id))!.SetValue(file, given);
        await using var db = CreateDb();
        db.Attachments.Add(file);
        await db.SaveChangesAsync();
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }
}
