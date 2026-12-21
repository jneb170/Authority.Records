using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure.Attachments;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 4c, files on the shared index records (D3, D6, D11): a name, location, property item or vehicle takes files
/// by a holder of its write permission while no other user holds its lock, not once it is deleted or (a name) merged into
/// another. The index is shared by the jurisdiction's agencies, but a file is the adding agency's only: another agency neither
/// lists it, counts it nor learns of it from a reference, since each agency numbers its own files on the record.
/// </summary>
public sealed class AttachmentIndexOwnerTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";
    private static readonly Guid OtherUser = Guid.NewGuid();

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, string title = "Tattoo, left forearm")
    {
        var upload = await _uploads.BufferAsync(TestUploads.Jpeg());
        return await Send(new AddAttachmentCommand(ownerType, ownerId, upload, Photo, title));
    }

    private async Task<IReadOnlyList<AttachmentDto>> ListAsync(string ownerType, Guid ownerId, bool includeRemoved = false) =>
        (await Send(new GetAttachmentsByOwnerQuery(ownerType, ownerId, includeRemoved))).Items;

    private async Task<Guid> PropertyItemAsync() => (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = "Apple",
        Model = "MacBook Pro",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = NextIncidentNumber("C02XK"),
        Description = "Sticker of a cactus on the lid",
    }))).Id;

    private async Task<Guid> VehicleAsync() => (await Send(new CreateVehicleCommand(new VehicleDetailsInput
    {
        // A known VIN makes it an identified vehicle, shared by the jurisdiction's agencies (roadmap 1.9, D1).
        VinState = VehicleVinStates.Known,
        Vin = "1HGCM82633A004352",
        ModelYear = 2003,
        MakeCode = "HOND",
        Model = "Accord",
        StyleCode = "4D",
        PrimaryColorCode = "SIL",
        VehicleTypeCode = VehicleTypes.Automobile,
    }, null))).Id;

    private async Task<(string OwnerType, Guid OwnerId)[]> EveryIndexRecordAsync() =>
    [
        (AttachmentOwnerTypes.Name, await CreateNameAsync("Okafor", "Chidi")),
        (AttachmentOwnerTypes.Location, await CreateLocationAsync("Elm St")),
        (AttachmentOwnerTypes.Property, await PropertyItemAsync()),
        (AttachmentOwnerTypes.Vehicle, await VehicleAsync()),
    ];

    [Fact]
    public async Task Each_index_record_takes_files_numbered_by_its_own_prefix_and_lists_edits_removes_and_restores_them()
    {
        foreach (var (ownerType, ownerId) in await EveryIndexRecordAsync())
        {
            var first = await AddAsync(ownerType, ownerId);
            var second = await AddAsync(ownerType, ownerId, "Second view");

            var prefix = AttachmentOwnerTypes.PrefixOf(ownerType);
            Assert.Equal(($"{prefix}-A1", $"{prefix}-A2"), (first.Reference, second.Reference));
            Assert.Equal([first.Id, second.Id], (await ListAsync(ownerType, ownerId)).Select(a => a.Id));

            var changed = await Send(new UpdateAttachmentDetailsCommand(first.Id, Photo, "Tattoo, right forearm", null, null, first.Version));
            Assert.Equal("Tattoo, right forearm", changed.Title);
            await Send(new RemoveAttachmentCommand(second.Id, "Added to the wrong record."));
            Assert.Single(await ListAsync(ownerType, ownerId));
            await Send(new RestoreAttachmentCommand(second.Id));
            Assert.Equal(2, (await ListAsync(ownerType, ownerId)).Count);
            Assert.False(first.Withheld);
        }
    }

    [Fact]
    public async Task Another_agencys_files_on_a_shared_name_are_neither_listed_counted_nor_told_by_their_numbers()
    {
        var nameId = await CreateNameAsync("Okafor", "Chidi");
        var ours = await AddAsync(AttachmentOwnerTypes.Name, nameId, "Booking sheet, agency A");
        await AddAsync(AttachmentOwnerTypes.Name, nameId, "Second sheet, agency A");

        ActAs(UserB, AgencyB);
        Assert.Empty(await ListAsync(AttachmentOwnerTypes.Name, nameId, includeRemoved: true));
        var theirs = await AddAsync(AttachmentOwnerTypes.Name, nameId, "Field contact card, agency B");
        // Agency B's first file on the name, whatever agency A holds there (D11).
        Assert.Equal("NAME-A1", theirs.Reference);
        Assert.Equal([theirs.Id], (await ListAsync(AttachmentOwnerTypes.Name, nameId)).Select(a => a.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentQuery(ours.Id)));

        ActAs(UserA, AgencyA);
        Assert.Equal(2, (await ListAsync(AttachmentOwnerTypes.Name, nameId)).Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentQuery(theirs.Id)));
    }

    [Fact]
    public async Task The_agencys_limit_counts_its_own_files_on_the_record_only()
    {
        var locationId = await CreateLocationAsync("Elm St");
        await SetAsync(ConfigurationKeys.AttachmentMaxPerRecord, "10", AgencyA);
        for (var i = 0; i < 10; i++)
            await AddAsync(AttachmentOwnerTypes.Location, locationId, $"Photo {i}");

        var refused = await Assert.ThrowsAsync<DomainException>(() => AddAsync(AttachmentOwnerTypes.Location, locationId, "One more"));
        Assert.Equal("attachment-limit-reached", refused.Code);

        // Agency B's own count is nothing, so its refusal tells it nothing of agency A's ten.
        ActAs(UserB, AgencyB);
        await SetAsync(ConfigurationKeys.AttachmentMaxPerRecord, "10", AgencyB);
        Assert.Equal("LOC-A1", (await AddAsync(AttachmentOwnerTypes.Location, locationId)).Reference);
    }

    [Fact]
    public async Task While_another_user_holds_the_records_lock_its_files_do_not_change_and_the_holders_own_lock_does_not_stop_them()
    {
        var nameId = await CreateNameAsync("Okafor", "Chidi");
        var locationId = await CreateLocationAsync("Elm St");
        var itemId = await PropertyItemAsync();
        var onName = await AddAsync(AttachmentOwnerTypes.Name, nameId);

        ActAs(OtherUser, AgencyA);
        await Send(new AcquireNameLockCommand(nameId));
        await Send(new AcquireLocationLockCommand(locationId));
        await Send(new AcquirePropertyItemLockCommand(itemId));
        // The holder's own lock is no bar.
        await AddAsync(AttachmentOwnerTypes.Name, nameId, "Holder's file");

        ActAs(UserA, AgencyA);
        foreach (var (ownerType, ownerId) in new[]
                 {
                     (AttachmentOwnerTypes.Name, nameId), (AttachmentOwnerTypes.Location, locationId), (AttachmentOwnerTypes.Property, itemId),
                 })
            Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() => AddAsync(ownerType, ownerId))).Code);
        Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateAttachmentDetailsCommand(onName.Id, Photo, "New title", null, null, onName.Version)))).Code);
        Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RemoveAttachmentCommand(onName.Id, "Added in error.")))).Code);

        // Another agency's user holding the lock bars it too: their save could land on the record while it changes.
        var vehicleId = await VehicleAsync();
        ActAs(UserB, AgencyB);
        await Send(new AcquireVehicleLockCommand(vehicleId));
        ActAs(UserA, AgencyA);
        Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() => AddAsync(AttachmentOwnerTypes.Vehicle, vehicleId))).Code);
        // Reading is never barred.
        Assert.Equal(2, (await ListAsync(AttachmentOwnerTypes.Name, nameId)).Count);
    }

    [Fact]
    public async Task A_lock_past_its_timeout_is_no_bar()
    {
        var locationId = await CreateLocationAsync("Elm St");
        ActAs(OtherUser, AgencyA);
        await Send(new AcquireLocationLockCommand(locationId));
        ActAs(UserA, AgencyA);
        Assert.Equal("record.locked", (await Assert.ThrowsAsync<DomainException>(() => AddAsync(AttachmentOwnerTypes.Location, locationId))).Code);

        // Taken two days ago and never released: past any agency's timeout.
        await using (var db = CreateDb())
            await db.Locations.IgnoreQueryFilters().Where(l => l.Id == locationId)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.LockedAtUtc, (DateTime?)DateTime.UtcNow.AddDays(-2)));

        Assert.Equal("LOC-A1", (await AddAsync(AttachmentOwnerTypes.Location, locationId)).Reference);
    }

    [Fact]
    public async Task A_deleted_index_record_or_a_merged_name_takes_no_file()
    {
        var locationId = await CreateLocationAsync("Elm St");
        await Send(new SoftDeleteLocationCommand(locationId));
        // A holder of location.delete still finds it, but its files do not change.
        Assert.Equal("location.attachment.deleted", (await Assert.ThrowsAsync<DomainException>(() =>
            AddAsync(AttachmentOwnerTypes.Location, locationId))).Code);
        ActWith(Permissions.Agency.Where(p => p != Permissions.LocationDelete).ToHashSet());
        await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync(AttachmentOwnerTypes.Location, locationId));
        ActWith(null);

        var survivor = await CreateNameAsync("Okafor", "Chidi");
        var retired = await CreateNameAsync("Okafor", "Chidie");
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));
        Assert.Equal("name.merged", (await Assert.ThrowsAsync<DomainException>(() => AddAsync(AttachmentOwnerTypes.Name, retired))).Code);
        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task Changing_an_index_records_files_needs_its_write_permission()
    {
        var records = await EveryIndexRecordAsync();
        var files = new List<AttachmentDto>();
        foreach (var (ownerType, ownerId) in records)
            files.Add(await AddAsync(ownerType, ownerId));

        foreach (var ((ownerType, ownerId), write) in records.Zip(new[]
                 {
                     Permissions.NameWrite, Permissions.LocationWrite, Permissions.PropertyWrite, Permissions.VehicleWrite,
                 }))
        {
            ActWith(Permissions.Agency.Where(p => p != write).ToHashSet());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => AddAsync(ownerType, ownerId));
            var file = files.Single(f => f.OwnerId == ownerId);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RemoveAttachmentCommand(file.Id, "Added in error.")));
            // Reading needs only the record's read permission.
            Assert.Single(await ListAsync(ownerType, ownerId));
        }
    }

    [Fact]
    public async Task A_download_is_named_by_the_reference_and_the_records_own_number_never_a_persons_name()
    {
        var nameId = await CreateNameAsync("Okafor", "Chidi");
        var file = await AddAsync(AttachmentOwnerTypes.Name, nameId);
        await using var db = CreateDb();
        var number = await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();

        await using var download = await Send(new DownloadAttachmentCommand(file.Id));

        Assert.Equal($"NAME-A1-{number}.jpg", download.FileName);
        Assert.DoesNotContain("Okafor", download.FileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_name_merge_moves_every_agencys_files_to_the_survivor_numbered_after_its_own_and_an_unmerge_puts_them_back()
    {
        var survivor = await CreateNameAsync("Okafor", "Chidi");
        var retired = await CreateNameAsync("Okafor", "Chidie");
        var onSurvivor = await AddAsync(AttachmentOwnerTypes.Name, survivor, "Survivor's photo");
        var first = await AddAsync(AttachmentOwnerTypes.Name, retired, "Retired's first");
        var second = await AddAsync(AttachmentOwnerTypes.Name, retired, "Retired's second");
        ActAs(UserB, AgencyB);
        var theirs = await AddAsync(AttachmentOwnerTypes.Name, retired, "Agency B's card");

        // The preview counts the reviewer's agency's files only (D11).
        ActAs(UserA, AgencyA);
        var preview = (await Send(new GetNameMergePreviewQuery(await NumberOfAsync(survivor), await NumberOfAsync(retired))))!;
        var sides = new[] { preview.First, preview.Second };
        Assert.Equal(1, sides.Single(s => s.NameId == survivor).Attachments);
        Assert.Equal(2, sides.Single(s => s.NameId == retired).Attachments);

        var merged = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

        // Agency A's two follow its own file on the survivor; agency B's is its first there. Each keeps its old reference.
        var ours = await ListAsync(AttachmentOwnerTypes.Name, survivor);
        Assert.Equal([(onSurvivor.Id, "NAME-A1", (string?)null), (first.Id, "NAME-A2", "NAME-A1"), (second.Id, "NAME-A3", "NAME-A2")],
            ours.Select(a => (a.Id, a.Reference, a.PreviousReference)));
        Assert.Empty(await ListAsync(AttachmentOwnerTypes.Name, retired));
        ActAs(UserB, AgencyB);
        Assert.Equal([(theirs.Id, "NAME-A1", (string?)"NAME-A1")],
            (await ListAsync(AttachmentOwnerTypes.Name, survivor)).Select(a => (a.Id, a.Reference, a.PreviousReference)));

        // Each move is a change row in its file's own agency's trail.
        await using (var db = CreateDb())
        {
            var moves = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.RecordType == "Attachment" && r.ActionType == "Moved").ToListAsync();
            Assert.Equal(2, moves.Count(r => r.AgencyId == AgencyA));
            Assert.Equal(theirs.Id, Assert.Single(moves, r => r.AgencyId == AgencyB).AggregateId);
        }

        ActAs(UserA, AgencyA);
        var unmerged = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));
        // Files are counted nowhere: a count could tell of another agency's files, or of ones the user may not see.
        Assert.Equal((0, 0), (unmerged.ItemsMovedBack, unmerged.ItemsKept));

        Assert.Equal([(onSurvivor.Id, "NAME-A1")], (await ListAsync(AttachmentOwnerTypes.Name, survivor)).Select(a => (a.Id, a.Reference)));
        Assert.Equal([(first.Id, "NAME-A1"), (second.Id, "NAME-A2")],
            (await ListAsync(AttachmentOwnerTypes.Name, retired)).Select(a => (a.Id, a.Reference)));
        ActAs(UserB, AgencyB);
        Assert.Equal([theirs.Id], (await ListAsync(AttachmentOwnerTypes.Name, retired)).Select(a => a.Id));
        Assert.Empty(await ListAsync(AttachmentOwnerTypes.Name, survivor));

        // The numbers the merge gave on the survivor stay spent (D4): agency B's next there is its second, agency A's its fourth.
        Assert.Equal("NAME-A2", (await AddAsync(AttachmentOwnerTypes.Name, survivor, "Agency B's next")).Reference);
        ActAs(UserA, AgencyA);
        Assert.Equal("NAME-A4", (await AddAsync(AttachmentOwnerTypes.Name, survivor, "Agency A's next")).Reference);

        // Merged again, each file goes past every number spent there.
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person after all"));
        Assert.Equal(["NAME-A1", "NAME-A4", "NAME-A5", "NAME-A6"],
            (await ListAsync(AttachmentOwnerTypes.Name, survivor)).Select(a => a.Reference).Order());
        ActAs(UserB, AgencyB);
        Assert.Equal(["NAME-A2", "NAME-A3"], (await ListAsync(AttachmentOwnerTypes.Name, survivor)).Select(a => a.Reference).Order());
    }

    private async Task<long> NumberOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task SetAsync(string key, string value, Guid agencyId)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }
}
