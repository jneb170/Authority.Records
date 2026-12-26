using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Court orders and the daily sweep that sets leftover attachment files aside (roadmap 1.8 PR 3b, D15; 1.20, D31 and A4): the sweep
/// leaves alone the files an order has still to delete, and an order deletes its files where the sweep has put them too, so that no
/// order is said to be carried out while a file of its records is still there.
/// </summary>
public sealed class CourtOrderSetAsideFileTests : CourtOrderRestoreHarness
{
    private readonly CourtOrderExecutorServices.RecordingLogger<AttachmentOrphanSweeper> _swept = new([]);

    public CourtOrderSetAsideFileTests() => RecordFiles.AgeOf = _ => TimeSpan.FromDays(2);

    [Fact]
    public async Task The_sweep_leaves_a_file_an_order_has_still_to_delete()
    {
        var r = await ArrestWithEverythingAsync();
        var file = Assert.Single(RecordFiles.Files.Keys);
        await UnrelatedAttachmentAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        RecordFiles.FailDelete = _ => new IOException("The disk is read-only.");
        await CarryOutAsync(orderId);

        Assert.Equal(new AttachmentOrphanSweep(0, 0, 0, StoodDown: false), await SweepAsync());

        Assert.Equal([file], RecordFiles.Files.Keys);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        RecordFiles.FailDelete = null;
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>The database had been restored for a while to before the upload; one that has the attachment is there again, and an order removes it.</summary>
    [Fact]
    public async Task An_order_deletes_the_file_of_its_record_where_it_was_set_aside()
    {
        var r = await ArrestWithEverythingAsync();
        var file = Assert.Single(RecordFiles.Files.Keys);
        Assert.True(await RecordFiles.MoveAsync(file, RecordFileQuarantine.LeftoverKeyOf(file), CancellationToken.None));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    [Fact]
    public async Task An_order_is_not_carried_out_while_its_file_is_set_aside_and_will_not_delete()
    {
        var r = await ArrestWithEverythingAsync();
        var file = Assert.Single(RecordFiles.Files.Keys);
        var setAside = RecordFileQuarantine.LeftoverKeyOf(file);
        Assert.True(await RecordFiles.MoveAsync(file, setAside, CancellationToken.None));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        RecordFiles.FailDelete = key => key == setAside ? new IOException("The disk is read-only.") : null;

        await CarryOutAsync(orderId);

        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        await using (var db = CreateDb())
        {
            var left = Assert.Single(await db.CourtOrderPendingFiles.ToListAsync());
            Assert.Equal((file, 1), (left.Key, left.Attempts));
        }
        RecordFiles.FailDelete = null;
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>The sweep can put a file back after an order looked for it in its place and before the order looks where it was set aside.</summary>
    [Fact]
    public async Task A_file_put_back_while_it_is_looked_for_is_found()
    {
        const string file = "att/a";
        var setAside = RecordFileQuarantine.LeftoverKeyOf(file);
        await RecordFiles.PutAsync(setAside, new MemoryStream([1]), CancellationToken.None);
        RecordFiles.FailOpen = key =>
        {
            if (key == setAside)
                Assert.True(RecordFiles.MoveAsync(setAside, file, CancellationToken.None).IsCompletedSuccessfully);
            return null;
        };

        Assert.True(await RecordFiles.HoldsAnywhereAsync(file, CancellationToken.None));
        Assert.Equal([file], RecordFiles.Files.Keys);
    }

    /// <summary>
    /// A copy of the uploads laid back brings back a file an order removed. Its row does not come back with it, so the sweep takes it for
    /// a leftover; the check after a restore still finds it, by the key the journal has, and deletes it.
    /// </summary>
    [Fact]
    public async Task The_check_after_a_restore_finds_a_removed_file_that_came_back_and_was_set_aside()
    {
        var r = await ArrestWithEverythingAsync();
        var (file, bytes) = Assert.Single(RecordFiles.Files);
        await UnrelatedAttachmentAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        Assert.Empty(RecordFiles.Files);
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        await RecordFiles.PutAsync(file, new MemoryStream(bytes), CancellationToken.None);
        Assert.Equal(new AttachmentOrphanSweep(1, 1, 0, StoodDown: false), await SweepAsync());
        Assert.Equal([RecordFileQuarantine.LeftoverKeyOf(file)], RecordFiles.Files.Keys);

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
    }

    private async Task<AttachmentOrphanSweep?> SweepAsync()
    {
        var (userId, agencyId, permissions) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            using var sweeper = new AttachmentOrphanSweeper(
                Provider.GetRequiredService<IServiceScopeFactory>(), RecordFiles, Options.Create(new AttachmentOrphanSweeperOptions()), TimeProvider.System, _swept);
            return await sweeper.RunOnceAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
            ActWith(permissions);
        }
    }

    /// <summary>The row of an attachment that no order reaches, so that the table is not empty. Its file does not matter here.</summary>
    private async Task UnrelatedAttachmentAsync()
    {
        await using var db = CreateDb();
        db.Attachments.Add(new AttachmentFactory().Create(
            JurisdictionId, Acting.AgencyId, AttachmentOwnerTypes.Case, Guid.NewGuid(), 1, new AttachmentDetails(null, "Front door", null, null),
            new AttachmentFile("door.jpg", "image/jpeg", 16, new string('a', 64)), AttachmentScanStatuses.NotScanned, Acting.UserId));
        await db.SaveChangesAsync();
    }
}
