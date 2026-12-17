using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentContent;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Common.Nibrs;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 4a, "Visibility, one test per path": a file is seen by whoever may see its record and only by them (D10).
/// A restricted record's files, a record outside the user's read scope, a deleted record's and a removed file are each "not
/// found", exactly as an id that does not exist; a case's files follow its incident; a scoped permission on a request that
/// names only an attachment is checked against its record (D33). The owner check itself: every owner type of a record's
/// parts has an arm, an unknown type is refused, and the holders of <c>location.delete</c> and <c>property.delete</c> keep
/// the answers they had.
/// </summary>
public sealed class AttachmentVisibilityTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly Guid OtherOfficer = Guid.NewGuid();

    /// <summary>A supervisor who may mark a record Sensitive or Internal and set its access list.</summary>
    private static readonly IReadOnlySet<string> Restricter = new HashSet<string>(RolePermissions.For(RoleNames.Supervisor))
    {
        Permissions.RecordRestrict, Permissions.RestrictedSensitive, Permissions.RestrictedInternal,
    };

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    // ---- Each path ----

    [Fact]
    public async Task A_juvenile_arrests_files_are_not_found_by_an_officer_who_cannot_see_it()
    {
        // UserA arrests a 14-year-old: the arrest is Juvenile, seen by UserA, who took part, and not by another officer.
        ActWith(Officer);
        var juvenile = await CreateNameAsync("YOUNG", "ALEX", YearsAgo(14));
        var arrestId = await ArrestOfAsync(juvenile);
        var file = await AddAsync(AttachmentOwnerTypes.Arrest, arrestId, "Booking photo");

        ActAs(OtherOfficer, AgencyA);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Arrest, arrestId, file);

        ActAs(UserA, AgencyA);
        Assert.Single(await ListAsync(AttachmentOwnerTypes.Arrest, arrestId));
    }

    [Theory]
    [InlineData(RestrictionCategories.Sensitive)]
    [InlineData(RestrictionCategories.Internal)]
    public async Task A_restricted_reports_files_and_its_cases_are_not_found_until_the_user_is_on_its_access_list(string category)
    {
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Front door");
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var caseFile = await AddAsync(AttachmentOwnerTypes.Case, caseId, "Canvass notes");
        // A supervisor marks the report (an administrator holds no restricted.* permission and may not).
        ActWith(Restricter);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, category, "Informant."));

        // Another officer, without the category: neither the report's files nor its case's (D10).
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Incident, incidentId, file);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Case, caseId, caseFile);

        // On the report's access list, they see both.
        ActAs(UserA, AgencyA);
        ActWith(Restricter);
        UserAgencies[OtherOfficer] = AgencyA;
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [OtherOfficer], []));
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        Assert.Equal(file.Id, Assert.Single(await ListAsync(AttachmentOwnerTypes.Incident, incidentId)).Id);
        Assert.Equal(caseFile.Id, Assert.Single(await ListAsync(AttachmentOwnerTypes.Case, caseId)).Id);
    }

    [Fact]
    public async Task A_report_outside_the_users_read_scope_shows_none_of_its_files()
    {
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Front door");

        // Another officer who reads only their own reports.
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        await AssertNotFoundAsync(AttachmentOwnerTypes.Incident, incidentId, file);

        // Read across the agency, they see it.
        ActWith(Officer);
        Assert.Single(await ListAsync(AttachmentOwnerTypes.Incident, incidentId));
    }

    [Fact]
    public async Task A_scoped_permission_on_a_request_naming_only_an_attachment_is_checked_against_its_record()
    {
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Front door");

        // A user who may read and edit every report, but remove and restore files only on their own (D33).
        ActAs(OtherOfficer, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsDelete },
            new Dictionary<string, PermissionScope> { [Permissions.RecordsDelete] = PermissionScope.Own });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RemoveAttachmentCommand(file.Id, "Added in error.")));
        Assert.Single(await ListAsync(AttachmentOwnerTypes.Incident, incidentId));
    }

    [Fact]
    public async Task A_cases_files_follow_its_incident()
    {
        var incidentId = await CreateIncidentAsync();
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var file = await AddAsync(AttachmentOwnerTypes.Case, caseId, "Canvass notes");
        // Only a draft report is deleted by a request; an opened one's deletion is a restore's data (an import, a court's
        // order), so it is marked here as the table would hold it.
        await MarkDeletedAsync(incidentId, deleted: true);

        // An officer who may not see deleted reports finds neither the case nor its files.
        ActWith(Officer);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Case, caseId, file);

        // A holder who may sees them, and may change none while the incident is deleted.
        ActWith(null);
        Assert.Single(await ListAsync(AttachmentOwnerTypes.Case, caseId));
        Assert.Equal("case.attachment.deleted", (await Assert.ThrowsAsync<DomainException>(() =>
            AddAsync(AttachmentOwnerTypes.Case, caseId, "More notes"))).Code);

        await MarkDeletedAsync(incidentId, deleted: false);
        ActWith(Officer);
        Assert.Single(await ListAsync(AttachmentOwnerTypes.Case, caseId));
    }

    [Fact]
    public async Task A_deleted_reports_files_are_hidden_until_it_is_restored()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Front door");
        await Send(new SoftDeleteIncidentCommand(incidentId));

        ActWith(Officer);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Incident, incidentId, file);

        // A holder who may see deleted reports sees the files, and changes none (D6: a deleted record's files are frozen).
        ActWith(null);
        Assert.Single(await ListAsync(AttachmentOwnerTypes.Incident, incidentId));
        Assert.Equal("incident.attachment.deleted", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RemoveAttachmentCommand(file.Id, "Added in error.")))).Code);

        await Send(new RestoreIncidentCommand(incidentId));
        ActWith(Officer);
        Assert.Equal(file.Id, Assert.Single(await ListAsync(AttachmentOwnerTypes.Incident, incidentId)).Id);
    }

    [Fact]
    public async Task A_removed_file_is_seen_only_by_a_holder_of_records_delete()
    {
        var incidentId = await CreateIncidentAsync();
        var kept = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Front door");
        var removed = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Back door");
        await Send(new RemoveAttachmentCommand(removed.Id, "Added in error."));

        // An officer asking for removed ones gets the others, and the removed one by id is not found.
        ActWith(Officer);
        Assert.Equal(kept.Id, Assert.Single(await ListAsync(AttachmentOwnerTypes.Incident, incidentId, includeRemoved: true)).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentQuery(removed.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateAttachmentDetailsCommand(removed.Id, Photo, "New title", null, null, removed.Version)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentContentQuery(removed.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DownloadAttachmentCommand(removed.Id)));
        Assert.Empty(_store.Opened);

        ActWith(null);
        Assert.Equal(2, (await ListAsync(AttachmentOwnerTypes.Incident, incidentId, includeRemoved: true)).Count);
        Assert.True((await Send(new GetAttachmentQuery(removed.Id))).IsRemoved);
        // A holder may still see what it was (PR 4b).
        await using (var content = await Send(new GetAttachmentContentQuery(removed.Id)))
            Assert.Equal(removed.SizeBytes, content.Length);
    }

    [Fact]
    public async Task Another_agencys_report_and_case_files_are_not_found()
    {
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, "Front door");
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var caseFile = await AddAsync(AttachmentOwnerTypes.Case, caseId, "Canvass notes");

        ActAs(UserB, AgencyB);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Incident, incidentId, file);
        await AssertNotFoundAsync(AttachmentOwnerTypes.Case, caseId, caseFile);
        Assert.Equal("Attachment not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RestoreAttachmentCommand(file.Id)))).Message);
    }

    // ---- The owner check (D10) ----

    [Fact]
    public async Task Every_owner_type_of_a_records_parts_has_an_arm()
    {
        // Narratives, involvements, photos and attachments all ask the one owner check: every owner type any of them
        // declares, so a new one fails here until it is an attachment owner below, with its arm.
        var partOwners = new[] { typeof(NarrativeOwnerTypes), typeof(InvolvementOwnerTypes), typeof(MugshotOwnerTypes), typeof(AttachmentOwnerTypes) }
            .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Distinct()
            .ToList();
        Assert.Equal(8, partOwners.Count);
        Assert.All(partOwners, t => Assert.Contains(t, AttachmentOwnerTypes.All));

        var owners = new Dictionary<string, Guid>
        {
            [AttachmentOwnerTypes.Incident] = await CreateIncidentAsync(),
            [AttachmentOwnerTypes.Name] = await CreateNameAsync("DOE", "JOHN"),
            [AttachmentOwnerTypes.Location] = await CreateLocationAsync(),
            [AttachmentOwnerTypes.Property] = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
            {
                PropertyDescriptionCode = NibrsCodes.PropertyMoney, IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
            }))).Id,
            [AttachmentOwnerTypes.Vehicle] = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
            {
                VinState = VehicleVinStates.Unknown, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "SIL",
                VehicleTypeCode = VehicleTypes.Automobile,
            }))).Id,
        };
        owners[AttachmentOwnerTypes.Case] = await Send(new OpenCaseCommand(owners[AttachmentOwnerTypes.Incident]));
        await using (var db = CreateDb())
        {
            var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, owners[AttachmentOwnerTypes.Name], DateTime.UtcNow.AddHours(-3),
                NextIncidentNumber("AR-"));
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 5, 1), NextIncidentNumber("CT-"));
            db.Arrests.Add(arrest);
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
            owners[AttachmentOwnerTypes.Arrest] = arrest.Id;
            owners[AttachmentOwnerTypes.Citation] = citation.Id;
        }

        Assert.Equal(AttachmentOwnerTypes.All.Order(), owners.Keys.Order());
        await using var check = CreateDb();
        foreach (var (type, id) in owners)
            Assert.True(await AgencyRecordAccess.CanAccessOwnerAsync(check, type, id, CancellationToken.None), type);
    }

    [Theory]
    [InlineData("Warrant")]
    [InlineData("Unit")]
    [InlineData("incident")]
    [InlineData("")]
    public async Task An_owner_type_with_no_arm_is_refused(string ownerType)
    {
        var incidentId = await CreateIncidentAsync();

        await using var db = CreateDb();
        Assert.False(await AgencyRecordAccess.CanAccessOwnerAsync(db, ownerType, incidentId, CancellationToken.None));
    }

    [Fact]
    public async Task Holders_of_location_and_property_delete_keep_their_answers()
    {
        var locationId = await CreateLocationAsync();
        await Send(new SoftDeleteLocationCommand(locationId));
        var propertyId = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = NibrsCodes.PropertyMoney, IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
        }))).Id;

        // As before 1.8: a holder of the delete permission is answered yes for a location or item, deleted or not.
        ActWith(new HashSet<string> { Permissions.RecordsRead, Permissions.LocationRead, Permissions.LocationDelete, Permissions.PropertyRead, Permissions.PropertyDelete });
        await using (var db = CreateDb())
        {
            Assert.True(await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Location, locationId, CancellationToken.None));
            Assert.True(await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Property, propertyId, CancellationToken.None));
        }

        // Without it, the deleted location is not found and the item is.
        ActWith(new HashSet<string> { Permissions.RecordsRead, Permissions.LocationRead, Permissions.PropertyRead });
        await using (var db = CreateDb())
        {
            Assert.False(await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Location, locationId, CancellationToken.None));
            Assert.True(await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Property, propertyId, CancellationToken.None));
        }
    }

    // ---- Helpers ----

    /// <summary>Every request about the record's files answers "not found", as for an id that does not exist.</summary>
    private async Task AssertNotFoundAsync(string ownerType, Guid ownerId, AttachmentDto file)
    {
        // In the words used for an id that does not exist, so the answer does not say the file or its record is there.
        Assert.Equal($"{ownerType} record not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => ListAsync(ownerType, ownerId))).Message);
        Assert.Equal("Attachment not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentQuery(file.Id)))).Message);
        Assert.Equal("Attachment not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateAttachmentDetailsCommand(file.Id, Photo, "New title", null, null, file.Version)))).Message);
        // Its content and its download (PR 4b), before its stored file is opened.
        var opened = _store.Opened.Count;
        Assert.Equal("Attachment not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentContentQuery(file.Id)))).Message);
        Assert.Equal("Attachment not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DownloadAttachmentCommand(file.Id)))).Message);
        Assert.Equal(opened, _store.Opened.Count);
        // An upload to the record too, from a user who holds the owner type's write permission, and nothing is stored.
        var stored = _store.Files.Keys.ToHashSet();
        var upload = await _uploads.BufferAsync(TestUploads.Jpeg());
        Assert.Equal($"{ownerType} record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AddAttachmentCommand(ownerType, ownerId, upload, Photo, "Another")))).Message);
        Assert.Equal(stored, _store.Files.Keys.ToHashSet());
    }

    private async Task MarkDeletedAsync(Guid incidentId, bool deleted)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.IsDeleted, deleted));
    }

    private async Task<Guid> ArrestOfAsync(Guid nameId)
    {
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-2);
        var number = await Send(new CreateArrestCommand(nameId, arrestedAt, [], NextIncidentNumber("AR-")));
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
    }

    private async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, string title)
    {
        var upload = await _uploads.BufferAsync(TestUploads.Jpeg());
        return await Send(new AddAttachmentCommand(ownerType, ownerId, upload, Photo, title));
    }

    private async Task<IReadOnlyList<AttachmentDto>> ListAsync(string ownerType, Guid ownerId, bool includeRemoved = false) =>
        (await Send(new GetAttachmentsByOwnerQuery(ownerType, ownerId, includeRemoved))).Items;
}
