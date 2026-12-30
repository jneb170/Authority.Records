using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// How a carried-out order ends (roadmap 1.20 PR 10a; D10, D27, D28 and B15 (f)) through the real pipeline: its letters are printed and recorded as sent, what
/// the search finds since is decided, somebody verifies it, and the register forgets the person of an order that took records away.
/// </summary>
public sealed class CourtOrderVerificationTests : CourtOrderRetainedLineHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<ICourtOrderHostFacts>(new CourtOrderHostFacts(Options.Create(new CourtOrderOptions())));
    }

    private static string Text(RecordReport report) => JsonSerializer.Serialize(report.Sections.Select(s => new { s.Title, Blocks = s.Blocks.Cast<object>() }));

    private static async Task<string?> CodeAsync(Func<Task> step) => (await Assert.ThrowsAsync<DomainException>(step)).Code;

    private async Task<Guid> VersionAsync(Guid orderId) => Guid.Parse((await GetAsync(orderId)).Version);

    private async Task SentAsync(Guid orderId, string kind, DateOnly? on = null) =>
        await Send(new RecordCourtOrderLetterCommand(orderId, await VersionAsync(orderId), kind, on ?? Today, CourtOrders.CertifiedMail));

    private async Task VerifyAsync(Guid orderId) => await Send(new VerifyCourtOrderCommand(orderId, await VersionAsync(orderId)));

    /// <summary>An expunction of one arrest, carried out.</summary>
    private async Task<(Guid OrderId, Record Removed)> RemovedAsync()
    {
        var removed = await ArrestAsync("AR-26-VF1");
        await WithoutTextAsync(removed.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, removed.ArrestId));
        await CarryOutAsync(orderId);
        return (orderId, removed);
    }

    /// <summary>An order on which nothing was found, closed by two people.</summary>
    private async Task<Guid> ClosedAsync(string kind, string outcome)
    {
        var orderId = await LogAsync(Today.AddDays(-5), kind);
        await Send(new ProposeCourtOrderCloseCommand(orderId, null, outcome, "Searched by name and date of birth."));
        var asker = Acting;
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(orderId, outcome, await VersionAsync(orderId)));
        ActAs(asker.UserId, asker.AgencyId);
        return orderId;
    }

    /// <summary>The queue as it opens: what somebody still has to do something about.</summary>
    private async Task<bool> IsQueuedAsync(Guid orderId) => (await Send(new GetCourtOrdersQuery())).Items.Any(o => o.Id == orderId);

    [Fact]
    public async Task An_expunction_waits_for_its_letter_and_once_verified_the_register_forgets_the_person()
    {
        AsCustodian();
        var (orderId, removed) = await RemovedAsync();
        await using (var db = CreateDb())
        {
            db.CourtOrderCopiesLeft.Add(new(orderId, 1, CourtOrders.CopyKinds[0], "Example County District Attorney", Today.AddDays(-20), null, null, null, [], false, null));
            await db.SaveChangesAsync();
        }

        var before = await GetAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, before.Status);
        Assert.Equal([CourtOrders.ReturnOfRecordsLetter, CourtOrders.CertificateLetter], before.PossibleLetters);
        Assert.Equal([CourtOrders.ReturnOfRecordsLetter], before.LettersOwed);
        Assert.Equal([CourtOrders.WaitsForLetters], before.VerificationWaitsFor);
        Assert.True(await IsQueuedAsync(orderId));
        Assert.Equal(CourtOrders.LetterCode, await CodeAsync(() => VerifyAsync(orderId)));

        // The day a letter went is not to come, and not before the order arrived.
        Assert.Equal("court-order.date", await CodeAsync(() => SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter, Today.AddDays(3))));
        Assert.Equal("court-order.date", await CodeAsync(() => SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter, Today.AddDays(-30))));
        await SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter);
        var sent = await GetAsync(orderId);
        Assert.Equal((CourtOrders.ReturnOfRecordsLetter, Today, CourtOrders.CertifiedMail), Assert.Single(sent.Letters) is var l ? (l.Kind, l.SentOn, l.Method) : default);
        Assert.Empty(sent.VerificationWaitsFor);

        // The page the caller looked at is the order they verify: this cannot be taken back.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new VerifyCourtOrderCommand(orderId, Guid.Parse(before.Version))));
        Assert.False((await GetAsync(orderId)).IsReduced);
        await VerifyAsync(orderId);

        var ended = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Verified, true, string.Empty, (DateOnly?)null, (string?)null, (string?)null, (string?)null),
            (ended.Status, ended.IsReduced, ended.SubjectName, ended.SubjectDateOfBirth, ended.Court, ended.CauseNumber, ended.County));
        Assert.Empty(ended.Matters);
        Assert.Empty(ended.SetAsides);
        Assert.Equal((CourtOrders.ArrestRecord, (Guid?)null), Assert.Single(ended.ScopeLines) is var line ? (line.RecordType, line.RecordId) : default);
        Assert.Equal((sent.Number, sent.KindCode, sent.ReceivedOn), (ended.Number, ended.KindCode, ended.ReceivedOn));
        Assert.Single(ended.Letters);
        Assert.Empty(ended.PossibleLetters.Concat(ended.LettersOwed).Concat(ended.VerificationWaitsFor));
        Assert.False(await IsQueuedAsync(orderId));
        await using (var db = CreateDb())
        {
            Assert.False(await db.CourtOrderCopiesLeft.AnyAsync(c => c.OrderId == orderId));
            Assert.False(await db.CourtOrderTextReviews.AnyAsync(r => r.OrderId == orderId));
            // The journal is compared with the lines after a restore: the id of what was removed stays.
            Assert.Equal([removed.ArrestId], (await OrderInDbAsync(orderId)).ScopeLines.Select(s => s.RecordId));
        }

        // Nothing is asked of it any more: not its copies, not a letter, not a second end.
        Assert.Equal(CourtOrders.ReducedCode, await CodeAsync(() => CopiesAsync(orderId)));
        Assert.Equal(CourtOrders.ReducedCode, await CodeAsync(() => VerifyAsync(orderId)));
        Assert.Equal(CourtOrders.ReducedCode, await CodeAsync(() => SentAsync(orderId, CourtOrders.CertificateLetter)));
        Assert.Equal(CourtOrders.ReducedCode, await CodeAsync(() => Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.ReturnOfRecordsLetter))));
        Assert.Empty((await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates);
    }

    [Fact]
    public async Task An_agency_may_keep_the_court_and_the_cause_number_of_an_order_that_ended()
    {
        AsCustodian();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderKeepsCourtReference, "On"));
        var (orderId, _) = await RemovedAsync();
        await SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter);
        await VerifyAsync(orderId);

        var ended = await GetAsync(orderId);
        Assert.Equal((true, string.Empty, Court, CauseNumber), (ended.IsReduced, ended.SubjectName, ended.Court, ended.CauseNumber));
    }

    [Fact]
    public async Task A_letter_is_a_numbered_print_in_the_agencys_words_and_the_trail_says_neither_which_nor_for_whom()
    {
        AsCustodian();
        var (orderId, removed) = await RemovedAsync();
        DateTime before;
        await using (var db = CreateDb())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);

        var report = await Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.ReturnOfRecordsLetter));
        await SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter);
        await VerifyAsync(orderId);

        var order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.LetterLabel(CourtOrders.ReturnOfRecordsLetter), $"Court order {order.Number}"), (report.Title, report.RecordLabel));
        Assert.Equal((Court, PrintCourtOrderLetterHandler.Marking), (report.Header.Recipient, report.Header.Marking));
        var page = Text(report);
        Assert.All([SubjectName, CauseNumber], t => Assert.Contains(t, page));
        Assert.Contains(JsonEncodedText.Encode(CourtOrderLetterTexts.TexasReturnOfRecords).ToString(), page);

        await using var read = CreateDb();
        var output = await read.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal((RecordOutputs.CourtOrderLetter, AuditSubjects.CourtOrder, (Guid?)orderId, (string?)null, RecordOutputs.Completed),
            (output.OutputType, output.SubjectRecordType, output.SubjectId, output.Recipient, output.Outcome));
        Assert.Equal(report.Header.OutputNumber, output.DisplayNumber);

        var rows = await read.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).Where(a => a.OccurredOnUtc > before).ToListAsync();
        Assert.Contains(rows, a => a.RequestName == nameof(PrintCourtOrderLetterCommand) && a.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal([$"Court order {order.Number}: carried out to verified.", $"Court order {order.Number}: letter recorded as sent."],
            rows.Where(a => a.RequestName == null && a.ActionType != "Printed").Select(a => a.Message).Order(StringComparer.Ordinal));
        Assert.All(rows.Where(a => a.RequestName != null), a => Assert.Equal([orderId], Named(a)));
        string[] never = [.. Typed, .. CourtOrders.LetterKinds, removed.ArrestId.ToString(), "AR-26-VF1"];
        Assert.All(rows, a => Assert.All(never, t => Assert.DoesNotContain(t, a.Message + a.Payload)));
        var outbox = await read.OutboxMessages.IgnoreQueryFilters().Where(o => o.OccurredOnUtc > before).Select(o => o.Content).ToListAsync();
        Assert.All(outbox, o => Assert.All(never, t => Assert.DoesNotContain(t, o)));
    }

    [Fact]
    public async Task Outside_texas_a_letter_waits_for_the_agencys_own_words_and_cites_no_texas_law()
    {
        AsCustodian();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var removed = await ArrestAsync("AR-26-VF2");
        await WithoutTextAsync(removed.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.GenericRemove, "22 O.S. 18");
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove));
        await ConfirmAsync(orderId);
        var print = new PrintCourtOrderLetterCommand(orderId, CourtOrders.ReturnOfRecordsLetter);
        Assert.Equal("court-order.status", await CodeAsync(() => Send(print)));
        await CarryOutAsync(orderId);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(print));
        Assert.Equal(CourtOrders.LetterCode, refused.Code);
        Assert.Contains("settings", refused.Message, StringComparison.Ordinal);
        await using (var db = CreateDb())
            Assert.False(await db.RecordOutputs.IgnoreQueryFilters().AnyAsync());

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderLetterReturnOfRecords, "The agency returns what it held on this order."));
        var page = Text(await Send(print));
        Assert.Contains("The agency returns what it held on this order.", page);
        Assert.Contains("22 O.S. 18", page);
        Assert.All(["Texas", "Family Code", "Code of Criminal Procedure", "55A", "58."], t => Assert.DoesNotContain(t, page));
        // No law on file asks for a letter: the order can be verified with none.
        Assert.Empty((await GetAsync(orderId)).VerificationWaitsFor);
        await VerifyAsync(orderId);
        Assert.True((await GetAsync(orderId)).IsReduced);
    }

    [Fact]
    public async Task A_sealing_order_ends_once_what_was_found_since_is_decided_and_stays_whole_and_in_force()
    {
        AsCustodian();
        var closed = await ArrestAsync("AR-26-VF3");
        await WithoutTextAsync(closed.IncidentId);
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, closed.ArrestId));
        // The person is arrested again before the letter goes.
        var since = await ArrestAsync("AR-26-VF4");

        var waits = await GetAsync(orderId);
        Assert.True(waits.UndecidedCandidates > 0);
        Assert.Equal([CourtOrders.WaitsForCandidates, CourtOrders.WaitsForLetters], waits.VerificationWaitsFor);
        const string Undecided = "court-order.candidates-undecided";
        Assert.Equal(Undecided, await CodeAsync(() => Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.SealingVerifiedLetter))));
        Assert.Equal(Undecided, await CodeAsync(() => SentAsync(orderId, CourtOrders.SealingVerifiedLetter)));
        Assert.Equal(Undecided, await CodeAsync(() => VerifyAsync(orderId)));

        // What was found since is decided; what the order closed stays as it is.
        var found = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates
            .Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided).Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList();
        Assert.Contains(found, c => c.RecordId == since.ArrestId);
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, found, CourtOrders.NotCoveredByOrder, "Another day."));
        var decided = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, 0, waits.ScopeVersion), (decided.Status, decided.UndecidedCandidates, decided.ScopeVersion));

        await Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.SealingVerifiedLetter));
        await SentAsync(orderId, CourtOrders.SealingVerifiedLetter);
        await VerifyAsync(orderId);
        var ended = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Verified, false, SubjectName, Court), (ended.Status, ended.IsReduced, ended.SubjectName, ended.Court));
        Assert.False(await IsQueuedAsync(orderId));
        Assert.Equal(RecordRestrictions.Sealed, await MarksOfAsync(closed.ArrestId));

        // A later order still lifts it.
        await LiftSealAsync(orderId);
        Assert.Equal((CourtOrders.Verified, None), ((await GetAsync(orderId)).Status, await MarksOfAsync(closed.ArrestId)));
    }

    /// <summary>
    /// The other answer to a match found since (B15 (f)): the same paper is logged as a further order, which seals it. Nothing is left to decide on the first one,
    /// and neither of the reasons to set a record aside would be true of it.
    /// </summary>
    [Fact]
    public async Task A_match_that_a_further_order_sealed_is_answered_and_the_first_order_ends()
    {
        AsCustodian();
        var closed = await ArrestAsync("AR-26-VG1");
        await WithoutTextAsync(closed.IncidentId);
        var first = await SealedAsync((CourtOrders.ArrestRecord, closed.ArrestId), (CourtOrders.IncidentRecord, closed.IncidentId));
        var since = await ArrestAsync("AR-26-VG2");
        await WithoutTextAsync(since.IncidentId);
        Assert.Equal(2, (await GetAsync(first)).UndecidedCandidates);

        // Before it is carried out, an order has each of its candidates decided, a sealed one too.
        var second = await SealingAsync((CourtOrders.ArrestRecord, since.ArrestId), (CourtOrders.IncidentRecord, since.IncidentId));
        Assert.All((await Send(new GetCourtOrderCandidatesQuery(second)))!.Candidates, c => Assert.NotEqual(GetCourtOrderCandidatesHandler.SealedApart, c.Decision));
        await CarryOutAsync(second);

        AsCustodian();
        var answered = await GetAsync(first);
        Assert.Equal(0, answered.UndecidedCandidates);
        Assert.Equal([CourtOrders.WaitsForLetters], answered.VerificationWaitsFor);
        var found = (await Send(new GetCourtOrderCandidatesQuery(first)))!;
        Assert.Equal((0, 0), (found.UndecidedCount, found.HiddenUndecidedCount));
        Assert.Equal([since.ArrestId, since.IncidentId],
            found.Candidates.Where(c => c.Decision == GetCourtOrderCandidatesHandler.SealedApart).OrderBy(c => c.RecordType, StringComparer.Ordinal).Select(c => c.RecordId));
        var certificate = Text(await Send(new PrintCourtOrderCertificateCommand(first)));
        Assert.Contains("2 more records the search finds are not on this order and are sealed already.", certificate, StringComparison.Ordinal);
        Assert.DoesNotContain("nobody has decided", certificate, StringComparison.Ordinal);

        await Send(new PrintCourtOrderLetterCommand(first, CourtOrders.SealingVerifiedLetter));
        await SentAsync(first, CourtOrders.SealingVerifiedLetter);
        await VerifyAsync(first);
        Assert.Equal(CourtOrders.Verified, (await GetAsync(first)).Status);

        // Once the other seal is off, nothing answers the match any more.
        await LiftSealAsync(second);
        Assert.Contains((await Send(new GetCourtOrderCandidatesQuery(first)))!.Candidates,
            c => (c.RecordId, c.Decision) == (since.ArrestId, GetCourtOrderCandidatesHandler.Undecided));
    }

    /// <summary>
    /// A case opened since on a report the order sealed is sealed with it, by no other order: it is answered, and the certificate says of it no more than that.
    /// The certificate can still be recorded as sent once the order is verified, since it can still be printed.
    /// </summary>
    [Fact]
    public async Task A_case_opened_since_on_a_report_the_order_sealed_is_sealed_with_it()
    {
        AsCustodian();
        var closed = await ArrestAsync("AR-26-VG3");
        await WithoutTextAsync(closed.IncidentId);
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, closed.ArrestId), (CourtOrders.IncidentRecord, closed.IncidentId));
        var caseId = await Send(new OpenCaseCommand(closed.IncidentId));

        AsCustodian();
        Assert.Equal(0, (await GetAsync(orderId)).UndecidedCandidates);
        Assert.Contains((await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates,
            c => (c.RecordId, c.Decision) == (caseId, GetCourtOrderCandidatesHandler.SealedApart));
        Assert.Contains("1 more record the search finds is not on this order and is sealed already.",
            Text(await Send(new PrintCourtOrderCertificateCommand(orderId))), StringComparison.Ordinal);

        await SentAsync(orderId, CourtOrders.SealingVerifiedLetter);
        await VerifyAsync(orderId);
        await Send(new PrintCourtOrderCertificateCommand(orderId));
        await SentAsync(orderId, CourtOrders.CertificateLetter);
        var ended = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Verified, 2), (ended.Status, ended.Letters.Count));
        Assert.Equal([CourtOrders.CertificateLetter], ended.PossibleLetters);
    }

    /// <summary>The second look finds a file that a running request had stored, and its store does not answer: the order is carried out, and not done.</summary>
    [Fact]
    public async Task An_order_waits_for_a_file_found_after_it_was_carried_out()
    {
        AsCustodian();
        var (orderId, _) = await RemovedAsync();
        await using (var db = CreateDb())
        {
            db.CourtOrderPendingFiles.Add(new(orderId, CourtOrderPendingFile.MugshotStore, "2026/12/late.jpg", DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var waits = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, true), (waits.Status, waits.VerificationWaitsFor.Contains(CourtOrders.WaitsForFiles)));
        Assert.All(
            new[]
            {
                await CodeAsync(() => Send(new PrintCourtOrderCertificateCommand(orderId))),
                await CodeAsync(() => Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.ReturnOfRecordsLetter))),
                await CodeAsync(() => SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter)),
                await CodeAsync(() => VerifyAsync(orderId)),
            },
            code => Assert.Equal("court-order.status", code));

        await AfterCommit.RunAsync(null, CancellationToken.None);
        await SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter);
        await VerifyAsync(orderId);
        Assert.True((await GetAsync(orderId)).IsReduced);
    }

    /// <summary>Outside Texas no kind has a law of its own: the order has the only words for it, and the closed record's prints go on naming it.</summary>
    [Fact]
    public async Task The_prints_of_a_record_kept_closed_name_its_law_after_the_order_is_reduced()
    {
        AsCustodian();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        const string Law = "22 O.S. 18";
        var (removed, kept) = await TwoArrestsAsync();
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.GenericRemove, Law);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        var lineId = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, kept.ArrestId, CourtOrders.Retain,
            Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says."));
        var order = new Retaining(orderId, removed, kept, lineId);
        await SayTermsAsync(order);
        await DecideKeptNameFieldsAsync(order, false);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);
        Assert.Equal(Law, (await GetAsync(orderId)).Authority);
        await VerifyAsync(orderId);

        Assert.Contains(Law, (await Send(new PrintArrestReportCommand(kept.ArrestId))).Header.Marking, StringComparison.Ordinal);
        // The order's own page does not: it would tell whoever reads it that a record is kept closed.
        Assert.Equal((true, (string?)null), ((await GetAsync(orderId)).IsReduced, (await GetAsync(orderId)).Authority));
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Null((await OrderInDbAsync(orderId)).Authority);
    }

    /// <summary>
    /// What says that an order was reduced comes with PR 10b. Until then the check after a restore meets orders that ended, and leaves them, and what they closed, as
    /// they are; a file of theirs that a backup brings back alone goes again.
    /// </summary>
    [Fact]
    public async Task The_check_after_a_restore_leaves_an_order_that_ended_as_it_is_and_takes_its_files_again()
    {
        AsCustodian();
        var ended = await ArrestWithEverythingAsync();
        BackUp();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, ended.ArrestId));
        await CarryOutAsync(orderId);
        await EndAsync(orderId);
        var retaining = await RetainedAsync();
        await EndAsync(retaining.OrderId);
        AsCustodian();
        var files = StoredFiles.Files.Count;

        await CheckAsync();
        await AssertAsItWasAsync();
        Assert.Empty(await RowsOfTheCheckAsync());

        var before = (await OrderInDbAsync(orderId)).LastClearedAtUtc;
        await RestoreFilesAsync();
        Assert.True(StoredFiles.Files.Count > files);
        await CheckAsync();
        await AssertAsItWasAsync();
        var after = (await OrderInDbAsync(orderId)).LastClearedAtUtc;
        Assert.True(after > before, $"{after} is not after {before}");

        async Task AssertAsItWasAsync()
        {
            Assert.Equal(files, StoredFiles.Files.Count);
            foreach (var id in new[] { orderId, retaining.OrderId })
            {
                var order = await OrderInDbAsync(id);
                Assert.Equal((CourtOrders.Verified, true, string.Empty), (order.Status, order.IsReduced, order.SubjectName));
            }
            Assert.Equal(RecordRestrictions.Sealed, await MarksOfAsync(retaining.Kept.ArrestId));
            await using var db = CreateDb();
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == ended.ArrestId));
        }

        async Task EndAsync(Guid id)
        {
            foreach (var kind in (await GetAsync(id)).LettersOwed)
                await SentAsync(id, kind);
            await VerifyAsync(id);
        }
    }

    [Fact]
    public async Task The_letter_that_nothing_was_found_ends_a_sealing_order_and_an_expunction_is_ended_by_somebody()
    {
        AsCustodian();
        var sealing = await ClosedAsync(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.NoRecords);
        Assert.Equal([CourtOrders.NoRecordsLetter], (await GetAsync(sealing)).LettersOwed);
        Assert.True(await IsQueuedAsync(sealing));
        Assert.Contains(SubjectName, Text(await Send(new PrintCourtOrderLetterCommand(sealing, CourtOrders.NoRecordsLetter))));
        await SentAsync(sealing, CourtOrders.NoRecordsLetter);
        var ended = await GetAsync(sealing);
        Assert.Equal((CourtOrders.NoRecords, true, string.Empty), (ended.Status, ended.IsReduced, ended.SubjectName));
        Assert.False(await IsQueuedAsync(sealing));

        // The law asks for no letter that says so about an expunction: somebody ends it.
        var expunction = await ClosedAsync(CourtOrderKinds.TexasExpunction, CourtOrders.NoRecords);
        Assert.Empty((await GetAsync(expunction)).LettersOwed);
        Assert.True(await IsQueuedAsync(expunction));
        await VerifyAsync(expunction);
        Assert.Equal((CourtOrders.NoRecords, true), ((await GetAsync(expunction)).Status, (await GetAsync(expunction)).IsReduced));
        Assert.False(await IsQueuedAsync(expunction));

        // One that restricts forgets nobody and waits for nothing.
        var nondisclosure = await ClosedAsync(CourtOrderKinds.TexasNondisclosure, CourtOrders.NoRecords);
        Assert.False(await IsQueuedAsync(nondisclosure));
        Assert.Equal("court-order.status", await CodeAsync(() => VerifyAsync(nondisclosure)));
        Assert.Equal(SubjectName, (await GetAsync(nondisclosure)).SubjectName);
    }

    [Fact]
    public async Task An_order_whose_person_cannot_be_identified_stays_in_the_queue_until_the_court_was_told_and_can_be_received_again()
    {
        AsCustodian();
        var orderId = await ClosedAsync(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.CannotIdentify);
        Assert.Equal([CourtOrders.CannotIdentifyLetter], (await GetAsync(orderId)).LettersOwed);
        Assert.True(await IsQueuedAsync(orderId));
        await Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.CannotIdentifyLetter));
        await SentAsync(orderId, CourtOrders.CannotIdentifyLetter);

        var told = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CannotIdentify, false, SubjectName), (told.Status, told.IsReduced, told.SubjectName));
        Assert.False(await IsQueuedAsync(orderId));

        // The corrected order arrives the day the letter went, and nobody can be found by it either: the court is told again.
        await using (var db = CreateDb())
        {
            var order = await db.CourtOrders.SingleAsync(o => o.Id == orderId);
            order.ReceiveOrder(new CourtOrderReceipt(Today, CourtOrders.FromCourt, CourtOrders.SecureEmail), 30, Today, UserA, DateTime.UtcNow);
            order.ProposeClose(CourtOrders.CannotIdentify, null, UserA, DateTime.UtcNow, 0);
            order.ConfirmClose(CourtOrders.CannotIdentify, Supervisor, true, DateTime.UtcNow, 0);
            await db.SaveChangesAsync();
        }
        var again = await GetAsync(orderId);
        Assert.Equal((Today, true), Assert.Single(again.Letters) is var l ? (l.SentOn, l.AnsweredEarlierOrder) : default);
        Assert.Equal([CourtOrders.CannotIdentifyLetter], again.LettersOwed);
        Assert.True(await IsQueuedAsync(orderId));
        await SentAsync(orderId, CourtOrders.CannotIdentifyLetter);
        Assert.Empty((await GetAsync(orderId)).LettersOwed);
        Assert.False(await IsQueuedAsync(orderId));
    }

    [Fact]
    public async Task A_record_the_order_lets_the_agency_keep_closed_is_watched_after_the_rest_is_forgotten()
    {
        AsCustodian();
        var (removed, kept) = (await ArrestAsync("AR-26-VF5"), await ArrestAsync("AR-26-VF6"));
        await WithoutTextAsync(removed.IncidentId);
        await WithoutTextAsync(kept.IncidentId);
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        await SentAsync(order.OrderId, CourtOrders.ReturnOfRecordsLetter);
        await VerifyAsync(order.OrderId);

        // The line that keeps the record stays whole, and the order knows the name record on it.
        var reduced = await OrderInDbAsync(order.OrderId);
        var line = reduced.ScopeLines.Single(l => l.Id == order.LineId);
        Assert.Equal((true, string.Empty, (Guid?)kept.NameId, Clause), (reduced.IsReduced, reduced.SubjectName, line.PersonNameId, line.Note));
        var shown = (await GetAsync(order.OrderId)).ScopeLines;
        Assert.Equal([null, kept.ArrestId], shown.OrderBy(l => l.RecordId is not null).Select(l => l.RecordId));
        Assert.All(shown, l => Assert.Null(l.PersonNameId));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));

        // A citation of the person entered since is a match to look at; one of somebody else is not.
        await CitationAsync(kept.NameId, "CT-26-VF7", kept.IncidentNumber);
        await ArrestAsync("AR-26-VF8", "Harrowgate", "Linus", new DateTime(1988, 7, 3));
        Assert.Equal(1, Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery())).NewMatches);

        // The steps of the kept record go on: another day to look, and its end by two people.
        await Send(new SetCourtOrderRetainedLineReviewCommand(order.OrderId, await VersionAsync(order.OrderId), order.LineId, Today.AddDays(60)));
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
    }

    [Fact]
    public async Task A_record_that_was_kept_closed_is_not_told_from_any_other_when_a_clerk_sets_one_aside()
    {
        AsCustodian();
        var (removed, kept) = (await ArrestAsync("AR-26-VF9"), await ArrestAsync("AR-26-VG1"));
        await WithoutTextAsync(removed.IncidentId);
        await WithoutTextAsync(kept.IncidentId);
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        var since = await ArrestAsync("AR-26-VG2");
        var stranger = await ArrestAsync("AR-26-VG3", "Harrowgate", "Linus", new DateTime(1988, 7, 3));

        AsClerk();
        var listed = (await Send(new GetCourtOrderCandidatesQuery(order.OrderId)))!.Candidates;
        Assert.Contains(listed, c => c.RecordId == since.ArrestId);
        Assert.DoesNotContain(listed, c => c.RecordId == kept.ArrestId);
        Task SetAside(Guid arrest) => Send(new SetAsideCourtOrderCandidatesCommand(
            order.OrderId, null, [new(CourtOrders.ArrestRecord, arrest)], CourtOrders.NotCoveredByOrder, "Another day."));
        var (hidden, unlisted) = (await Assert.ThrowsAsync<DomainException>(() => SetAside(kept.ArrestId)), await Assert.ThrowsAsync<DomainException>(() => SetAside(stranger.ArrestId)));
        Assert.Equal((unlisted.Code, unlisted.Message), (hidden.Code, hidden.Message));
        await SetAside(since.ArrestId);
    }
}
