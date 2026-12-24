using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.ProtectionOrders.Queries;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The person's other records (roadmap 1.20 and 3.3, PR 3b; the Out of Scope list of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): warrants on the person and protection orders naming them are
/// listed beside the candidates, each to the readers of its own module, counted for everyone else, never a scope line, and
/// decided by a set-aside, "handled by hand" among the reasons, before the scope is declared.
/// </summary>
public sealed class CourtOrderOtherRecordTests : MasterIndexHarness
{
    private const string SubjectName = "Marlowe Quillfeather";
    private static readonly DateTime SubjectBirth = new(1990, 4, 12);

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);
    private static readonly Guid Supervisor = Guid.NewGuid();

    public CourtOrderOtherRecordTests() => ActWith(Clerk);

    // A day back: the agency (US Central) is still on the previous date for six hours after UTC midnight.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

    private Task<LoggedCourtOrder> LogAsync() =>
        Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, "County Court at Law No. 9", "CR-2025-00417-EXP", "Example", null, null, SubjectName,
            DateOnly.FromDateTime(SubjectBirth), null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]));

    private async Task<Guid> ArrestOfAsync(Guid nameId, DateTime arrestedAt)
    {
        await Send(new CreateArrestCommand(nameId, arrestedAt, [], $"AR-{Guid.NewGuid():N}"[..14]));
        await using var read = CreateDb();
        return await read.Arrests.Where(a => a.NameId == nameId && a.ArrestedAt == arrestedAt).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> WarrantOnAsync(Guid subject, int issuedDaysAgo = 10)
    {
        var options = await Send(new GetWarrantOptionsQuery());
        var created = await Send(new CreateWarrantCommand(new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id,
            WarrantNumber = "MC-" + Guid.NewGuid().ToString("N")[..8],
            CourtCaseNumber = "C-118-2026",
            IssuingCourtName = "Springfield Municipal Court",
            IssuedOn = Today.AddDays(-issuedDaysAgo),
            ReceivedOn = Today.AddDays(-issuedDaysAgo + 1),
            SubjectNameId = subject,
            SubjectNameAsOnWarrant = "QUILLFEATHER, MARLOWE",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Failure to appear (traffic)", 1, "5015", "C-118-2026")],
            BondKind = WarrantBondKind.Amount,
            BondAmount = 425m,
            BondTypeId = options.BondTypes.Single(b => b.Value == "Cash").Id,
            CautionIds = [],
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "Within the county only",
        }));
        return created.Id;
    }

    private async Task<Guid> ProtectionOrderAsync(Guid restrained, Guid protectedPerson)
    {
        var options = await Send(new GetProtectionOrderOptionsQuery());
        var details = new ProtectionOrderDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasProtectionOrderTypes.EmergencyProtection).Id,
            IssuingCourtName = "Magistrate, Precinct 2",
            CourtCaseNumber = "MAG-2026-0100",
            IssuedOn = Today.AddDays(-2),
            ReceivedOn = Today,
            ReceivedFrom = ProtectionOrderSource.Magistrate,
            Parties =
            [
                new(null, ProtectionOrderPartyRole.Restrained, restrained),
                new(null, ProtectionOrderPartyRole.Protected, protectedPerson),
            ],
            Conditions = [new(options.Conditions.Single(c => c.Value == NcicProtectionOrderConditions.StayAway).Id, ConditionAppliesTo.RestrainedPerson, "500 feet")],
            Places = [],
        };
        var order = await Send(new CreateProtectionOrderCommand(details,
            new ProtectionOrderExpiry(ProtectionOrderExpiryKind.Date, details.IssuedOn.AddDays(75))));
        return order.Id;
    }

    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid orderId) => (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;

    private static DateTime DaysAgo(int days) => DateTime.UtcNow.Date.AddDays(-days).AddHours(10);

    [Fact]
    public async Task The_persons_warrants_and_protection_orders_are_listed_beside_the_candidates_and_decided_before_the_scope()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var victim = await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6));
        var stranger = await CreateNameAsync("Brackenridge", "Ottoline", new DateTime(1960, 2, 2));
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var warrant = await WarrantOnAsync(person);
        var restraining = await ProtectionOrderAsync(person, victim);
        var protecting = await ProtectionOrderAsync(stranger, person);
        // Records that do not name the person are not proposed.
        var strangersWarrant = await WarrantOnAsync(stranger);
        var strangersOrder = await ProtectionOrderAsync(stranger, victim);

        var logged = await LogAsync();
        var found = await CandidatesAsync(logged.Id);
        Assert.Equal([arrest], found.Candidates.Select(c => c.RecordId));
        Assert.Equal(
            new HashSet<(string, Guid)>
            {
                (CourtOrders.WarrantRecord, warrant), (CourtOrders.ProtectionOrderRecord, restraining),
                (CourtOrders.ProtectionOrderRecord, protecting),
            },
            found.OtherRecords.Select(o => (o.RecordType, o.RecordId)).ToHashSet());
        Assert.Equal(CourtOrders.WarrantRecord, found.OtherRecords[0].RecordType);
        Assert.DoesNotContain(found.OtherRecords, o => o.RecordId == strangersWarrant || o.RecordId == strangersOrder);
        var warrantItem = Assert.Single(found.OtherRecords, o => o.RecordId == warrant);
        Assert.Equal([CourtOrderCandidateSearch.WarrantSubjectRole], warrantItem.Roles);
        Assert.Equal(Today.AddDays(-10), warrantItem.On);
        Assert.Equal([person], warrantItem.PersonNameIds);
        Assert.NotNull(warrantItem.RecordNumber);
        Assert.Equal(["Restrained"], Assert.Single(found.OtherRecords, o => o.RecordId == restraining).Roles);
        Assert.Equal(["Protected"], Assert.Single(found.OtherRecords, o => o.RecordId == protecting).Roles);
        Assert.All(found.OtherRecords, o => Assert.Equal(GetCourtOrderCandidatesHandler.Undecided, o.Decision));
        Assert.Equal(4, found.UndecidedCount);
        Assert.Equal(0, found.HiddenCount);

        // No scope line carries one.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.WarrantRecord, warrant, CourtOrders.Remove)));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove));

        // Each holds the scope until it is decided, as a candidate does.
        var undecided = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)));
        Assert.Equal("court-order.candidates-undecided", undecided.Code);
        Assert.Equal(3, (await CandidatesAsync(logged.Id)).UndecidedCount);

        // Handled by hand needs a note, and is for these records alone.
        var unsaid = await Assert.ThrowsAsync<DomainException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.WarrantRecord, warrant)], CourtOrders.HandledByHand)));
        Assert.Equal("court-order.note", unsaid.Code);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.WarrantRecord, warrant)],
            CourtOrders.HandledByHand, "The records supervisor asks the court to recall the warrant."));
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.ProtectionOrderRecord, restraining), new(CourtOrders.ProtectionOrderRecord, protecting)],
            CourtOrders.NotCoveredByOrder, "The order lists the theft arrest only."));
        // A warrant that is not among the records found for the order is refused, as a candidate is.
        var notFound = await Assert.ThrowsAsync<DomainException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.WarrantRecord, strangersWarrant)], CourtOrders.DifferentPerson)));
        Assert.Equal("court-order.record", notFound.Code);

        found = await CandidatesAsync(logged.Id);
        Assert.Equal(0, found.UndecidedCount);
        var decided = Assert.Single(found.OtherRecords, o => o.RecordId == warrant);
        Assert.Equal((GetCourtOrderCandidatesHandler.SetAside, CourtOrders.HandledByHand, "The records supervisor asks the court to recall the warrant."),
            (decided.Decision, decided.SetAsideReason, decided.SetAsideNote));
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.Contains(order.SetAsides, a => a is { Readable: true, RecordType: CourtOrders.WarrantRecord, Reason: CourtOrders.HandledByHand });
        Assert.Equal(2, order.SetAsides.Count(a => a.RecordType == CourtOrders.ProtectionOrderRecord));

        // The trail names neither record, nor the reason that would say a warrant or protection order is among them (D21).
        await using (var db = CreateDb())
        {
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.RecordType == "CourtOrder" || (a.RequestName != null && a.RequestName.Contains("CourtOrder")))
                .ToListAsync();
            Assert.Contains(rows, r => r.Message.Contains("candidates set aside"));
            IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(rows),
                [warrant.ToString(), restraining.ToString(), protecting.ToString(), CourtOrders.HandledByHand, "recall the warrant"]);
        }

        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        ActAs(Supervisor, AgencyA);
        order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.True(order.CanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion)));
        Assert.Equal(CourtOrders.Confirmed, (await Send(new GetCourtOrderQuery(logged.Id)))!.Status);
    }

    [Fact]
    public async Task A_sealed_warrant_or_an_order_the_clerk_cannot_read_is_counted_never_shown_nor_set_aside_by_them()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var victim = await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6));
        var sealedWarrant = await WarrantOnAsync(person);
        await Send(new SealWarrantCommand(sealedWarrant, "Sealed indictment until served"));
        var protectionOrder = await ProtectionOrderAsync(person, victim);
        var logged = await LogAsync();

        // A holder of the sealed-warrant read sees it.
        Assert.Contains((await CandidatesAsync(logged.Id)).OtherRecords, o => o.RecordId == sealedWarrant);

        // Without it, the sealed warrant is counted and nothing of it shown; nor can they set it aside.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.WarrantConfidential])));
        var found = await CandidatesAsync(logged.Id);
        Assert.DoesNotContain(found.OtherRecords, o => o.RecordId == sealedWarrant);
        Assert.Contains(found.OtherRecords, o => o.RecordId == protectionOrder);
        Assert.Equal((1, 1), (found.HiddenCount, found.HiddenUndecidedCount));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.WarrantRecord, sealedWarrant)], CourtOrders.DifferentPerson)));
        Assert.Equal("Record not found.", refused.Message);

        // Without the protection orders' read, the order is counted too.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ProtectionOrderRead])));
        found = await CandidatesAsync(logged.Id);
        Assert.Empty(found.OtherRecords.Where(o => o.RecordId == protectionOrder));
        Assert.Equal(1, found.HiddenCount);

        // A holder sets both aside; a clerk who cannot open the sealed warrant sees its set-aside by its id alone and cannot
        // take it back or confirm a scope that holds it.
        ActWith(Clerk);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.WarrantRecord, sealedWarrant), new(CourtOrders.ProtectionOrderRecord, protectionOrder)],
            CourtOrders.HandledByHand, "The court that sealed it is told of the order."));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.WarrantConfidential])));
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        var hidden = Assert.Single(order.SetAsides, a => !a.Readable);
        Assert.Null(hidden.RecordType);
        Assert.Null(hidden.Reason);
        var takeBack = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RemoveCourtOrderSetAsideCommand(logged.Id, null, hidden.Id)));
        Assert.Equal("Record not found.", takeBack.Message);

        // Nor confirm a scope that holds it: a holder declares it, and the confirmer without the sealed read is refused.
        ActWith(Clerk);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.WarrantConfidential])));
        order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.False(order.CanBeConfirmedByCaller);
        var unconfirmable = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion))));
        Assert.Equal("court-order.scope.unreadable", unconfirmable.Code);
        ActWith(Clerk);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion)));
        ActAs(UserA, AgencyA);
        await Send(new ReopenCourtOrderScopeCommand(logged.Id, null));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.WarrantConfidential])));

        // Closing as no records, or declaring a scope with no line, turns on the reasons of the set-asides, so neither
        // answers by the reason of one they cannot open: the refusal is the same whatever it is (D25).
        async Task<(string Close, string Declare)> RefusalsAsync() =>
            ((await Assert.ThrowsAsync<DomainException>(() =>
                    Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Nothing on file.")))).Code,
                (await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)))).Code);
        Assert.Equal(("court-order.scope.unreadable", "court-order.scope.unreadable"), await RefusalsAsync());
        ActWith(Clerk);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.WarrantRecord, sealedWarrant)],
            CourtOrders.DifferentPerson));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.WarrantConfidential])));
        Assert.Equal(("court-order.scope.unreadable", "court-order.scope.unreadable"), await RefusalsAsync());
    }

    [Fact]
    public async Task A_deleted_warrant_or_protection_order_is_still_the_persons_and_is_shown_by_its_number_alone()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var warrant = await WarrantOnAsync(person);
        await Send(new SoftDeleteWarrantCommand(warrant, "Entered twice"));
        Assert.Null(await Send(new GetWarrantByIdQuery(warrant)));
        var protectionOrder = await ProtectionOrderAsync(person, await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6)));
        await Send(new SoftDeleteProtectionOrderCommand(protectionOrder, "Entered twice"));

        var logged = await LogAsync();
        var found = (await CandidatesAsync(logged.Id)).OtherRecords;
        Assert.Equal(new HashSet<Guid> { warrant, protectionOrder }, found.Select(o => o.RecordId).ToHashSet());
        Assert.All(found, o =>
        {
            Assert.NotNull(o.RecordNumber);
            Assert.Null(o.On);
        });
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.WarrantRecord, warrant), new(CourtOrders.ProtectionOrderRecord, protectionOrder)],
            CourtOrders.HandledByHand, "Entered in error; the court is told no warrant was served."));
        Assert.Equal(0, (await CandidatesAsync(logged.Id)).UndecidedCount);

        // The order reaches a record, so it is not closed as having none; its scope is declared on that record alone.
        var noRecords = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Nothing on file.")));
        Assert.Equal("court-order.scope", noRecords.Code);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        Assert.Equal(CourtOrders.Scoped, (await Send(new GetCourtOrderQuery(logged.Id)))!.Status);
    }

    /// <summary>A field contact (roadmap 1.17) the clerk recorded, saved directly: no request writes one before 1.17 PR 4a.</summary>
    private async Task<FieldContact> ContactAsync(params FieldContactPersonInput[] persons)
    {
        var place = await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, UserA, persons);
        await using var db = CreateDb();
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    private async Task<Name> NameRecordAsync(string last, string first, DateTime birth)
    {
        var id = await CreateNameAsync(last, first, birth);
        await using var db = CreateDb();
        return await db.Names.AsNoTracking().SingleAsync(n => n.Id == id);
    }

    [Fact]
    public async Task The_field_contacts_that_name_the_person_are_listed_deleted_ones_too_and_decided_before_the_scope()
    {
        var person = await NameRecordAsync("Quillfeather", "Marlowe", SubjectBirth);
        var stranger = await NameRecordAsync("Brackenridge", "Ottoline", new DateTime(1960, 2, 2));
        var contacted = await ContactAsync(TestFieldContacts.Named(stranger, UserA, FieldContactPersonRole.Driver),
            TestFieldContacts.Named(person, UserA, FieldContactPersonRole.Passenger));
        // A stop recorded from a citation with no name record keeps the driver's copy only.
        var byCopy = await ContactAsync(TestFieldContacts.Named(person, UserA, FieldContactPersonRole.Driver) with { NameId = null });
        var deleted = await ContactAsync(TestFieldContacts.Named(person, UserA));
        await ContactAsync(TestFieldContacts.Named(stranger, UserA), TestFieldContacts.Unidentified(20, 30));
        await using (var db = CreateDb())
        {
            (await db.FieldContacts.SingleAsync(c => c.Id == deleted.Id)).SoftDelete(UserA, "Entered twice");
            await db.SaveChangesAsync();
        }

        var logged = await LogAsync();
        var found = await CandidatesAsync(logged.Id);
        Assert.Empty(found.Candidates);
        Assert.All(found.OtherRecords, o => Assert.Equal(CourtOrders.FieldContactRecord, o.RecordType));
        Assert.Equal(new HashSet<Guid> { contacted.Id, byCopy.Id, deleted.Id }, found.OtherRecords.Select(o => o.RecordId).ToHashSet());
        var item = Assert.Single(found.OtherRecords, o => o.RecordId == contacted.Id);
        Assert.Equal([nameof(FieldContactPersonRole.Passenger)], item.Roles);
        Assert.Equal([person.Id], item.PersonNameIds);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-2)), item.On); // the day at the agency
        Assert.True(item.RecordNumber >= 70000);
        var copied = Assert.Single(found.OtherRecords, o => o.RecordId == byCopy.Id);
        Assert.Equal([nameof(FieldContactPersonRole.Driver)], copied.Roles);
        Assert.Empty(copied.PersonNameIds);
        Assert.NotNull(Assert.Single(found.OtherRecords, o => o.RecordId == deleted.Id).On); // the clerk may see deleted contacts

        // One who may not is shown a deleted one by its number alone (D30).
        ActWith(new HashSet<string>(Clerk.Except([Permissions.FieldContactDelete])));
        var byNumber = Assert.Single((await CandidatesAsync(logged.Id)).OtherRecords, o => o.RecordId == deleted.Id);
        Assert.Null(byNumber.On);
        Assert.NotNull(byNumber.RecordNumber);

        // Never a scope line, and the scope waits until each is decided.
        ActWith(Clerk);
        Assert.Equal("court-order.disposition", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.FieldContactRecord, contacted.Id, CourtOrders.Remove)))).Code);
        const string byHand = "The records supervisor takes the person off each contact.";
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.FieldContactRecord, contacted.Id), new(CourtOrders.FieldContactRecord, byCopy.Id)], CourtOrders.HandledByHand, byHand));
        var undecided = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)));
        Assert.Equal("court-order.candidates-undecided", undecided.Code);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.FieldContactRecord, deleted.Id)],
            CourtOrders.HandledByHand, byHand));
        Assert.Equal(0, (await CandidatesAsync(logged.Id)).UndecidedCount);
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        Assert.Equal(CourtOrders.Scoped, (await Send(new GetCourtOrderQuery(logged.Id)))!.Status);
    }

    [Fact]
    public async Task A_field_contact_the_clerk_cannot_open_is_counted_never_shown_nor_set_aside_by_them_and_a_sealed_one_is_neither()
    {
        var person = await NameRecordAsync("Quillfeather", "Marlowe", SubjectBirth);
        var contact = await ContactAsync(TestFieldContacts.Named(person, UserA), TestFieldContacts.Unidentified(12, 14, FieldContactPersonRole.Companion));
        var logged = await LogAsync();

        // Juvenile, for the child beside the person; and read by nobody without the contacts' read.
        foreach (var without in new[] { Permissions.RestrictedJuvenile, Permissions.FieldContactRead })
        {
            ActAs(Supervisor, AgencyA);
            ActWith(new HashSet<string>(Clerk.Except([without])));
            var found = await CandidatesAsync(logged.Id);
            Assert.Empty(found.OtherRecords);
            Assert.Equal((1, 1), (found.HiddenCount, found.HiddenUndecidedCount));
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
                logged.Id, null, [new(CourtOrders.FieldContactRecord, contact.Id)], CourtOrders.DifferentPerson)));
            Assert.Equal("Record not found.", refused.Message);
        }

        // A sealed contact is neither listed nor counted for anyone but a custodian of records (D25).
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().Where(r => r.RecordId == contact.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Restrictions, (int)RecordRestrictions.Sealed));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed])));
        var none = await CandidatesAsync(logged.Id);
        Assert.Empty(none.OtherRecords);
        Assert.Equal((0, 0), (none.UndecidedCount, none.HiddenCount));
        ActWith(Clerk);
        var shown = Assert.Single((await CandidatesAsync(logged.Id)).OtherRecords);
        Assert.Equal((contact.Id, true), (shown.RecordId, shown.IsSealed));
    }

    [Fact]
    public async Task A_field_contact_that_names_nobody_is_listed_when_it_is_linked_to_the_persons_arrest()
    {
        var person = await NameRecordAsync("Quillfeather", "Marlowe", SubjectBirth);
        var other = await NameRecordAsync("Sample", "Jordan", new DateTime(1980, 1, 2));
        var (theirs, others) = (await ArrestOfAsync(person.Id, DaysAgo(20)), await ArrestOfAsync(other.Id, DaysAgo(21)));

        async Task<Guid> LinkedAsync(Guid arrestId)
        {
            var contact = await ContactAsync(TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Driver));
            await using var db = CreateDb();
            var stored = await db.FieldContacts.SingleAsync(c => c.Id == contact.Id);
            stored.AcquireLock(new UserModificationContext(UserA), TimeSpan.FromMinutes(10));
            stored.AddLink(InvolvementOwnerTypes.Arrest, arrestId, null, new UserModificationContext(UserA));
            await db.SaveChangesAsync();
            return contact.Id;
        }

        var stop = await LinkedAsync(theirs);
        await LinkedAsync(others);
        var logged = await LogAsync();

        var found = await CandidatesAsync(logged.Id);
        Assert.Contains(found.Candidates, c => c.RecordId == theirs);
        var item = Assert.Single(found.OtherRecords);
        Assert.Equal((CourtOrders.FieldContactRecord, stop), (item.RecordType, item.RecordId));
        Assert.Empty(item.PersonNameIds);
    }
}
