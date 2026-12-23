using System.Text.Json;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Deciding a mistaken identity (roadmap 1.20 PR 8a, D17): an arrest or a citation stays, the wrongly named person is to be taken off it, and a person
/// says who takes their place and whose each detail is that the record put on the indices. Nothing is carried out here (PR 8b).
/// </summary>
public sealed class CourtOrderReIdentifyTests : CourtOrderSharedReportHarness
{
    private const string ArrestSource = InvolvementOwnerTypes.Arrest;

    private readonly AuditWriterSwitch _writer = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<IAuditWriter>(sp => _writer.Around(
            new ScopedAuditWriter(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<AuditDisplayNameCache>())));
    }

    // ---- What a line says ----

    [Fact]
    public async Task A_line_says_whom_it_takes_off_the_arrest_how_it_happened_and_who_takes_their_place()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();

        Assert.Equal(CourtOrders.IdentityCode, (await RefusedLineAsync(orderId, r.ArrestId, r.NameId, basis: null)).Code);
        Assert.Equal("court-order.person", (await RefusedLineAsync(orderId, r.ArrestId, person: null)).Code);
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real, protectionOrder: true);

        var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.Equal((lineId, CourtOrders.ReIdentify, (Guid?)r.NameId, CourtOrders.GivenFalsely, (Guid?)real, (bool?)true, (int?)0),
            (line.Id, line.Disposition, line.PersonNameId, line.IdentityBasis, line.SubstituteNameId, line.ProtectionOrderNamedWrongPerson, line.UndecidedRows));

        await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.ClericalError));
        line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.Equal((CourtOrders.ClericalError, (Guid?)null, (bool?)null), (line.IdentityBasis, line.SubstituteNameId, line.ProtectionOrderNamedWrongPerson));
    }

    [Fact]
    public async Task The_person_a_line_names_is_the_one_on_the_arrest_or_the_citation()
    {
        var r = await ArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-1", r.IncidentNumber);
        // Another who matches the order as well as the person does, so that nothing but the record tells them apart.
        var twin = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var orderId = await MistakenAsync();

        foreach (var (type, id) in new[] { (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation) })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => LineAsync(orderId, id, twin, type: type));
            Assert.Equal(("court-order.person", "The person named is not the one on this record."), (refused.Code, refused.Message));
        }

        // Their other name record is them, once the two are one person.
        await MergeAsync(survivor: twin, retired: r.NameId);
        await LineAsync(orderId, r.ArrestId, twin);
        await LineAsync(orderId, citation, twin, type: CourtOrders.CitationRecord);
        Assert.Equal(2, (await GetAsync(orderId)).ScopeLines.Count);
    }

    [Fact]
    public async Task Whoever_takes_the_place_is_a_standing_person_and_not_the_same_one()
    {
        var r = await ArrestAsync();
        var orderId = await MistakenAsync();
        async Task RefusedAsync(Guid substitute, string message)
        {
            var refused = await RefusedLineAsync(orderId, r.ArrestId, r.NameId, substitute);
            Assert.Equal(CourtOrders.SubstituteCode, refused.Code);
            Assert.StartsWith(message, refused.Message, StringComparison.Ordinal);
        }

        await RefusedAsync(r.NameId, CourtOrders.SamePersonNote);
        var merged = await CreateNameAsync("Quillfeather", "Marlo", new DateTime(1990, 4, 12));
        await MergeAsync(survivor: r.NameId, retired: merged);
        await RefusedAsync(merged, CourtOrders.SamePersonNote); // the same person under a name record that is no more
        await RefusedAsync(await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business), "Whoever takes the person's place");
        var (survivor, retired) = (await CreateNameAsync("Vexley", "Orson"), await CreateNameAsync("Vexly", "Orson", new DateTime(1979, 9, 1)));
        await MergeAsync(survivor, retired);
        await RefusedAsync(retired, "The name record picked");

        // One that is not there is not found, and is told so in the words for any name record.
        await Assert.ThrowsAsync<InvalidOperationException>(() => LineAsync(orderId, r.ArrestId, r.NameId, Guid.NewGuid()));
        Assert.Empty((await GetAsync(orderId)).ScopeLines);
        await LineAsync(orderId, r.ArrestId, r.NameId, survivor);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("merged into the wrongly named person")]
    public async Task A_scope_whose_substitute_no_longer_stands_is_neither_declared_nor_confirmed(string since)
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await SetRestAsideAsync(orderId);
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        ActAs(Supervisor, AgencyA);
        Assert.True((await GetAsync(orderId)).CanBeConfirmedByCaller);

        if (since == "deleted")
            await Send(new SoftDeleteNameCommand(real));
        else
            await MergeAsync(survivor: r.NameId, retired: real);

        var order = await GetAsync(orderId);
        Assert.False(order.CanBeConfirmedByCaller);
        Assert.True(Assert.Single(order.ScopeLines).Readable); // a name record that is gone hides nothing
        Assert.Equal(CourtOrders.SubstituteCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(order.ScopeVersion))))).Code);
        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        Assert.Equal(CourtOrders.SubstituteCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)))).Code);

        await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.GivenFalsely));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
    }

    [Fact]
    public async Task Taking_off_somebody_the_search_does_not_match_needs_the_advisers_instruction()
    {
        // The arrest is under a name the order does not have: the clerk reads that it is them, which a person has to answer for.
        var r = await ArrestAsync(last: "Fennimore", first: "Odo", born: new DateTime(1966, 6, 6));
        var orderId = await MistakenAsync();

        var refused = await RefusedLineAsync(orderId, r.ArrestId, r.NameId, instruction: null);

        Assert.Contains(CourtOrders.OtherPersonReplacedNote, refused.Message, StringComparison.Ordinal);
        await LineAsync(orderId, r.ArrestId, r.NameId, instruction: "Adviser: it is the same man, by his fingerprints.");
    }

    [Fact]
    public async Task On_a_report_their_entries_are_named_and_on_its_case_the_person_only()
    {
        var r = await SharedReportAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await MistakenAsync();

        var report = await LineAsync(orderId, r.IncidentId, r.PersonId, r.OtherId, CourtOrders.IncidentRecord, instruction: "Adviser: do.");
        var onCase = await LineAsync(orderId, caseId, r.PersonId, r.OtherId, CourtOrders.CaseRecord, instruction: "Adviser: do.");

        var lines = (await GetAsync(orderId)).ScopeLines.ToDictionary(l => l.Id);
        Assert.Equal([r.Suspect], lines[report].InvolvementIds); // left unsaid, the entries in an offender's role
        Assert.Empty(lines[onCase].InvolvementIds);
        // What the report told of the victim is hers or somebody's to decide; what it told of the person goes with them.
        Assert.Equal((1, 0), (lines[report].UndecidedRows!.Value, lines[onCase].UndecidedRows!.Value));
        var details = await RowsAsync(orderId, report);
        Assert.Equal((r.VictimId, 1), (Assert.Single(details.Rows).NameId, details.GoWithThePerson));
        Assert.Equal((0, 0), ((await RowsAsync(orderId, onCase)).Rows.Count, (await RowsAsync(orderId, onCase)).GoWithThePerson));
    }

    // ---- The details learned from the record ----

    [Fact]
    public async Task Every_kind_of_detail_the_record_put_on_somebody_elses_name_record_is_listed_in_words()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        await LearnEverythingAsync(r.ArrestId, real, r.NameId);
        await Send(new SaveNameAliasCommand(r.NameId, null, null, "Wexcombe", "Mo", null, ArrestSource, r.ArrestId)); // theirs: it goes with them
        await Send(new SaveNameAliasCommand(real, null, null, "Harbin", "Odie", null)); // from nowhere: nobody decides it
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);

        var details = await RowsAsync(orderId, lineId);

        Assert.Equal((1, 0, 0), (details.GoWithThePerson, details.Hidden, details.HiddenUndecided));
        Assert.Equal(CourtOrderLineRowKinds.All.Order(StringComparer.Ordinal), details.Rows.Select(d => d.Kind).Order(StringComparer.Ordinal));
        Assert.Equal(CourtOrderLineRowKinds.All.Count, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);
        string TextOf(string kind) => details.Rows.Single(d => d.Kind == kind).Text;
        Assert.Contains("Vexen", TextOf(NameProfileItemKinds.Alias), StringComparison.Ordinal);
        Assert.Equal("1979-01-09", TextOf(NameProfileItemKinds.AdditionalDateOfBirth));
        Assert.Contains("TX7654321", TextOf(NameProfileItemKinds.Identifier), StringComparison.Ordinal);
        Assert.Equal("Feather, left wrist", TextOf(NameProfileItemKinds.ScarMarkTattoo));
        Assert.Contains("Larkspur Ln", TextOf(NameProfileItemKinds.Address), StringComparison.Ordinal);
        Assert.Equal("orson@example.test", TextOf(NameProfileItemKinds.Email));
        Assert.Contains("Example Freight", TextOf(NameProfileItemKinds.Employer), StringComparison.Ordinal);
        Assert.Contains("5 ft 11 in", TextOf(CourtOrderLineRowKinds.Descriptor), StringComparison.Ordinal);
        Assert.Contains("HOND", TextOf(CourtOrderLineRowKinds.VehicleLink), StringComparison.Ordinal);
        // On an organization, whose contact is the wrongly named person: it says who, and stays the organization's.
        var contact = details.Rows.Single(d => d.Kind == NameProfileItemKinds.OrganizationContact);
        Assert.Contains("Quillfeather", contact.Text, StringComparison.Ordinal);
        Assert.Equal((CourtOrders.DeleteRow, 2), (contact.SuggestedDecision, contact.AllowedDecisions.Count));
        Assert.All(details.Rows.Where(d => d != contact), d => Assert.Equal((real, null, null, 2), (d.NameId, d.SuggestedDecision, d.Decision, d.AllowedDecisions.Count)));
    }

    /// <summary>What repeats the wrongly named person is suggested to go; a relative's last name, and what the record itself taught about them, is no sign.</summary>
    [Fact]
    public async Task A_detail_that_repeats_the_person_is_suggested_for_deletion_and_nothing_is_decided_by_it()
    {
        var r = await ArrestAsync();
        var (real, sid) = (await RealAsync(), await RoleAsync(PicklistTypes.NameIdentifierType, "SID"));
        await Send(new SaveNameIdentifierCommand(r.NameId, null, sid, "TX1234567", "TX"));
        await Send(new SaveNameAliasCommand(r.NameId, null, null, "Wexcombe", "Mo", null, ArrestSource, r.ArrestId)); // learned from this arrest
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);

        async Task<string?> SuggestedAsync(Task<Guid> saving)
        {
            var id = await saving;
            return (await RowsAsync(orderId, lineId)).Rows.Single(d => d.RowId == id).SuggestedDecision;
        }

        Assert.Equal(CourtOrders.DeleteRow, await SuggestedAsync(AliasAsync(real, r.ArrestId, "QUILLFEATHER", "marlowe")));
        Assert.Equal(CourtOrders.DeleteRow, await SuggestedAsync(Send(new SaveNameAdditionalDateOfBirthCommand(real, null, new DateTime(1990, 4, 12), ArrestSource, r.ArrestId))));
        Assert.Null(await SuggestedAsync(AliasAsync(real, r.ArrestId, "Quillfeather", "Ambrose")));
        Assert.Null(await SuggestedAsync(AliasAsync(real, r.ArrestId, "Wexcombe", "Mo")));
        Assert.Null(await SuggestedAsync(Send(new SaveNameAdditionalDateOfBirthCommand(real, null, new DateTime(1979, 1, 9), ArrestSource, r.ArrestId))));
        // A number of the person's on another's name record is stopped on the way in as a duplicate, so it is put there past the check.
        Guid number = default;
        await SendPastDuplicateCheckAsync(new SaveNameIdentifierCommand(real, null, sid, "TX-1234567", "TX", ArrestSource, r.ArrestId),
            (c, ids, reason) => c with { ReviewedMatchNameIds = ids, NotDuplicateReason = reason });
        await using (var db = CreateDb())
            number = await db.Names.Where(n => n.Id == real).SelectMany(n => n.Identifiers).Select(i => i.Id).SingleAsync();
        Assert.Equal(CourtOrders.DeleteRow, await SuggestedAsync(Task.FromResult(number)));

        Assert.All((await RowsAsync(orderId, lineId)).Rows, d => Assert.Null(d.Decision));
        Assert.Equal(6, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);
    }

    [Fact]
    public async Task The_scope_waits_until_somebody_has_decided_every_detail_and_the_second_person_confirms_them()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var (theirs, his) = (await AliasAsync(real, r.ArrestId, "Quillfeather", "Marlowe"), await AliasAsync(real, r.ArrestId, "Vexen", "Orson"));
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await SetRestAsideAsync(orderId);

        await DecideAsync(orderId, lineId, (his, CourtOrders.KeepRow));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)));
        Assert.Equal(CourtOrders.RowsCode, refused.Code);
        Assert.StartsWith("One detail learned", refused.Message, StringComparison.Ordinal);
        await DecideAsync(orderId, lineId, (theirs, CourtOrders.DeleteRow));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));

        // Reads by the second person, who confirms them with the rest; a change of one opens the scope again.
        ActAs(Supervisor, AgencyA);
        Assert.Equal([(his, CourtOrders.KeepRow), (theirs, CourtOrders.DeleteRow)],
            (await RowsAsync(orderId, lineId)).Rows.Select(d => (d.RowId, d.Decision!)).OrderBy(d => d.Item1 == theirs));
        var read = Guid.Parse((await GetAsync(orderId)).ScopeVersion);
        ActAs(UserA, AgencyA);
        await DecideAsync(orderId, lineId, (his, CourtOrders.DeleteRow));
        Assert.Equal(CourtOrders.Received, (await GetAsync(orderId)).Status);
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        ActAs(Supervisor, AgencyA);
        Assert.Equal("court-order.scope.stale", (await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(orderId, read)))).Code);
        await Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));

        // One recorded while the scope is confirmed is nobody's decision yet, and is counted.
        await AliasAsync(real, r.ArrestId, "Vex", "O.");
        Assert.Equal(1, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);
        // Carrying one out comes with PR 8b.
        Assert.Contains("What it asks for cannot be carried out yet.", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
        await using var db = CreateDb();
        Assert.Equal((r.NameId, 3), (await db.Arrests.Where(a => a.Id == r.ArrestId).Select(a => a.NameId!.Value).SingleAsync(),
            await db.Names.Where(n => n.Id == real).SelectMany(n => n.Aliases).CountAsync(a => a.RemovedAtUtc == null)));
    }

    [Theory]
    [InlineData("corrected")]
    [InlineData("removed")]
    [InlineData("moved by a merge")]
    [InlineData("on a name record that was deleted")]
    public async Task A_decision_holds_for_the_detail_as_it_was_read(string since)
    {
        var r = await ArrestAsync();
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        var alias = await AliasAsync(third, r.ArrestId, "Vexen", "Orson");
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        var before = Assert.Single((await RowsAsync(orderId, lineId)).Rows);
        await DecideAsync(orderId, lineId, (alias, CourtOrders.MoveRow));
        Assert.Equal(0, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);

        switch (since)
        {
            case "corrected":
                await Send(new SaveNameAliasCommand(third, alias, null, "Vexson", "Orson", null, ArrestSource, r.ArrestId));
                break;
            case "removed":
                await Send(new RemoveNameProfileItemCommand(third, NameProfileItemKinds.Alias, alias));
                break;
            case "moved by a merge":
                await MergeAsync(survivor: await CreateNameAsync("Harbinger", "Oda"), retired: third);
                break;
            default:
                await Send(new SoftDeleteNameCommand(third));
                break;
        }

        // Removed, or on a deleted name record, it still says what it said, and it is still there to go.
        var holds = since is "removed" or "on a name record that was deleted";
        var now = Assert.Single((await RowsAsync(orderId, lineId)).Rows, d => d.RowId == alias);
        Assert.Equal((holds ? CourtOrders.MoveRow : null, since == "removed", holds), (now.Decision, now.IsRemoved, now.Digest == before.Digest));
        Assert.Equal(holds ? 0 : 1, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);
        if (holds)
            return;
        var stale = await Assert.ThrowsAsync<DomainException>(() => DecideAsReadAsync(orderId, lineId, alias, before.Digest, CourtOrders.KeepRow));
        Assert.Equal((CourtOrders.RowsCode, "A detail has changed since it was shown. Read them again before deciding."), (stale.Code, stale.Message));
        await DecideAsync(orderId, lineId, (alias, CourtOrders.KeepRow));
    }

    /// <summary>What stands on the wrongly named person's name record is deleted with the order: a detail somebody wanted kept does not get there unseen.</summary>
    [Theory]
    [InlineData(CourtOrders.KeepRow, true)]
    [InlineData(CourtOrders.MoveRow, true)]
    [InlineData(CourtOrders.KeepRow, false)]
    public async Task A_detail_to_be_kept_is_decided_again_once_a_merge_puts_it_on_the_wrongly_named_persons_name_record(string decision, bool personSurvives)
    {
        var r = await ArrestAsync();
        var (real, third) = (await RealAsync(), await CreateNameAsync("Quillfeather", "Marlo", new DateTime(1990, 4, 12)));
        var (kept, gone) = (await AliasAsync(third, r.ArrestId, "Vexen", "Orson"), await AliasAsync(third, r.ArrestId, "Vexson", "Orson"));
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await DecideAsync(orderId, lineId, (kept, decision), (gone, CourtOrders.DeleteRow));
        await SetRestAsideAsync(orderId);
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));

        await MergeAsync(personSurvives ? r.NameId : third, personSurvives ? third : r.NameId);

        var details = await RowsAsync(orderId, lineId);
        var row = Assert.Single(details.Rows);
        Assert.Equal((kept, null, 1), (row.RowId, row.Decision, details.GoWithThePerson));
        Assert.Equal([CourtOrders.DeleteRow], row.AllowedDecisions);
        ActAs(Supervisor, AgencyA);
        var order = await GetAsync(orderId);
        Assert.Equal((1, false), (Assert.Single(order.ScopeLines).UndecidedRows, order.CanBeConfirmedByCaller));
        Assert.Equal(CourtOrders.RowsCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(order.ScopeVersion))))).Code);
        ActAs(UserA, AgencyA);
        Assert.StartsWith("A detail named is on the wrongly named person's own name record now", (await Assert.ThrowsAsync<DomainException>(
            () => DecideAsync(orderId, lineId, (kept, CourtOrders.KeepRow)))).Message, StringComparison.Ordinal);

        await DecideAsync(orderId, lineId, (kept, CourtOrders.DeleteRow));
        Assert.Equal((0, 2), ((await RowsAsync(orderId, lineId)).Rows.Count, (await RowsAsync(orderId, lineId)).GoWithThePerson));
    }

    /// <summary>Whoever puts the substitute's own name record on the order is not told that a line, which they may not be able to read, names it: the scope waits.</summary>
    [Fact]
    public async Task A_scope_that_removes_the_substitutes_name_record_waits_and_says_so_to_nobody_who_adds_it()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-1", r.IncidentNumber);
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await LineAsync(orderId, citation, r.NameId, type: CourtOrders.CitationRecord);
        await SetRestAsideAsync(orderId);

        var name = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.NameRecord, real, CourtOrders.Remove, Instruction: "Adviser: remove it."));

        Assert.Equal(CourtOrders.SubstituteCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)))).Code);
        var onCitation = (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.CitationRecord).Id;
        Assert.Equal(CourtOrders.SubstituteCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new ChangeCourtOrderScopeLineCommand(
            orderId, null, onCitation, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real)))).Code);
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, name));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
    }

    [Fact]
    public void Deciding_a_detail_needs_the_version_it_was_read_with()
    {
        var row = new CourtOrderLineRowInput(Guid.NewGuid(), new string('a', CourtOrders.DigestLength), CourtOrders.KeepRow);
        bool IsValid(Guid? version, params CourtOrderLineRowInput[] rows) =>
            new DecideCourtOrderLineRowsValidator().Validate(new DecideCourtOrderLineRowsCommand(Guid.NewGuid(), version, Guid.NewGuid(), rows)).IsValid;

        foreach (var decision in CourtOrders.RowDecisions)
        {
            Assert.True(IsValid(Guid.NewGuid(), row with { Decision = decision }));
            Assert.False(IsValid(null, row with { Decision = decision }));
        }
        Assert.False(IsValid(Guid.NewGuid(), row, null!));
    }

    [Fact]
    public async Task A_detail_moves_only_to_somebody_and_not_to_where_it_is()
    {
        var r = await ArrestAsync();
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        var (onReal, onThird) = (await AliasAsync(real, r.ArrestId, "Vexen", "Orson"), await AliasAsync(third, r.ArrestId, "Vexson", "Orson"));
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId);
        async Task RefusedMoveAsync(Guid row) => Assert.Equal(CourtOrders.RowsCode,
            (await Assert.ThrowsAsync<DomainException>(() => DecideAsync(orderId, lineId, (row, CourtOrders.MoveRow)))).Code);

        Assert.All((await RowsAsync(orderId, lineId)).Rows, d => Assert.Equal([CourtOrders.KeepRow, CourtOrders.DeleteRow], d.AllowedDecisions));
        await RefusedMoveAsync(onThird);

        await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.ReIdentify, r.NameId,
            IdentityBasis: CourtOrders.GivenFalsely, SubstituteNameId: real));
        await RefusedMoveAsync(onReal);
        await DecideAsync(orderId, lineId, (onThird, CourtOrders.MoveRow), (onReal, CourtOrders.KeepRow));
        Assert.Equal(CourtOrders.RowDecisions, (await RowsAsync(orderId, lineId)).Rows.Single(d => d.RowId == onThird).AllowedDecisions);

        // Nobody else's detail, and nothing on a line that takes nobody off a record.
        Assert.Equal(CourtOrders.RowsCode, (await Assert.ThrowsAsync<DomainException>(() => DecideAsReadAsync(orderId, lineId, Guid.NewGuid(), new string('a', CourtOrders.DigestLength), CourtOrders.KeepRow))).Code);
        var removes = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var other = Assert.Single((await GetAsync(removes)).ScopeLines);
        Assert.Null(other.UndecidedRows);
        Assert.Empty((await RowsAsync(removes, other.Id)).Rows);
        Assert.Equal(CourtOrders.RowsCode, (await Assert.ThrowsAsync<DomainException>(() => DecideAsReadAsync(removes, other.Id, onReal, new string('a', CourtOrders.DigestLength), CourtOrders.KeepRow))).Code);
    }

    // ---- Who may read and decide what ----

    /// <summary>A detail about a place needs location.read: whoever has none is told how many there are, decides none of them and confirms no scope with one (D32).</summary>
    [Fact]
    public async Task A_detail_somebody_may_not_read_is_counted_for_them_and_not_theirs_to_decide_or_confirm()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var alias = await AliasAsync(real, r.ArrestId, "Vexen", "Orson");
        var address = await Send(new SaveNameAddressCommand(real, null, await CreateLocationAsync("Larkspur Ln"), null, null, null, ArrestSource, r.ArrestId));
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await SetRestAsideAsync(orderId);
        var digest = (await RowsAsync(orderId, lineId)).Rows.Single(d => d.RowId == address).Digest;

        ActWith(Without(Permissions.LocationRead));
        var details = await RowsAsync(orderId, lineId);
        Assert.Equal((alias, 1, 1), (Assert.Single(details.Rows).RowId, details.Hidden, details.HiddenUndecided));
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(details), ["Larkspur", address.ToString()]);
        Assert.Equal(2, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);
        // Answered as a detail that is not there, with the right digest or a wrong one.
        foreach (var guess in new[] { digest, new string('a', CourtOrders.DigestLength) })
            Assert.StartsWith("A detail named is not among those you can decide", (await Assert.ThrowsAsync<DomainException>(() => DecideAsReadAsync(orderId, lineId, address, guess, CourtOrders.KeepRow))).Message, StringComparison.Ordinal);
        await DecideAsync(orderId, lineId, (alias, CourtOrders.KeepRow));

        ActWith(Clerk);
        await DecideAsync(orderId, lineId, (address, CourtOrders.KeepRow));
        ActWith(Without(Permissions.LocationRead));
        Assert.Equal((1, 0), ((await RowsAsync(orderId, lineId)).Hidden, (await RowsAsync(orderId, lineId)).HiddenUndecided));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)); // they answer for the line, not for the address

        ActAs(Supervisor, AgencyA);
        ActWith(Without(Permissions.LocationRead));
        var order = await GetAsync(orderId);
        Assert.False(order.CanBeConfirmedByCaller);
        Assert.Equal("court-order.scope.unreadable", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(order.ScopeVersion))))).Code);
        ActWith(Clerk);
        Assert.True((await GetAsync(orderId)).CanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(order.ScopeVersion)));
    }

    [Fact]
    public async Task The_details_of_a_restricted_arrest_are_kept_from_whoever_may_not_open_it_and_reading_them_is_on_its_trail()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        await AliasAsync(real, r.ArrestId, "Vexen", "Orson");
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        var digest = new string('a', CourtOrders.DigestLength);

        ActAs(UserB, AgencyA); // whoever wrote the arrest may open it
        ActWith(Without(Permissions.RestrictedSensitive));
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => RowsAsync(orderId, lineId))).Message);
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => DecideAsReadAsync(orderId, lineId, Guid.NewGuid(), digest, CourtOrders.KeepRow))).Message);
        var hidden = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.Equal((false, null, null, null, null),
            (hidden.Readable, hidden.IdentityBasis, hidden.SubstituteNameId, hidden.ProtectionOrderNamedWrongPerson, hidden.UndecidedRows));

        ActWith(Clerk);
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();
        Assert.Single((await RowsAsync(orderId, lineId)).Rows);
        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
        var opened = Assert.Single(rows, x => x.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Equal((r.ArrestId, nameof(GetArrestByIdQuery), (Guid?)UserB), (Assert.Single(Named(opened))!.Value, opened.RequestName!, opened.UserId));
        // The order's own row says that the order was read, and names no record (D21).
        var viewed = Assert.Single(rows, x => x.EventType == nameof(GetCourtOrderLineRowsQuery));
        Assert.Equal([orderId], Named(viewed));
    }

    /// <summary>
    /// 1.27: whether somebody is on the arrest, and what it told of them, would say who the victim on its report is. An order that takes the arrest as it is,
    /// and a citation, which shows the true name on its own screens, ask nothing of the kind.
    /// </summary>
    [Fact]
    public async Task An_arrest_whose_report_has_a_victim_with_a_pseudonym_is_closed_to_whoever_may_not_know_the_name()
    {
        var r = await SharedReportAsync();
        var citation = await CitationAsync(r.PersonId, "CT-26-7", r.IncidentNumber);
        await AliasAsync(r.VictimId, r.ArrestId, "Harbourne", "Odette");
        var (orderId, other) = (await MistakenAsync(), await MistakenAsync());
        var lineId = await LineAsync(orderId, r.ArrestId, r.PersonId, r.OtherId);
        Assert.Single((await RowsAsync(orderId, lineId)).Rows);

        ActWith(Without(Permissions.RecordsPseudonym));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.False(line.Readable);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(line), [r.ArrestId.ToString(), r.PersonId.ToString(), r.OtherId.ToString()]);
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => RowsAsync(orderId, lineId))).Message);
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => DecideAsReadAsync(orderId, lineId, Guid.NewGuid(), new string('a', CourtOrders.DigestLength), CourtOrders.KeepRow))).Message);
        // The victim, the one arrested and a stranger are answered alike.
        foreach (var person in new[] { r.VictimId, r.PersonId, r.OtherId })
            Assert.Equal(CourtOrders.PseudonymCode, (await RefusedLineAsync(other, r.ArrestId, person)).Code);
        var candidates = (await Send(new GetCourtOrderCandidatesQuery(other)))!;
        Assert.DoesNotContain(candidates.Candidates, c => c.RecordId == r.ArrestId);
        Assert.Equal(CourtOrders.PseudonymCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            other, null, [new CourtOrderCandidateRef(CourtOrders.ArrestRecord, r.ArrestId)], CourtOrders.DifferentPerson)))).Code);
        await LineAsync(other, citation, r.PersonId, type: CourtOrders.CitationRecord);

        var removes = await LogAsync(Today.AddDays(-5));
        Assert.Contains((await Send(new GetCourtOrderCandidatesQuery(removes)))!.Candidates, c => c.RecordId == r.ArrestId);
        var removed = await Send(new AddCourtOrderScopeLineCommand(removes, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove));

        // Nor does such an order tell who is on the arrest by how it refuses what it does not do: the one arrested, the victim and a stranger again.
        var another = await LogAsync(Today.AddDays(-5));
        var stranger = await CreateNameAsync("Vexmoor", "Tamsin", new DateTime(1984, 5, 6));
        foreach (var person in new[] { r.PersonId, r.VictimId, stranger })
        {
            Assert.Equal("court-order.disposition", (await RefusedLineAsync(another, r.ArrestId, person)).Code);
            Assert.Equal("court-order.disposition", (await Assert.ThrowsAsync<DomainException>(() => Send(new ChangeCourtOrderScopeLineCommand(
                removes, null, removed, CourtOrders.ReIdentify, person, IdentityBasis: CourtOrders.GivenFalsely)))).Code);
        }
    }

    /// <summary>1.3, D30: without name.delete, which the roles that work an order have not, a deleted name record's number and name are not told; its detail is still decided.</summary>
    [Fact]
    public async Task A_detail_on_a_deleted_name_record_is_decided_without_being_told_whose_it_was()
    {
        var r = await ArrestAsync();
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        var alias = await AliasAsync(third, r.ArrestId, "Vexen", "Orson");
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        var contact = await Send(new SaveNameOrganizationContactCommand(bakery, null, third, OrganizationContactRoles.KeyHolder, null, null, null, ArrestSource, r.ArrestId));
        await Send(new SoftDeleteNameCommand(third));
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);

        var rows = (await RowsAsync(orderId, lineId)).Rows.ToDictionary(d => d.RowId);
        Assert.Contains("Harbinger", rows[alias].Name, StringComparison.Ordinal);
        Assert.Contains("Harbinger", rows[contact].Text, StringComparison.Ordinal);
        Assert.Equal((true, false), (rows[alias].IsNameDeleted, rows[contact].IsNameDeleted));

        ActWith(Without(Permissions.NameDelete));
        var details = await RowsAsync(orderId, lineId);
        rows = details.Rows.ToDictionary(d => d.RowId);
        Assert.Equal((0, null, null, true), (details.Hidden, rows[alias].NameRecordNumber, rows[alias].Name, rows[alias].IsNameDeleted));
        Assert.Contains("somebody on a deleted name record", rows[contact].Text, StringComparison.Ordinal);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(details), ["Harbinger", "Odalys"]);
        await DecideAsync(orderId, lineId, (alias, CourtOrders.MoveRow), (contact, CourtOrders.KeepRow));
        Assert.Equal(0, Assert.Single((await GetAsync(orderId)).ScopeLines).UndecidedRows);
    }

    /// <summary>D29: a name record held for a court order is opened by whoever carries orders out, and that is always on its trail, which does not lead to the order's.</summary>
    [Fact]
    public async Task Reading_a_detail_on_a_held_name_record_is_on_that_records_own_trail()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        await AliasAsync(real, r.ArrestId, "Vexen", "Orson");
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(RestrictedRecord.HeldForCourtOrder(real, JurisdictionId, AgencyA, CourtOrders.NameRecord, DateTime.UtcNow));
            await db.SaveChangesAsync();
            await db.AuditLogReadModels.ExecuteDeleteAsync();
        }

        Assert.Single((await RowsAsync(orderId, lineId)).Rows);

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
        var opened = Assert.Single(rows, x => x.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Equal((real, nameof(GetNameByIdQuery)), (Assert.Single(Named(opened))!.Value, opened.RequestName!));
        Assert.NotEqual(Assert.Single(rows, x => x.EventType == nameof(GetCourtOrderLineRowsQuery)).CorrelationId, opened.CorrelationId);

        // The name record is closed to them though they read names, and so is the line that puts it on the arrest, whatever they ask of it.
        ActWith(Without(Permissions.CourtOrderCarryOut));
        Assert.False(Assert.Single((await GetAsync(orderId)).ScopeLines).Readable);
        foreach (var ask in new Func<Task>[]
                 {
                     () => RowsAsync(orderId, lineId),
                     () => DecideAsReadAsync(orderId, lineId, Guid.NewGuid(), new string('a', CourtOrders.DigestLength), CourtOrders.KeepRow),
                     () => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.ClericalError)),
                     () => Send(new RemoveCourtOrderScopeLineCommand(orderId, null, lineId)),
                 })
            Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(ask)).Message);
    }

    [Fact]
    public async Task A_substitute_whose_name_record_is_gone_altogether_hides_nothing_and_holds_the_scope()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await SetRestAsideAsync(orderId);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Names.Where(n => n.Id == real).ExecuteDeleteAsync());

        Assert.True(Assert.Single((await GetAsync(orderId)).ScopeLines).Readable);
        Assert.Equal(CourtOrders.SubstituteCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)))).Code);
    }

    /// <summary>1.27: a protected victim's true name was shown, which the arrest's own trail says; and a restricted citation was read, which its own does.</summary>
    [Fact]
    public async Task Showing_a_victims_detail_or_a_restricted_citations_is_on_that_records_own_trail_or_is_refused()
    {
        var r = await SharedReportAsync();
        var citation = await CitationAsync(r.PersonId, "CT-26-8", r.IncidentNumber);
        await AliasAsync(r.VictimId, r.ArrestId, "Harbourne", "Odette");
        var ofCitation = await Send(new SaveNameAliasCommand(r.OtherId, null, null, "Vexen", "Orson", null, InvolvementOwnerTypes.Citation, citation));
        var orderId = await MistakenAsync();
        var (onArrest, onCitation) = (await LineAsync(orderId, r.ArrestId, r.PersonId), await LineAsync(orderId, citation, r.PersonId, type: CourtOrders.CitationRecord));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, citation, RestrictionCategories.Sensitive, "Informant."));
        Guid pseudonym;
        await using (var db = CreateDb())
        {
            pseudonym = await db.VictimPseudonyms.Where(p => p.InvolvementId == r.VictimEntry).Select(p => p.Id).SingleAsync();
            await db.AuditLogReadModels.ExecuteDeleteAsync();
        }
        // Only the records' own rows fail: the order's would refuse the read by itself.
        _writer.Fails = e => e.EventType == nameof(GetArrestByIdQuery) || e.EventType == IRestrictedRecordAccessLog.Opened;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => RowsAsync(orderId, onArrest));
        await Assert.ThrowsAsync<AuditUnavailableException>(() => RowsAsync(orderId, onCitation));
        _writer.Fails = _ => false;
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();

        Assert.Single((await RowsAsync(orderId, onArrest)).Rows);
        Assert.Equal(ofCitation, Assert.Single((await RowsAsync(orderId, onCitation)).Rows).RowId);

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
        var shown = Assert.Single(rows, x => x.EventType == nameof(GetArrestByIdQuery));
        Assert.Equal(new Guid?[] { r.ArrestId, pseudonym }.Order(), Named(shown).Order());
        var opened = Assert.Single(rows, x => x.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Equal((citation, nameof(GetCitationByIdQuery)), (Assert.Single(Named(opened))!.Value, opened.RequestName!));
        Assert.DoesNotContain(rows.Where(x => x.EventType == nameof(GetCourtOrderLineRowsQuery)), x => x.CorrelationId == shown.CorrelationId || x.CorrelationId == opened.CorrelationId);
    }

    [Fact]
    public async Task A_line_with_a_substitute_is_closed_to_somebody_who_may_not_read_name_records()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        await AliasAsync(real, r.ArrestId, "Vexen", "Orson");
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);

        ActWith(Without(Permissions.NameRead));
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.False(line.Readable);
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => RowsAsync(orderId, lineId))).Message);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(line), [real.ToString(), r.NameId.ToString(), "Vexley", "Vexen"]);
    }

    [Fact]
    public async Task Another_agency_finds_neither_the_order_nor_its_details()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var alias = await AliasAsync(real, r.ArrestId, "Vexen", "Orson");
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real);
        var digest = Assert.Single((await RowsAsync(orderId, lineId)).Rows).Digest;

        ActAs(UserB, AgencyB);
        ActWith(Clerk);
        Assert.Null(await Send(new GetCourtOrderLineRowsQuery(orderId, lineId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DecideAsReadAsync(orderId, lineId, alias, digest, CourtOrders.DeleteRow));

        ActAs(UserA, AgencyA);
        Assert.Null(await Send(new GetCourtOrderLineRowsQuery(orderId, Guid.NewGuid())));
        Assert.Null(Assert.Single((await RowsAsync(orderId, lineId)).Rows).Decision);
    }

    /// <summary>D21, D25: the trail and the events outlive the order, and would say of whom an arrest was cleared and who takes their place.</summary>
    [Fact]
    public async Task Neither_the_trail_nor_an_event_says_who_was_mistaken_for_whom_or_what_was_decided()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var alias = await AliasAsync(real, r.ArrestId, "Vexen", "Orson");
        await DeliverOutboxAsync();
        await using (var db = CreateDb())
        {
            await db.AuditLogReadModels.ExecuteDeleteAsync();
            await db.OutboxMessages.ExecuteDeleteAsync();
        }

        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId, real, protectionOrder: true, instruction: "Adviser: it was Vexley.");
        await RowsAsync(orderId, lineId);
        await DecideAsync(orderId, lineId, (alias, CourtOrders.DeleteRow));
        await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.ReIdentify, r.NameId, IdentityBasis: CourtOrders.ClericalError, SubstituteNameId: real));
        await DeliverOutboxAsync();

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
        Assert.True(rows.Count(a => a.Category == nameof(AuditKind.Change)) >= 4); // logged, added, decided, changed
        Assert.Contains(rows, a => a.EventType == nameof(GetCourtOrderLineRowsQuery));
        Assert.All(rows, a => Assert.Equal([orderId], Named(a)));
        string[] never =
        [
            r.ArrestId.ToString(), r.NameId.ToString(), real.ToString(), alias.ToString(), "Vexley", "Vexen", CourtOrders.GivenFalsely, CourtOrders.ClericalError, .. Typed,
        ];
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(rows), never);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(await after.OutboxMessages.IgnoreQueryFilters().Where(o => o.Type.Contains("CourtOrder"))
            .Select(o => o.Content).ToListAsync()), never);
    }

    // ---- Helpers ----

    [Fact]
    public async Task A_scope_that_takes_off_somebody_the_arrest_no_longer_names_waits()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId);
        await SetRestAsideAsync(orderId);
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));

        // Somebody puts the arrest right by hand meanwhile: what the line would take off now is the one really arrested.
        await Send(new AcquireArrestLockCommand(r.ArrestId));
        var arrest = (await Send(new GetArrestByIdQuery(r.ArrestId)))!;
        await Send(Versioned(new SaveArrestPageCommand(r.ArrestId, real, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum ?? string.Empty)));

        ActAs(Supervisor, AgencyA);
        var order = await GetAsync(orderId);
        Assert.False(order.CanBeConfirmedByCaller);
        Assert.Equal("court-order.person", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(order.ScopeVersion))))).Code);
        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        Assert.Equal("court-order.person", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)))).Code);

        // Whoever may not open the arrest gets the same answer: it does not turn on who asks.
        ActWith(Without(Permissions.ArrestRead));
        Assert.Equal("court-order.person", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)))).Code);

        ActWith(Clerk);
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, lineId));
        Assert.Empty((await GetAsync(orderId)).ScopeLines);
    }

    /// <summary>The link alone was moved (a wrong person chosen on the page): what the arrest copied of the person is still there to be taken off.</summary>
    [Fact]
    public async Task A_scope_does_not_wait_for_an_arrest_whose_link_alone_was_moved()
    {
        var r = await ArrestAsync();
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await SetRestAsideAsync(orderId);
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Arrest, r.ArrestId, r.NameId, real, "Wrong person chosen"));

        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        ActAs(Supervisor, AgencyA);
        Assert.True((await GetAsync(orderId)).CanBeConfirmedByCaller);
    }

    /// <summary>Whatever of a detail is read is in its digest: a change of any of it has it decided again.</summary>
    [Fact]
    public async Task Every_part_of_a_detail_is_in_its_digest()
    {
        var r = await ArrestAsync();
        var (real, third) = (await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
        await LearnEverythingAsync(r.ArrestId, real, third);
        var orderId = await MistakenAsync();
        var lineId = await LineAsync(orderId, r.ArrestId, r.NameId);
        var label = await RoleAsync(PicklistTypes.NameIdentifierType, "FBI");
        var (day, place) = (new DateTime(2001, 2, 3), await CreateLocationAsync("Harbor St"));
        var otherVehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1M8GDM9AXKP042788", ModelYear = 1989, MakeCode = "FORD", Model = "Ranger", StyleCode = "PK", PrimaryColorCode = "BLU",
        }))).Id;
        async Task ChangesAsync<T>(Func<AppDbContext, IQueryable<T>> table, params (string Property, object Value)[] parts) where T : class
        {
            foreach (var (property, value) in parts)
            {
                var before = (await RowsAsync(orderId, lineId)).Rows;
                Guid id;
                await using (var db = CreateDb())
                {
                    var row = db.Entry(await table(db).SingleAsync(x => EF.Property<Guid?>(x, "SourceOwnerId") == r.ArrestId));
                    id = (Guid)row.Property("Id").CurrentValue!;
                    Assert.NotEqual(value, row.Property(property).CurrentValue);
                    row.Property(property).CurrentValue = value;
                    await db.SaveChangesAsync();
                }
                var after = (await RowsAsync(orderId, lineId)).Rows;
                Assert.True(before.Single(d => d.RowId == id).Digest != after.Single(d => d.RowId == id).Digest, $"{typeof(T).Name}.{property} is not in the digest.");
                Assert.Equal(before.Where(d => d.RowId != id).Select(d => d.Digest), after.Where(d => d.RowId != id).Select(d => d.Digest));
            }
        }

        (string, object)[] dates = [("FromDate", day), ("ToDate", day.AddDays(1))];
        await ChangesAsync(db => db.Names.SelectMany(n => n.Aliases),
            [("LastOrBusinessName", "Vexmoor"), ("FirstName", "Tamsin"), ("MiddleName", "Q"), ("AliasTypeId", label), .. dates]);
        await ChangesAsync(db => db.Names.SelectMany(n => n.AdditionalDatesOfBirth), ("DateOfBirth", day));
        await ChangesAsync(db => db.Names.SelectMany(n => n.Identifiers), ("Value", "TX1111111"), ("IssuingAuthority", "OK"), ("IdentifierTypeId", label));
        await ChangesAsync(db => db.Names.SelectMany(n => n.ScarsMarksTattoos), ("Description", "Anchor"), ("TypeId", label), ("BodyLocationId", label));
        await ChangesAsync(db => db.Names.SelectMany(n => n.Addresses), [("LocationId", place), ("AddressTypeId", label), .. dates]);
        await ChangesAsync(db => db.Names.SelectMany(n => n.Emails), ("Address", "tamsin@example.test"));
        await ChangesAsync(db => db.Names.SelectMany(n => n.Employers), [("EmployerName", "Example Bakery"), ("EmployerNameId", third), ("Occupation", "Baker"), .. dates]);
        await ChangesAsync(db => db.Names.SelectMany(n => n.OrganizationContacts), [("ContactNameId", real), ("RoleCode", OrganizationContactRoles.Owner), ("Phone", "5551234567"), .. dates]);
        await ChangesAsync(db => db.Names.SelectMany(n => n.DescriptorHistory),
            ("EffectiveDate", day), ("HeightInches", 60), ("WeightLbs", 120), ("HairColorId", label), ("EyeColorId", label), ("SkinToneId", label));
        await ChangesAsync(db => db.VehiclePersonLinks,
            [("VehicleId", otherVehicle), ("Role", VehiclePersonRoles.RegisteredOwner), ("Basis", VehiclePersonBases.OwnerStatement), .. dates]);
    }

    private static HashSet<string> Without(string permission) => [.. Clerk.Except([permission])];

    /// <summary>Who was really arrested.</summary>
    private Task<Guid> RealAsync() => CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));

    private Task<Guid> MistakenAsync() => LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasExpunctionIdentity);

    private Task<Guid> AliasAsync(Guid nameId, Guid arrestId, string last, string first) =>
        Send(new SaveNameAliasCommand(nameId, null, null, last, first, null, ArrestSource, arrestId));

    private Task<Guid> LineAsync(
        Guid orderId, Guid recordId, Guid? person, Guid? substitute = null, string type = CourtOrders.ArrestRecord, string? basis = CourtOrders.GivenFalsely,
        bool? protectionOrder = null, string? instruction = null) =>
        Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.ReIdentify, person, Instruction: instruction,
            IdentityBasis: basis, SubstituteNameId: substitute, ProtectionOrderNamedWrongPerson: protectionOrder));

    private Task<DomainException> RefusedLineAsync(
        Guid orderId, Guid arrestId, Guid? person, Guid? substitute = null, string? basis = CourtOrders.GivenFalsely, string? instruction = null) =>
        Assert.ThrowsAsync<DomainException>(() => LineAsync(orderId, arrestId, person, substitute, basis: basis, instruction: instruction));

    private async Task<CourtOrderLineRowsDto> RowsAsync(Guid orderId, Guid lineId) => (await Send(new GetCourtOrderLineRowsQuery(orderId, lineId)))!;

    /// <summary>Decides the details as the caller reads them now.</summary>
    private async Task DecideAsync(Guid orderId, Guid lineId, params (Guid Row, string Decision)[] decisions)
    {
        var read = await RowsAsync(orderId, lineId);
        await Send(new DecideCourtOrderLineRowsCommand(orderId, Guid.Parse(read.Version), lineId,
            [.. decisions.Select(d => new CourtOrderLineRowInput(d.Row, read.Rows.Single(r => r.RowId == d.Row).Digest, d.Decision))]));
    }

    /// <summary>Decides one detail with the order's version as it is, whatever the caller may read of either.</summary>
    private async Task DecideAsReadAsync(Guid orderId, Guid lineId, Guid row, string digest, string decision)
    {
        await using var db = CreateDb();
        var version = await db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == orderId).Select(o => o.ContentVersion).SingleAsync();
        await Send(new DecideCourtOrderLineRowsCommand(orderId, version, lineId, [new CourtOrderLineRowInput(row, digest, decision)]));
    }

    private async Task SetRestAsideAsync(Guid orderId)
    {
        var rest = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates.Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided)
            .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList();
        if (rest.Count > 0)
            await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, rest, CourtOrders.DifferentPerson));
    }

    private async Task MergeAsync(Guid survivor, Guid retired) => await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

    /// <summary>One detail of every kind, learned from the arrest: a contact on an organization, the rest on <paramref name="nameId"/>.</summary>
    private async Task LearnEverythingAsync(Guid arrestId, Guid nameId, Guid contact)
    {
        await AliasAsync(nameId, arrestId, "Vexen", "Orson");
        await Send(new SaveNameAdditionalDateOfBirthCommand(nameId, null, new DateTime(1979, 1, 9), ArrestSource, arrestId));
        await Send(new SaveNameIdentifierCommand(nameId, null, await RoleAsync(PicklistTypes.NameIdentifierType, "SID"), "TX7654321", "TX", ArrestSource, arrestId));
        await Send(new SaveNameScarMarkTattooCommand(nameId, null, null, null, "Feather, left wrist", ArrestSource, arrestId));
        await Send(new SaveNameAddressCommand(nameId, null, await CreateLocationAsync("Larkspur Ln"), null, null, null, ArrestSource, arrestId));
        await Send(new SaveNameEmailCommand(nameId, null, "orson@example.test", ArrestSource, arrestId));
        await Send(new SaveNameEmployerCommand(nameId, null, "Example Freight", null, "Driver", null, null, ArrestSource, arrestId));
        await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddDays(-30), 71, 180, null, null, null, ArrestSource, arrestId));
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        await Send(new SaveNameOrganizationContactCommand(bakery, null, contact, OrganizationContactRoles.KeyHolder, null, null, null, ArrestSource, arrestId));
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D", PrimaryColorCode = "SIL",
        }))).Id;
        await Send(new LinkVehiclePersonCommand(vehicle, nameId, VehiclePersonRoles.KnownUser, VehiclePersonBases.Report, SourceOwnerType: ArrestSource, SourceOwnerId: arrestId));
        await DeliverOutboxAsync();
    }
}
