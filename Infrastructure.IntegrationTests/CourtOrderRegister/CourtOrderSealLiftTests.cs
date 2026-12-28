using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Lifting an order that sealed (roadmap 1.20 PR 7b-2; decisions D20 and D21 and amendments B7, B11 and B15 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): by custodians of records alone; the seal comes off but where another order still holds it; the
/// names get back what the seal emptied and the description its record gave, and nothing that a record still sealed would tell.
/// </summary>
public sealed class CourtOrderSealLiftTests : CourtOrderSealHarness
{
    public CourtOrderSealLiftTests() => AsCustodian();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<IAuditOrigin, WebOrigin>();
    }

    private sealed class WebOrigin : IAuditOrigin
    {
        public const string Address = "198.51.100.7";
        public string Source => AuditSources.Web;
        public string? ClientAddress => Address;
        public string? SessionId => "sid-42";
    }

    [Fact]
    public async Task A_lift_takes_the_seal_off_touches_nothing_else_of_the_records_and_the_order_stays_the_custodians()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await DeliverOutboxAsync();
        var before = (Arrest: await RowAsync("Arrests", r.ArrestId), Incident: await RowAsync("Incidents", r.IncidentId));
        AsClerk();
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Null(await Send(new GetNameByIdQuery(r.NameId))); // on sealed records alone, the name is closed with them
        AsCustodian();
        var started = DateTime.UtcNow;

        await LiftSealAsync(orderId);

        Assert.Equal((None, None, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId), await MarksOfAsync(caseId)));
        // The record itself is as it was, its version too (D31).
        Assert.Equal((before.Arrest, before.Incident), (await RowAsync("Arrests", r.ArrestId), await RowAsync("Incidents", r.IncidentId)));
        var order = await OrderInDbAsync(orderId);
        Assert.True(order is { IsLifted: true, Status: CourtOrders.CarriedOut });
        Assert.Equal((VacatedSeal, UserA, Supervisor), (order.Lift!.Authority, order.Lift.AskedByUserId, order.Lift.ConfirmedByUserId));
        // The journal says that the order was lifted, in an entry of the order's own, complete.
        var lifted = Assert.Single(await JournalAsync(), e => e.Disposition == CourtOrderJournalEntry.Lifted);
        Assert.Equal((order.Lift.JournalEntryId, orderId, true), (lifted.Id, lifted.LineId, lifted.CompletedAtUtc is not null));

        await using (var db = CreateDb())
        {
            // No event and no audit row says which records the order reached (D21, D31, B15 c).
            var said = await db.OutboxMessages.IgnoreQueryFilters().Where(m => m.OccurredOnUtc >= started).ToListAsync();
            Assert.NotEmpty(said);
            Assert.All(said, m => Assert.Equal(orderId, m.AggregateId));
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.OccurredOnUtc >= started && a.Category == AuditCategories.Change).ToListAsync();
            Assert.All(rows, a => Assert.DoesNotContain(new[] { r.ArrestId, r.IncidentId, caseId, r.NameId },
                id => $"{a.AggregateId} {a.Payload} {a.Message}".Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)));
        }

        // The records are everybody's again who could open them before. The order is not (B11): it says that there was a seal.
        AsClerk();
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        Assert.NotNull(await Send(new GetNameByIdQuery(r.NameId)));
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
        AsCustodian();
        Assert.NotNull((await GetAsync(orderId)).Lift!.LiftedAtUtc);

        // The check at every start finds nothing to do, and hides nothing.
        var report = await CheckAsync();
        Assert.Equal((0, 0, false), (report.Unresolved, report.Held, report.NeedsAttention));
        Assert.Equal((None, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        Assert.Empty(await RowsOfTheCheckAsync());
    }

    [Fact]
    public async Task Only_custodians_of_records_lift_a_seal_two_of_them_or_one_where_the_agency_lets_the_same_person_confirm()
    {
        var r = await ArrestAsync();
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        // To anybody else the order is not there, whatever they ask of it.
        AsClerk();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal)));
        AsCustodian();
        await Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal));
        var version = Guid.Parse((await GetAsync(orderId)).Version);
        AsClerk();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CancelCourtOrderLiftCommand(orderId, null)));
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));

        // Whoever asked does not confirm, unless the agency allows it (D20, D32).
        AsCustodian();
        Assert.Equal("court-order.second-person", (await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        await Send(new CancelCourtOrderLiftCommand(orderId, null));
        Assert.Null((await OrderInDbAsync(orderId)).Lift);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderConfirmation, CourtOrders.SameUserMayConfirm));
        await Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal));
        await Send(new ConfirmCourtOrderLiftCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version)));
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        // Lifted once, for good: a later order of the court is a new order.
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal)))).Code);
    }

    [Fact]
    public async Task Nothing_is_lifted_while_the_read_models_are_rebuilt_or_when_the_journal_cannot_be_written()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(orderId);
        await CarryOutAsync(orderId);
        await Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal));
        var version = Guid.Parse((await GetAsync(orderId)).Version);
        ActAs(Supervisor, AgencyA);

        using (RebuildReadModelsHandler.Begin(JurisdictionId))
            Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        Executor.JournalFails = new IOException("No space left on device");
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)));
        Executor.JournalFails = null;

        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        var order = await OrderInDbAsync(orderId);
        Assert.False(order.IsLifted);
        Assert.Equal(Fbi, Assert.Single(Assert.Single(order.ScopeLines).NameFields).Kept);

        await Send(new ConfirmCourtOrderLiftCommand(orderId, version));
        Assert.Equal((None, Fbi), (await MarksOfAsync(r.ArrestId), (await NameAsync(r.NameId)).FbiNumber));
    }

    /// <summary>The seal comes off a record only when no other order in force keeps it there (B11).</summary>
    [Fact]
    public async Task A_record_that_another_order_still_seals_stays_sealed_until_that_order_is_lifted_too()
    {
        var r = await ArrestAsync();
        var first = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var second = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(first);
        await CarryOutAsync(second);

        await LiftSealAsync(first);

        Assert.Equal((Sealed, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        Assert.True((await OrderInDbAsync(first)).IsLifted);
        AsClerk();
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(r.IncidentId)));
        AsCustodian();
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));

        await LiftSealAsync(second);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task A_seal_comes_off_and_whatever_else_restricts_the_record_stays_on_it()
    {
        var r = await ArrestAsync();
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await using (var db = CreateDb())
        {
            var mark = await db.Set<RestrictedRecord>().IgnoreQueryFilters().SingleAsync(m => m.RecordId == r.ArrestId);
            mark.Set(mark.Flags | RecordRestrictions.Nondisclosed, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        await LiftSealAsync(orderId);

        Assert.Equal(RecordRestrictions.Nondisclosed, await MarksOfAsync(r.ArrestId));
    }

    // ---- What the names on the record get back (B7) ----

    [Fact]
    public async Task A_lift_puts_back_what_the_seal_emptied_where_nothing_was_entered_since()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi, local: "L-4471", method: "Enters by the back window.");
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal((null, null, null), ((await NameAsync(r.NameId)).FbiNumber, (await NameAsync(r.NameId)).LocalNumber, (await NameAsync(r.NameId)).ModusOperandi));
        // The agency gave the person a local number again since.
        await SetNameFieldsAsync(r.NameId, fbi: null, local: "L-9000");
        await Send(new AcquireNameLockCommand(r.NameId)); // somebody has the name open, with the empty number on their form
        var version = (await NameAsync(r.NameId)).ContentVersion;

        await LiftSealAsync(orderId);

        var name = await NameAsync(r.NameId);
        Assert.Equal((Fbi, "L-9000", "Enters by the back window."), (name.FbiNumber, name.LocalNumber, name.ModusOperandi));
        // Their form is refused when it saves: the lock is gone, and the version is another.
        Assert.Null(name.LockedByUserId);
        Assert.NotEqual(version, name.ContentVersion);
        await using (var db = CreateDb())
            Assert.Equal(Fbi, (await db.NameReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == r.NameId)).FbiNumber);
        // The order keeps nothing of the name any more, and the journal never held a value.
        Assert.Empty(Assert.Single((await OrderInDbAsync(orderId)).ScopeLines).NameFields);
        Assert.All(await JournalAsync(), e => Assert.DoesNotContain(Fbi, e.Content));
    }

    /// <summary>
    /// A number that can tell of a booking is not put back on a person whom a record still sealed names: the order that seals it keeps the value in turn,
    /// as if its custodian had cleared it, and puts it back when it is lifted.
    /// </summary>
    [Fact]
    public async Task What_a_lifted_order_kept_goes_to_the_order_that_still_seals_a_record_of_the_same_person()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var contact = await ContactAsync(r.NameId);
        var ofArrest = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(ofArrest);
        await CarryOutAsync(ofArrest);
        var ofContact = await SealedAsync((CourtOrders.FieldContactRecord, contact));
        Assert.Empty(Assert.Single((await OrderInDbAsync(ofContact)).ScopeLines).NameFields);

        await LiftSealAsync(ofArrest);

        Assert.Equal((None, Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        Assert.Empty(Assert.Single((await OrderInDbAsync(ofArrest)).ScopeLines).NameFields);
        var kept = Assert.Single(Assert.Single((await OrderInDbAsync(ofContact)).ScopeLines).NameFields);
        Assert.Equal((r.NameId, CourtOrders.NameFbiNumber, Fbi), (kept.NameId, kept.Field, kept.Kept));

        await LiftSealAsync(ofContact);
        Assert.Equal(Fbi, (await NameAsync(r.NameId)).FbiNumber);
        Assert.Empty(Assert.Single((await OrderInDbAsync(ofContact)).ScopeLines).NameFields);
    }

    [Fact]
    public async Task A_value_the_other_order_keeps_already_is_the_later_one_and_what_the_lifted_order_kept_gives_way()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var contact = await ContactAsync(r.NameId);
        var ofArrest = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(ofArrest);
        await CarryOutAsync(ofArrest);
        // Entered again since, and cleared by the second order.
        await SetNameFieldsAsync(r.NameId, "881200PA4");
        var ofContact = await SealingAsync((CourtOrders.FieldContactRecord, contact));
        await ClearEveryNameFieldAsync(ofContact);
        await CarryOutAsync(ofContact);

        await LiftSealAsync(ofArrest);
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        Assert.Equal("881200PA4", Assert.Single(Assert.Single((await OrderInDbAsync(ofContact)).ScopeLines).NameFields).Kept);

        await LiftSealAsync(ofContact);
        Assert.Equal("881200PA4", (await NameAsync(r.NameId)).FbiNumber);
    }

    /// <summary>Whichever is lifted first, the later of the values is the one that is left: an older one never takes its place, and it is never dropped for one.</summary>
    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public async Task Of_what_several_orders_kept_of_one_field_the_latest_goes_back_in_whatever_order_they_are_lifted(params int[] liftedAs)
    {
        var r = await ArrestAsync();
        var orders = new List<Guid>();
        foreach (var (record, value) in new (Func<Task<(string, Guid)>>, string)[]
                 {
                     (async () => (CourtOrders.FieldContactRecord, await ContactAsync(r.NameId)), Fbi),
                     (() => Task.FromResult((CourtOrders.ArrestRecord, r.ArrestId)), "881200PA4"),
                     (async () => (CourtOrders.FieldContactRecord, await ContactAsync(r.NameId)), "990315TX7"),
                 })
        {
            // Entered again since the order before it, and emptied by this one.
            await SetNameFieldsAsync(r.NameId, value);
            var orderId = await SealingAsync(await record());
            await ClearEveryNameFieldAsync(orderId);
            await CarryOutAsync(orderId);
            orders.Add(orderId);
        }

        foreach (var at in liftedAs)
        {
            Assert.Null((await NameAsync(r.NameId)).FbiNumber); // a record still sealed names the person
            await LiftSealAsync(orders[at]);
        }

        Assert.Equal("990315TX7", (await NameAsync(r.NameId)).FbiNumber);
        foreach (var orderId in orders)
            Assert.All((await OrderInDbAsync(orderId)).ScopeLines, l => Assert.Empty(l.NameFields));
    }

    /// <summary>An order of agency B that seals a field contact there of the same person: a name record is the jurisdiction's.</summary>
    private async Task<(Guid OrderId, Guid ContactId)> SealedInAgencyBAsync(Guid nameId, bool clear = false)
    {
        var place = await CreateLocationAsync("Oak " + Guid.NewGuid().ToString("N")[..6]);
        Guid contactId;
        await using (var db = CreateDb())
        {
            var contact = TestFieldContacts.New(JurisdictionId, AgencyB, place, UserB, TestFieldContacts.Named(await NameAsync(nameId), UserB));
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
            contactId = contact.Id;
        }
        ActAs(UserB, AgencyB);
        var orderId = await SealingAsync((CourtOrders.FieldContactRecord, contactId));
        if (clear)
            await ClearEveryNameFieldAsync(orderId);
        await CarryOutAsync(orderId);
        AsCustodian();
        return (orderId, contactId);
    }

    /// <summary>The lift that was asked for, confirmed by a custodian of agency A who has done nothing else.</summary>
    private async Task<Guid> ConfirmedByAnotherAsync(Guid orderId)
    {
        var version = Guid.Parse((await GetAsync(orderId)).Version);
        var custodian = Guid.NewGuid();
        ActAs(custodian, AgencyA);
        await Send(new ConfirmCourtOrderLiftCommand(orderId, version));
        AsCustodian();
        return custodian;
    }

    private async Task LiftInAgencyBAsync(Guid orderId)
    {
        ActAs(UserB, AgencyB);
        await Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal));
        var version = Guid.Parse((await GetAsync(orderId)).Version);
        ActAs(Supervisor, AgencyB);
        await Send(new ConfirmCourtOrderLiftCommand(orderId, version));
        AsCustodian();
    }

    /// <summary>
    /// The agencies of a jurisdiction share the name records, so a number put back is read by all of them: while another agency's order seals a record of the
    /// person, that order keeps it.
    /// </summary>
    [Fact]
    public async Task What_a_lifted_order_kept_goes_to_another_agencys_order_that_still_seals_a_record_of_the_same_person()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var ofA = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(ofA);
        await CarryOutAsync(ofA);
        var (ofB, contactId) = await SealedInAgencyBAsync(r.NameId);
        var lastChanged = (await OrderInDbAsync(ofB)).ModifiedBy;
        Assert.NotNull(lastChanged);

        await Send(new LiftCourtOrderCommand(ofA, null, VacatedSeal));
        var custodianOfA = await ConfirmedByAnotherAsync(ofA);

        Assert.Equal((None, Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contactId)));
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        var taker = await OrderInDbAsync(ofB);
        Assert.Equal((Fbi, lastChanged), (Assert.Single(Assert.Single(taker.ScopeLines).NameFields).Kept, taker.ModifiedBy));
        // What the lift wrote on agency B's order is in agency B's audit trail, and names nobody: not the person, and not who lifted what, or from where.
        await using (var db = CreateDb())
        {
            var taken = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == ofB && a.Message!.Contains("took over")).ToListAsync());
            Assert.Equal(AgencyB, taken.AgencyId);
            Assert.DoesNotContain(Fbi, taken.Payload + taken.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(r.NameId.ToString(), taken.Payload + taken.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal((null, null, null, null, AuditSources.System), (taken.UserId, taken.UserDisplayName, taken.ClientAddress, taken.SessionId, taken.Source));
            // Agency A's own trail says who and from where, of the same request.
            var lifted = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == ofA && a.Message!.EndsWith(": lifted.")).ToListAsync());
            Assert.Equal((AgencyA, custodianOfA, WebOrigin.Address, taken.CorrelationId), (lifted.AgencyId, lifted.UserId, lifted.ClientAddress, lifted.CorrelationId));
            Assert.NotNull(taken.CorrelationId);
            Assert.DoesNotContain(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AgencyId == AgencyB).ToListAsync(),
                a => JsonSerializer.Serialize(a).Contains(custodianOfA.ToString(), StringComparison.OrdinalIgnoreCase));
        }

        await LiftInAgencyBAsync(ofB);
        Assert.Equal((Fbi, None), ((await NameAsync(r.NameId)).FbiNumber, await MarksOfAsync(contactId)));
    }

    /// <summary>Within one agency the trail says who: the row of the order that took over names whoever lifted the other. Nobody edited that order all the same.</summary>
    [Fact]
    public async Task What_an_order_of_the_same_agency_takes_over_is_told_with_who_lifted_the_other()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var contact = await ContactAsync(r.NameId);
        var lifted = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(lifted);
        await CarryOutAsync(lifted);
        var takes = await SealedAsync((CourtOrders.FieldContactRecord, contact));
        var lastChanged = (await OrderInDbAsync(takes)).ModifiedBy;

        await Send(new LiftCourtOrderCommand(lifted, null, VacatedSeal));
        var custodian = await ConfirmedByAnotherAsync(lifted);

        await using var db = CreateDb();
        var taken = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == takes && a.Message!.Contains("took over")).ToListAsync());
        Assert.Equal((AgencyA, custodian, WebOrigin.Address, AuditSources.Web), (taken.AgencyId, taken.UserId, taken.ClientAddress, taken.Source));
        Assert.Equal(lastChanged, (await OrderInDbAsync(takes)).ModifiedBy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_what_two_agencies_orders_kept_of_one_field_the_later_goes_back_whichever_is_lifted_first(bool earlierFirst)
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var ofA = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(ofA);
        await CarryOutAsync(ofA);
        // Entered again since, and emptied by the custodian of agency B.
        await SetNameFieldsAsync(r.NameId, "881200PA4");
        var (ofB, _) = await SealedInAgencyBAsync(r.NameId, clear: true);

        await (earlierFirst ? LiftSealAsync(ofA) : LiftInAgencyBAsync(ofB));
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        await (earlierFirst ? LiftInAgencyBAsync(ofB) : LiftSealAsync(ofA));

        Assert.Equal("881200PA4", (await NameAsync(r.NameId)).FbiNumber);
    }

    [Fact]
    public async Task No_value_that_a_seal_took_off_a_name_is_in_the_audit_trail_the_outbox_or_the_journal()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi, local: "LOC-77812", method: "Pries rear doors with a tyre iron");
        var contact = await ContactAsync(r.NameId);
        var one = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(one);
        await CarryOutAsync(one);
        var two = await SealedAsync((CourtOrders.FieldContactRecord, contact));
        await LiftSealAsync(one);
        await LiftSealAsync(two);
        Assert.Equal(Fbi, (await NameAsync(r.NameId)).FbiNumber);
        await using var db = CreateDb();
        var texts = (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Select(a => JsonSerializer.Serialize(a))
            .Concat((await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Select(m => JsonSerializer.Serialize(m)))
            .Concat((await JournalAsync()).Select(j => j.Content)).ToList();
        Assert.NotEmpty(texts);
        foreach (var value in new[] { Fbi, "LOC-77812", "tyre iron" })
            Assert.DoesNotContain(texts, t => t.Contains(value, StringComparison.OrdinalIgnoreCase));
        var ofOrders = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == one || a.AggregateId == two).ToListAsync();
        foreach (var id in new[] { r.ArrestId, contact, r.NameId })
            Assert.DoesNotContain(ofOrders, a => JsonSerializer.Serialize(a).Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    // ---- The description a record gave (B11) ----

    [Fact]
    public async Task A_lift_gives_the_name_the_description_its_record_gave_and_none_that_a_record_still_sealed_gave()
    {
        var r = await ArrestAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-60), 72, 170, null, null, null, InvolvementOwnerTypes.Incident, r.IncidentId));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        async Task<(int? Height, int? Weight)> ShownAsync() => ((await NameAsync(r.NameId)).HeightInches, (await NameAsync(r.NameId)).WeightLbs);
        var ofArrest = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var ofReport = await SealedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        Assert.Equal((70, 160), await ShownAsync());

        // The report is open again; the arrest, which gave the newest description, is not.
        await LiftSealAsync(ofReport);
        Assert.Equal((72, 170), await ShownAsync());

        await LiftSealAsync(ofArrest);
        Assert.Equal((71, 185), await ShownAsync());
    }

    [Fact]
    public async Task A_description_recorded_since_the_seal_that_is_newer_than_the_records_stays_what_the_name_shows()
    {
        var r = await ArrestAsync();
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-2), 73, 190, null, null, null));
        var version = (await NameAsync(r.NameId)).ContentVersion;

        await LiftSealAsync(orderId);

        var name = await NameAsync(r.NameId);
        Assert.Equal((73, 190, version), (name.HeightInches, name.WeightLbs, name.ContentVersion));
    }
}
