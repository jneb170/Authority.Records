using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Outbox;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Taking one person out of a report that stays (roadmap 1.20 PR 5b, D14): what is theirs goes, with every copy made while they were on it,
/// and what is anybody else's stays as it was.
/// </summary>
public sealed class CourtOrderObliterateTests : CourtOrderSharedReportHarness
{
    private readonly TestFieldKeys _keys = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    private async Task<string> RefusedForAsync(Guid orderId)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.DoesNotContain("Quillfeather", refused.Message, StringComparison.OrdinalIgnoreCase);
        return refused.Message;
    }

    private async Task<string?> TextOfAsync(string table, string column, Guid id)
    {
        await using var db = CreateDb();
        return (await db.Database.SqlQueryRaw<string?>($"SELECT \"{column}\" AS \"Value\" FROM \"{table}\" WHERE \"Id\" = {{0}}", id).ToListAsync()).Single();
    }

    /// <summary>
    /// The report stays, and so does the evidence taken on it (roadmap 1.20 PR 4d, second part). What its chain of custody, a hold on it and a
    /// request to dispose of it say of the person in typed words is read as any text of a record that stays, and what somebody marks is taken
    /// out, though nothing else ever changes those rows.
    /// </summary>
    [Fact]
    public async Task A_person_is_taken_out_of_a_report_that_evidence_was_taken_on_and_out_of_what_its_chain_says_of_them()
    {
        var r = await SharedReportAsync();
        var disposed = Modules.Records.Domain.Entities.Evidence.EvidenceStatus.Disposed;
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("Status", disposed),
            ("IntakeCopy_Description", "A phone, said to be Quillfeather's"));
        var taken = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Reason", "Taken from Quillfeather at the door"), ("RecipientName", "Mara Quillfeather"));
        var hold = await PlantAsync("EvidenceHolds", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("Note", "Asked for by the court, not by anybody named"));
        var request = await PlantAsync("EvidenceDispositionRequests");
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        var terms = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Reason", "Quillfeather asked for it back"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        // Each is listed, and each can be marked: the words of the chain, of the request that names no report, and of the item at intake.
        var review = await TextsAsync(orderId);
        foreach (var (store, field) in new[] { ("EvidenceCustodyEvents", "Reason"), ("EvidenceCustodyEvents", "RecipientName"), ("EvidenceHolds", "Note"),
                     ("EvidenceDispositionTerms", "Reason"), ("EvidenceItems", "IntakeCopy_Description") })
            Assert.True(Assert.Single(review.Texts, t => t.Store == store && t.Field == field).CanRedact, $"{store}.{field}");
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, refused.Code);

        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        Assert.Equal($"Taken from {CourtOrderTexts.Mark} at the door", await TextOfAsync("EvidenceCustodyEvents", "Reason", taken));
        Assert.Equal($"Mara {CourtOrderTexts.Mark}", await TextOfAsync("EvidenceCustodyEvents", "RecipientName", taken));
        Assert.Equal($"{CourtOrderTexts.Mark} asked for it back", await TextOfAsync("EvidenceDispositionTerms", "Reason", terms));
        Assert.Equal($"A phone, said to be {CourtOrderTexts.Mark}'s", await TextOfAsync("EvidenceItems", "IntakeCopy_Description", item));
        // What said nothing of them is as it was.
        Assert.Equal("Asked for by the court, not by anybody named", await TextOfAsync("EvidenceHolds", "Note", hold));
    }

    /// <summary>
    /// The item says who holds it now in a column of its own, which moves only with an act (roadmap 1.11, D25), and its chain has to read the same.
    /// So the name of whoever holds it is confirmed and not marked, in the chain as on the item, until the item is checked back in.
    /// </summary>
    [Fact]
    public async Task The_name_of_whoever_holds_an_item_now_is_not_marked_in_its_chain()
    {
        var r = await SharedReportAsync();
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId),
            ("Status", Modules.Records.Domain.Entities.Evidence.EvidenceStatus.CheckedOut), ("HolderPartyPersonName", "Clerk Quillfeather"));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 2), ("ToPartyPersonName", "Clerk Quillfeather"), ("Reason", "To the court"));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Sequence", 3), ("ToPartyPersonName", "Somebody at the laboratory"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        var review = await TextsAsync(orderId);
        Assert.False(Assert.Single(review.Texts, t => t.Store == "EvidenceItems" && t.Field == "HolderPartyPersonName").CanRedact);
        Assert.False(Assert.Single(review.Texts, t => t.Store == "EvidenceCustodyEvents" && t.Text == "Clerk Quillfeather").CanRedact);
        Assert.True(Assert.Single(review.Texts, t => t.Store == "EvidenceCustodyEvents" && t.Text == "Somebody at the laboratory").CanRedact);
        Assert.True(Assert.Single(review.Texts, t => t.Store == "EvidenceCustodyEvents" && t.Text == "To the court").CanRedact);
    }

    [Fact]
    public async Task The_person_is_out_of_the_report_and_everybody_else_is_on_it_as_they_were()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        // What the report tells the state: the other offender under their own number, and the victim, who knows only of that one.
        Assert.Equal([(2, (Guid?)r.OtherId)], incident.Offenders.Select(o => (o.SequenceNumber, o.NameId)));
        var victim = Assert.Single(incident.Victims);
        Assert.Equal((r.VictimId, "02ST"), (victim.NameId!.Value, string.Join('|', victim.Details.Relationships)));
        var lines = incident.TexasSexOffenses.OrderBy(l => l.OffenderSequenceNumber).ToList();
        Assert.Equal([(1, "55", null, null, null, ""), (2, "55", "47", "W", "ST", "")],
            lines.Select(l => (l.OffenderSequenceNumber, l.VictimAge, l.OffenderAge, l.OffenderRace, l.Relationship, l.OffenderSuspectedOfUsing)));
        Assert.Equal([r.OtherId, r.VictimId], await db.NameInvolvements.Where(x => x.OwnerId == r.IncidentId).Select(x => x.NameId).ToListAsync(),
            new SetComparer<Guid>());
        Assert.Equal("A.B.", await db.VictimPseudonyms.Where(p => p.InvolvementId == r.VictimEntry).Select(p => p.Pseudonym).SingleAsync());
        Assert.Equal(["Harbour"], await db.Set<NameAlias>().IgnoreQueryFilters().Select(a => a.LastOrBusinessName).ToListAsync());
        Assert.True(await db.Arrests.AnyAsync(a => a.Id == r.OtherArrestId));
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
        Assert.True(await db.Names.AnyAsync(n => n.Id == r.PersonId)); // their name record is another line's

        // The order says that it is done, and the journal names rows of the report and not the report as one that went.
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await using var accounts = CreateAccountsDb();
        var entry = await accounts.CourtOrderJournalEntries.SingleAsync(e => e.Disposition == CourtOrders.Obliterate);
        Assert.DoesNotContain(r.PersonId.ToString(), entry.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(r.Suspect.ToString(), entry.Content, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SetComparer<T> : IEqualityComparer<IEnumerable<T>>
    {
        public bool Equals(IEnumerable<T>? x, IEnumerable<T>? y) => x is not null && y is not null && x.ToHashSet().SetEquals(y);
        public int GetHashCode(IEnumerable<T> obj) => 0;
    }

    [Fact]
    public async Task The_same_person_as_a_witness_stays_unless_somebody_said_that_entry_goes_too()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r); // as an offender, which is what the server takes when no entry is named
        Assert.Equal([r.Suspect], (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).InvolvementIds!);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal([r.Witness], await EntriesOf(db, r.IncidentId, r.PersonId).ToListAsync());
        Assert.False(await db.NameInvolvements.IgnoreQueryFilters().AnyAsync(x => x.Id == r.Suspect));
        Assert.False(await db.Incidents.AnyAsync(i => i.Offenders.Any(o => o.NameId == r.PersonId)));
        // Who drove is said of a suspect; whose it is, of anybody. What the report told the index may be the witness's.
        var vehicle = await db.VehicleInvolvements.SingleAsync(v => v.OwnerId == r.IncidentId);
        Assert.Equal((null, r.PersonId), (vehicle.DriverNameId, vehicle.OwnerNameId));
        Assert.Equal(2, await db.Set<NameAlias>().CountAsync());
        var rows = await db.InvolvementReadModels.Where(x => x.OwnerId == r.IncidentId && x.IndexEntryId == r.PersonId).Select(x => x.RoleId).ToListAsync();
        Assert.Equal([await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")], rows);
    }

    [Fact]
    public async Task What_the_line_says_is_checked_against_the_report()
    {
        var r = await SharedReportAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        Task<DomainException> Refused(Guid person, params Guid[] entries) =>
            Assert.ThrowsAsync<DomainException>(() => TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, person, entries));

        foreach (var refused in new[]
                 {
                     await Refused(r.PersonId, r.Witness), // the suspect's entry is left out
                     await Refused(r.PersonId, r.Suspect, r.VictimEntry), // somebody else's
                     await Refused(r.VictimId), // nobody said which, and the victim is no offender
                     await Refused(await CreateNameAsync("Nobody", "Nell", new DateTime(1960, 1, 1))), // not on it
                 })
            Assert.Equal(CourtOrders.InvolvementCode, refused.Code);

        // Somebody the order is not about needs the adviser's word.
        var other = await Assert.ThrowsAsync<DomainException>(() => Send(new AddCourtOrderScopeLineCommand(
            orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Obliterate, r.OtherId, "Shared.")));
        Assert.Equal(("court-order.instruction", CourtOrders.OtherPersonTakenOutNote), (other.Code, other.Message));
    }

    [Fact]
    public async Task A_person_put_on_the_report_as_an_offender_since_or_taken_off_it_since_is_decided_again()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r);
        await PutOnReportAsync(r.IncidentId, r.PersonId, "Arrestee");
        Assert.Contains("was put on the report since this line was decided", await RefusedForAsync(orderId), StringComparison.Ordinal);

        await using (var db = CreateDb())
            foreach (var entry in await EntriesOf(db, r.IncidentId, r.PersonId, except: r.Witness).ToListAsync())
                await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
        Assert.Contains("is not the person's there any more", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    /// <summary>A person who is on the report only in its history is taken out of that.</summary>
    [Fact]
    public async Task A_person_who_was_taken_off_the_report_before_is_taken_out_of_its_history()
    {
        var r = await SharedReportAsync();
        foreach (var entry in new[] { r.Suspect, r.Witness })
            await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
        var orderId = await OrderedAsync(r);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
    }

    /// <summary>Arrested on the report and entered on it nowhere: the line names no entry, and what else says that they were on it goes.</summary>
    [Fact]
    public async Task A_person_whom_only_their_arrest_puts_on_the_report_is_taken_out_of_it()
    {
        var r = await SharedReportAsync();
        await WithoutEntriesAsync(r);
        var orderId = await OrderedAsync(r);
        Assert.Empty((await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).InvolvementIds!);
        await PutOnReportAsync(r.IncidentId, r.PersonId, "Witness");
        Assert.Contains("was put on the report since this line was decided", await RefusedForAsync(orderId), StringComparison.Ordinal);
        await WithoutEntriesAsync(r);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
    }

    [Fact]
    public async Task A_person_whose_arrest_or_filing_stays_cannot_be_taken_out_of_the_report()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId); // the arrest is set aside

        var refused = await RefusedForAsync(orderId);

        Assert.Contains("An arrest or a citation of the person that stays is on this report", refused, StringComparison.Ordinal);
        Assert.Contains("for an arrest that this order leaves", refused, StringComparison.Ordinal);

        // That there is such an arrest is told to nobody who may not open it (D25): neither here, nor when a line is written.
        await RestrictAsync(r.ArrestId);
        ActAs(UserB, AgencyA); // whoever wrote the arrest may open it
        ActWith(Without(Permissions.RestrictedSensitive));
        refused = await RefusedForAsync(orderId);
        Assert.Contains("Something stands in its way", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("arrest", refused, StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<string> Without(string permission) => [.. Clerk.Except([permission])];

    private async Task RestrictAsync(Guid arrestId) =>
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrestId, RestrictionCategories.Sensitive, "Officer involved."));

    [Fact]
    public async Task A_person_only_an_arrest_the_clerk_may_not_open_puts_on_the_report_is_not_on_it_for_them()
    {
        var r = await SharedReportAsync();
        await WithoutEntriesAsync(r);
        await RestrictAsync(r.ArrestId);
        var nobody = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1960, 1, 1));
        var orderId = await LogAsync(Today.AddDays(-5));
        ActAs(UserB, AgencyA); // whoever wrote the arrest may open it
        ActWith(Without(Permissions.RestrictedSensitive));

        var refused = new List<string>();
        foreach (var person in new[] { r.PersonId, nobody })
            foreach (var entries in new Guid[]?[] { null, [] })
                refused.Add((await Assert.ThrowsAsync<DomainException>(() => TakeOutOfReportAsync(orderId, r, person, entries))).Message);

        Assert.Equal("The person named is not on this report.", Assert.Single(refused.Distinct()));
        ActWith(Clerk);
        await TakeOutOfReportAsync(orderId, r, r.PersonId, null);
    }

    private Task<Guid> TakeOutOfReportAsync(Guid orderId, SharedReport r, Guid person, IReadOnlyList<Guid>? entries) =>
        Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Obliterate, person, "Shared.",
            Instruction: "Adviser: take them out.", InvolvementIds: entries));

    /// <summary>
    /// 1.27: who is on a report with a victim whose name is kept from the clerk, and as what, is not for them to find out by naming somebody, nor to
    /// read off a line that somebody else wrote. What an order does with such a report they do not decide at all, so that no answer tells them
    /// whether it has a line.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.IncidentRecord)]
    [InlineData(CourtOrders.CaseRecord)]
    public async Task A_guess_at_a_victim_with_a_pseudonym_is_answered_as_any_other_and_the_line_is_hidden(string type)
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var record = type == CourtOrders.CaseRecord ? await OpenCaseAsync(r.IncidentId) : r.IncidentId;
        var nobody = await CreateNameAsync("Nobody", "Nell", new DateTime(1960, 1, 1));
        var orderId = await LogAsync(Today.AddDays(-5));
        Task<Guid> TakeOut(Guid person, IReadOnlyList<Guid>? entries) => Send(new AddCourtOrderScopeLineCommand(
            orderId, null, type, record, CourtOrders.Obliterate, person, "Shared.", Instruction: "Adviser: take them out.", InvolvementIds: entries));
        var refusals = new List<string>();
        ActWith(Without(Permissions.RecordsPseudonym));
        await RefusedAsBeforeAsync();
        var listed = await ListedAsync();

        ActWith(Clerk);
        Assert.Contains((await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates, c => c.RecordId == record);
        var line = await TakeOut(r.PersonId, null);
        ActWith(Without(Permissions.RecordsPseudonym));
        await RefusedAsBeforeAsync();
        Assert.Equal(listed, await ListedAsync());
        Assert.StartsWith(CourtOrders.PseudonymCode, Assert.Single(refusals.Distinct()), StringComparison.Ordinal);

        ActWith(Clerk);
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates
            .Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided).Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList(), CourtOrders.DifferentPerson));
        var shown = await LineAsync();
        Assert.Equal((true, (Guid?)r.PersonId), (shown.Readable, shown.PersonNameId));
        ActWith(Without(Permissions.RecordsPseudonym));
        var hidden = await LineAsync();
        Assert.Equal((false, (Guid?)null, (Guid?)null, 0), (hidden.Readable, hidden.PersonNameId, hidden.RecordId, hidden.InvolvementIds.Count));
        foreach (var command in new Func<Task>[]
                 {
                     () => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, line, CourtOrders.Obliterate, r.VictimId, "Shared.", Instruction: "Adviser: do.")),
                     () => Send(new RemoveCourtOrderScopeLineCommand(orderId, null, line)),
                 })
            Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(command)).Message);
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        var scope = Guid.Parse((await GetAsync(orderId)).ScopeVersion);
        ActAs(Supervisor, AgencyA);
        Assert.Equal("court-order.scope.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderScopeCommand(orderId, scope)))).Code);

        async Task<CourtOrderScopeLineDto> LineAsync() => Assert.Single((await GetAsync(orderId)).ScopeLines);

        async Task RefusedAsBeforeAsync()
        {
            var tried = new List<Func<Task>>
            {
                () => Send(new AddCourtOrderScopeLineCommand(orderId, null, type, record, CourtOrders.Retain, Note: "The prosecutor keeps it.")),
                () => Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new CourtOrderCandidateRef(type, record)], CourtOrders.DifferentPerson)),
            };
            foreach (var person in new[] { r.VictimId, r.PersonId, nobody })
                foreach (var entries in new IReadOnlyList<Guid>?[] { null, [], [r.VictimEntry], [r.Suspect], [Guid.NewGuid()] })
                    tried.Add(() => TakeOut(person, entries));
            foreach (var attempt in tried)
            {
                var answer = await Assert.ThrowsAsync<DomainException>(attempt);
                refusals.Add($"{answer.Code}: {answer.Message}");
            }
        }

        async Task<(string Shown, int Hidden)> ListedAsync()
        {
            var list = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;
            Assert.DoesNotContain(list.Candidates, c => c.RecordId == record);
            return (string.Join(' ', list.Candidates.Select(c => c.RecordId).Order()), list.HiddenCount);
        }
    }

    /// <summary>A case lists nobody, so a wrong name on its line would take nothing out of it and say so to nobody.</summary>
    [Fact]
    public async Task Somebody_who_is_neither_on_a_case_nor_on_its_report_is_not_taken_out_of_it()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var nobody = await CreateNameAsync("Nobody", "Nell", new DateTime(1960, 1, 1));
        var orderId = await LogAsync(Today.AddDays(-5));

        var refused = await Assert.ThrowsAsync<DomainException>(() => TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, nobody));
        Assert.Equal((CourtOrders.InvolvementCode, "The person named is not on this case or its report, as far as you can open them."), (refused.Code, refused.Message));

        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
    }

    /// <summary>Somebody who turned out to have only seen it: their entry as a suspect ended, and they are on the report as a witness now.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Who_was_a_suspect_and_is_only_a_witness_stays_as_one_and_what_said_otherwise_goes(bool withoutAnEntry)
    {
        var r = await SharedReportAsync();
        if (withoutAnEntry) // arrested, listed for the state, and never entered as a suspect
            await using (var before = CreateDb())
            {
                await before.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == r.Suspect).ExecuteDeleteAsync();
                await before.InvolvementReadModels.Where(x => x.OwnerId == r.IncidentId && x.Id == r.Suspect).ExecuteDeleteAsync();
                await before.NameInvolvements.Where(x => x.Id == r.Suspect).ExecuteDeleteAsync();
            }
        else
            await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, r.Suspect));
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        if (withoutAnEntry)
        {
            // Nobody can tell from the report that the witness is meant to stay: somebody says it.
            Assert.Contains("in no offender's role", (await Assert.ThrowsAsync<DomainException>(() => TakeOutOfReportAsync(orderId, r, r.PersonId, null))).Message,
                StringComparison.Ordinal);
            await TakeOutOfReportAsync(orderId, r, r.PersonId, []);
        }
        else
            await TakeOutOfReportAsync(orderId, r, r.PersonId, null);
        Guid[] named = withoutAnEntry ? [] : [r.Suspect];
        Assert.Equal(named, (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).InvolvementIds);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal([r.Witness], await db.NameInvolvements.IgnoreQueryFilters().Where(x => x.OwnerId == r.IncidentId && x.NameId == r.PersonId).Select(x => x.Id).ToListAsync());
        Assert.False(await db.Incidents.AnyAsync(i => i.Offenders.Any(o => o.NameId == r.PersonId)));
        Assert.Empty(await TracesAsync([r.Suspect], [.. MayNameIt, "CourtOrderLineInvolvements"]));
    }

    /// <summary>
    /// What the report tells the state of an unknown offender is nobody's, and stays. Of one it has no row for, nobody can say whether it is the
    /// person: the order waits until that offender is listed, beside the person, who has a row of their own.
    /// </summary>
    [Fact]
    public async Task What_the_crime_data_says_of_an_offender_the_report_does_not_list_is_not_erased_on_a_guess()
    {
        var r = await SharedReportAsync();
        foreach (var (number, age) in new[] { (0, "30"), (7, "61") })
            await PlantAsync("IncidentTexasSexOffenses", ("IncidentId", r.IncidentId), ("VictimSequenceNumber", 1), ("OffenderSequenceNumber", number), ("HasExtended", true),
                ("VictimAge", "55"), ("OffenderAge", age), ("OffenderSex", "M"), ("OffenderRace", "W"), ("Relationship", "ST"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        Assert.Contains("describes an offender it does not list", await RefusedForAsync(orderId), StringComparison.Ordinal);

        await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 7), ("NameId", null), ("Age", "61"), ("Sex", "M"), ("Race", "W"));
        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var lines = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId)).TexasSexOffenses.OrderBy(l => l.OffenderSequenceNumber);
        Assert.Equal([(0, "30"), (1, null), (2, "47"), (7, "61")], lines.Select(l => (l.OffenderSequenceNumber, l.OffenderAge)));
    }

    /// <summary>What the entry page filled in on a person's entry (4.13 entry by type, E13) goes with the entry: a value left on the list would say what it held.</summary>
    [Fact]
    public async Task The_filled_in_answers_on_the_persons_own_entry_go_with_it_and_the_others_stay()
    {
        var r = await SharedReportAsync();
        Dictionary<int, Guid> offenders;
        await using (var db = CreateDb())
            offenders = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId)).Offenders.ToDictionary(o => o.SequenceNumber, o => o.Id);
        foreach (var entry in offenders.Values)
            await PlantAsync("IncidentFilledAnswers", ("IncidentId", r.IncidentId), ("Answer", "38"), ("EntryId", entry), ("Value", "M"), ("Kind", FilledAnswerKind.FromEntries));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        var listed = (await after.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId)).FilledAnswers;
        Assert.Equal(offenders[2], Assert.Single(listed).EntryId);
        Assert.Empty(await PlacesOfPersonAsync(r, offenders[1]));
    }

    /// <summary>A victim's relationships are listed as the page filled them in, the person's number and what they were to the victim among them: gone from the list with the answer.</summary>
    [Theory]
    [InlineData("01AQ,02ST", "02ST")]
    [InlineData("01AQ", null)]
    public async Task A_listed_relationship_to_the_person_goes_with_the_answer_and_what_is_left_stays_listed(string relationships, string? left)
    {
        var r = await SharedReportAsync();
        var victim = await FilledInAsync(r.IncidentId, relationships, ("35", relationships), ("25", "I"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        Assert.Equal(left ?? string.Empty, Assert.Single(incident.Victims).Relationships);
        (string, Guid, string)[] listed = left is null ? [("25", victim, "I")] : [("25", victim, "I"), ("35", victim, left)];
        Assert.Equal(listed, incident.FilledAnswers.Select(a => (a.Answer, a.EntryId, a.Value)).Order());
    }

    /// <summary>
    /// A report saved whole by one request keeps a digest of it (4.13 entry by type, E22), which a guess at the person could be held
    /// against. The key stays, so the request that comes again finds the report and does not make a second one with the person on it.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)] // an officer took them off the report before the order: their entry is still in its history, and the order finds it there
    [InlineData(false, false)] // only their arrest is on the order, and the report is not
    public async Task The_digest_of_the_request_the_report_was_saved_from_goes_and_its_key_stays(bool offTheReport, bool takenOffBefore)
    {
        var r = await SharedReportAsync();
        if (takenOffBefore)
            foreach (var entry in new[] { r.Suspect, r.Witness })
                await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
        var key = await SavedByOneRequestAsync(r.IncidentId);
        var another = await CreateIncidentAsync();
        var anotherKey = await SavedByOneRequestAsync(another);
        Guid orderId;
        if (offTheReport)
            orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        else
        {
            orderId = await LogAsync(Today.AddDays(-5));
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
            await ConfirmAsync(orderId);
        }

        await CarryOutAsync(orderId);

        Assert.Equal((key, null), await StartOfAsync(r.IncidentId));
        Assert.Equal((anotherKey, $"{anotherKey:N}{anotherKey:N}"), await StartOfAsync(another));
    }

    /// <summary>An offender can be listed before anybody knows who it is. While the person is on the report as one and none is linked to them, it can be them.</summary>
    [Fact]
    public async Task An_offender_the_crime_data_names_nobody_for_is_not_left_there_unsaid()
    {
        var r = await SharedReportAsync();
        await LinkRowsAsync("IncidentOffenders", null);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        Assert.Contains("lists somebody and does not say who it is", await RefusedForAsync(orderId), StringComparison.Ordinal);

        await LinkRowsAsync("IncidentOffenders", r.PersonId);
        await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 3), ("NameId", null), ("Age", "61"), ("Sex", "M"), ("Race", "W"));
        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        Assert.Equal([(2, (Guid?)r.OtherId), (3, null)], incident.Offenders.OrderBy(o => o.SequenceNumber).Select(o => (o.SequenceNumber, o.NameId)));
        Assert.Equal([(1, null), (2, "47")], incident.TexasSexOffenses.OrderBy(l => l.OffenderSequenceNumber).Select(l => (l.OffenderSequenceNumber, l.OffenderAge)));

        async Task LinkRowsAsync(string table, Guid? name)
        {
            await using var linking = CreateDb();
            await linking.Database.ExecuteSqlRawAsync($"UPDATE \"{table}\" SET \"NameId\" = {{0}} WHERE \"IncidentId\" = {{1}} AND \"SequenceNumber\" = 1", name!, r.IncidentId);
        }
    }

    /// <summary>
    /// A person can be both on one report: hurt in the fight they were arrested for. What it tells the state of them as a victim goes with their entry
    /// as one, and stays with it; and a victim it names nobody for can be them, when none that it does is.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_report_says_of_them_as_a_victim_goes_only_with_their_entry_as_one(bool asVictimToo)
    {
        var r = await SharedReportAsync();
        var entry = await PutOnReportAsync(r.IncidentId, r.PersonId, "Victim");
        var row = await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 2), ("NameId", null), ("VictimType", "I"), ("Relationships", "02ST"));
        await PlantAsync("IncidentTexasSexOffenses", ("IncidentId", r.IncidentId), ("VictimSequenceNumber", 2), ("OffenderSequenceNumber", 2), ("HasExtended", true),
            ("VictimAge", "36"), ("OffenderAge", "47"), ("OffenderSex", "M"), ("OffenderRace", "W"), ("Relationship", "ST"));
        var orderId = asVictimToo ? await OrderedAsync(r, r.Suspect, r.Witness, entry) : await OrderedAsync(r, r.Suspect);
        if (asVictimToo)
            Assert.Contains("lists somebody and does not say who it is", await RefusedForAsync(orderId), StringComparison.Ordinal);
        await using (var linking = CreateDb())
            await linking.Database.ExecuteSqlAsync($"UPDATE \"IncidentVictims\" SET \"NameId\" = {r.PersonId} WHERE \"Id\" = {row}");

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        (int, Guid?)[] victims = asVictimToo ? [(1, r.VictimId)] : [(1, r.VictimId), (2, r.PersonId)];
        Assert.Equal(victims, incident.Victims.OrderBy(v => v.SequenceNumber).Select(v => (v.SequenceNumber, v.NameId)));
        Assert.Equal(asVictimToo ? 0 : 1, incident.TexasSexOffenses.Count(l => l.VictimSequenceNumber == 2));
        Assert.Equal(r.OtherId, Assert.Single(incident.Offenders).NameId);
        if (asVictimToo)
            Assert.Empty(await PlacesOfPersonAsync(r, entry));
    }

    /// <summary>A family violence section that says something of the suspect and of each victim (post-MVP item 7).</summary>
    private async Task SectionAsync(Guid incidentId, params Guid[] victims)
    {
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes", ChildrenPresent: true, DeadlyWeapon: true, EarlierViolence: "Yes",
            OrderRequestedBy: "Officer", FosterHome: false, SuspectMilitary: true,
            Victims: [.. victims.Select(v => new FamilyViolenceVictimInput(v, NoticeNotGiven: "Refused", BreathingImpeded: true, Injury: "Visible", InjuriesPhotographed: true))])));
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"IncidentFamilyViolences\" SET \"MilitaryNoticeAtUtc\" = '2026-11-20 12:00:00' WHERE \"IncidentId\" = {incidentId}");
        await DeliverOutboxAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_family_violence_section_says_of_the_suspect_goes_with_them_and_the_victims_part_stays(bool asVictimToo)
    {
        var r = await SharedReportAsync();
        var entry = await PutOnReportAsync(r.IncidentId, r.PersonId, "Victim");
        await SectionAsync(r.IncidentId, r.VictimEntry, entry);
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 2), ("NameId", r.PersonId), ("VictimType", "I"), ("Relationships", "02ST"));
        var read = (await Send(new GetFamilyViolenceQuery(r.IncidentId)))!.Version;
        var orderId = asVictimToo ? await OrderedAsync(r, r.Suspect, r.Witness, entry) : await OrderedAsync(r, r.Suspect);

        await CarryOutAsync(orderId);

        // Whoever had it open before cannot put back what went.
        await Send(new AcquireIncidentLockCommand(r.IncidentId));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SaveFamilyViolenceCommand(r.IncidentId, read, new("Yes", SuspectMilitary: true, Victims: []))));
        await using var db = CreateDb();
        var section = await db.IncidentFamilyViolences.AsNoTracking().SingleAsync(s => s.IncidentId == r.IncidentId);
        Assert.Equal((null, null, null, null), (section.EarlierViolence, section.OrderRequestedBy, section.SuspectMilitary, section.MilitaryNoticeAtUtc));
        // What was found and done for the victim is the victim's.
        Assert.Equal((true, true, false), (section.ChildrenPresent, section.DeadlyWeapon, section.FosterHome));
        Assert.Equal("Yes", await db.Incidents.Where(i => i.Id == r.IncidentId).Select(i => i.FamilyViolenceAnswer).SingleAsync());
        Assert.Equal(asVictimToo ? [r.VictimEntry] : new HashSet<Guid> { r.VictimEntry, entry }, section.Victims.Select(v => v.InvolvementId).ToHashSet());
        Assert.All(section.Victims, v => Assert.Equal(("Refused", true, "Visible", true), (v.NoticeNotGiven, v.BreathingImpeded, v.Injury, v.InjuriesPhotographed)));
        if (asVictimToo)
            Assert.Empty(await PlacesOfPersonAsync(r, entry));
    }

    /// <summary>Somebody who was no offender on the report is taken out of it: what the section says of the suspect is somebody else's, and stays.</summary>
    [Fact]
    public async Task What_the_family_violence_section_says_of_the_suspect_stays_when_a_victim_is_taken_out()
    {
        var r = await SharedReportAsync();
        var other = await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Marrow", "Tess", new DateTime(1980, 5, 6)), "Victim");
        await SectionAsync(r.IncidentId, r.VictimEntry, other);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.VictimId, r.VictimEntry);
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var section = await db.IncidentFamilyViolences.AsNoTracking().SingleAsync(s => s.IncidentId == r.IncidentId);
        Assert.Equal(("Yes", "Officer", true), (section.EarlierViolence, section.OrderRequestedBy, section.SuspectMilitary));
        Assert.NotNull(section.MilitaryNoticeAtUtc);
        Assert.Equal([other], section.Victims.Select(v => v.InvolvementId));
    }

    [Fact]
    public async Task A_family_violence_section_goes_whole_with_its_report()
    {
        var r = await SharedReportAsync();
        await SectionAsync(r.IncidentId, r.VictimEntry);
        Guid section;
        await using (var db = CreateDb())
            section = await db.IncidentFamilyViolences.Where(s => s.IncidentId == r.IncidentId).Select(s => s.Id).SingleAsync();
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, r.OtherArrestId));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([r.IncidentId, r.VictimEntry, section], MayNameIt));
        await using var after = CreateDb();
        Assert.False(await after.IncidentFamilyViolences.IgnoreQueryFilters().AnyAsync());
    }

    /// <summary>Their entries stand under a record that was merged into the one the line names.</summary>
    [Fact]
    public async Task Entries_under_a_name_record_that_was_merged_into_theirs_go_too()
    {
        var r = await SharedReportAsync();
        var second = await CreateNameAsync("Quillfeather", "Marl", new DateTime(1990, 3, 4));
        var entry = await PutOnReportAsync(r.IncidentId, second, "Suspect");
        await using (var linking = CreateDb())
            await linking.Database.ExecuteSqlAsync($"UPDATE \"IncidentOffenders\" SET \"NameId\" = {second} WHERE \"NameId\" = {r.PersonId}");
        await Send(new MergeNamesCommand(r.PersonId, second, [], "The same person."));
        await DeliverOutboxAsync();
        await using (var unmoved = CreateDb()) // as an entry that the merge did not move
            await unmoved.Database.ExecuteSqlAsync($"UPDATE \"NameInvolvements\" SET \"NameId\" = {second} WHERE \"Id\" = {entry}");
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness, entry);
        await ReadTextsAsync(orderId); // why the records were merged, since the merge loses what it says of the report

        await CarryOutAsync(orderId);

        // That the two are one is their own name record's, and stays with it.
        Assert.Empty(await TracesAsync([r.Suspect, entry], [.. MayNameIt, "CourtOrderLineInvolvements"]));
        await using var db = CreateDb();
        Assert.False(await db.NameInvolvements.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == r.IncidentId && (x.NameId == second || x.NameId == r.PersonId)));
        Assert.Equal(r.OtherId, Assert.Single((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId)).Offenders).NameId);
    }

    /// <summary>
    /// What a merge of the person's name records says it moved from the one to the other goes as what it moved does: that they were an offender and drove, always; that they
    /// were a witness and whose the vehicle was, only when they are on the report no more.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_merge_of_their_name_records_says_of_the_report_only_what_it_still_says_of_them(bool isStillOn)
    {
        var r = await SharedReportAsync();
        var survivor = await CreateNameAsync("Quillfether", "Marlow", new DateTime(1990, 4, 21));
        await Send(new MergeNamesCommand(survivor, r.PersonId, [], "The same person."));
        await DeliverOutboxAsync();
        string[] onReport = [NameMergeEntryKinds.IncidentOffender, NameMergeEntryKinds.Involvement, NameMergeEntryKinds.VehicleDriver, NameMergeEntryKinds.VehicleOwner];
        async Task<List<string>> SaidAsync()
        {
            await using var db = CreateDb();
            return (await db.NameMerges.SelectMany(m => m.Entries).Select(e => e.Kind).ToListAsync()).Where(onReport.Contains).Order(StringComparer.Ordinal).ToList();
        }
        Assert.Equal([NameMergeEntryKinds.IncidentOffender, NameMergeEntryKinds.Involvement, NameMergeEntryKinds.Involvement, NameMergeEntryKinds.VehicleDriver,
            NameMergeEntryKinds.VehicleOwner], await SaidAsync());
        var orderId = await OrderedAsync(r with { PersonId = survivor }, isStillOn ? [r.Suspect] : [r.Suspect, r.Witness]);
        await ReadTextsAsync(orderId); // why the records were merged

        await CarryOutAsync(orderId);

        Assert.Equal(isStillOn ? [NameMergeEntryKinds.Involvement, NameMergeEntryKinds.VehicleOwner] : [], await SaidAsync());
    }

    /// <summary>
    /// What a blotter asked about the person because of the report, on its own row and on that of another's arrest on it, and what was answered. Asked
    /// because of another report on the same blotter, it is not this order's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_age_a_blotter_asked_because_they_were_on_the_report_is_not_kept_on_it(bool alsoOnAnother)
    {
        var r = await SharedReportAsync();
        var another = Guid.NewGuid();
        var (person, victim) = ($"name.{r.PersonId}.child", $"name.{r.VictimId}.child");
        BlotterRowContent Row(string type, Guid id) => new($"{type.ToLowerInvariant()}.{id:D}", type, id, "26-X", BlotterTreatment.Full,
            [new BlotterHeldPerson(person, "A witness", true), new BlotterHeldPerson(victim, "A victim", true)], false,
            new BlotterPrintedRow(type, "26-X", "Monday", "Theft", null, null, null));
        List<BlotterRowContent> rows = [Row(AuditSubjects.Incident, r.IncidentId), Row(AuditSubjects.Arrest, r.OtherArrestId)];
        if (alsoOnAnother)
            rows.Add(Row(AuditSubjects.Incident, another));
        await using (var before = CreateDb())
        {
            var now = DateTime.UtcNow;
            PreparedPublicOutput Prepared(IReadOnlyList<BlotterRowContent> of) => PreparedPublicOutput.PrepareBlotter(JurisdictionId, AgencyA, Today,
                PublicOutputContent.Serialize(new BlotterContent(Today, of, "", [])), new string('a', PublicOutputs.Sha256Length), of.Count, 0,
                [(PublicOutputs.AgeConfirmed, person), (PublicOutputs.AgeConfirmed, victim)], UserA, now);
            var issued = Prepared(rows);
            var issue = IssuedPublicOutput.Issue(issued, Guid.NewGuid(), "P-2026-000779", new string('a', PublicOutputs.Sha256Length),
                rows.Select(x => (x.RecordType, x.RecordId)).ToList(), [], null, UserB, now);
            issued.MarkIssued(issue.Id);
            before.PreparedPublicOutputs.AddRange(issued, Prepared([rows[1]]));
            before.IssuedPublicOutputs.Add(issue);
            await before.SaveChangesAsync();
        }
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        // The one not issued asked it on the row of the other's arrest: it is prepared again.
        var left = await db.PreparedPublicOutputs.AsNoTracking().SingleAsync();
        var content = PublicOutputContent.Deserialize<BlotterContent>(left.ContentJson);
        Guid[] records = alsoOnAnother ? [r.OtherArrestId, another] : [r.OtherArrestId];
        Assert.Equal(records, content.Rows.Select(x => x.RecordId));
        Assert.Equal([victim], content.Rows[0].HeldPeople.Select(p => p.Key));
        string[] answered = alsoOnAnother ? [person, victim] : [victim];
        Assert.Equal(answered.Order(StringComparer.Ordinal), left.Decisions.Select(d => d.Key).Order(StringComparer.Ordinal));
        if (!alsoOnAnother)
            Assert.Empty(await PlacesOfPersonAsync(r));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Their_filings_and_the_packets_that_name_them_go_and_the_filing_of_another_stays(bool anothersPacketNamesThem)
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var own = await FileAsync(caseId, r.PersonId, r.ArrestId);
        var others = await FileAsync(caseId, r.OtherId, r.OtherArrestId);
        await Send(new ExportFilingPacketCommand(others, 1));
        await DeliverOutboxAsync();
        await using (var before = CreateDb())
        {
            Assert.Equal(2, await before.CaseFilingPackets.CountAsync());
            if (!anothersPacketNamesThem) // as one that was sent before they were on the report
            {
                var sent = await before.CaseFilingPackets.AsNoTracking().SingleAsync(p => p.FilingId == others);
                var packet = FilingPacket.Deserialize(sent.Content);
                var number = await before.Names.Where(n => n.Id == r.PersonId).Select(n => n.RecordNumber).SingleAsync();
                var without = (packet with { OtherRecords = null, Persons = packet.Persons.Where(p => p.NameRecordNumber() != number).ToList() }).Serialize();
                Assert.NotEqual(sent.Content, without);
                await before.Database.ExecuteSqlAsync($"UPDATE \"CaseFilingPackets\" SET \"Content\" = {without} WHERE \"Id\" = {sent.Id}");
            }
        }
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        Assert.Empty(await TracesAsync([own], MayNameIt));
        await using var db = CreateDb();
        Assert.Equal(caseId, await db.Cases.Select(c => c.Id).SingleAsync());
        Assert.Equal(others, await db.CaseFilings.Select(f => f.Id).SingleAsync());
        Assert.Equal(1, await db.CaseFilingExports.CountAsync(e => e.FilingId == others)); // that it was sent, and when, stays
        Guid[] kept = anothersPacketNamesThem ? [] : [others];
        Assert.Equal(kept, await db.CaseFilingPackets.Select(p => p.FilingId).ToListAsync());
    }

    /// <summary>
    /// A file sent to the prosecutor (roadmap 1.8, D26) that somebody decides should go takes what the filing says of it and every packet that
    /// lists it. One that stays with its title redacted takes the packets, which hold it as it was.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_was_sent_to_the_prosecutor_goes_with_the_packets_that_list_it(bool deleted)
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var (theirs, door) = (await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId), await AddFileAsync(AttachmentOwnerTypes.Case, caseId));
        await using (var titled = CreateDb())
        {
            await titled.Attachments.Where(a => a.Id == theirs).ExecuteUpdateAsync(a => a.SetProperty(x => x.Title, "The heron man at the till"));
        }
        var filingId = await FileAsync(caseId, r.OtherId, r.OtherArrestId);
        await DeliverOutboxAsync();
        await using (var before = CreateDb())
        {
            var sent = await before.CaseFilingPackets.AsNoTracking().SingleAsync();
            var packet = FilingPacket.Deserialize(sent.Content);
            Assert.Equal([theirs, door], packet.Attachments!.Select(a => a.Id));
            // As one that was sent before they were on the report, so that only the file can take it.
            var number = await before.Names.Where(n => n.Id == r.PersonId).Select(n => n.RecordNumber).SingleAsync();
            var without = (packet with { OtherRecords = null, Persons = packet.Persons.Where(p => p.NameRecordNumber() != number).ToList() }).Serialize();
            await before.Database.ExecuteSqlAsync($"UPDATE \"CaseFilingPackets\" SET \"Content\" = {without} WHERE \"Id\" = {sent.Id}");
        }
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, deleted ? [] : ["heron man"]);
        await DecideFilesAsync(orderId, deleted ? [theirs] : []);

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(["heron man"]));
        await using var db = CreateDb();
        Assert.Equal(0, await db.CaseFilingPackets.CountAsync());
        var filing = await db.CaseFilings.Include(f => f.DisclosedItems).AsNoTracking().SingleAsync(f => f.Id == filingId);
        Guid[] kept = deleted ? [door] : [theirs, door];
        Assert.Equal(kept.Order(), filing.DisclosedItems.Where(i => i.ItemType == CaseFilings.AttachmentItem).Select(i => i.ItemId).Order());
        Assert.Equal(kept.Order(), await db.Attachments.IgnoreQueryFilters().Select(a => a.Id).Order().ToListAsync());
    }

    /// <summary>A packet stays where the file that goes was never on it.</summary>
    [Fact]
    public async Task A_packet_that_does_not_list_the_file_that_goes_stays()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var filingId = await FileAsync(caseId, r.OtherId, r.OtherArrestId);
        var later = await AddFileAsync(AttachmentOwnerTypes.Case, caseId);
        await DeliverOutboxAsync();
        await using (var before = CreateDb())
        {
            var sent = await before.CaseFilingPackets.AsNoTracking().SingleAsync();
            var packet = FilingPacket.Deserialize(sent.Content);
            var number = await before.Names.Where(n => n.Id == r.PersonId).Select(n => n.RecordNumber).SingleAsync();
            var without = (packet with { OtherRecords = null, Persons = packet.Persons.Where(p => p.NameRecordNumber() != number).ToList() }).Serialize();
            await before.Database.ExecuteSqlAsync($"UPDATE \"CaseFilingPackets\" SET \"Content\" = {without} WHERE \"Id\" = {sent.Id}");
        }
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await DecideFilesAsync(orderId, later);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(filingId, await db.CaseFilingPackets.Select(p => p.FilingId).SingleAsync());
        Assert.Empty(await db.Attachments.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_case_somebody_set_aside_from_the_order_and_that_has_their_filing_is_put_on_it_first()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await ReadTextsAsync(orderId);
        Assert.Contains("Put the case on the order", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copies_made_of_the_report_with_the_person_on_it_go_and_that_they_left_stays()
    {
        var r = await SharedReportAsync();
        var issued = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueReleaseCopyAsync(issued);
        var draft = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueBlotterAsync(r.IncidentId, AuditSubjects.Incident);
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        await using var db = CreateDb();
        Assert.Empty(await db.ReleaseCopyFiles.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(ReleaseCopies.Issued, await db.ReleaseCopies.Where(c => c.Id == issued).Select(c => c.Status).SingleAsync());
        Assert.Equal((ReleaseCopies.Discarded, "The report changed. Start a new copy."),
            await db.ReleaseCopies.Where(c => c.Id == draft).Select(c => new ValueTuple<string, string?>(c.Status, c.DiscardReason)).SingleAsync());
        Assert.False(await db.IssuedPublicOutputs.AnyAsync(o => o.Records.Any(x => x.RecordId == r.IncidentId)));
        Assert.Equal((1, 0), (await db.IssuedPublicOutputs.CountAsync(), await db.IssuedPublicOutputFiles.CountAsync()));
        // The list of what left was stored before any of it went.
        Assert.Contains((await CopiesAsync(orderId)).Copies, c => c.Kind == CourtOrders.ReleasedCopy);
    }

    [Fact]
    public async Task What_the_report_says_of_them_is_read_and_taken_out_and_no_copy_of_it_is_left()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Arrest of the heron man", "Marlowe Quillfeather, the heron man, hid in the shed. Orson Vexley ran.");
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        var waits = await RefusedAsync(orderId);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, waits.Code);

        await ReadTextsAsync(orderId, "Marlowe Quillfeather, the heron man,", "the heron man");
        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(["heron man"]));
        await using var db = CreateDb();
        Assert.Equal("[redacted] hid in the shed. Orson Vexley ran.", await db.Narratives.Select(n => n.Content).SingleAsync());
    }

    [Fact]
    public async Task Each_file_on_the_report_waits_for_somebody_who_opened_it_to_say_whether_it_goes()
    {
        var r = await SharedReportAsync();
        var (theirs, door) = (await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId), await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId));
        string key;
        await using (var db = CreateDb())
            key = await db.Attachments.Where(a => a.Id == theirs).Select(a => a.StorageKey).SingleAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId)).Code);
        var files = (await TextsAsync(orderId)).Texts.Where(t => t.IsFile).ToList();
        Assert.Equal(2, files.Count);
        // A file is not a text: nothing in it is marked, and nobody passes over it as one that says nothing.
        var version = (await TextsAsync(orderId)).ScopeVersion;
        Assert.Equal("court-order.text", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderTextCommand(orderId, version, files[0].ItemId, files[0].Digest, null)))).Code);

        await DecideFilesAsync(orderId, theirs);
        await CarryOutAsync(orderId);

        await using (var trail = CreateDb())
        {
            // That one goes and one stays is on the trail; which, is not.
            var rows = await trail.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking()
                .Where(a => a.RequestName == nameof(KeepCourtOrderFileCommand) || a.RequestName == nameof(DeleteCourtOrderFileCommand)).ToListAsync();
            Assert.Equal([nameof(DeleteCourtOrderFileCommand), nameof(KeepCourtOrderFileCommand)], rows.Select(a => a.RequestName!).Order(StringComparer.Ordinal));
            Assert.All(rows, a => Assert.Equal(((Guid?)orderId, 0), (a.AggregateId, a.Subjects.Count)));
        }
        await using var after = CreateDb();
        Assert.Equal(door, await after.Attachments.IgnoreQueryFilters().Select(a => a.Id).SingleAsync());
        Assert.False(RecordFiles.Files.ContainsKey(key));
        Assert.Single(RecordFiles.Files);
    }

    /// <summary>A file that was taken off the report is still kept, and is opened only by somebody who may see such files.</summary>
    [Fact]
    public async Task A_file_that_was_taken_off_the_report_waits_for_somebody_who_can_open_it()
    {
        var r = await SharedReportAsync();
        var file = await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        await Send(new RemoveAttachmentCommand(file, "Added to the wrong report."));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId);

        ActWith(Without(Permissions.RecordsDelete));
        var review = await TextsAsync(orderId);
        Assert.DoesNotContain(review.Texts, t => t.IsFile);
        Assert.Equal(1, review.HiddenUnread);

        ActWith(Clerk);
        Assert.Equal((Guid?)file, Assert.Single((await TextsAsync(orderId)).Texts, t => t.IsFile).AttachmentId);
        await DecideFilesAsync(orderId, file);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Empty(await db.Attachments.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(RecordFiles.Files);
    }

    /// <summary>1.27: a file can show a protected victim whatever it is called, so whoever is shown one on the report saw who they are.</summary>
    [Fact]
    public async Task Files_of_a_report_with_a_protected_victim_are_on_the_trail_as_shown()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Shed", "Orson Vexley ran.");
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        Assert.False(await IsVictimOnTrailAsync()); // no text says who the victim is

        await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        Assert.True(await IsVictimOnTrailAsync());

        async Task<bool> IsVictimOnTrailAsync()
        {
            await using var db = CreateDb();
            await db.AuditLogReadModels.ExecuteDeleteAsync();
            Assert.NotEmpty((await TextsAsync(orderId)).Texts);
            var pseudonym = await db.VictimPseudonyms.Select(p => p.Id).SingleAsync();
            var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
            return rows.Where(x => x.EventType == nameof(GetIncidentByIdQuery)).Any(x => x.Subjects.Any(s => s.RecordId == pseudonym));
        }
    }

    /// <summary>D23: a request the person themselves made about nothing but the report they are taken out of goes whole, with the copies made for it.</summary>
    [Fact]
    public async Task A_request_the_person_made_about_the_report_goes_whole_with_its_copies()
    {
        var r = await SharedReportAsync();
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId, requester: "Marlowe Quillfeather"));
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        var request = Assert.Single((await TextsAsync(orderId)).Texts, t => t.CanDeleteRequest);

        await Send(new DeleteCourtOrderTextRequestCommand(orderId, (await TextsAsync(orderId)).ScopeVersion, request.ItemId, request.Digest, null));
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        Assert.Equal(["CourtOrderCopiesLeft.Recipient"], await PlacesOfPersonAsync(r)); // whom a copy went to is on the order's own list (D30)
        await using var db = CreateDb();
        Assert.Equal((0, 0), (await db.ReleaseRequests.IgnoreQueryFilters().CountAsync(), await db.ReleaseCopies.IgnoreQueryFilters().CountAsync()));
        Assert.Contains((await CopiesAsync(orderId)).Copies, c => c.Kind == CourtOrders.ReleasedCopy);
    }

    [Fact]
    public async Task An_entry_of_the_person_that_is_written_while_the_order_is_carried_out_stops_it()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        Executor.BeforeCommit = async db =>
        {
            await db.NameInvolvements.Where(x => x.Id == r.VictimEntry).ExecuteUpdateAsync(s => s.SetProperty(x => x.NameId, r.PersonId));
        };

        Assert.Equal("court-order.busy", (await RefusedAsync(orderId)).Code);

        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);
    }

    [Fact]
    public async Task Nothing_that_was_said_of_the_report_with_the_person_on_it_waits_to_be_sent_again()
    {
        var r = await SharedReportAsync();
        await using (var db = CreateDb())
        {
            Assert.True(await db.OutboxMessages.CountAsync(m => m.AggregateId == r.IncidentId) > 0);
            db.DeadLetterMessages.Add(DeadLetterMessage.From(await db.OutboxMessages.FirstAsync(m => m.AggregateId == r.IncidentId)));
            await db.SaveChangesAsync();
        }
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Empty(await PlacesOfPersonAsync(r, r.Witness));
        Assert.Empty(await after.DeadLetterMessages.ToListAsync());
    }
}
