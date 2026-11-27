using Infrastructure.IntegrationTests.MasterIndices;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Locks;

/// <summary>
/// A lock takeover needs records.read beside the record's write permission (agreed with the Permissions track after
/// #314's review), whichever way the take-over handler is written: the six that run the shared checks, and the property
/// item's, which calls <c>LockTakeover.AuthorizeAsync</c> itself. The API test covers the rest of the record types over
/// HTTP (LockTakeoverApiTests).
/// </summary>
public sealed class TakeOverNeedsRecordsReadTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> EverythingButRecordsRead =
        RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.RecordsRead).ToHashSet();

    [Fact]
    public async Task EveryTakeoverPath_IsRefusedWithoutRecordsRead()
    {
        var incidentId = await CreateIncidentAsync(open: true);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.Today.AddDays(-1), "CT-RR-1");
        await using (var db = CreateDb())
        {
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
        }
        var item = await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07",
            IsIdentifiable = true,
            Make = "Apple",
            Model = "MacBook Pro",
            Description = "Takeover test",
        }));

        ActWith(EverythingButRecordsRead);
        foreach (var takeover in new Func<Task>[]
        {
            () => Send(new TakeOverIncidentLockCommand(incidentId, "Officer off shift")),
            () => Send(new TakeOverCitationLockCommand(citation.Id, "Officer off shift")),
            () => Send(new TakeOverPropertyItemLockCommand(item.Id, "Officer off shift")),
        })
        {
            var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(takeover);
            Assert.Contains("records.read", refused.Message);
        }
    }
}
