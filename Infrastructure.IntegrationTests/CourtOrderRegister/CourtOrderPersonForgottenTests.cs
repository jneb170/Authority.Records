using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;
using static Modules.Records.Domain.Common.RecordRestrictions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order in force forgets its person once a later order took them out of the records it restricts or seals (roadmap 1.20 PR 10c; 3.3, D28 and B11 (4)). The
/// records stay restricted or sealed, and the order can be lifted. It never forgets anybody else.
/// </summary>
public sealed class CourtOrderPersonForgottenTests : CourtOrderPersonForgottenHarness
{
    private async Task<(int Copies, int Texts)> BesideAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return (await db.CourtOrderCopiesLeft.IgnoreQueryFilters().CountAsync(c => c.OrderId == orderId),
            await db.CourtOrderTextReviews.IgnoreQueryFilters().CountAsync(r => r.OrderId == orderId));
    }

    /// <summary>The order can be lifted after it forgot its person: nothing the lift needs is gone, and nothing of the person comes back with it.</summary>
    [Theory]
    [InlineData(CourtOrders.Restrict)]
    [InlineData(CourtOrders.Seal)]
    public async Task An_order_in_force_forgets_its_person_and_is_lifted_afterwards(string effect)
    {
        var r = await SharedReportAsync();
        await IssueBlotterAsync(r.IncidentId, AuditSubjects.Incident);
        var earlier = await EarlierAsync(effect, r, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        var number = (await GetAsync(earlier)).Number;
        Assert.True((await BesideAsync(earlier)).Copies > 0);
        var mark = effect == CourtOrders.Seal ? Sealed : Nondisclosed;

        await TakenOutAsync(r);

        await AssertForgottenAsync(earlier, r.IncidentId);
        Assert.Equal((0, 0), await BesideAsync(earlier));
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(mark));
        var page = await GetAsync(earlier);
        // The number that stays is the register's own; the court's is gone.
        Assert.Equal((number, true, false, string.Empty, null, null, null), (page.Number, page.IsPersonForgotten, page.IsReduced, page.SubjectName, page.SubjectDateOfBirth, page.Court, page.CauseNumber));
        Assert.Empty(page.Matters);
        Assert.Empty(page.SetAsides);
        Assert.Empty(page.PossibleLetters);
        Assert.Empty(page.LettersOwed);
        var line = Assert.Single(page.ScopeLines, l => l.RecordId == r.IncidentId);
        Assert.Equal((true, r.IncidentNumber, (Guid?)null, false), (line.Readable, line.RecordNumber, line.PersonNameId, line.PersonToCheck));
        Assert.Equal("court-order.reduced", (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderCertificateCommand(earlier)))).Code);
        var found = (await Send(new GetCourtOrderCandidatesQuery(earlier)))!;
        Assert.Empty(found.Candidates);
        Assert.False(await IsWaitedForAsync(earlier));

        await Send(new LiftCourtOrderCommand(earlier, null, VacatedSeal));
        Assert.Equal(VacatedSeal, (await OrderInDbAsync(earlier)).Lift!.Authority);
        await ConfirmLiftAsync(earlier);

        await AssertForgottenAsync(earlier, r.IncidentId, isLifted: true);
        Assert.Null((await OrderInDbAsync(earlier)).Lift!.Authority);
        Assert.False((await MarksOfAsync(r.IncidentId)).HasFlag(mark));
        Assert.Contains(await JournalAsync(), e => e.OrderId == earlier && e.Disposition == CourtOrderJournalEntry.Lifted);
        if (effect == CourtOrders.Restrict)
            await DraftReleaseCopyAsync(r.IncidentId);
    }

    [Fact]
    public async Task The_report_is_not_released_until_the_order_is_lifted()
    {
        var r = await SharedReportAsync();
        var earlier = await EarlierAsync(CourtOrders.Restrict, r, (CourtOrders.IncidentRecord, r.IncidentId));
        await TakenOutAsync(r);
        await AssertForgottenAsync(earlier, r.IncidentId);

        var refused = await Assert.ThrowsAsync<DomainException>(() => DraftReleaseCopyAsync(r.IncidentId));
        Assert.Equal(ReleaseRefusals.Nondisclosed, refused.Code);
        Assert.Contains("or the order is lifted", refused.Message, StringComparison.Ordinal);
        await LiftAsync(earlier);
        await DraftReleaseCopyAsync(r.IncidentId);
    }

    /// <summary>Of a report with two people, each under an order of their own, only the one that was taken out is forgotten.</summary>
    [Fact]
    public async Task An_order_about_somebody_else_on_the_same_report_never_forgets_them()
    {
        var r = await SharedReportAsync();
        var theirs = await EarlierAsync(CourtOrders.Restrict, r, (CourtOrders.IncidentRecord, r.IncidentId));
        var restrictsOther = await LogForAsync(CourtOrderKinds.TexasNondisclosure, Other, OtherBorn);
        await Send(new AddCourtOrderScopeLineCommand(restrictsOther, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Restrict, r.OtherId));
        await ConfirmAsync(restrictsOther);
        await CarryOutAsync(restrictsOther);
        await EndAsync(restrictsOther);
        var sealsOther = await SealedForAsync(Other, OtherBorn, (CourtOrders.IncidentRecord, r.IncidentId));
        var before = (await OrderInDbAsync(restrictsOther), await OrderInDbAsync(sealsOther));

        await TakenOutAsync(r);

        await AssertForgottenAsync(theirs, r.IncidentId);
        foreach (var order in new[] { before.Item1, before.Item2 })
        {
            var after = await OrderInDbAsync(order.Id);
            Assert.Equal((Other, OtherBorn, CauseNumber, false), (after.SubjectName, after.SubjectDateOfBirth, after.CauseNumber, after.IsPersonForgotten));
            Assert.Equal((order.ContentVersion, order.ScopeLines.Single().PersonNameId, null), (after.ContentVersion, after.ScopeLines.Single().PersonNameId, after.ScopeLines.Single().PersonGone));
            Assert.Empty(await SaidOfPersonAsync(order.Id));
        }
        Assert.False(await IsWaitedForAsync(sealsOther));
    }

    [Fact]
    public async Task An_order_with_a_record_that_still_names_the_person_goes_on_knowing_them()
    {
        var r = await SharedReportAsync();
        var citation = await CitationAsync(r.PersonId, "CT-26-PF1");
        var earlier = await EarlierAsync(CourtOrders.Restrict, r, (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CitationRecord, citation));

        await TakenOutAsync(r);

        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, SubjectName, CauseNumber), (order.IsPersonForgotten, order.SubjectName, order.CauseNumber));
        var report = order.ScopeLines.Single(l => l.RecordId == r.IncidentId);
        Assert.Equal((true, (Guid?)null), (report.IsPersonOut, report.PersonNameId));

        // The last record that names them goes.
        await CarryOutAsync(await ConfirmedAsync((CourtOrders.CitationRecord, citation)));
        await AssertForgottenAsync(earlier, r.IncidentId);
        var said = await SaidOfPersonAsync(earlier);
        Assert.Equal((2, true, false), (said.Count, PersonOf(said[0]).Forgotten is null, PersonOf(said[1]).Forgotten is null));
    }

    [Fact]
    public async Task A_person_with_two_name_records_merged_since_is_one_person()
    {
        var r = await SharedReportAsync();
        var twin = await CreateNameAsync("Quillfeather", "Marlo", new DateTime(1990, 4, 12));
        await PutOnReportAsync(r.IncidentId, twin, "Witness");
        var earlier = await NondisclosureAsync(twin, (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(earlier);
        await EndAsync(earlier);
        await MergeAsync(r.PersonId, twin);

        await TakenOutAsync(r);

        await AssertForgottenAsync(earlier, r.IncidentId);
    }

    /// <summary>
    /// Where the register cannot tell whether it was the order's own person, it keeps the name and asks whoever may be asked. Until then the order says to nobody else
    /// that there is something to ask: not on its page, not in a list or its count, not in the trail, and not by a version that moved.
    /// </summary>
    [Theory]
    [InlineData("no date of birth", false)]
    [InlineData("two of one name", false)]
    [InlineData("two of one name", true)]
    [InlineData("a name that matches nobody", false)]
    public async Task Where_it_is_not_certain_who_was_taken_out_somebody_says(string why, bool stillOnRecord)
    {
        var r = await SuspectOnlyAsync();
        if (why == "two of one name")
            await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12)), "Witness");
        var earlier = await SealedForAsync(why == "a name that matches nobody" ? "Thaddeus Brackenbury" : SubjectName, why == "no date of birth" ? null : Born,
            (CourtOrders.IncidentRecord, r.IncidentId));
        var (named, version) = (await OrderInDbAsync(earlier), (await GetAsync(earlier)).Version);
        var (trail, waiting) = (await TrailOfAsync(earlier), (await Send(new GetCourtOrdersQuery())).TotalCount);
        Assert.False(await IsWaitedForAsync(earlier));

        var later = await TakenOutAsync(r.IncidentId, r.PersonId);

        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, named.SubjectName, CauseNumber), (order.IsPersonForgotten, order.SubjectName, order.CauseNumber));
        Assert.True(Assert.Single(order.ScopeLines).IsPersonInDoubt);
        Assert.Equal(version, (await GetAsync(earlier)).Version);
        Assert.Equal(trail, await TrailOfAsync(earlier));

        // To whoever reads name records and is kept from no victim's name: on the page, and in the queue.
        var line = Assert.Single((await GetAsync(earlier)).ScopeLines);
        Assert.True(line.PersonToCheck);
        Assert.True(await IsWaitedForAsync(earlier));
        var queued = await Send(new GetCourtOrdersQuery());
        Assert.Contains(queued.Items, o => o.Id == later);
        Assert.Equal(waiting + 2, queued.TotalCount);

        foreach (var missing in new[] { Permissions.NameRead, Permissions.RecordsPseudonym })
        {
            ActWith(new HashSet<string>(Clerk.Except([missing])));
            var page = await GetAsync(earlier);
            Assert.All(page.ScopeLines, l => Assert.False(l.PersonToCheck));
            Assert.Equal((version, named.SubjectName), (page.Version, page.SubjectName));
            var list = await Send(new GetCourtOrdersQuery());
            Assert.Equal((waiting + 1, false), (list.TotalCount, list.Items.Any(o => o.Id == earlier)));
            // The answer to one that has nothing to check, word for word, whichever version they send.
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new AnswerCourtOrderCheckCommand(earlier, Guid.NewGuid(), line.Id, true)));
            Assert.Equal(("court-order.person", "There is nothing to check about the person on this record."), (refused.Code, refused.Message));
        }
        ActWith(Clerk);
        Assert.Equal(version, (await GetAsync(earlier)).Version);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new AnswerCourtOrderCheckCommand(earlier, Guid.NewGuid(), line.Id, true)));

        await AnswerAsync(earlier, stillOnRecord);

        // That they are still there changes nothing that the others read.
        Assert.Equal(stillOnRecord, version == (await GetAsync(earlier)).Version);
        Assert.False(await IsWaitedForAsync(earlier));
        var said = await SaidOfPersonAsync(earlier);
        Assert.Equal((2, 1), (said.Count, PersonOf(said[0]).InDoubt.Count));
        if (stillOnRecord)
        {
            order = await OrderInDbAsync(earlier);
            Assert.Equal((false, SubjectName, (string?)null), (order.IsPersonForgotten, order.SubjectName, order.ScopeLines.Single().PersonGone));
            Assert.Empty(PersonOf(said[1]).Out);
        }
        else
        {
            await AssertForgottenAsync(earlier, r.IncidentId);
            Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(Sealed));
        }
        var last = Assert.Single((await GetAsync(earlier)).ScopeLines);
        Assert.False(last.PersonToCheck);
        Assert.Equal("court-order.person", (await Assert.ThrowsAsync<DomainException>(async () =>
            await Send(new AnswerCourtOrderCheckCommand(earlier, await VersionAsync(earlier), last.Id, false)))).Code);
        // The trail has that somebody answered something, and not what.
        Assert.DoesNotContain(await TrailOfAsync(earlier), t => t.Contains("stillOnRecord", StringComparison.OrdinalIgnoreCase) || t.Contains(line.Id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A clerk without the custodian's permission is not told of an order that seals at all, and cannot answer for it.</summary>
    [Fact]
    public async Task What_there_is_to_check_on_a_seal_is_a_custodians()
    {
        var r = await SharedReportAsync();
        var earlier = await SealedForAsync(SubjectName, null, (CourtOrders.IncidentRecord, r.IncidentId));
        await TakenOutAsync(r);
        var (version, line) = (await VersionAsync(earlier), Assert.Single((await GetAsync(earlier)).ScopeLines).Id);
        AsClerk();
        Assert.False(await IsWaitedForAsync(earlier));
        Assert.Null(await Send(new GetCourtOrderQuery(earlier)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AnswerCourtOrderCheckCommand(earlier, version, line, false)));
        Assert.True(Assert.Single((await OrderInDbAsync(earlier)).ScopeLines).IsPersonInDoubt);
    }

    [Fact]
    public async Task An_order_that_owes_its_letter_forgets_its_person_when_somebody_verifies_it()
    {
        var r = await SharedReportAsync();
        var earlier = await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(earlier);

        await TakenOutAsync(r);
        var order = await OrderInDbAsync(earlier);
        Assert.Equal((CourtOrders.CarriedOut, false, SubjectName, CauseNumber), (order.Status, order.IsPersonForgotten, order.SubjectName, order.CauseNumber));
        Assert.True(await IsWaitedForAsync(earlier));

        await EndAsync(earlier);
        await AssertForgottenAsync(earlier, r.IncidentId);
        Assert.Equal((0, 0), await BesideAsync(earlier));
        Assert.Equal(CourtOrders.SealingVerifiedLetter, Assert.Single((await OrderInDbAsync(earlier)).Letters).Kind);
    }

    /// <summary>
    /// Nothing tells whoever carries out an order that marks its records that somebody is not on one of them any more, so it is told now, while they still are.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.Restrict)]
    [InlineData(CourtOrders.Seal)]
    public async Task An_order_still_open_when_the_person_is_taken_out_forgets_them_once_it_is_verified(string effect)
    {
        var r = await SharedReportAsync();
        var earlier = effect == CourtOrders.Seal
            ? await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId))
            : await NondisclosureAsync(r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));

        await TakenOutAsync(r);

        var order = await OrderInDbAsync(earlier);
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((CourtOrders.Confirmed, false, SubjectName, true), (order.Status, order.IsPersonForgotten, order.SubjectName, line.IsPersonOut));
        await CarryOutAsync(earlier);
        await EndAsync(earlier);

        await AssertForgottenAsync(earlier, r.IncidentId);
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(effect == CourtOrders.Seal ? Sealed : Nondisclosed));
    }

    [Fact]
    public async Task An_order_that_let_somebody_see_the_report_closes_and_one_that_was_withdrawn_is_forgotten()
    {
        var r = await SharedReportAsync();
        var sealing = await SealedForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        var inspecting = await InspectionAsync(open: false);
        await Send(new AddCourtOrderScopeLineCommand(inspecting, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Inspect));
        await OpenInspectionAsync(inspecting);
        var withdrawn = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasNondisclosure);
        await Send(new AddCourtOrderScopeLineCommand(withdrawn, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Restrict, r.PersonId));
        await Send(new ProposeCourtOrderCloseCommand(withdrawn, null, CourtOrders.Withdrawn, "Quillfeather's attorney called."));
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(withdrawn, CourtOrders.Withdrawn, await VersionAsync(withdrawn)));
        ActAs(UserA, AgencyA);

        await TakenOutAsync(r);

        await AssertForgottenAsync(sealing, r.IncidentId);
        foreach (var (orderId, status) in new[] { (inspecting, CourtOrders.Verified), (withdrawn, CourtOrders.Withdrawn) })
        {
            var order = await OrderInDbAsync(orderId);
            Assert.Equal((status, true, string.Empty, (string?)null), (order.Status, order.IsReduced, order.SubjectName, order.CauseNumber));
            Assert.Equal((order.ReductionJournalEntryId, status), ((await NoteOfAsync(orderId)).Id, Said(await NoteOfAsync(orderId)).Status));
            var row = await RowAsync("CourtOrders", orderId);
            Assert.All(Typed, t => Assert.DoesNotContain(t, row, StringComparison.OrdinalIgnoreCase));
        }
        Assert.Null((await OrderInDbAsync(inspecting)).InspectorName);
    }

    /// <summary>What a seal emptied of the person's name goes with them; what it keeps of somebody who is still on the report goes back at the lift (B7).</summary>
    [Fact]
    public async Task What_a_seal_keeps_of_a_name_goes_with_the_person_and_nobody_elses()
    {
        const string others = "881200PA4";
        var r = await SharedReportAsync();
        await SetNameFieldsAsync(r.PersonId, Fbi);
        await SetNameFieldsAsync(r.OtherId, others);
        var earlier = await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        await ClearEveryNameFieldAsync(earlier);
        await CarryOutAsync(earlier);
        await EndAsync(earlier);
        Assert.Equal(new[] { others, Fbi }.Order(), (await OrderInDbAsync(earlier)).ScopeLines.Single().NameFields.Select(f => f.Kept).Order());

        await TakenOutAsync(r);

        await AssertForgottenAsync(earlier, r.IncidentId);
        var kept = Assert.Single((await OrderInDbAsync(earlier)).ScopeLines.Single().NameFields);
        Assert.Equal((r.OtherId, others), (kept.NameId, kept.Kept));
        Assert.DoesNotContain(Fbi, string.Join(' ', (await JournalAsync()).Where(e => e.Disposition == CourtOrderJournalEntry.PersonOut).Select(e => e.Content)), StringComparison.Ordinal);

        await LiftSealAsync(earlier);
        Assert.Equal((others, (string?)null), ((await NameAsync(r.OtherId)).FbiNumber, (await NameAsync(r.PersonId)).FbiNumber));
    }

    [Fact]
    public async Task The_journal_says_it_in_the_later_orders_own_write_and_names_nobody()
    {
        var r = await SuspectOnlyAsync();
        var earlier = await EarlierAsync(CourtOrders.Restrict, r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));
        var before = await OrderInDbAsync(earlier);
        var later = await TakingOutAsync(r.IncidentId, r.PersonId);
        Executor.AfterIntent = entry =>
        {
            if (entry.Disposition == CourtOrderJournalEntry.PersonOut)
                throw new IOException("The disk is full.");
        };

        Assert.Equal("court-order.journal", (await RefusedAsync(later, CourtOrders.EvidenceNotDirected)).Code);
        var after = await OrderInDbAsync(earlier);
        Assert.Equal((false, SubjectName, (Guid?)null, before.ContentVersion), (after.IsPersonForgotten, after.SubjectName, after.PersonJournalEntryId, after.ContentVersion));

        Executor.AfterIntent = null;
        await CarryOutAsync(later);

        await AssertForgottenAsync(earlier, r.IncidentId);
        // One of the two was undone, and no order names it.
        var entry = Assert.Single(await SaidOfPersonAsync(earlier), e => e.CompletedAtUtc is not null);
        after = await OrderInDbAsync(earlier);
        Assert.Equal((after.PersonJournalEntryId, earlier, CourtOrderJournalEntry.FormatOfPerson), (entry.Id, entry.LineId, entry.Format));
        var said = PersonOf(entry);
        Assert.Equal([after.ScopeLines.Single().Id], said.Out);
        Assert.Equal((CourtOrders.Verified, before.ClosedAtUtc, before.ClosedByUserId), (said.Forgotten!.Status, said.Forgotten.EndedAtUtc, said.Forgotten.EndedByUserId));
        foreach (var value in Typed.Concat([r.PersonId.ToString(), later.ToString(), r.IncidentId.ToString()]))
            Assert.DoesNotContain(value, entry.Content, StringComparison.OrdinalIgnoreCase);
        // The trail of the earlier order has that something changed, and neither whom nor which other order.
        var trail = await TrailOfAsync(earlier);
        Assert.True(trail.Any(t => t.Contains("what the register keeps of it changed", StringComparison.Ordinal)), string.Join('\n', trail));
        Assert.All(trail, t => Assert.DoesNotContain(later.ToString(), t, StringComparison.OrdinalIgnoreCase));
    }
}
