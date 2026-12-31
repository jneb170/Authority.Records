using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A report that is all that keeps a protected victim's name from somebody else's arrest or from a field contact is not destroyed while it does (roadmap 1.20 PR
/// 10d, item 5; 1.27): the order waits, and says what can be done instead.
/// </summary>
public sealed class CourtOrderVictimNamesTests : CourtOrderEndingHarness
{
    private const string Uncovers = "This report keeps a victim's name from other records that stay.";
    private const string KeepReport = "Keep the report and take the person out of it";
    private const string Victim = "Harbinger";

    /// <param name="Order">Removes the person's arrest and its report, on which somebody else was arrested too.</param>
    private sealed record Protecting(Guid IncidentId, long IncidentNumber, Guid ArrestId, Guid PersonId, Guid VictimId, Guid OtherId, Guid OtherArrestId);

    private async Task<Protecting> ProtectingAsync()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-CO1");
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO2"));
        var victim = await CreateNameAsync(Victim, "Odalys", new DateTime(1971, 2, 3));
        await ProtectAsync(r.IncidentId, victim);
        await using var db = CreateDb();
        return new Protecting(r.IncidentId, r.IncidentNumber, r.ArrestId, r.NameId, victim, other, await db.Arrests.Where(a => a.NameId == other).Select(a => a.Id).SingleAsync());
    }

    private async Task ProtectAsync(Guid incidentId, Guid victim) => await Send(new RecordVictimPseudonymCommand(
        await ListAsync(InvolvementOwnerTypes.Incident, incidentId, victim), "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    private async Task<Guid> ListAsync(string ownerType, Guid ownerId, Guid nameId) =>
        await Send(new LinkNameInvolvementCommand(ownerType, ownerId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));

    private Task<Guid> DestroyingAsync(Protecting p) => ConfirmedAsync((CourtOrders.ArrestRecord, p.ArrestId), (CourtOrders.IncidentRecord, p.IncidentId));

    private async Task AssertWaitsAsync(Guid orderId, params string[] ways)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.StartsWith("The order was not carried out, and nothing was deleted.", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"{Uncovers} {string.Join(", ", ways)}", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Victim, refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    private async Task AssertDestroyedAsync(Guid orderId, Protecting p)
    {
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.False(await db.Incidents.IgnoreQueryFilters().AnyAsync(i => i.Id == p.IncidentId));
        Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == p.OtherArrestId));
    }

    /// <summary>Who somebody without the permission to see the names behind pseudonyms reads on the other's arrest.</summary>
    private async Task<List<string?>> ReadOnArrestAsync(Guid arrestId)
    {
        var acting = Acting;
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());
        var read = JsonSerializer.Serialize(await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Arrest, arrestId)));
        ActAs(acting.UserId, acting.AgencyId);
        ActWith(acting.Permissions);
        return [.. new[] { "A.B.", Victim }.Where(name => read.Contains(name, StringComparison.OrdinalIgnoreCase))];
    }

    [Fact]
    public async Task An_order_that_would_uncover_a_victim_on_another_arrest_waits_and_goes_through_with_the_report_kept()
    {
        var p = await ProtectingAsync();
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.VictimId);
        Assert.Equal(["A.B."], await ReadOnArrestAsync(p.OtherArrestId));
        var orderId = await DestroyingAsync(p);

        await AssertWaitsAsync(orderId, KeepReport, "put those records on the order", "or take the victim off them.");
        AsClerk();
        await AssertWaitsAsync(orderId, KeepReport);

        // As it says: the report stays, and the person is taken out of it.
        AsCustodian();
        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == p.IncidentId).Id));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, p.IncidentId, p.PersonId);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal(["A.B."], await ReadOnArrestAsync(p.OtherArrestId));
    }

    [Fact]
    public async Task The_order_goes_through_once_the_victim_is_taken_off_the_other_arrest()
    {
        var p = await ProtectingAsync();
        var entry = await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.VictimId);
        var orderId = await DestroyingAsync(p);
        await AssertWaitsAsync(orderId, KeepReport);

        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
        await AssertDestroyedAsync(orderId, p);
    }

    [Fact]
    public async Task The_order_goes_through_when_another_report_of_that_arrest_keeps_the_same_victims_name()
    {
        var p = await ProtectingAsync();
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.VictimId);
        var second = await CreateIncidentAsync();
        await WithoutTextAsync(second);
        await Send(new LinkArrestToIncidentCommand(p.OtherArrestId, second));
        var orderId = await DestroyingAsync(p);
        await AssertWaitsAsync(orderId, KeepReport);

        await ProtectAsync(second, p.VictimId);
        await AssertDestroyedAsync(orderId, p);
        Assert.Equal(["A.B."], await ReadOnArrestAsync(p.OtherArrestId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_typed_on_the_other_arrest_makes_it_wait_until_the_victims_name_is_marked(bool marked)
    {
        var p = await ProtectingAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, p.OtherArrestId, "Arrest", "Vexley was found beside Harbinger, near the shed."));
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId, marked ? ["Harbinger"] : []);

        if (marked)
            await AssertDestroyedAsync(orderId, p);
        else
            await AssertWaitsAsync(orderId, KeepReport);
    }

    /// <summary>A contact is under the pseudonyms of the reports it is linked to, and of the reports of an arrest it is linked to.</summary>
    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    public async Task A_field_contact_that_shows_the_victim_makes_the_order_wait(string tie)
    {
        var p = await ProtectingAsync();
        var contact = await ContactAsync(p.VictimId);
        await Send(new AcquireFieldContactLockCommand(contact));
        await Send(new LinkFieldContactCommand(contact, tie, tie == InvolvementOwnerTypes.Incident ? p.IncidentId : p.OtherArrestId, "Same evening."));
        await Send(new ReleaseFieldContactLockCommand(contact));
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId);

        await AssertWaitsAsync(orderId, KeepReport, "or take the victim off them.");
        // Under an order that allows a return alone, no person is taken out of a report that stays.
        var order = await GetAsync(orderId);
        await Send(new UpdateCourtOrderCommand(orderId, null, order.Court, order.CauseNumber, order.County, order.SignedOn, order.FinalOn, order.SubjectName!, order.SubjectDateOfBirth,
            order.Authority, ReturnOnly: true));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await AssertWaitsAsync(orderId, "Take the victim off them.");
    }

    /// <summary>To say that the order waits for the sake of a sealed arrest would say that it is there (3.3 D21).</summary>
    [Fact]
    public async Task Whoever_cannot_open_a_sealed_arrest_is_told_nothing_of_it_and_a_custodian_is_asked()
    {
        var p = await ProtectingAsync();
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.VictimId);
        var orderId = await DestroyingAsync(p);
        await SealedAsync((CourtOrders.ArrestRecord, p.OtherArrestId));

        AsCustodian();
        await AssertWaitsAsync(orderId, KeepReport);
        AsClerk();
        await AssertDestroyedAsync(orderId, p);
    }
}
