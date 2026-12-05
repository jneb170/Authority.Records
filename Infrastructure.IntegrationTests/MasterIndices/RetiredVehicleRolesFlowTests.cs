using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// What the <c>SwitchOffRetiredVehicleRoles</c> data step (roadmap 1.9, D24) does in SQL, done on the Picklists page
/// through the real pipeline: a Stolen or Recovered vehicle role switched off is kept, is offered as a role no more, and
/// is audited as <see cref="AuditLogEntryFactory"/> words a <see cref="PicklistItemDeactivatedDomainEvent"/>, at the
/// item's next version. <c>RetiredVehicleRolesOffTests</c> compares the step's rows on PostgreSQL with the same.
/// </summary>
public sealed class RetiredVehicleRolesFlowTests : MasterIndexHarness
{
    [Theory]
    [InlineData("Stolen")]
    [InlineData("Recovered")]
    public async Task A_retired_role_switched_off_on_the_Picklists_page_is_kept_offered_no_more_and_audited_as_the_step_audits_it(string role)
    {
        // An item as the defaults seeded it before D24.
        var item = await Send(new CreatePicklistItemCommand(PicklistTypes.VehicleInvolvementRole, role, role, 2));
        Assert.Contains(await Send(new GetPicklistItemsQuery(PicklistTypes.VehicleInvolvementRole)), i => i.Id == item);

        await Send(new DeactivatePicklistItemCommand(item));

        Assert.DoesNotContain(await Send(new GetPicklistItemsQuery(PicklistTypes.VehicleInvolvementRole)), i => i.Id == item);
        var kept = Assert.Single(await Send(new GetPicklistItemsQuery(PicklistTypes.VehicleInvolvementRole, ActiveOnly: false)), i => i.Id == item);
        Assert.Equal((role, role, 2, false), (kept.Value, kept.Label, kept.SortOrder, kept.IsActive));

        await using var db = CreateDb();
        var stored = await db.PicklistItems.AsNoTracking().SingleAsync(p => p.Id == item);
        var row = Assert.Single(await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == item && a.ActionType == "Deactivated").ToListAsync());
        var expected = AuditLogEntryFactory.CreateFromDomainEvent(
            new PicklistItemDeactivatedDomainEvent(item, PicklistTypes.VehicleInvolvementRole, role, role), JurisdictionId, null, agencyId: AgencyA);

        Assert.Equal(
            (expected.EventType, expected.Severity, expected.RecordType, expected.ActionType, expected.Message, expected.Category, expected.Outcome),
            (row.EventType, row.Severity, row.RecordType, row.ActionType, row.Message, row.Category, row.Outcome));
        Assert.Equal(
            ("PicklistItemDeactivated", "Warning", "Picklist", $"Picklist VehicleInvolvementRole: item \"{role}\" (\"{role}\") switched off."),
            (row.EventType, row.Severity, row.RecordType, row.Message));
        // In the item's agency, at the version the switch-off gave the item.
        Assert.Equal((JurisdictionId, AgencyA, stored.Version), (row.JurisdictionId, row.AgencyId, row.AggregateVersion));
    }
}
