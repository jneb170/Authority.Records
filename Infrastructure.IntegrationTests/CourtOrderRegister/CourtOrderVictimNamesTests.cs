using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Application.Restrictions;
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
    private const string Uncovers = "This report keeps a victim's name or details from other records that stay.";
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
        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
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

    /// <summary>A telephone that only the report on the order copied is shown once it is gone, whatever else protects the victim's name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_detail_that_only_the_destroyed_report_knows_makes_the_order_wait_though_another_report_keeps_the_name(bool marked)
    {
        var p = await ProtectingAsync();
        await using (var db = CreateDb())
        {
            var entry = await db.NameInvolvements.SingleAsync(n => n.OwnerId == p.IncidentId && n.NameId == p.VictimId);
            db.Entry(entry.Snapshot!).Property(s => s.Phone).CurrentValue = "972-555-0188";
            await db.SaveChangesAsync();
        }
        var second = await CreateIncidentAsync();
        await WithoutTextAsync(second);
        await Send(new LinkArrestToIncidentCommand(p.OtherArrestId, second));
        await ProtectAsync(second, p.VictimId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, p.OtherArrestId, "Arrest", "Harbinger can be reached at 972-555-0188."));
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId, marked ? ["972-555-0188"] : []);

        if (marked)
            await AssertDestroyedAsync(orderId, p);
        else
            await AssertWaitsAsync(orderId, KeepReport);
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

    /// <summary>A contact on the other's arrest alone is joined to nothing that goes, so the clerk is shown none of it: the order reads it itself.</summary>
    [Theory]
    [InlineData("Odalys Harbinger was in the shed.")]
    [InlineData("She gave her date of birth as 02/03/1971.")]
    public async Task What_was_typed_on_a_contact_that_nobody_is_asked_to_read_makes_the_order_wait(string typed)
    {
        var p = await ProtectingAsync();
        var third = await CreateNameAsync("Quillon", "Tamsin", new DateTime(1988, 4, 4));
        var contact = await TiedAsync(third, InvolvementOwnerTypes.Arrest, p.OtherArrestId);
        await TypeOnAsync(contact, typed);
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId);

        await AssertWaitsAsync(orderId, KeepReport, "or take the victim off them.");
        await TypeOnAsync(contact, "Spoke for twelve minutes");
        await AssertDestroyedAsync(orderId, p);
    }

    [Fact]
    public async Task A_name_marked_on_a_contact_of_the_report_holds_nothing()
    {
        var p = await ProtectingAsync();
        var third = await CreateNameAsync("Quillon", "Tamsin", new DateTime(1988, 4, 4));
        await TypeOnAsync(await TiedAsync(third, InvolvementOwnerTypes.Incident, p.IncidentId), "Harbinger was in the shed.");
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId, "Harbinger");

        await AssertDestroyedAsync(orderId, p);
    }

    [Fact]
    public async Task A_contact_with_the_victims_vehicle_makes_the_order_wait()
    {
        var p = await ProtectingAsync();
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2004, MakeCode = "HOND", Model = "Accord", StyleCode = "4D", PrimaryColorCode = "SIL",
        }))).Id;
        await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, p.IncidentId, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null, new ReportVehicleFactsInput { OwnerNameId = p.VictimId }));
        var third = await CreateNameAsync("Quillon", "Tamsin", new DateTime(1988, 4, 4));
        await TiedAsync(third, InvolvementOwnerTypes.Arrest, p.OtherArrestId, new FieldContactVehicleInput { VehicleId = vehicle, Snapshot = await CopyOfAsync(vehicle) });
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId);

        await AssertWaitsAsync(orderId, KeepReport, "or take the victim off them.");
    }

    /// <summary>The report stays, but the arrest was all that put the contact under its pseudonyms.</summary>
    [Fact]
    public async Task An_order_that_removes_the_only_arrest_tying_a_contact_to_the_report_waits()
    {
        var p = await ProtectingAsync();
        var contact = await TiedAsync(p.VictimId, InvolvementOwnerTypes.Arrest, p.ArrestId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, p.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, p.IncidentId, p.PersonId);
        // The search proposes the contact as one of the person's other records, which no line can carry.
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.FieldContactRecord, contact)], CourtOrders.HandledByHand, "Told the court."));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
        Assert.Contains("This arrest keeps a victim's name or details from a field contact that stays. Take the victim off it.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Victim, refused.Message, StringComparison.OrdinalIgnoreCase);

        // With a link of its own to the report, the contact stays under it.
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, p.IncidentId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
    }

    /// <summary>Somebody else's street can be called what the victim is: their contact shows it whole today, so there is nothing to uncover.</summary>
    [Theory]
    [InlineData("12 Harbinger St, Plano, TX 75023", false)]
    [InlineData("Shed behind Odalys Harbinger's house, Plano, TX 75023", true)]
    public async Task An_address_copied_on_a_contact_holds_the_order_only_where_its_screen_replaces_it(string address, bool waits)
    {
        var p = await ProtectingAsync();
        var third = await CreateNameAsync("Quillon", "Tamsin", new DateTime(1988, 4, 4));
        var contact = await TiedAsync(third, InvolvementOwnerTypes.Arrest, p.OtherArrestId);
        await using (var db = CreateDb())
        {
            var on = await db.FieldContacts.SingleAsync(c => c.Id == contact);
            db.Entry(on.Persons.Single().Snapshot!).Property(s => s.Address).CurrentValue = address;
            await db.SaveChangesAsync();
        }
        var orderId = await DestroyingAsync(p);
        await ReadTextsAsync(orderId);

        if (waits)
            await AssertWaitsAsync(orderId, KeepReport, "or take the victim off them.");
        else
            await AssertDestroyedAsync(orderId, p);
    }

    /// <summary>
    /// Somebody arrested on a report can be a protected victim on it as well (a dual arrest). An order that takes them out of it takes their pseudonym with the entry as
    /// a victim, and another arrest on that report, which stays under it, would then show their name.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Taking_a_protected_victims_entry_off_a_report_waits_while_another_arrest_shows_them(bool typed)
    {
        var p = await ProtectingAsync();
        await ProtectAsync(p.IncidentId, p.PersonId);
        var listed = Guid.Empty;
        if (typed)
            await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, p.OtherArrestId, "Arrest", "Vexley was found beside Quillfeather, near the shed."));
        else
            listed = await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.PersonId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, p.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, p.IncidentId, p.PersonId, await EntriesAsync(p));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.Contains("This line takes a victim's entry off the report, which keeps their name or details from other records that stay. Leave that entry on the report, "
            + "put those records on the order, or take the victim off them.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Quillfeather", refused.Message, StringComparison.OrdinalIgnoreCase);

        if (typed)
            return;
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, listed));
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Equal(p.VictimId, Assert.Single(await db.VictimPseudonyms.IgnoreQueryFilters().ToListAsync()).NameId);
    }

    /// <summary>With their entry as a victim left on the report, their pseudonym stays, and so does what it keeps.</summary>
    [Fact]
    public async Task Taking_a_protected_victim_off_a_report_as_an_offender_alone_holds_nothing()
    {
        var p = await ProtectingAsync();
        await PutOnReportAsync(p.IncidentId, p.PersonId, "Suspect");
        await ProtectAsync(p.IncidentId, p.PersonId);
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.PersonId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, p.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, p.IncidentId, p.PersonId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Equal(2, await db.VictimPseudonyms.CountAsync());
    }

    [Fact]
    public async Task A_victim_who_stays_protected_on_the_cleared_report_holds_nothing()
    {
        var p = await ProtectingAsync();
        await ProtectAsync(p.IncidentId, p.PersonId);
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.VictimId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, p.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, p.IncidentId, p.PersonId, await EntriesAsync(p));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);
    }

    /// <summary>Somebody listed twice can have a pseudonym on each entry: taking one entry off leaves them protected, whichever came first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Taking_one_of_two_protected_entries_off_a_report_holds_nothing(bool witnessFirst)
    {
        var p = await ProtectingAsync();
        var witness = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, p.IncidentId, p.PersonId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        Task ProtectWitnessAsync() => Send(new RecordVictimPseudonymCommand(witness, "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        if (witnessFirst)
        {
            await ProtectWitnessAsync();
            await ProtectAsync(p.IncidentId, p.PersonId);
        }
        else
        {
            await ProtectAsync(p.IncidentId, p.PersonId);
            await ProtectWitnessAsync();
        }
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.PersonId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, p.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, p.IncidentId, p.PersonId, witness);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);
    }

    private async Task<Guid[]> EntriesAsync(Protecting p)
    {
        await using var db = CreateDb();
        return await db.NameInvolvements.Where(n => n.OwnerId == p.IncidentId && n.NameId == p.PersonId).Select(n => n.Id).ToArrayAsync();
    }

    /// <summary>A closure that is no seal is no secret that anything stands in the way, only what does.</summary>
    [Fact]
    public async Task A_sensitive_arrest_holds_the_order_and_is_not_named_to_who_cannot_open_it()
    {
        var p = await ProtectingAsync();
        await ListAsync(InvolvementOwnerTypes.Arrest, p.OtherArrestId, p.VictimId);
        var orderId = await DestroyingAsync(p);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, p.OtherArrestId, RestrictionCategories.Sensitive, "Informant."));
        await using (var db = CreateDb()) // the reason is a text of a record that stays
            await db.Database.ExecuteSqlRawAsync("UPDATE \"RecordRestrictionLedger\" SET \"Reason\" = ''");
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Where(permission => permission != Permissions.RestrictedSensitive).ToHashSet());

        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.Contains("Something stands in its way.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("victim", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("arrest", refused.Message.Replace("nothing was deleted", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<Guid> TiedAsync(Guid nameId, string tie, Guid recordId, params FieldContactVehicleInput[] vehicles)
    {
        var place = await CreateLocationAsync("Oak " + Guid.NewGuid().ToString("N")[..6]);
        await using var db = CreateDb();
        var contact = new FieldContactFactory().Create(JurisdictionId, AgencyA, new FieldContactDetails
        {
            Kind = FieldContactKind.Detention,
            ReasonId = Guid.NewGuid(),
            ContactedAt = AgencyLocalTime.FromLocal(
                DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-2).AddHours(10), DateTimeKind.Unspecified), TimeZoneInfo.Utc),
            LocationId = place,
            LegalBasis = "Matched the broadcast description",
            Narrative = "Spoke for twelve minutes",
            Persons = [TestFieldContacts.Named(await NameAsync(nameId), UserA)],
            Vehicles = vehicles,
        }, UserA);
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        await LinkAsync(contact.Id, tie, recordId);
        return contact.Id;
    }

    private async Task LinkAsync(Guid contactId, string tie, Guid recordId)
    {
        await Send(new AcquireFieldContactLockCommand(contactId));
        await Send(new LinkFieldContactCommand(contactId, tie, recordId, "Same evening."));
        await Send(new ReleaseFieldContactLockCommand(contactId));
    }

    private async Task<ReportVehicleSnapshot> CopyOfAsync(Guid vehicleId)
    {
        await using var db = CreateDb();
        return ReportVehicleSnapshot.Of(await db.Vehicles.SingleAsync(v => v.Id == vehicleId), null, UserA);
    }

    private async Task TypeOnAsync(Guid contactId, string typed)
    {
        await using var db = CreateDb();
        var contact = await db.FieldContacts.SingleAsync(c => c.Id == contactId);
        db.Entry(contact).Property(c => c.Narrative).CurrentValue = typed;
        await db.SaveChangesAsync();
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
