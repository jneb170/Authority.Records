using System.Text.Json;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A field contact with a victim shown by a pseudonym, among a court order's candidates (the owner's ruling of 24 December 2026): whoever may not see
/// the name is not told by an order that the contact is about its subject, neither in the list, nor on the order's page, nor by what is refused.
/// </summary>
public sealed class CourtOrderHiddenContactTests : FieldContactHarness
{
    private const string VictimName = "Alma Pseudovictim";
    private const string VictimPhone = "9725550144";
    private const string OtherName = "Jordan Sample";

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);

    private void AsHolder() => ActWith(Clerk);

    /// <summary>Works on orders and reads field contacts, and may not see the names behind pseudonyms.</summary>
    private void AsReader() => ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());

    // A day back: the agency (US Central) is still on the previous date for six hours after UTC midnight.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

    /// <summary>An order about <paramref name="subject"/>, with one matter, on a day nothing else happened.</summary>
    private async Task<Guid> LogAsync(string subject) =>
        (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, "County Court at Law No. 9", "CR-2025-00417-EXP", "Example", null, null, subject, null, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]))).Id;

    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid orderId) => (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;
    private async Task<CourtOrderDto> OrderAsync(Guid orderId) => (await Send(new GetCourtOrderQuery(orderId)))!;
    private async Task<FieldContactDto> ViewAsync(Guid contact) => (await Send(new GetFieldContactByIdQuery(contact)))!;

    private Task SetAsideAsync(Guid orderId, Guid contact, string reason = CourtOrders.HandledByHand) =>
        Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.FieldContactRecord, contact)], reason, "The records supervisor sees to it."));

    private static CourtOrderOtherRecordDto? Row(CourtOrderCandidatesDto found, Guid contact) => found.OtherRecords.SingleOrDefault(o => o.RecordId == contact);

    private static void TellsNothingOf(Guid contact, object answer) =>
        Assert.DoesNotContain(contact.ToString(), JsonSerializer.Serialize(answer), StringComparison.OrdinalIgnoreCase);

    /// <summary>The contact of <see cref="FieldContactHarness.VictimAsync"/>, tied to the victim's incident by <paramref name="tie"/> alone.</summary>
    private async Task<(Guid Contact, Guid Incident, Guid Victim, Guid Other)> ContactAsync(string tie = InvolvementOwnerTypes.Incident)
    {
        var (contact, incident, victim, other, _) = await VictimAsync();
        ActWith(Permissions.All.ToHashSet());
        if (tie != InvolvementOwnerTypes.Incident)
        {
            var record = tie == InvolvementOwnerTypes.Arrest ? await ArrestAsync(other) : await CitationAsync();
            await using (var db = CreateDb())
            {
                if (tie == InvolvementOwnerTypes.Arrest)
                    db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident, record, Officer));
                else
                    db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident, record, Officer));
                await db.SaveChangesAsync();
            }
            await LinkAsync(contact, tie, record);
            await UnlinkAsync(contact, InvolvementOwnerTypes.Incident, incident);
        }
        return (contact, incident, victim, other);
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Citation)]
    public async Task A_contact_that_hides_the_orders_subject_is_counted_and_not_shown_whichever_record_ties_it_to_their_report(string tie)
    {
        var (contact, _, victim, _) = await ContactAsync(tie);
        AsHolder();
        var orderId = await LogAsync(VictimName);
        var whole = await CandidatesAsync(orderId);
        var row = Row(whole, contact)!;
        Assert.Equal([victim], row.PersonNameIds);
        Assert.Equal([nameof(FieldContactPersonRole.Contacted)], row.Roles);

        AsReader();
        Assert.True((await ViewAsync(contact)).Persons[0].NameWithheld);
        var found = await CandidatesAsync(orderId);
        TellsNothingOf(contact, found);
        Assert.Equal(whole.UndecidedCount, found.UndecidedCount); // the scope still waits for it
        // Hidden: the contact, and the victim's own report.
        Assert.Equal((2, 2), (found.HiddenCount, found.HiddenUndecidedCount));
    }

    [Fact]
    public async Task Nobody_learns_who_is_on_the_contact_by_trying_to_decide_on_it_under_an_order_about_a_guess()
    {
        var (contact, incident, _, _) = await ContactAsync();
        AsReader();
        var said = new List<string>();
        // The victim, the other person, whom the contact shows, and somebody who is not on it.
        foreach (var subject in new[] { VictimName, OtherName, "Nell Nobody" })
        {
            var orderId = await LogAsync(subject);
            TellsNothingOf(contact, await CandidatesAsync(orderId));
            foreach (var reason in new[] { CourtOrders.HandledByHand, CourtOrders.DifferentPerson })
                said.Add((await RefusedAsync(CourtOrders.PseudonymCode, () => SetAsideAsync(orderId, contact, reason))).Message);
        }
        // As the contact's own page says it: the reader may be unable to open the report that protects them.
        var message = Assert.Single(said.Distinct());
        Assert.StartsWith("Something on this field contact is kept from you.", message, StringComparison.Ordinal);
        Assert.DoesNotContain("victim", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pseudonym", message, StringComparison.OrdinalIgnoreCase);

        // Of the victim's report the refusal speaks as it did, with the contact beside it too.
        var about = await LogAsync(VictimName);
        Assert.StartsWith("A victim on this record's report", (await RefusedAsync(CourtOrders.PseudonymCode, () => Send(new SetAsideCourtOrderCandidatesCommand(
            about, null, [new(CourtOrders.FieldContactRecord, contact), new(CourtOrders.IncidentRecord, incident)], CourtOrders.DifferentPerson)))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_somebody_else_decided_on_the_contact_is_hidden_on_the_order_and_neither_taken_back_nor_confirmed()
    {
        var (contact, incident, _, _) = await ContactAsync();
        AsHolder();
        var orderId = await LogAsync(VictimName);
        await SetAsideAsync(orderId, contact);
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.IncidentRecord, incident)], CourtOrders.DifferentPerson));
        var aside = Assert.Single((await OrderAsync(orderId)).SetAsides, a => a.RecordId == contact);
        Assert.Equal(CourtOrders.HandledByHand, Row(await CandidatesAsync(orderId), contact)!.SetAsideReason);

        AsReader();
        var page = await OrderAsync(orderId);
        TellsNothingOf(contact, page);
        var hidden = Assert.Single(page.SetAsides, a => a.Id == aside.Id);
        Assert.Equal((false, null, null, null, null, null),
            (hidden.Readable, hidden.RecordType, hidden.RecordNumber, hidden.Reason, hidden.Note, hidden.SetAsideByName));
        var found = await CandidatesAsync(orderId);
        TellsNothingOf(contact, found);
        // Hidden: the contact, and the victim's own report, which was set aside as well.
        Assert.Equal((2, 0), (found.HiddenCount, found.HiddenUndecidedCount));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id)));
        Assert.Equal("Record not found.", refused.Message);
        // The scope has no line and rests on the set-aside, so it is declared, and confirmed by the second person, only by who can read it.
        await RefusedAsync("court-order.scope.unreadable", () => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)));
        AsHolder();
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        var scope = Guid.Parse((await OrderAsync(orderId)).ScopeVersion);
        ActAs(Supervisor, AgencyA);
        AsReader();
        await RefusedAsync("court-order.scope.unreadable", () => Send(new ConfirmCourtOrderScopeCommand(orderId, scope)));

        AsHolder();
        await Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id));
        Assert.Equal(GetCourtOrderCandidatesHandler.Undecided, Row(await CandidatesAsync(orderId), contact)!.Decision);
    }

    [Fact]
    public async Task An_order_whose_records_are_all_set_aside_is_closed_only_by_who_is_shown_the_contact()
    {
        var (contact, incident, _, _) = await ContactAsync();
        AsHolder();
        var orderId = await LogAsync(VictimName);
        await Send(new SetAsideCourtOrderCandidatesCommand(
            orderId, null, [new(CourtOrders.FieldContactRecord, contact), new(CourtOrders.IncidentRecord, incident)], CourtOrders.DifferentPerson));
        var close = new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.NoRecords, "Somebody else.");
        AsReader();
        await RefusedAsync("court-order.scope.unreadable", () => Send(close));
        AsHolder();
        await Send(close);
        ActAs(Supervisor, AgencyA);
        AsReader();
        var page = await OrderAsync(orderId);
        Assert.False(page.CloseCanBeConfirmedByCaller);
        await RefusedAsync("court-order.scope.unreadable", () => Send(new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.NoRecords, Guid.Parse(page.Version))));
        AsHolder();
        await Send(new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.NoRecords, Guid.Parse(page.Version)));
    }

    [Fact]
    public async Task A_right_to_true_names_on_one_of_two_linked_reports_does_not_show_the_contact()
    {
        var (contact, _, victim, _, _) = await VictimAsync();
        AsHolder();
        var orderId = await LogAsync(VictimName);
        void AsAuthorOfTheFirst()
        {
            ActAs(Supervisor, AgencyA);
            ActWith(Clerk, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        }
        AsAuthorOfTheFirst();
        Assert.Equal([victim], Row(await CandidatesAsync(orderId), contact)!.PersonNameIds);

        var (another, _) = await ReportOfVictimAsync(SecondSupervisor, victim);
        As(Officer);
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, another);
        AsAuthorOfTheFirst();
        TellsNothingOf(contact, await CandidatesAsync(orderId));
        await RefusedAsync(CourtOrders.PseudonymCode, () => SetAsideAsync(orderId, contact));
    }

    [Fact]
    public async Task A_contact_known_by_the_copy_of_the_victim_alone_is_hidden_deleted_or_not()
    {
        var (_, incident, victim, _) = await ContactAsync();
        Name person;
        await using (var db = CreateDb())
            person = await db.Names.AsNoTracking().SingleAsync(n => n.Id == victim);
        // A stop recorded from a citation keeps the driver's copy with no name record.
        async Task<Guid> ByCopyAsync(bool deleted)
        {
            var contact = TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync(), Officer,
                TestFieldContacts.Named(person, Officer, FieldContactPersonRole.Driver) with { NameId = null });
            var by = new UserModificationContext(Officer);
            contact.AcquireLock(by, TimeSpan.FromMinutes(10));
            contact.AddLink(InvolvementOwnerTypes.Incident, incident, null, by);
            if (deleted)
                contact.SoftDelete(Officer, "Entered twice");
            await using var db = CreateDb();
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
            return contact.Id;
        }
        Guid[] contacts = [await ByCopyAsync(deleted: false), await ByCopyAsync(deleted: true)];

        AsHolder();
        var orderId = await LogAsync(VictimName);
        var whole = await CandidatesAsync(orderId);
        Assert.All(contacts, c => Assert.Equal([nameof(FieldContactPersonRole.Driver)], Row(whole, c)!.Roles));
        AsReader();
        var found = await CandidatesAsync(orderId);
        foreach (var contact in contacts)
        {
            TellsNothingOf(contact, found);
            await RefusedAsync(CourtOrders.PseudonymCode, () => SetAsideAsync(orderId, contact));
        }
        // Whoever may not see deleted contacts is not even shown such a one by its number.
        ActWith(Clerk.Except([Permissions.RecordsPseudonym, Permissions.FieldContactDelete]).ToHashSet());
        TellsNothingOf(contacts[1], await CandidatesAsync(orderId));
    }

    /// <summary>
    /// The search finds it by the victim's citation. To a reader who can't open that citation the contact's page doesn't name it, and an order about the victim
    /// would alone say whose the vehicle is, or whom the pseudonym in a text stands for. The answer is the same for a reader who can, as here.
    /// </summary>
    [Theory]
    [InlineData("vehicle")]
    [InlineData("text")]
    [InlineData("phone")]
    public async Task A_contact_that_hides_only_the_victims_vehicle_or_their_details_is_not_shown_by_the_citation_it_is_linked_to(string kept)
    {
        var (_, incident, victim, other) = await ContactAsync();
        Guid vehicle;
        await using (var db = CreateDb())
            vehicle = (await db.Vehicles.SingleAsync()).Id;
        await Send(new LinkVehiclePersonCommand(vehicle, victim, VehiclePersonRoles.RegisteredOwner, VehiclePersonBases.OwnerStatement));
        var entry = await EntryAsync();
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == other).ExecuteUpdateAsync(n => n.SetProperty(x => x.PrimaryPhone, VictimPhone));
        var contact = (await CreateAsync(kept switch
        {
            "vehicle" => entry with { Vehicles = [new() { PlateNumber = "ABC1234", PlateStateCode = "TX" }] },
            "text" => entry with { Narrative = $"{VictimName} walked past" },
            _ => entry with { Persons = [Named(other)] },
        })).Id;
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, incident);
        var citation = await CitationAsync();
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(c => c.SetProperty(x => x.DefendantNameId, victim));
        await LinkAsync(contact, InvolvementOwnerTypes.Citation, citation);

        AsHolder();
        var orderId = await LogAsync(VictimName);
        Assert.Empty(Row(await CandidatesAsync(orderId), contact)!.PersonNameIds);
        AsReader();
        var view = await ViewAsync(contact);
        Assert.False(view.Persons[0].NameWithheld);
        if (kept == "vehicle")
            Assert.True(view.Vehicles[0].VehicleWithheld);
        else if (kept == "text")
            Assert.Equal("[A.B.] walked past", view.Narrative);
        else
            IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(view), VictimPhone);
        TellsNothingOf(contact, await CandidatesAsync(orderId));
        await RefusedAsync(CourtOrders.PseudonymCode, () => SetAsideAsync(orderId, contact));
    }

    /// <summary>1.27, D26: whoever may read the contact may be unable to open the report, and is not to learn of the victim on it by what is kept from them here.</summary>
    [Fact]
    public async Task A_contact_that_hides_nobody_is_listed_and_decided_whatever_report_it_is_linked_to()
    {
        var (_, incident, _, other) = await ContactAsync();
        var contact = (await CreateAsync(Named(other, FieldContactPersonRole.Driver))).Id;
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, incident);

        AsReader();
        Assert.False((await ViewAsync(contact)).Persons[0].NameWithheld);
        var orderId = await LogAsync(OtherName);
        var row = Row(await CandidatesAsync(orderId), contact)!;
        Assert.Equal([other], row.PersonNameIds);
        Assert.Equal([nameof(FieldContactPersonRole.Driver)], row.Roles);
        await SetAsideAsync(orderId, contact);
        var aside = Assert.Single((await OrderAsync(orderId)).SetAsides);
        Assert.Equal((true, contact), (aside.Readable, aside.RecordId));
        Assert.Equal(GetCourtOrderCandidatesHandler.SetAside, Row(await CandidatesAsync(orderId), contact)!.Decision);
        await Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id));
    }
}
