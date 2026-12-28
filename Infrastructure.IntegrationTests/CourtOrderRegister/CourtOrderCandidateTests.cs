using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The candidate search and its set-asides (roadmap 1.20 and 3.3, PR 3; decisions D8, D12, D14 and D25 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>) through the real pipeline on SQLite: what is proposed and why, what
/// a clerk who cannot open a record is told about it, what is never proposed, and that nothing the search finds is left
/// undecided before a scope is declared or an order is closed as having no records.
/// </summary>
public sealed class CourtOrderCandidateTests : MasterIndexHarness
{
    private const string SubjectName = "Marlowe Quillfeather";
    private static readonly DateTime SubjectBirth = new(1990, 4, 12);

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);
    private static readonly Guid Supervisor = Guid.NewGuid();

    public CourtOrderCandidateTests() => ActWith(Clerk);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

    private Task<LoggedCourtOrder> LogAsync(
        string kind = CourtOrderKinds.TexasExpunction, string subject = SubjectName, DateOnly? birth = null, DateOnly? matterDay = null,
        string? authority = null, bool noBirth = false) =>
        Send(new LogCourtOrderCommand(
            kind, "County Court at Law No. 9", "CR-2025-00417-EXP", "Example", null, null, subject,
            noBirth ? null : birth ?? DateOnly.FromDateTime(SubjectBirth), authority,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", matterDay ?? new DateOnly(2025, 3, 9), null, null, null, null)]));

    private async Task<Guid> ArrestOfAsync(Guid nameId, DateTime arrestedAt, Guid? incidentId = null)
    {
        long[] incidents = [];
        if (incidentId is { } id)
        {
            await using var db = CreateDb();
            incidents = [await db.Incidents.Where(i => i.Id == id).Select(i => i.RecordNumber).SingleAsync()];
        }
        await Send(new CreateArrestCommand(nameId, arrestedAt, incidents, $"AR-{Guid.NewGuid():N}"[..14]));
        await using var read = CreateDb();
        return await read.Arrests.Where(a => a.NameId == nameId && a.ArrestedAt == arrestedAt).Select(a => a.Id).SingleAsync();
    }

    private async Task InvolveAsync(Guid incidentId, Guid nameId, string role) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid orderId) => (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;

    private async Task RestrictAsync(Guid recordId, string type, RecordRestrictions restrictions)
    {
        await using var db = CreateDb();
        db.Set<RestrictedRecord>().Add(new RestrictedRecord(recordId, JurisdictionId, AgencyA, type, restrictions, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private static DateTime DaysAgo(int days, int hour = 10) => DateTime.UtcNow.Date.AddDays(-days).AddHours(hour);

    [Fact]
    public async Task The_search_proposes_the_persons_records_their_reports_and_the_days_matches_and_says_why()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        var caseId = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(incident));
        var arrest = await ArrestOfAsync(person, DaysAgo(30), incident);
        var witnessed = await CreateIncidentAsync();
        await InvolveAsync(witnessed, person, "Witness");

        // Someone else born the same day, and someone else arrested on the day the order lists.
        var sameBirth = await ArrestOfAsync(await CreateNameAsync("Smithers", "Gale", SubjectBirth), DaysAgo(40));
        var matterDay = DaysAgo(50);
        var sameDay = await ArrestOfAsync(await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), matterDay);
        // And someone else on another day: not proposed.
        var unrelated = await ArrestOfAsync(await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), DaysAgo(60));

        var logged = await LogAsync(matterDay: DateOnly.FromDateTime(matterDay));
        var found = await CandidatesAsync(logged.Id);

        CourtOrderCandidateDto At(Guid id) => Assert.Single(found.Candidates, c => c.RecordId == id);
        Assert.Contains(CourtOrders.MatchedName, At(arrest).Reasons);
        Assert.Contains(CourtOrders.MatchedDateOfBirth, At(arrest).Reasons);
        Assert.Equal([person], At(arrest).PersonNameIds);
        Assert.Contains(CourtOrders.MatchedLinked, At(incident).Reasons);
        Assert.Equal([CourtOrders.MatchedLinked], At(caseId).Reasons);
        Assert.Null(At(caseId).RecordNumber);
        Assert.Contains(CourtOrders.MatchedPersonInvolved, At(witnessed).Reasons);
        Assert.Contains(CourtOrders.MatchedDateOfBirth, At(sameBirth).Reasons);
        Assert.DoesNotContain(CourtOrders.MatchedName, At(sameBirth).Reasons);
        Assert.Equal([CourtOrders.MatchedMatterDate], At(sameDay).Reasons);
        Assert.DoesNotContain(found.Candidates, c => c.RecordId == unrelated);

        // The person the index matched, and where the order would start each record (D14): nothing is in scope yet.
        Assert.Equal(person, Assert.Single(found.Persons!).NameId);
        Assert.Equal(CourtOrders.Remove, At(arrest).SuggestedDisposition);
        Assert.Equal([CourtOrders.Remove, CourtOrders.Retain], At(arrest).AllowedDispositions);
        Assert.False(At(incident).ConcernsOthers);
        Assert.Equal(CourtOrders.Remove, At(incident).SuggestedDisposition);
        Assert.False(At(arrest).ConcernsOthers);
        // Someone else's arrest is proposed with nothing suggested for it.
        Assert.True(At(sameBirth).ConcernsOthers);
        Assert.Null(At(sameBirth).SuggestedDisposition);
        Assert.Equal(CourtOrders.OtherPersonsRecordNote, found.OtherPersonsRecordNote);
        Assert.All(found.Candidates, c => Assert.Equal(GetCourtOrderCandidatesHandler.Undecided, c.Decision));
        Assert.Equal(found.Candidates.Count, found.UndecidedCount);
        Assert.Equal(0, found.HiddenCount);
        Assert.Empty((await Send(new GetCourtOrderQuery(logged.Id)))!.ScopeLines);
        Assert.Null(found.ReachesPersonNote);
        Assert.NotNull(found.JuvenileNote);
        Assert.Equal(CourtOrders.SharedReportNote, found.SharedReportNote);

        // A record in the scope, and one set aside, say so.
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove));
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.ArrestRecord, sameBirth), new(CourtOrders.ArrestRecord, sameDay)], CourtOrders.DifferentPerson));
        found = await CandidatesAsync(logged.Id);
        Assert.Equal(GetCourtOrderCandidatesHandler.InScope, At(arrest).Decision);
        Assert.Equal(CourtOrders.Remove, At(arrest).Disposition);
        Assert.Equal(GetCourtOrderCandidatesHandler.SetAside, At(sameDay).Decision);
        Assert.Equal(CourtOrders.DifferentPerson, At(sameDay).SetAsideReason);
        Assert.Equal(3, found.UndecidedCount); // the incident, its case and the one witnessed

        // The scope cannot be declared complete, nor the order closed as no records, while one is undecided.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)));
        Assert.Equal("court-order.candidates-undecided", refused.Code);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.IncidentRecord, witnessed)], CourtOrders.NotCoveredByOrder, "A report the person witnessed."));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Remove));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.CaseRecord, caseId, CourtOrders.Remove));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.Equal(CourtOrders.Scoped, order.Status);
        Assert.Equal(3, order.SetAsides.Count);
        Assert.All(order.SetAsides, a => Assert.True(a.Readable));
        Assert.Equal("A report the person witnessed.", order.SetAsides.Single(a => a.RecordId == witnessed).Note);

        // A record entered between the declaration and the confirmation is decided before the scope is confirmed.
        await ArrestOfAsync(person, DaysAgo(2));
        ActAs(Supervisor, AgencyA);
        var stale = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion))));
        Assert.Equal("court-order.candidates-undecided", stale.Code);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_name_read_from_the_order_finds_its_person_whichever_way_it_is_written()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));

        foreach (var written in new[]
                 {
                     "QUILLFEATHER, MARLOWE J.", "Marlowe J. Quillfeather Jr.", "marlowe quillfeather", "Marlowe Quillfeather, Jr.",
                     "Marlowe Q. Quillfeather, III", "QUILLFEATHER, MARLOWE, JR.",
                 })
        {
            var logged = await LogAsync(subject: written);
            var found = await CandidatesAsync(logged.Id);
            Assert.Contains(CourtOrders.MatchedName, Assert.Single(found.Candidates, c => c.RecordId == arrest).Reasons);
        }

        Assert.Equal([("Quillfeather", "Marlowe")], CourtOrderCandidateSearch.Readings("Quillfeather, Marlowe J."));
        Assert.Equal([("Quillfeather", "Marlowe")], CourtOrderCandidateSearch.Readings("Marlowe Quillfeather III"));
        // A suffix after a comma is not a given name: the name before it is read as written.
        Assert.Equal(("Quillfeather", "Marlowe"), CourtOrderCandidateSearch.Readings("Marlowe Quillfeather, Jr.")[0]);
        Assert.Equal(("Quillfeather", "Marlowe"), CourtOrderCandidateSearch.Readings("Quillfeather, Marlowe, Jr.")[0]);
        Assert.Equal([("Cruz", "Juan"), ("La Cruz", "Juan"), ("De La Cruz", "Juan")], CourtOrderCandidateSearch.Readings("Juan De La Cruz"));
    }

    [Fact]
    public async Task The_person_as_recorded_at_the_arrest_is_matched_after_the_name_record_changes()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        // The name record is corrected to someone else: the arrest's copy still holds the name given at the time.
        await using (var db = CreateDb())
        {
            var name = await db.Names.SingleAsync(n => n.Id == person);
            db.Entry(name).Property(nameof(Name.LastOrBusinessName)).CurrentValue = "Brackenridge";
            db.Entry(name).Property(nameof(Name.DateOfBirth)).CurrentValue = new DateTime(1971, 1, 1);
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
        {
            db.NameMatchKeyReadModels.RemoveRange(db.NameMatchKeyReadModels.Where(k => k.NameId == person));
            await db.SaveChangesAsync();
        }

        var logged = await LogAsync();
        var candidate = Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == arrest);
        Assert.Contains(CourtOrders.MatchedRecordedName, candidate.Reasons);
    }

    [Fact]
    public async Task A_surname_recorded_with_an_apostrophe_is_matched_without_one()
    {
        var person = await CreateNameAsync("O'Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        // Only the copy recorded at the arrest can match: the name record now names someone else.
        await using (var db = CreateDb())
        {
            var name = await db.Names.SingleAsync(n => n.Id == person);
            db.Entry(name).Property(nameof(Name.LastOrBusinessName)).CurrentValue = "Brackenridge";
            db.Entry(name).Property(nameof(Name.DateOfBirth)).CurrentValue = new DateTime(1971, 1, 1);
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
        {
            db.NameMatchKeyReadModels.RemoveRange(db.NameMatchKeyReadModels.Where(k => k.NameId == person));
            await db.SaveChangesAsync();
        }

        // The order states the name without the apostrophe and gives no date of birth.
        var logged = await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasExpunction, "County Court at Law No. 9", "CR-2025-00418-EXP", "Example", null, null,
            "OQUILLFEATHER, MARLOWE", null, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]));
        var candidate = Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == arrest);
        Assert.Contains(CourtOrders.MatchedRecordedName, candidate.Reasons);
    }

    [Fact]
    public async Task A_deleted_record_is_proposed_by_its_number_and_another_agencys_record_never_is()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        await using (var db = CreateDb())
        {
            (await db.Arrests.SingleAsync(a => a.Id == arrest)).SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        ActAs(UserB, AgencyB);
        var theirs = await ArrestOfAsync(person, DaysAgo(20));
        var theirOrder = await LogAsync();
        Assert.Equal([theirs], (await CandidatesAsync(theirOrder.Id)).Candidates.Select(c => c.RecordId));
        ActAs(UserA, AgencyA);

        var logged = await LogAsync();
        var found = await CandidatesAsync(logged.Id);
        var deleted = Assert.Single(found.Candidates);
        Assert.Equal(arrest, deleted.RecordId);
        Assert.NotNull(deleted.RecordNumber);
        Assert.Equal(DateOnly.FromDateTime(DaysAgo(30)), deleted.On);

        // A clerk who may not see deleted arrests is shown its number, never its date (D30).
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestDelete])));
        deleted = Assert.Single((await CandidatesAsync(logged.Id)).Candidates);
        Assert.NotNull(deleted.RecordNumber);
        Assert.Null(deleted.On);
        // Nor the reasons that would give its date or its person's date of birth back.
        Assert.Contains(CourtOrders.MatchedName, deleted.Reasons);
        Assert.DoesNotContain(CourtOrders.MatchedDateOfBirth, deleted.Reasons);
        ActWith(Clerk);
    }

    [Fact]
    public async Task A_candidate_the_clerk_cannot_open_is_counted_never_shown_and_holds_the_scope_open()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        long number;
        await using (var db = CreateDb())
            number = await db.Arrests.Where(a => a.Id == arrest).Select(a => a.RecordNumber).SingleAsync();
        await RestrictAsync(arrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sensitive);
        var logged = await LogAsync();

        // A supervisor who took no part in the arrest and does not qualify for sensitive records.
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSensitive])));
        var found = await CandidatesAsync(logged.Id);
        Assert.Empty(found.Candidates);
        Assert.Equal(1, found.HiddenCount);
        Assert.Equal(1, found.HiddenUndecidedCount);
        Assert.Equal(1, found.UndecidedCount);
        // Name and arrest numbers count from the same start, so the number is looked for where the arrest would be.
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(found), [arrest.ToString()]);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(found.Candidates), [number.ToString()]);

        // They can neither decide it nor go past it.
        var notFound = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.DifferentPerson)));
        Assert.Equal("Record not found.", notFound.Message);
        var noRecords = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Searched.")));
        Assert.Equal("court-order.candidates-undecided", noRecords.Code);

        // Someone who can open it decides it; the supervisor still cannot confirm a close that rests on it.
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.DifferentPerson));
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Searched by name and date of birth."));
        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSensitive])));
        found = await CandidatesAsync(logged.Id);
        Assert.Equal(1, found.HiddenCount);
        Assert.Equal(0, found.HiddenUndecidedCount);
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        var hidden = Assert.Single(order.SetAsides);
        Assert.False(hidden.Readable);
        Assert.Null(hidden.RecordId);
        Assert.Null(hidden.Reason);
        Assert.False(order.CloseCanBeConfirmedByCaller);
        var unreadable = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, Guid.Parse(order.Version))));
        Assert.Equal("court-order.scope.unreadable", unreadable.Code);
        ActWith(Clerk);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_sealed_record_is_neither_proposed_nor_counted_for_anyone_but_a_custodian()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        var arrest = await ArrestOfAsync(person, DaysAgo(30), incident);
        await RestrictAsync(arrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        await RestrictAsync(incident, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed);
        var logged = await LogAsync();

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed])));
        var found = await CandidatesAsync(logged.Id);
        Assert.Empty(found.Candidates);
        Assert.Equal(0, found.HiddenCount);
        Assert.Equal(0, found.UndecidedCount);
        // Nothing is left for this clerk to decide, so they can propose to close the order as having no records. A custodian of records, who is
        // shown both, confirms it (CourtOrderSealRegisterTests).
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Searched."));
        ActWith(Clerk);
        Assert.Equal([arrest, incident], (await CandidatesAsync(logged.Id)).Candidates.Where(c => c.IsSealed).Select(c => c.RecordId)
            .OrderBy(id => id == incident));
    }

    [Fact]
    public async Task No_records_needs_every_candidate_decided_and_a_set_aside_answers_only_a_candidate()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var notCandidate = await ArrestOfAsync(await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), DaysAgo(60));
        var logged = await LogAsync();

        var undecided = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Did not look.")));
        Assert.Equal("court-order.candidates-undecided", undecided.Code);

        var notOne = await Assert.ThrowsAsync<DomainException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.ArrestRecord, notCandidate)], CourtOrders.DifferentPerson)));
        Assert.Equal("court-order.record", notOne.Code);
        var noNote = await Assert.ThrowsAsync<DomainException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.OtherSetAside)));
        Assert.Equal("court-order.note", noNote.Code);
        var tooMany = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, Enumerable.Range(0, CourtOrders.MaxSetAsidesPerRequest + 1).Select(_ => new CourtOrderCandidateRef(CourtOrders.ArrestRecord, Guid.NewGuid())).ToList(),
            CourtOrders.DifferentPerson)));
        Assert.Contains(tooMany.Errors, e => e.PropertyName == nameof(SetAsideCourtOrderCandidatesCommand.Records));

        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.DifferentPerson));
        // Set aside again, the same set-aside takes the new reason and note.
        var first = (await Send(new GetCourtOrderQuery(logged.Id)))!.SetAsides.Single();
        await Send(new SetAsideCourtOrderCandidatesCommand(
            logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.NotCoveredByOrder, "Another matter."));
        var again = (await Send(new GetCourtOrderQuery(logged.Id)))!.SetAsides.Single();
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(CourtOrders.NotCoveredByOrder, again.Reason);
        Assert.Equal("Another matter.", again.Note);
        // Taken back, it is undecided again; set aside once more, the close can be proposed.
        var setAsideId = again.Id;
        await Send(new RemoveCourtOrderSetAsideCommand(logged.Id, null, setAsideId));
        Assert.Equal(1, (await CandidatesAsync(logged.Id)).UndecidedCount);
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.DifferentPerson));
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "The only match is another man."));

        // A record entered since the proposal holds the second person's confirmation.
        await ArrestOfAsync(person, DaysAgo(1));
        ActAs(Supervisor, AgencyA);
        var version = Guid.Parse((await Send(new GetCourtOrderQuery(logged.Id)))!.Version);
        var held = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.NoRecords, version)));
        Assert.Equal("court-order.candidates-undecided", held.Code);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_texas_expunction_line_on_a_juveniles_arrest_needs_the_advisers_instruction_and_a_generic_order_does_not()
    {
        var birth = DateTime.UtcNow.Date.AddYears(-15);
        var person = await CreateNameAsync("Quillfeather", "Marlowe", birth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        // An adult arrested on the day the order lists.
        var adult = await ArrestOfAsync(await CreateNameAsync("Brackenridge", "Ottoline", new DateTime(1960, 2, 2)), DaysAgo(31));

        var logged = await LogAsync(birth: DateOnly.FromDateTime(birth), matterDay: DateOnly.FromDateTime(DaysAgo(31)));
        var found = await CandidatesAsync(logged.Id);
        Assert.Equal(CourtOrderKinds.TexasExpunctionJuvenileNote, found.JuvenileNote);
        Assert.True(Assert.Single(found.Candidates, c => c.RecordId == arrest).Juvenile);
        Assert.False(Assert.Single(found.Candidates, c => c.RecordId == adult).Juvenile);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove)));
        Assert.Equal("court-order.instruction", refused.Code);
        Assert.Equal(CourtOrderKinds.TexasExpunctionJuvenileNote, refused.Message);
        // A retained line's clause does not stand for the instruction (D12; the owner, 6 December 2026).
        var retained = await Assert.ThrowsAsync<DomainException>(() => Send(new AddCourtOrderScopeLineCommand(
            logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Retain, null, "Paragraph 3: the agency may retain.", true)));
        Assert.Equal("court-order.instruction", retained.Code);
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove,
            Instruction: "Adviser: entered under art. 45A.463; carry it out."));
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, adult)], CourtOrders.DifferentPerson));
        var line = (await Send(new GetCourtOrderQuery(logged.Id)))!.ScopeLines.Single(l => l.RecordId == arrest);
        Assert.Equal("Adviser: entered under art. 45A.463; carry it out.", line.Instruction);
        Assert.Null(line.Note);
        // The instruction stays required on a change of the line, whatever the disposition.
        var change = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, line.Id, CourtOrders.Retain, null, "Paragraph 3.", true)));
        Assert.Equal("court-order.instruction", change.Code);
        await Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, line.Id, CourtOrders.Retain, null, "Paragraph 3.", true,
            "Adviser: retain it as paragraph 3 says."));
        line = (await Send(new GetCourtOrderQuery(logged.Id)))!.ScopeLines.Single(l => l.RecordId == arrest);
        Assert.Equal(("Paragraph 3.", "Adviser: retain it as paragraph 3 says."), (line.Note, line.Instruction));

        // A generic order to destroy records carries no such check (D12 is the Texas profile's).
        var generic = await LogAsync(kind: CourtOrderKinds.GenericRemove, birth: DateOnly.FromDateTime(birth), authority: "Art. 45A.463, Code of Criminal Procedure");
        var genericFound = await CandidatesAsync(generic.Id);
        Assert.Null(genericFound.JuvenileNote);
        Assert.False(Assert.Single(genericFound.Candidates, c => c.RecordId == arrest).Juvenile);
        await Send(new AddCourtOrderScopeLineCommand(generic.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove));
    }

    [Fact]
    public async Task An_adults_arrest_for_what_they_did_as_a_child_needs_the_advisers_instruction()
    {
        // Post-MVP item 5: nineteen at the arrest, fifteen on a charge's offense date, which nothing else says.
        var birth = DateTime.UtcNow.Date.AddYears(-19);
        var arrest = await ArrestOfAsync(await CreateNameAsync("Quillfeather", "Marlowe", birth), DaysAgo(30));
        var logged = await LogAsync(birth: DateOnly.FromDateTime(birth), matterDay: DateOnly.FromDateTime(DaysAgo(30)));
        Assert.False(Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == arrest).Juvenile);

        await using (var db = CreateDb())
        {
            var charge = Charge.FromDpsList(JurisdictionId, AgencyA, "99990001", "THEFT", "PC", "31.03", OffenseLevel.ClassAMisdemeanor, 1, new DateOnly(2010, 1, 1));
            db.AddRange(charge, new ArrestChargeLink(JurisdictionId, arrest, charge.Id, UserA, 1, 1, DateOnly.FromDateTime(birth.AddYears(15))));
            await db.SaveChangesAsync();
        }

        Assert.True(Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == arrest).Juvenile);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove)));
        Assert.Equal("court-order.instruction", refused.Code);
    }

    [Fact]
    public async Task Removing_a_report_that_concerns_someone_else_whole_needs_the_advisers_instruction()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var shared = await CreateIncidentAsync();
        await ArrestOfAsync(person, DaysAgo(30), shared);
        await InvolveAsync(shared, await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6)), "Victim");
        var alone = await CreateIncidentAsync();
        await ArrestOfAsync(person, DaysAgo(31), alone);

        var logged = await LogAsync();
        var found = await CandidatesAsync(logged.Id);
        var sharedCandidate = Assert.Single(found.Candidates, c => c.RecordId == shared);
        Assert.True(sharedCandidate.ConcernsOthers);
        Assert.Equal(CourtOrders.Obliterate, sharedCandidate.SuggestedDisposition);
        var aloneCandidate = Assert.Single(found.Candidates, c => c.RecordId == alone);
        Assert.False(aloneCandidate.ConcernsOthers);
        Assert.Equal(CourtOrders.Remove, aloneCandidate.SuggestedDisposition);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, shared, CourtOrders.Remove)));
        Assert.Equal("court-order.instruction", refused.Code);
        Assert.Equal(CourtOrders.SharedReportNote, refused.Message);
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, alone, CourtOrders.Remove));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, shared, CourtOrders.Obliterate,
            person, "The victim's report stays; the person is taken out of it."));

        // Under any other effect nothing is removed, so the question is not asked.
        var sealing = await LogAsync(kind: CourtOrderKinds.TexasJuvenileSealing);
        var sealingFound = await CandidatesAsync(sealing.Id);
        Assert.Null(Assert.Single(sealingFound.Candidates, c => c.RecordId == shared).ConcernsOthers);
        Assert.Null(sealingFound.SharedReportNote);
        Assert.NotNull(sealingFound.ReachesPersonNote);
    }

    [Fact]
    public async Task The_trail_and_the_events_never_name_a_candidate_a_set_aside_or_its_note()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        var arrest = await ArrestOfAsync(person, DaysAgo(30), incident);
        var logged = await LogAsync();
        await CandidatesAsync(logged.Id);
        const string note = "Checked against the booking photograph of the other man";
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            [new(CourtOrders.ArrestRecord, arrest), new(CourtOrders.IncidentRecord, incident)], CourtOrders.OtherSetAside, note));
        var setAsideId = (await Send(new GetCourtOrderQuery(logged.Id)))!.SetAsides.First().Id;
        await Send(new RemoveCourtOrderSetAsideCommand(logged.Id, null, setAsideId));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.RecordType == "CourtOrder" || (a.RequestName != null && a.RequestName.Contains("CourtOrder")))
            .ToListAsync();
        Assert.Contains(rows, r => r.RequestName != null && r.RequestName.Contains(nameof(GetCourtOrderCandidatesQuery)));
        Assert.Contains(rows, r => r.Message.Contains("candidates set aside"));
        var rowIds = rows.Select(r => r.Id).ToList();
        var subjects = await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters().Where(s => rowIds.Contains(s.AuditEntryId)).ToListAsync();
        Assert.All(subjects, s => Assert.Equal(AuditSubjects.CourtOrder, s.RecordType));
        var trail = System.Text.Json.JsonSerializer.Serialize(new { rows, subjects });
        IdentifierLeakAssert.NotInJson(trail, [arrest.ToString(), incident.ToString(), person.ToString(), note, "Quillfeather"]);
        var events = System.Text.Json.JsonSerializer.Serialize(await db.OutboxMessages.IgnoreQueryFilters()
            .Where(o => o.Type.Contains("CourtOrder")).Select(o => o.Content).ToListAsync());
        IdentifierLeakAssert.NotInJson(events, [arrest.ToString(), incident.ToString(), note]);
    }

    [Fact]
    public async Task Removing_someone_elses_arrest_needs_the_advisers_instruction()
    {
        var other = await ArrestOfAsync(await CreateNameAsync("Smithers", "Gale", SubjectBirth), DaysAgo(40));
        var logged = await LogAsync();
        var candidate = Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == other);
        Assert.Equal([CourtOrders.MatchedDateOfBirth], candidate.Reasons);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, other, CourtOrders.Remove)));
        Assert.Equal("court-order.instruction", refused.Code);
        Assert.Equal(CourtOrders.OtherPersonsRecordNote, refused.Message);
        // Retaining it destroys nothing, so it needs no instruction beyond its clause.
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, other, CourtOrders.Retain, null,
            "Paragraph 3.", true));
        var lineId = (await Send(new GetCourtOrderQuery(logged.Id)))!.ScopeLines.Single().Id;
        // A note is not the instruction.
        Assert.Equal("court-order.instruction", (await Assert.ThrowsAsync<DomainException>(() => Send(new ChangeCourtOrderScopeLineCommand(
            logged.Id, null, lineId, CourtOrders.Remove, null, "Adviser: the order names him under the name he gave at the time.")))).Code);
        await Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, lineId, CourtOrders.Remove,
            Instruction: "Adviser: the order names him under the name he gave at the time."));
    }

    [Fact]
    public async Task A_report_is_a_juveniles_only_when_the_person_the_order_concerns_was_one()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        await ArrestOfAsync(person, DaysAgo(30), incident);
        await InvolveAsync(incident, await CreateNameAsync("Brackenridge", "Tamsin", DateTime.UtcNow.Date.AddYears(-15)), "Suspect");

        var logged = await LogAsync();
        var found = await CandidatesAsync(logged.Id);
        Assert.False(Assert.Single(found.Candidates, c => c.RecordId == incident).Juvenile);
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Obliterate,
            person, "A co-defendant's report."));
    }

    [Fact]
    public async Task Correcting_the_subject_or_adding_a_matter_puts_what_it_changes_back_to_decide()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var other = await ArrestOfAsync(await CreateNameAsync("Smithers", "Gale", SubjectBirth), DaysAgo(40));
        var logged = await LogAsync();
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, other)], CourtOrders.DifferentPerson));
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)],
            CourtOrders.NotCoveredByOrder, "A later arrest, not on the order."));

        // A matter added: the record set aside as not covered is decided again; another person's stays set aside.
        await Send(new AddCourtOrderMatterCommand(logged.Id, null,
            new CourtOrderMatterInput("Criminal mischief", DateOnly.FromDateTime(DaysAgo(30)), null, null, null, null)));
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.Equal([other], order.SetAsides.Select(a => a.RecordId!.Value));

        // The subject corrected: every set-aside was judged against the person first named, and is decided again.
        await Send(new UpdateCourtOrderCommand(logged.Id, null, order.Court, order.CauseNumber, order.County, order.SignedOn,
            order.FinalOn, "Gale Smithers", order.SubjectDateOfBirth));
        Assert.Empty((await Send(new GetCourtOrderQuery(logged.Id)))!.SetAsides);
        Assert.Contains((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == other && c.Decision == GetCourtOrderCandidatesHandler.Undecided);
    }

    [Fact]
    public async Task A_candidate_whose_line_names_a_person_is_counted_for_a_caller_who_cannot_read_names()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        await ArrestOfAsync(person, DaysAgo(30), incident);
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Obliterate,
            person, "A co-defendant's report."));

        // The candidates are a search of the name index: a caller without name.read is told how many there are, and nothing
        // of them, so neither what the index holds about the person nor which record the hidden line is on.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.NameRead])));
        var found = await CandidatesAsync(logged.Id);
        Assert.Empty(found.Candidates);
        Assert.Equal(2, found.HiddenCount); // the arrest and its incident
        Assert.Equal(1, found.HiddenUndecidedCount);
        Assert.Null(found.Persons);

        // Naming the record of the hidden line answers as any record they cannot open, not "already on this order".
        foreach (var attempt in new Func<Task>[]
                 {
                     () => Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Seal)),
                     () => Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.IncidentRecord, incident)], CourtOrders.DifferentPerson)),
                 })
            Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(attempt)).Message);
        ActWith(Clerk);
    }

    private async Task OccurredAsync(Guid incidentId, DateTime occurredUtc)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = occurredUtc;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_name_merged_into_the_persons_brings_its_records_with_it()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        // A name entered under another spelling, later merged into the person's: the index no longer matches it by itself.
        var retired = await CreateNameAsync("Brackenridge", "Ottoline", new DateTime(1971, 1, 1));
        var arrest = await ArrestOfAsync(retired, DaysAgo(30));
        await using (var db = CreateDb())
        {
            var name = await db.Names.SingleAsync(n => n.Id == retired);
            db.Entry(name).Property(nameof(Name.MergedIntoNameId)).CurrentValue = person;
            await db.SaveChangesAsync();
        }

        // The merged name's own name and date of birth match nothing on the order: only the merge brings its arrest in.
        var logged = await LogAsync();
        var candidate = Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == arrest);
        Assert.Contains(CourtOrders.MatchedName, candidate.Reasons);
        Assert.Equal([person], candidate.PersonNameIds); // shown as the survivor it was matched through
        Assert.False(candidate.ConcernsOthers);
    }

    [Fact]
    public async Task A_citation_is_proposed_by_its_defendant_its_day_and_its_incident_as_an_arrest_is()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == incident).Select(i => i.RecordNumber).SingleAsync();
        var issued = TestAgencyTime.Now.Date.AddDays(-20).AddHours(9);
        var ownNumber = await Send(new CreateCitationCommand("Speeding", issued, [incidentNumber], DefendantNameId: person));
        var otherDay = TestAgencyTime.Now.Date.AddDays(-25).AddHours(9);
        var strangerNumber = await Send(new CreateCitationCommand("Speeding", otherDay, [],
            DefendantNameId: await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6))));
        Guid own, stranger;
        await using (var db = CreateDb())
        {
            own = await db.Citations.Where(c => c.RecordNumber == ownNumber).Select(c => c.Id).SingleAsync();
            stranger = await db.Citations.Where(c => c.RecordNumber == strangerNumber).Select(c => c.Id).SingleAsync();
        }

        var logged = await LogAsync(matterDay: DateOnly.FromDateTime(otherDay));
        var found = await CandidatesAsync(logged.Id);
        CourtOrderCandidateDto At(Guid id) => Assert.Single(found.Candidates, c => c.RecordId == id);
        Assert.Contains(CourtOrders.MatchedName, At(own).Reasons);
        Assert.Contains(CourtOrders.MatchedRecordedName, At(own).Reasons);
        Assert.Contains(CourtOrders.MatchedLinked, At(incident).Reasons);
        Assert.Equal([CourtOrders.MatchedMatterDate], At(stranger).Reasons);
        Assert.False(At(own).ConcernsOthers);
        Assert.Equal(CourtOrders.Remove, At(own).SuggestedDisposition);
        Assert.True(At(stranger).ConcernsOthers);
        Assert.Null(At(stranger).SuggestedDisposition);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.CitationRecord, stranger, CourtOrders.Remove)));
        Assert.Equal(CourtOrders.OtherPersonsRecordNote, refused.Message);
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.CitationRecord, own, CourtOrders.Remove));
    }

    [Fact]
    public async Task A_report_on_which_the_person_was_a_juvenile_needs_the_advisers_instruction()
    {
        var birth = DateTime.UtcNow.Date.AddYears(-15);
        var person = await CreateNameAsync("Quillfeather", "Marlowe", birth);
        var incident = await CreateIncidentAsync();
        await OccurredAsync(incident, DateTime.UtcNow.AddDays(-40));
        await InvolveAsync(incident, person, "Suspect");
        var caseId = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(incident));

        var logged = await LogAsync(birth: DateOnly.FromDateTime(birth));
        var found = await CandidatesAsync(logged.Id);
        Assert.True(Assert.Single(found.Candidates, c => c.RecordId == incident).Juvenile);
        Assert.True(Assert.Single(found.Candidates, c => c.RecordId == caseId).Juvenile);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Remove)));
        Assert.Equal(CourtOrderKinds.TexasExpunctionJuvenileNote, refused.Message);
    }

    [Fact]
    public async Task A_sealed_arrest_does_not_bring_its_incident_and_a_hidden_set_aside_says_nothing_of_its_batch()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        var sealedArrest = await ArrestOfAsync(person, DaysAgo(30), incident);
        await RestrictAsync(sealedArrest, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed);
        var logged = await LogAsync();
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed])));
        var found = await CandidatesAsync(logged.Id);
        // The incident is on the list only through the sealed arrest, so it is not on it, and nothing is counted.
        Assert.DoesNotContain(found.Candidates, c => c.RecordId == incident || c.RecordId == sealedArrest);
        Assert.Equal(0, found.HiddenCount);
        ActWith(Clerk);

        // Three strangers' arrests on the matter's day, set aside together; one is sensitive.
        var day = DaysAgo(50);
        var arrests = new List<Guid>();
        foreach (var last in new[] { "Abernathy", "Brackenridge", "Carrow" })
            arrests.Add(await ArrestOfAsync(await CreateNameAsync(last, "Ottoline", new DateTime(1971, 1, 1)), day.AddMinutes(arrests.Count)));
        await RestrictAsync(arrests[1], RestrictableRecordTypes.Arrest, RecordRestrictions.Sensitive);
        var dayOrder = await LogAsync(matterDay: DateOnly.FromDateTime(day));
        await Send(new SetAsideCourtOrderCandidatesCommand(dayOrder.Id, null,
            arrests.Select(a => new CourtOrderCandidateRef(CourtOrders.ArrestRecord, a)).ToList(), CourtOrders.OtherSetAside, "Batch note"));

        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSensitive])));
        var order = (await Send(new GetCourtOrderQuery(dayOrder.Id)))!;
        Assert.Equal([true, true, false], order.SetAsides.Select(a => a.Readable));
        var hidden = order.SetAsides[^1];
        Assert.Null(hidden.SetAsideAtUtc);
        Assert.Null(hidden.SetAsideByName);
        ActWith(Clerk);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task The_order_says_how_many_candidates_hold_its_confirmation()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var logged = await LogAsync();
        Assert.Null((await Send(new GetCourtOrderQuery(logged.Id)))!.UndecidedCandidates);
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        await ArrestOfAsync(person, DaysAgo(2));
        ActAs(Supervisor, AgencyA);
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.Equal(1, order.UndecidedCandidates);
        Assert.False(order.CanBeConfirmedByCaller);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_person_whose_name_record_was_deleted_is_still_found_on_the_reports_they_are_on()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        await InvolveAsync(incident, person, "Suspect");
        await Send(new Modules.Records.Application.Names.Commands.SoftDeleteName.SoftDeleteNameCommand(person));
        await DeliverOutboxAsync();
        await using (var db = CreateDb())
            Assert.False(await db.NameMatchKeyReadModels.AnyAsync(k => k.NameId == person)); // the index forgot it

        var logged = await LogAsync();
        var candidate = Assert.Single((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == incident);
        Assert.Contains(CourtOrders.MatchedPersonInvolved, candidate.Reasons);
        var noRecords = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.NoRecords, "Searched.")));
        Assert.Equal("court-order.candidates-undecided", noRecords.Code);
    }

    [Fact]
    public async Task A_line_that_came_to_need_the_advisers_instruction_holds_the_declaration_and_the_confirmation()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var logged = await LogAsync();
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        // The subject is corrected to someone else: the line's arrest is no longer the person's, and its removal needs the
        // adviser's instruction before the scope is confirmed or declared again.
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        await Send(new UpdateCourtOrderCommand(logged.Id, null, order.Court, order.CauseNumber, order.County, order.SignedOn,
            order.FinalOn, "Ottoline Brackenridge", new DateOnly(1971, 1, 1)));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)));
        Assert.Equal("court-order.instruction", refused.Code);

        var lineId = (await Send(new GetCourtOrderQuery(logged.Id)))!.ScopeLines.Single().Id;
        await Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, lineId, CourtOrders.Remove,
            Instruction: "Adviser: the order names him by the name he gave later."));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        Assert.Equal(CourtOrders.Scoped, (await Send(new GetCourtOrderQuery(logged.Id)))!.Status);
    }

    [Fact]
    public async Task A_retained_line_that_came_to_need_the_advisers_instruction_holds_the_confirmation_whatever_its_clause()
    {
        // The order's subject matches no name, so anyone in an offender's role on the report decides D12. The report is
        // found through an adult's arrest on the matter's day, and retained under the order's clause.
        var adult = await CreateNameAsync("Brackenridge", "Ottoline", new DateTime(1960, 2, 2));
        var incident = await CreateIncidentAsync();
        await OccurredAsync(incident, DaysAgo(40));
        var arrest = await ArrestOfAsync(adult, DaysAgo(30), incident);
        var logged = await LogAsync(subject: "Zebedee Nobodyknows", birth: new DateOnly(1950, 1, 1), matterDay: DateOnly.FromDateTime(DaysAgo(30)));
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.DifferentPerson));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Retain, null,
            "Paragraph 3: the agency may retain the report.", false));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        ActAs(Supervisor, AgencyA);
        Assert.True((await Send(new GetCourtOrderQuery(logged.Id)))!.CanBeConfirmedByCaller);

        // A juvenile suspect is added to the report: the line now needs the adviser's instruction (D12), and its clause
        // does not stand for it (the owner, 6 December 2026).
        ActAs(UserA, AgencyA);
        await InvolveAsync(incident, await CreateNameAsync("Youngblood", "Kit", DateTime.UtcNow.Date.AddYears(-15)), "Suspect");
        ActAs(Supervisor, AgencyA);
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.False(order.CanBeConfirmedByCaller);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion))));
        Assert.Equal("court-order.instruction", refused.Code);

        ActAs(UserA, AgencyA);
        await Send(new ReopenCourtOrderScopeCommand(logged.Id, null));
        var declared = await Assert.ThrowsAsync<DomainException>(() => Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null)));
        Assert.Equal("court-order.instruction", declared.Code);
        var lineId = Assert.Single(order.ScopeLines).Id;
        await Send(new ChangeCourtOrderScopeLineCommand(logged.Id, null, lineId, CourtOrders.Retain, null,
            "Paragraph 3: the agency may retain the report.", false, "Adviser: the order covers the adult's arrest; retain."));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));
        ActAs(Supervisor, AgencyA);
        order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.True(order.CanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion)));
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_set_aside_is_shown_only_to_a_reader_of_name_records()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var logged = await LogAsync();
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null, [new(CourtOrders.ArrestRecord, arrest)],
            CourtOrders.OtherSetAside, "The booking photograph is of another man"));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.NameRead])));
        var hidden = Assert.Single((await Send(new GetCourtOrderQuery(logged.Id)))!.SetAsides);
        Assert.False(hidden.Readable);
        Assert.Null(hidden.Note);
        Assert.Null(hidden.RecordId);
        var takeBack = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RemoveCourtOrderSetAsideCommand(logged.Id, null, hidden.Id)));
        Assert.Equal("Record not found.", takeBack.Message);
        ActWith(Clerk);
    }

    [Fact]
    public async Task A_deleted_name_written_with_an_apostrophe_is_still_found()
    {
        var person = await CreateNameAsync("O'Brien", "Sean", new DateTime(1980, 2, 2));
        var incident = await CreateIncidentAsync();
        await InvolveAsync(incident, person, "Suspect");
        await Send(new Modules.Records.Application.Names.Commands.SoftDeleteName.SoftDeleteNameCommand(person));
        await DeliverOutboxAsync();

        var logged = await LogAsync(subject: "Sean O'Brien", noBirth: true);
        Assert.Contains((await CandidatesAsync(logged.Id)).Candidates, c => c.RecordId == incident);
    }

    [Fact]
    public async Task A_caller_who_cannot_read_name_records_cannot_set_a_candidate_aside_or_put_a_record_on_the_order()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var arrest = await ArrestOfAsync(person, DaysAgo(30));
        var stranger = await ArrestOfAsync(await CreateNameAsync("Ottoline", "Brack", new DateTime(1971, 1, 1)), DaysAgo(60));
        var logged = await LogAsync();

        // Whether the record is a candidate, the person's or a stranger's, the answer is the same: not found.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.NameRead])));
        foreach (var id in new[] { arrest, stranger })
        {
            var setAside = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetAsideCourtOrderCandidatesCommand(
                logged.Id, null, [new(CourtOrders.ArrestRecord, id)], CourtOrders.DifferentPerson)));
            Assert.Equal("Record not found.", setAside.Message);
            var line = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.ArrestRecord, id, CourtOrders.Remove)));
            Assert.Equal("Record not found.", line.Message);
        }
        ActWith(Clerk);
    }

    [Fact]
    public async Task The_confirmation_flags_agree_with_the_server()
    {
        var person = await CreateNameAsync("Quillfeather", "Marlowe", SubjectBirth);
        var incident = await CreateIncidentAsync();
        await ArrestOfAsync(person, DaysAgo(30), incident);
        var logged = await LogAsync();
        await Send(new SetAsideCourtOrderCandidatesCommand(logged.Id, null,
            (await CandidatesAsync(logged.Id)).Candidates.Where(c => c.RecordId != incident)
                .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList(), CourtOrders.NotCoveredByOrder, "Not this one."));
        await Send(new AddCourtOrderScopeLineCommand(logged.Id, null, CourtOrders.IncidentRecord, incident, CourtOrders.Remove));
        await Send(new DeclareCourtOrderScopeCompleteCommand(logged.Id, null));

        // A victim added to the report after the line was put on it: the scope is not confirmed, and the order says so.
        await InvolveAsync(incident, await CreateNameAsync("Pemberton", "Vale", new DateTime(1985, 6, 6)), "Victim");
        ActAs(Supervisor, AgencyA);
        var order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.Equal(0, order.UndecidedCandidates);
        Assert.False(order.CanBeConfirmedByCaller);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderScopeCommand(logged.Id, Guid.Parse(order.ScopeVersion))));
        Assert.Equal("court-order.instruction", refused.Code);

        // A withdrawal does not rest on the candidates: a record entered since does not hold it, nor the flag.
        ActAs(UserA, AgencyA);
        await Send(new ProposeCourtOrderCloseCommand(logged.Id, null, CourtOrders.Withdrawn, "Logged twice."));
        await ArrestOfAsync(person, DaysAgo(2));
        ActAs(Supervisor, AgencyA);
        order = (await Send(new GetCourtOrderQuery(logged.Id)))!;
        Assert.True(order.CloseCanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderCloseCommand(logged.Id, CourtOrders.Withdrawn, Guid.Parse(order.Version)));
        ActAs(UserA, AgencyA);
    }
}
