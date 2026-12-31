using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The old and new values the audit log keeps of a change (the 1.4 specification, "Old and new values"), once an order removes what they say (3.3, "Old and new
/// values in the trail"): they go with the rest of the entry, whichever record's entry they are on, and the removal keeps none of its own.
/// </summary>
public sealed class CourtOrderValuesInTrailTests : CourtOrderSharedReportHarness
{
    /// <summary>
    /// An alias learned from an arrest and corrected by hand since: the name's page says nothing of the arrest any more, and the entry of the correction still
    /// holds what the arrest told.
    /// </summary>
    [Fact]
    public async Task What_was_learned_from_a_removed_arrest_goes_though_it_was_corrected_by_hand_since()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var aliasId = await Send(new SaveNameAliasCommand(r.NameId, null, null, "Wexcombe", "Mo", null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new SaveNameAliasCommand(r.NameId, aliasId, null, "Wexcombe-Hale", "Mo", null));
        // Learned from nowhere: nothing of the order's.
        var other = await Send(new SaveNameAliasCommand(r.NameId, null, null, "Pemberwick", "Mo", null));
        Assert.Contains("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        Assert.DoesNotContain("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe", r.ArrestId]));
        await using var db = CreateDb();
        var left = Assert.Single(await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == r.NameId && a.Payload.Contains("Pemberwick")).ToListAsync());
        Assert.Contains(other.ToString(), left.Payload);
    }

    /// <summary>Text of a report that stays, which named the person and was changed before the order: neither what it was nor what it became is left.</summary>
    [Fact]
    public async Task What_a_narrative_said_of_the_person_goes_with_them()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Statement", "Marlowe Quillfeather ran.");
        await using (var db = CreateDb())
        {
            var narrative = await db.Narratives.Select(n => new { n.Id, n.ContentVersion }).SingleAsync();
            await Send(new UpdateNarrativeContentCommand(narrative.Id, "Statement", "Marlowe Quillfeather ran off.", narrative.ContentVersion));
            var row = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.AggregateId == narrative.Id && a.EventType == "NarrativeContentUpdated");
            Assert.Contains("Quillfeather ran off", row.Payload);
        }
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId, "Marlowe Quillfeather");

        await CarryOutAsync(orderId);

        Assert.DoesNotContain(await PlacesOfPersonAsync(r), p => p.StartsWith("AuditTrailEntries", StringComparison.Ordinal));
    }

    /// <summary>
    /// A record that stays and that nobody is taken out of, whose text named the person and was reworded by hand before the order: the review reads it as it
    /// is now and finds nobody, and what it said before goes from the trail all the same.
    /// </summary>
    [Fact]
    public async Task What_a_text_said_before_it_was_reworded_goes_though_it_names_nobody_now()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await TellAsync(r.IncidentId, "Statement", "Wexcombe was booked.");
        Guid narrativeId;
        await using (var db = CreateDb())
        {
            var narrative = await db.Narratives.Select(n => new { n.Id, n.ContentVersion }).SingleAsync();
            narrativeId = narrative.Id;
            await Send(new UpdateNarrativeContentCommand(narrative.Id, "Statement", "The suspect was booked.", narrative.ContentVersion));
        }
        Assert.Contains("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");

        await CarryOutAsync(orderId);

        Assert.DoesNotContain("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
        await using var after = CreateDb();
        Assert.Equal("The suspect was booked.", (await after.Narratives.SingleAsync(n => n.Id == narrativeId)).Content);
    }

    /// <summary>
    /// The same of a text that was taken out altogether: there is nothing left to read, so nobody was shown it for the order, and what it said is in the trail
    /// alone. An entry that holds no text of the report keeps its values: nothing of the person's is in it.
    /// </summary>
    [Fact]
    public async Task What_a_text_said_before_it_was_cleared_goes_though_there_is_none_to_read()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var vehicle = await VehicleOnReportAsync(r.IncidentId, "Wexcombe drove it");
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { IsCommercial = true }));
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { IsCommercial = false }));
        Assert.Contains("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        Assert.DoesNotContain("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
        await using var db = CreateDb();
        Assert.Single(await db.AuditLogReadModels.AsNoTracking().Where(a => a.Payload.Contains(vehicle.ToString())).Select(a => a.Payload).ToListAsync(),
            p => p.Contains($"\"Field\":\"{nameof(VehicleInvolvement.IsCommercial)}\"", StringComparison.Ordinal));
    }

    /// <summary>What the order itself changes on records that stay is not written down beside it: its own entries say what was done, and quote nothing.</summary>
    [Fact]
    public async Task The_carrying_out_keeps_no_values()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        var before = DateTime.UtcNow;

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var since = await db.AuditLogReadModels.AsNoTracking().Where(a => a.OccurredOnUtc >= before && a.Category == AuditCategories.Change).ToListAsync();
        Assert.NotEmpty(since);
        Assert.DoesNotContain(since, a => a.Payload.StartsWith('{') && JsonDocument.Parse(a.Payload).RootElement.TryGetProperty(AuditLogReadModel.ValuesProperty, out _));
    }
}
