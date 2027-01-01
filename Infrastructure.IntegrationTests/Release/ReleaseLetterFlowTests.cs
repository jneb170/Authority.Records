using System.Text;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Release.Letters;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Letters to a requester (Documents/specs/3.4-letters-and-fees.md) through the real pipeline on SQLite: each letter needs its
/// facts before it is final, a final letter never changes, and marking one sent records the same step, with the same dates,
/// as recording that step by hand. What the clerk typed never reaches the audit trail.
/// </summary>
public sealed class ReleaseLetterFlowTests : MasterIndexHarness
{
    private const string RequesterName = "Quentin Requesterly";
    private const string RequesterContact = "quentin.requesterly@example.test";
    private const string Signer = "Dana Signwell";

    // 16:00 UTC on Monday 9 November 2026 is that morning in Texas (ReleaseRequestFlowTests works its dates from it).
    private static readonly DateTime Received = new(2026, 11, 9, 16, 0, 0, DateTimeKind.Utc);

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);

    public ReleaseLetterFlowTests() => ActWith(Clerk);

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserDirectory>(new Directory());

    /// <summary>One active clerk with a name in the first agency, and one without a name, who cannot sign.</summary>
    private sealed class Directory : IUserDirectory
    {
        public static readonly Guid Unnamed = Guid.NewGuid();

        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(agencyId == AgencyA
                ? [new AgencyUserDto(UserA, Signer, null, true, []), new AgencyUserDto(Unnamed, "unnamed@example.test", null, true, [], HasName: false)]
                : []);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(agencyId == AgencyA && (userId == UserA || userId == Unnamed));
    }

    private async Task<Guid> LogAsync(IReadOnlyList<Guid>? incidents = null) =>
        (await Send(new LogReleaseRequestCommand(RequesterName, "Example Gazette", RequesterContact, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report for the burglary on Elm Street.", Received, IncidentIds: incidents))).Id;

    /// <summary>Today on the agency's calendar: a letter is dated and sent no earlier, and never on a day that has not come.</summary>
    private DateOnly Today()
    {
        using var scope = Provider.CreateScope();
        var zone = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(Acting.AgencyId);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    }

    /// <summary>The number of the first request logged: its year is the year it is logged in, which is this one.</summary>
    private string Number => $"R-{Today().Year}-000001";

    private async Task<ReleaseLetterDto> ReadAsync(Guid requestId, Guid letterId) =>
        (await Send(new GetReleaseLetterQuery(requestId, letterId)))!;

    /// <summary>Saves a draft with the signer and the given facts, and reads it back.</summary>
    private async Task<ReleaseLetterDto> SaveAsync(
        Guid requestId, Guid letterId, string? body = null, DateOnly? availableOn = null, TimeOnly? availableAt = null,
        string? unavailability = null, string? determination = null, bool enclosure = false, Guid? signer = null, string? about = null,
        bool noSigner = false)
    {
        var read = await ReadAsync(requestId, letterId);
        await Send(new SaveReleaseLetterCommand(requestId, letterId, Guid.Parse(read.Version), read.RecipientName, read.Address, about, body,
            availableOn, availableAt, unavailability, determination, enclosure, noSigner ? null : signer ?? UserA));
        return await ReadAsync(requestId, letterId);
    }

    private async Task<FinalReleaseLetterDto> FinalAsync(Guid requestId, Guid letterId)
    {
        var read = await ReadAsync(requestId, letterId);
        return await Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(read.Version), TextChecked: true, read.TextFingerprint));
    }

    /// <summary>Saves a kind's wording over the one there is, as the wording page does.</summary>
    private async Task WordAsync(string kind, string? opening, string? closing)
    {
        var read = (await Send(new GetReleaseLetterWordingsQuery())).Single(w => w.Kind == kind);
        await Send(new SetReleaseLetterWordingCommand(kind, opening, closing, read.Fingerprint));
    }

    private async Task SentAsync(Guid requestId, Guid letterId, string method = ReleaseLetters.FirstClassMail, string? number = null) =>
        await Send(new MarkReleaseLetterSentCommand(requestId, letterId, Guid.Parse((await ReadAsync(requestId, letterId)).Version), Today(), method, number));

    private async Task<string> TextOfAsync(Guid requestId, Guid letterId) =>
        Encoding.UTF8.GetString((await Send(new GetReleaseLetterFileQuery(requestId, letterId))).Content);

    private async Task<string> CodeOf(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    /// <summary>What a request's dates and steps are, without what differs between two requests logged apart.</summary>
    private async Task<(ReleaseRequestDatesDto Dates, string Status, string?[] Steps)> StandingAsync(Guid requestId)
    {
        var request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        return (request.Dates, request.Status, [.. request.Entries.Select(e => $"{e.Kind} {e.OnDate:yyyy-MM-dd}")]);
    }

    private async Task AssertSameAsByHandAsync(Guid byLetter, Guid byHand)
    {
        var (letterDates, letterStatus, letterSteps) = await StandingAsync(byLetter);
        var (handDates, handStatus, handSteps) = await StandingAsync(byHand);
        Assert.Equal(handDates, letterDates);
        Assert.Equal(handStatus, letterStatus);
        Assert.Equal(handSteps, letterSteps);
    }

    // ---- Each letter ----

    [Fact]
    public async Task A_nothing_found_letter_is_drawn_once_kept_and_only_marking_it_sent_records_the_step()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));

        var draft = await ReadAsync(requestId, letterId);
        // Addressed from the request: the requester, then their organization and contact as the address.
        Assert.Equal((ReleaseLetters.Draft, RequesterName, $"Example Gazette\n{RequesterContact}", $"{Number}-L1"),
            (draft.Status, draft.RecipientName, draft.Address, draft.Number));
        Assert.Equal("Gov't Code 552.221(f)", draft.Citation);
        Assert.Empty(draft.Missing);
        Assert.False(draft.WordingReviewed);
        Assert.Contains(draft.Preview.Paragraphs, p => p.Source == "Required" && p.Text.Contains("has no information responsive to your request"));
        // Whoever starts the letter signs it unless another is chosen; the unnamed account is not offered as a signer.
        Assert.Equal(UserA, draft.SignerUserId);
        Assert.Equal([UserA], draft.Signers.Select(s => s.UserId));

        // No signer, then one with no name on the account, then somebody of no agency, then no tick: none of them makes it final.
        Assert.Equal(["signer"], (await SaveAsync(requestId, letterId, noSigner: true)).Missing.Select(m => m.Code));
        Assert.Equal("release.letter.incomplete", await CodeOf(() => FinalAsync(requestId, letterId)));
        await SaveAsync(requestId, letterId, signer: Directory.Unnamed);
        Assert.Equal("User record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SaveAsync(requestId, letterId, signer: Guid.NewGuid()))).Message);
        Assert.Equal("release.letter.signer", await CodeOf(() => FinalAsync(requestId, letterId)));
        draft = await SaveAsync(requestId, letterId, body: "We looked under both spellings of the street.");
        Assert.Equal("release.letter.unchecked", await CodeOf(() =>
            Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(draft.Version), TextChecked: false, draft.TextFingerprint))));

        var final = await FinalAsync(requestId, letterId);
        Assert.Equal($"{Number}-L1", final.Number);
        var text = await TextOfAsync(requestId, letterId);
        Assert.StartsWith(draft.Preview.AgencyHeading, text);
        Assert.Contains(RequesterName, text);
        Assert.Contains("has no information responsive to your request (Government Code section 552.221(f))", text);
        Assert.Contains("We looked under both spellings of the street.", text);
        Assert.Contains(Signer, text);
        // The clerk who signs is not the officer for public information (the agency's chief administrative officer): they sign for them.
        Assert.Contains("For the Officer for Public Information", text);
        Assert.Contains(final.OutputNumber, text);

        // Final is not sent: the request has no step, the queue says so, and the letter no longer changes.
        var request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        Assert.Empty(request.Entries);
        var listed = Assert.Single(request.Letters!);
        Assert.Equal((ReleaseLetters.Final, true, final.OutputNumber), (listed.Status, listed.NotSent, listed.OutputNumber));
        Assert.Equal(1, Assert.Single((await Send(new GetReleaseRequestsQuery())).Items).LettersNotSent);
        var read = await ReadAsync(requestId, letterId);
        Assert.True(read.FileReady);
        Assert.Equal("release.letter.not-draft", await CodeOf(() => Send(new SaveReleaseLetterCommand(requestId, letterId,
            Guid.Parse(read.Version), "Somebody Else", null, null, "Changed after final.", null, null, null, null, false, UserA))));
        Assert.Equal("release.letter.not-draft", await CodeOf(() => FinalAsync(requestId, letterId)));

        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.SingleAsync(o => o.OutputType == RecordOutputs.ReleaseLetter);
            Assert.Equal((RecordOutputs.Completed, final.OutputNumber, $"Requester of {Number}"), (output.Outcome, output.DisplayNumber, output.Recipient));
            Assert.Equal(final.Sha256, (await db.ReleaseLetterFiles.SingleAsync(f => f.LetterId == letterId)).Sha256);
        }

        await SentAsync(requestId, letterId);
        var sent = await ReadAsync(requestId, letterId);
        Assert.Equal((ReleaseLetters.Sent, Today(), ReleaseLetters.FirstClassMail), (sent.Status, sent.SentOn!.Value, sent.SentMethod));
        request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        var entry = Assert.Single(request.Entries);
        Assert.Equal((ReleaseRequests.NoRecordsNotice, Today()), (entry.Kind, entry.OnDate!.Value));
        Assert.Contains($"Letter {Number}-L1, output {final.OutputNumber}, sent by first-class mail.", entry.Note);
        Assert.False(Assert.Single(request.Letters!).NotSent);
        Assert.Equal(0, Assert.Single((await Send(new GetReleaseRequestsQuery())).Items).LettersNotSent);

        var byHand = await LogAsync();
        await Send(new RecordReleaseRequestStepCommand(byHand, null, ReleaseRequests.NoRecordsNotice, Today(), null));
        await AssertSameAsByHandAsync(requestId, byHand);

        // Sent is the end: not sent twice, not thrown away. The stored file is what was drawn.
        Assert.Equal("release.letter.not-final", await CodeOf(() => SentAsync(requestId, letterId)));
        Assert.Equal("release.letter.not-open", await CodeOf(async () => await Send(new DiscardReleaseLetterCommand(requestId, letterId,
            Guid.Parse((await ReadAsync(requestId, letterId)).Version), "Changed my mind."))));
        Assert.Equal(text, await TextOfAsync(requestId, letterId));
    }

    [Theory]
    [InlineData(ReleaseLetters.MoreTime)]
    [InlineData(ReleaseLetters.InUseOrStorage)]
    public async Task A_letter_that_promises_a_day_needs_the_date_and_hour_and_certifies_the_production_date(string kind)
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, kind));
        var day = Today().AddDays(20);

        var draft = await ReadAsync(requestId, letterId);
        string[] needed = kind == ReleaseLetters.InUseOrStorage ? ["unavailability", "availableOn", "availableAt"] : ["availableOn", "availableAt"];
        Assert.Equal(needed, draft.Missing.Select(m => m.Code));
        await SaveAsync(requestId, letterId, availableOn: day, unavailability: ReleaseLetters.InStorage);
        Assert.Equal("release.letter.incomplete", await CodeOf(() => FinalAsync(requestId, letterId)));
        // A day already gone is not promised.
        await SaveAsync(requestId, letterId, availableOn: new DateOnly(2026, 11, 20), availableAt: new TimeOnly(14, 30), unavailability: ReleaseLetters.InStorage);
        Assert.Equal("release.letter.date", await CodeOf(() => FinalAsync(requestId, letterId)));

        draft = await SaveAsync(requestId, letterId, availableOn: day, availableAt: new TimeOnly(14, 30), unavailability: ReleaseLetters.InStorage);
        Assert.Empty(draft.Missing);
        await FinalAsync(requestId, letterId);
        var text = await TextOfAsync(requestId, letterId);
        Assert.Contains($"will be available for inspection or duplication on {ReleaseLetters.Day(day)} at {ReleaseLetters.Hour(new TimeOnly(14, 30))}.", text);
        Assert.Contains(kind == ReleaseLetters.InUseOrStorage
            ? "unavailable at this time because it is in storage (Government Code section 552.221(c))"
            : "cannot produce the requested information for inspection or duplication within 10 business days", text);

        await SentAsync(requestId, letterId, ReleaseLetters.Email);
        var request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        var entry = Assert.Single(request.Entries);
        Assert.Equal((ReleaseRequests.ProductionDateCertified, day), (entry.Kind, entry.OnDate!.Value));
        Assert.Equal(day, request.Dates.ProductionPromisedOn);

        var byHand = await LogAsync();
        await Send(new RecordReleaseRequestStepCommand(byHand, null, ReleaseRequests.ProductionDateCertified, day, null));
        await AssertSameAsByHandAsync(requestId, byHand);
    }

    [Fact]
    public async Task A_ruling_notice_waits_for_the_ruling_request_and_the_enclosure()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.RulingNotice));
        Assert.Equal(["ruling", "enclosure"], (await ReadAsync(requestId, letterId)).Missing.Select(m => m.Code));

        await Send(new RecordReleaseRequestStepCommand(requestId, null, ReleaseRequests.RulingRequestedEntry, new DateOnly(2026, 11, 20), null));
        Assert.Equal(["enclosure"], (await SaveAsync(requestId, letterId)).Missing.Select(m => m.Code));
        Assert.Equal("release.letter.incomplete", await CodeOf(() => FinalAsync(requestId, letterId)));
        Assert.Empty((await SaveAsync(requestId, letterId, enclosure: true)).Missing);

        await FinalAsync(requestId, letterId);
        var text = await TextOfAsync(requestId, letterId);
        foreach (var required in ReleaseLetters.TexasRequirements.Where(r => r.Kind == ReleaseLetters.RulingNotice))
            Assert.Contains(required.Phrase, text);

        await SentAsync(requestId, letterId, ReleaseLetters.InPerson);
        var byHand = await LogAsync();
        await Send(new RecordReleaseRequestStepCommand(byHand, null, ReleaseRequests.RulingRequestedEntry, new DateOnly(2026, 11, 20), null));
        await Send(new RecordReleaseRequestStepCommand(byHand, null, ReleaseRequests.RequesterNotified, Today(), null));
        await AssertSameAsByHandAsync(requestId, byHand);
    }

    [Fact]
    public async Task A_previous_determination_letter_names_the_determination_and_records_it()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.PreviousDetermination));
        Assert.Equal(["determination"], (await ReadAsync(requestId, letterId)).Missing.Select(m => m.Code));
        await SaveAsync(requestId, letterId, determination: "OR2025-01234");

        await FinalAsync(requestId, letterId);
        var text = await TextOfAsync(requestId, letterId);
        Assert.Contains("subject to a previous determination that permits or requires it to withhold the information (Government Code section 552.221(g))", text);
        Assert.Contains("The previous determination this office is relying on is: OR2025-01234.", text);

        await SentAsync(requestId, letterId);
        var entry = Assert.Single((await Send(new GetReleaseRequestQuery(requestId)))!.Entries);
        Assert.Equal(ReleaseRequests.PreviousDetermination, entry.Kind);
        Assert.StartsWith($"OR2025-01234. Letter {Number}-L1", entry.Note);

        var byHand = await LogAsync();
        await Send(new RecordReleaseRequestStepCommand(byHand, null, ReleaseRequests.PreviousDetermination, Today(), "OR2025-01234"));
        await AssertSameAsByHandAsync(requestId, byHand);
    }

    [Theory]
    [InlineData(ReleaseLetters.CertifiedMail, ReleaseRequests.CertifiedMailToRequester)]
    [InlineData(ReleaseLetters.Email, ReleaseRequests.EmailToRequester)]
    [InlineData(ReleaseLetters.FirstClassMail, ReleaseRequests.OtherClarificationMethod)]
    public async Task A_clarification_letter_stops_the_clock_and_counts_toward_withdrawal_only_as_it_was_sent(string method, string byHandMethod)
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));
        Assert.Equal(["question"], (await ReadAsync(requestId, letterId)).Missing.Select(m => m.Code));
        await SaveAsync(requestId, letterId, body: "Which of the two reports from that night do you mean?");

        await FinalAsync(requestId, letterId);
        var text = await TextOfAsync(requestId, letterId);
        Assert.Contains("Which of the two reports from that night do you mean?", text);
        Assert.Contains("by the 61st day after the date this letter is sent, your request for public information is considered to have been withdrawn, "
            + "provided this letter was sent to you as the law requires (Government Code section 552.222(d), (f) and (g)).", text);
        Assert.Contains("by e-mail to the address it came from", (await ReadAsync(requestId, letterId)).Delivery);

        var number = method == ReleaseLetters.CertifiedMail ? "7019 0000 0000 0000 0001" : null;
        if (number is not null)
            await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SentAsync(requestId, letterId, method));
        await SentAsync(requestId, letterId, method, number);

        var request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        Assert.Equal(ReleaseRequests.AwaitingClarification, request.Status);
        Assert.Equal(method == ReleaseLetters.FirstClassMail, request.Dates.ClarificationWithdrawalOn is null);
        Assert.Equal(number, (await ReadAsync(requestId, letterId)).CertifiedMailNumber);

        var byHand = await LogAsync();
        await Send(new RecordReleaseRequestStepCommand(byHand, null, ReleaseRequests.ClarificationSent, Today(), null,
            Method: byHandMethod, ConsequenceStated: true));
        await AssertSameAsByHandAsync(requestId, byHand);
    }

    // ---- Thrown away, closed, another agency, permissions ----

    [Fact]
    public async Task A_draft_or_a_final_letter_is_thrown_away_with_a_reason_and_records_nothing()
    {
        var requestId = await LogAsync();
        var draftId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        var finalId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        Assert.Equal([1, 2], (await Send(new GetReleaseRequestQuery(requestId)))!.Letters!.Select(l => l.Sequence).Order());
        await SaveAsync(requestId, finalId);
        await FinalAsync(requestId, finalId);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new DiscardReleaseLetterCommand(requestId, draftId, null, " ")));
        foreach (var id in new[] { draftId, finalId })
            await Send(new DiscardReleaseLetterCommand(requestId, id, Guid.Parse((await ReadAsync(requestId, id)).Version), "Written twice by mistake."));

        var request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        Assert.Empty(request.Entries);
        Assert.All(request.Letters!, l => Assert.Equal((ReleaseLetters.Discarded, false), (l.Status, l.NotSent)));
        Assert.Equal("release.letter.not-final", await CodeOf(() => SentAsync(requestId, finalId)));
        var thrown = await ReadAsync(requestId, finalId);
        Assert.Equal("Written twice by mistake.", thrown.DiscardReason);
        Assert.False(thrown.FileReady);
        // The final letter's output number stays in the log: the number was given once and is never given again.
        await using var db = CreateDb();
        Assert.Equal(1, await db.RecordOutputs.CountAsync(o => o.OutputType == RecordOutputs.ReleaseLetter));
    }

    [Fact]
    public async Task Only_a_victim_with_a_pseudonym_is_warned_of_so_a_warning_never_tells_of_a_record_the_reader_may_not_see()
    {
        // A release copy withholds a child's name too, and the names on arrests held for a court order or under an order of
        // nondisclosure, read past the reader's own access. Here the reader chooses the text: a warning about one of those would
        // answer "is this person on such a record?" for any name typed.
        var incidentId = await CreateIncidentAsync(number: "26-LETTER2");
        var victimId = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
        var involvementId = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victimId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvementId, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var childId = await CreateNameAsync("Childwitness", "Tomas", new DateTime(2016, 3, 9));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, childId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var requestId = await LogAsync([incidentId]);
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));

        Assert.Empty((await SaveAsync(requestId, letterId, body: "Do you mean the report where Tomas Childwitness was a witness?")).NameWarnings);
        Assert.Single((await SaveAsync(requestId, letterId, body: "Do you mean the report Alma Pseudovictim made?")).NameWarnings);
        // Each part of the letter is read, and what else tells who the victim is.
        Assert.StartsWith("The line about the request holds", Assert.Single((await SaveAsync(requestId, letterId, about: "Ms. Pseudovictim's report")).NameWarnings));
        Assert.Single((await SaveAsync(requestId, letterId, body: "Do you mean the woman born 04/02/1990?")).NameWarnings);
        Assert.Empty((await SaveAsync(requestId, letterId, body: "Do you mean the report of the burglary?")).NameWarnings);

        // Not for somebody who may not read the people on a report.
        await SaveAsync(requestId, letterId, body: "Do you mean the report Alma Pseudovictim made?");
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsRead])));
        Assert.Empty((await ReadAsync(requestId, letterId)).NameWarnings);
        ActWith(Clerk);
    }

    [Fact]
    public async Task A_warning_depends_on_the_victim_alone_not_on_who_shares_the_surname_or_on_an_order_that_covers_them()
    {
        var incidentId = await CreateIncidentAsync(number: "26-LETTER3");
        var victimId = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
        var involvementId = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victimId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvementId, "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        var requestId = await LogAsync([incidentId]);
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));
        const string Surname = "Do you mean the report Ms. Pseudovictim made?";
        const string Whole = "Do you mean the report Alma Pseudovictim made?";
        var alone = Assert.Single((await SaveAsync(requestId, letterId, body: Surname)).NameWarnings);

        // A suspect who shares the surname, as in most family violence: the surname alone is still warned of, in the same words.
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, await CreateNameAsync("Pseudovictim", "Rex", new DateTime(1988, 7, 5)),
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        Assert.Equal([alone], (await SaveAsync(requestId, letterId, body: Surname)).NameWarnings);
        Assert.Equal([alone], (await SaveAsync(requestId, letterId, body: Whole)).NameWarnings);

        // An order of nondisclosure about the victim takes no warning away: a warning that went would tell of the order.
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, incidentId, victimId);
        Assert.Equal([alone], (await ReadAsync(requestId, letterId)).NameWarnings);
        Assert.Equal([alone], (await SaveAsync(requestId, letterId, body: Surname)).NameWarnings);
    }

    [Fact]
    public async Task A_letter_is_made_final_only_as_it_was_read()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        var read = await SaveAsync(requestId, letterId);
        FinalizeReleaseLetterCommand As(string? fingerprint) => new(requestId, letterId, Guid.Parse(read.Version), true, fingerprint);

        // An administrator changes the closing after the clerk read the letter: its own version is the same, and it is refused, without a number.
        await WordAsync(ReleaseLetters.NoRecords, null, "Call the records desk.");
        Assert.Equal(read.Version, (await ReadAsync(requestId, letterId)).Version);
        Assert.Contains("no longer prints as you read it", (await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(As(read.TextFingerprint)))).Message);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(As(null)));
        await using (var db = CreateDb())
        {
            Assert.Empty(await db.ReleaseLetterFiles.ToListAsync());
            Assert.Empty(await db.RecordOutputs.Where(o => o.OutputType == RecordOutputs.ReleaseLetter).ToListAsync());
        }

        await FinalAsync(requestId, letterId);
        Assert.Contains("Call the records desk.", await TextOfAsync(requestId, letterId));
    }

    [Fact]
    public async Task Two_clerks_who_make_one_letter_final_at_once_store_it_once_and_the_second_is_told()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        await SaveAsync(requestId, letterId);
        var renderer = Assert.IsType<TextReleaseLetterRenderer>(Provider.GetRequiredService<IReleaseLetterRenderer>());
        // The other clerk's step runs whole while this one's letter is drawn, which is after it read the draft and before it saves.
        renderer.WhileDrawing = () =>
        {
            renderer.WhileDrawing = null;
            FinalAsync(requestId, letterId).GetAwaiter().GetResult();
        };
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => FinalAsync(requestId, letterId));

        await using var db = CreateDb();
        Assert.Equal(ReleaseLetters.Final, (await db.ReleaseLetters.SingleAsync(l => l.Id == letterId)).Status);
        Assert.Single(await db.ReleaseLetterFiles.ToListAsync());
    }

    [Fact]
    public async Task A_draft_says_everything_the_final_step_would_refuse_it_for_and_a_final_letter_says_when_its_promise_has_passed()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.MoreTime));
        Assert.Empty((await SaveAsync(requestId, letterId, availableOn: Today().AddDays(9), availableAt: new TimeOnly(14, 30))).Missing);

        async Task PassAsync()
        {
            await using var db = CreateDb();
            await db.ReleaseLetters.Where(l => l.Id == letterId).ExecuteUpdateAsync(s => s.SetProperty(l => l.AvailableOn, Today().AddDays(-1)));
        }
        await PassAsync();
        Assert.Equal(["date"], (await ReadAsync(requestId, letterId)).Missing.Select(m => m.Code));
        Assert.Equal("release.letter.date", await CodeOf(() => FinalAsync(requestId, letterId)));
        await using (var db = CreateDb())
            await db.ReleaseLetters.Where(l => l.Id == letterId).ExecuteUpdateAsync(s => s.SetProperty(l => l.SignerUserId, Directory.Unnamed));
        Assert.Equal(["date", "signer"], (await ReadAsync(requestId, letterId)).Missing.Select(m => m.Code));

        await SaveAsync(requestId, letterId, availableOn: Today().AddDays(9), availableAt: new TimeOnly(14, 30));
        await FinalAsync(requestId, letterId);
        Assert.False((await ReadAsync(requestId, letterId)).PromisePassed);
        await PassAsync();
        Assert.True((await ReadAsync(requestId, letterId)).PromisePassed);
        // It may have gone out in time and be recorded late: the step is not refused, and a sent letter says nothing of it.
        await SentAsync(requestId, letterId);
        Assert.False((await ReadAsync(requestId, letterId)).PromisePassed);
    }

    [Fact]
    public async Task A_letter_made_final_for_one_state_is_not_marked_sent_in_another()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));
        await SaveAsync(requestId, letterId, body: "Which night do you mean?");
        await FinalAsync(requestId, letterId);
        Assert.Null((await ReadAsync(requestId, letterId)).CannotSend);

        // Marked sent in Texas it would set a withdrawal date, and the letter never said what no answer means (552.222(e)).
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"));
        var read = await ReadAsync(requestId, letterId);
        Assert.DoesNotContain(read.Preview.Paragraphs, p => p.Text.Contains("withdrawn", StringComparison.Ordinal));
        Assert.Null(read.Delivery);
        Assert.Contains("state changed", read.CannotSend, StringComparison.Ordinal);
        Assert.Equal("release.letter.state", await CodeOf(() => SentAsync(requestId, letterId, ReleaseLetters.CertifiedMail, "7019 0000 0000 0000 0002")));
    }

    [Fact]
    public async Task A_second_clarification_waits_for_the_answer_to_the_first()
    {
        var requestId = await LogAsync();
        var first = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));
        var second = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));
        var final = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));
        foreach (var id in new[] { first, second, final })
            await SaveAsync(requestId, id, body: "Which of the two reports do you mean?");
        await FinalAsync(requestId, first);
        await FinalAsync(requestId, final);
        Assert.Null((await ReadAsync(requestId, final)).CannotSend);
        await SentAsync(requestId, first, ReleaseLetters.Email);

        Assert.Equal(["pending"], (await ReadAsync(requestId, second)).Missing.Select(m => m.Code));
        Assert.Equal("release.letter.incomplete", await CodeOf(() => FinalAsync(requestId, second)));
        // One made final before the first went out says that it cannot be marked sent yet, and the step is refused.
        Assert.Contains("already waiting for an answer", (await ReadAsync(requestId, final)).CannotSend, StringComparison.Ordinal);
        Assert.Equal("release.clarification.pending", await CodeOf(() => SentAsync(requestId, final, ReleaseLetters.Email)));
        // A sent letter and a draft say nothing of it.
        Assert.Null((await ReadAsync(requestId, first)).CannotSend);
        Assert.Null((await ReadAsync(requestId, second)).CannotSend);
    }

    [Fact]
    public async Task A_letter_started_before_the_agencys_state_changed_is_not_made_final_or_sent_where_that_state_does_not_write_it()
    {
        var requestId = await LogAsync();
        await Send(new RecordReleaseRequestStepCommand(requestId, null, ReleaseRequests.RulingRequestedEntry, new DateOnly(2026, 11, 20), null));
        var draftId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.RulingNotice));
        await SaveAsync(requestId, draftId, enclosure: true);
        var finalId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.RulingNotice));
        await SaveAsync(requestId, finalId, enclosure: true);
        await FinalAsync(requestId, finalId);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));

        Assert.Equal(["kind"], (await ReadAsync(requestId, draftId)).Missing.Select(m => m.Code));
        Assert.Equal("release.letter.kind", await CodeOf(() => FinalAsync(requestId, draftId)));
        Assert.Equal("release.letter.kind", await CodeOf(() => SentAsync(requestId, finalId, ReleaseLetters.Email)));
        // Both can be thrown away.
        await Send(new DiscardReleaseLetterCommand(requestId, finalId, Guid.Parse((await ReadAsync(requestId, finalId)).Version), "The agency's state changed."));
        Assert.Equal(ReleaseLetters.Discarded, (await ReadAsync(requestId, finalId)).Status);
    }

    [Fact]
    public async Task A_request_whose_organization_and_contact_are_longer_than_an_address_starts_with_the_contact_alone()
    {
        var contact = string.Join("\n", Enumerable.Repeat("Suite 400, 1200 Example Parkway", 13));
        var requestId = (await Send(new LogReleaseRequestCommand(RequesterName, new string('G', 190), contact, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report for the burglary on Elm Street.", Received))).Id;
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));

        var address = (await ReadAsync(requestId, letterId)).Address;
        Assert.Equal(contact, address);
        Assert.True(address!.Length <= ReleaseLetters.AddressMaxLength);
    }

    [Fact]
    public async Task A_request_holds_a_limited_number_of_letters()
    {
        var requestId = await LogAsync();
        for (var i = 0; i < ReleaseLetters.MaxPerRequest; i++)
            await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        Assert.Equal("release.letter.limit", await CodeOf(() => Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords))));
    }

    [Fact]
    public async Task A_closed_request_takes_no_new_letter_and_no_change_to_a_draft()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        var draft = await SaveAsync(requestId, letterId);
        await Send(new CloseReleaseRequestCommand(requestId, null, ReleaseRequests.Withdrawn, "Withdrawn by phone."));

        Assert.Equal("release.closed", await CodeOf(() => Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords))));
        Assert.Equal("release.closed", await CodeOf(() => SaveAsync(requestId, letterId, body: "Too late.")));
        Assert.Equal("release.closed", await CodeOf(() => FinalAsync(requestId, letterId)));
        Assert.True((await ReadAsync(requestId, letterId)).RequestClosed);
        // The draft can still be thrown away, so nothing is left open on a closed request.
        await Send(new DiscardReleaseLetterCommand(requestId, letterId, Guid.Parse(draft.Version), "The request was withdrawn."));
        Assert.Equal(ReleaseLetters.Discarded, (await ReadAsync(requestId, letterId)).Status);
    }

    [Fact]
    public async Task Letters_need_the_release_permissions_and_another_agencys_letter_is_not_found()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        var version = Guid.Parse((await ReadAsync(requestId, letterId)).Version);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.ReleaseWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new FinalizeReleaseLetterCommand(requestId, letterId, version, true, "read")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DiscardReleaseLetterCommand(requestId, letterId, version, "No.")));
        Assert.NotNull(await Send(new GetReleaseLetterQuery(requestId, letterId)));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.ReleaseRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReleaseLetterQuery(requestId, letterId)));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.AdminConfig])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReleaseLetterWordingsQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetReleaseLetterWordingCommand(ReleaseLetters.NoRecords, "Hello.", null, "read")));

        ActWith(Clerk);
        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetReleaseLetterQuery(requestId, letterId)));
        Assert.Equal("Request record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords)))).Message);
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new FinalizeReleaseLetterCommand(requestId, letterId, version, true, "read")),
                     () => Send(new MarkReleaseLetterSentCommand(requestId, letterId, version, new DateOnly(2026, 12, 1), ReleaseLetters.Email)),
                     () => Send(new DiscardReleaseLetterCommand(requestId, letterId, version, "Not ours.")),
                     () => Send(new GetReleaseLetterFileQuery(requestId, letterId)),
                 })
            Assert.EndsWith("record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);
        ActAs(UserA, AgencyA);

        // A letter is reached only under its own request.
        var other = await LogAsync();
        Assert.Null(await Send(new GetReleaseLetterQuery(other, letterId)));
    }

    [Fact]
    public async Task A_stale_version_is_refused()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        var first = Guid.Parse((await ReadAsync(requestId, letterId)).Version);
        await SaveAsync(requestId, letterId, body: "A first change.");

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SaveReleaseLetterCommand(requestId, letterId, first,
            RequesterName, null, null, "A change from an old read.", null, null, null, null, false, UserA)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new FinalizeReleaseLetterCommand(requestId, letterId, first, true, "read")));
    }

    // ---- Another state ----

    [Fact]
    public async Task Outside_texas_a_letter_cites_no_texas_law_and_the_texas_only_letters_are_not_offered()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var requestId = await LogAsync();
        var request = (await Send(new GetReleaseRequestQuery(requestId)))!;
        Assert.Equal([ReleaseLetters.Clarification, ReleaseLetters.MoreTime, ReleaseLetters.InUseOrStorage, ReleaseLetters.NoRecords],
            request.LetterKinds!.Select(k => k.Kind));
        Assert.All(request.LetterKinds!, k => Assert.Null(k.Citation));
        foreach (var kind in new[] { ReleaseLetters.RulingNotice, ReleaseLetters.PreviousDetermination })
            Assert.Equal("release.letter.kind", await CodeOf(() => Send(new StartReleaseLetterCommand(requestId, kind))));

        var day = Today().AddDays(20);
        foreach (var kind in request.LetterKinds!.Select(k => k.Kind))
        {
            var letterId = await Send(new StartReleaseLetterCommand(requestId, kind));
            // No hour is asked for where no law on file asks for one.
            var draft = await SaveAsync(requestId, letterId, body: "Which report do you mean?", availableOn: day);
            Assert.Empty(draft.Missing);
            Assert.Null(draft.Citation);
            await FinalAsync(requestId, letterId);
            var text = await TextOfAsync(requestId, letterId);
            foreach (var texan in new[] { "Texas", "Government Code", "Gov't Code", "section 552", "Attorney General", "Public Information" })
                Assert.DoesNotContain(texan, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Records custodian", text);
        }
    }

    // ---- What the clerk typed ----

    [Fact]
    public async Task What_the_clerk_typed_never_reaches_the_audit_trail_and_a_protected_name_in_it_is_warned_of()
    {
        var incidentId = await CreateIncidentAsync(number: "26-LETTER1");
        var nameId = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
        var involvementId = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvementId, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var requestId = await LogAsync([incidentId]);
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.Clarification));

        // A determination and a reason for throwing a letter away are typed too, and are no more in the trail than the paragraphs.
        var other = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.PreviousDetermination));
        await SaveAsync(requestId, other, determination: "The Thistledown ruling");
        await Send(new DiscardReleaseLetterCommand(requestId, other, Guid.Parse((await ReadAsync(requestId, other)).Version), "The Foxglove report was the wrong one."));

        const string Typed = "Do you mean the report Alma Pseudovictim made on Marigold Lane?";
        var draft = await SaveAsync(requestId, letterId, body: Typed, about: "The Marigold Lane report");
        var warning = Assert.Single(draft.NameWarnings);
        Assert.DoesNotContain("Pseudovictim", warning);
        Assert.DoesNotContain("Alma", warning);

        // Somebody who may not see the protected name is told nothing: a warning would say that a name is protected.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        Assert.Empty((await ReadAsync(requestId, letterId)).NameWarnings);
        ActWith(Clerk);

        await FinalAsync(requestId, letterId);
        await SentAsync(requestId, letterId, ReleaseLetters.CertifiedMail, "7019 0000 0000 0000 0002");
        Assert.Empty((await ReadAsync(requestId, letterId)).NameWarnings);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync();
        Assert.Contains(audit, a => a.Message.Contains(Number));
        // The victim's own name is in the rows that made the person; what is looked for is what was typed on the letter.
        string[] typed = [RequesterName, RequesterContact, "Marigold", "Do you mean", "7019 0000", "Thistledown", "Foxglove"];
        Assert.All(audit.Where(a => a.RequestName?.Contains("ReleaseLetter", StringComparison.Ordinal) == true),
            a => Assert.DoesNotContain("Pseudovictim", a.Message + a.Payload));
        // It is among the old and new values alone, which are shown to who may open the request (1.4, "Old and new values"); where the letter was sent is not.
        Assert.Contains(audit, a => a.Payload.Contains("The Thistledown ruling"));
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(audit), [RequesterContact]);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(audit.Select(a => new { a.Message, Payload = AuditLogValues.WithoutValues(a.Payload), a.RequestName, a.RecordType, a.ActionType })), typed);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(
            await db.OutboxMessages.IgnoreQueryFilters().Select(o => o.Content).ToListAsync()), typed);
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(
            await db.RecordOutputs.IgnoreQueryFilters().ToListAsync()), typed);
    }

    [Fact]
    public async Task The_address_can_be_saved_to_the_request_as_a_correction()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        var read = await ReadAsync(requestId, letterId);

        await Send(new SaveReleaseLetterCommand(requestId, letterId, Guid.Parse(read.Version), RequesterName, "PO Box 12, Alder, TX 75000",
            null, null, null, null, null, null, false, UserA, SaveAddressToRequest: true));

        Assert.Equal("PO Box 12, Alder, TX 75000", (await Send(new GetReleaseRequestQuery(requestId)))!.RequesterContact);
        Assert.Equal(["PO Box 12, Alder, TX 75000"], (await ReadAsync(requestId, letterId)).Preview.AddressLines);

        // The organization's line is the request's own field: it is not saved with the address, so no later letter prints it twice.
        for (var i = 0; i < 2; i++)
        {
            var nextId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
            var next = await ReadAsync(requestId, nextId);
            Assert.Equal(["Example Gazette", "PO Box 12, Alder, TX 75000"], next.Preview.AddressLines);
            await Send(new SaveReleaseLetterCommand(requestId, nextId, Guid.Parse(next.Version), RequesterName, next.Address,
                null, null, null, null, null, null, false, UserA, SaveAddressToRequest: true));
            Assert.Equal("PO Box 12, Alder, TX 75000", (await Send(new GetReleaseRequestQuery(requestId)))!.RequesterContact);
        }
        var last = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        Assert.Equal("release.letter.address", await CodeOf(async () => await Send(new SaveReleaseLetterCommand(requestId, last,
            Guid.Parse((await ReadAsync(requestId, last)).Version), RequesterName, "Example Gazette", null, null, null, null, null, null, false, UserA,
            SaveAddressToRequest: true))));
    }

    // ---- The stored file ----

    [Fact]
    public async Task A_letter_whose_output_was_never_confirmed_is_not_sent_or_downloaded_until_it_is_made_final_again()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        await SaveAsync(requestId, letterId);
        var final = await FinalAsync(requestId, letterId);

        // As if the request's access row had failed after the save: the output was never confirmed (#330).
        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.SingleAsync(o => o.OutputType == RecordOutputs.ReleaseLetter);
            db.Entry(output).Property(nameof(RecordOutput.Outcome)).CurrentValue = RecordOutputs.Prepared;
            await db.SaveChangesAsync();
        }
        var unconfirmed = await ReadAsync(requestId, letterId);
        Assert.Equal((false, true), (unconfirmed.FileReady, unconfirmed.Unconfirmed));
        Assert.Equal("release.unconfirmed", await CodeOf(() => Send(new GetReleaseLetterFileQuery(requestId, letterId))));
        Assert.Equal("release.unconfirmed", await CodeOf(() => SentAsync(requestId, letterId)));

        var again = await FinalAsync(requestId, letterId);
        Assert.Equal((final.OutputNumber, final.Sha256), (again.OutputNumber, again.Sha256));
        var confirmed = await ReadAsync(requestId, letterId);
        Assert.Equal((true, false), (confirmed.FileReady, confirmed.Unconfirmed));
        await using (var db = CreateDb())
        {
            Assert.Equal(RecordOutputs.Completed, (await db.RecordOutputs.SingleAsync(o => o.OutputType == RecordOutputs.ReleaseLetter)).Outcome);
            Assert.Equal(1, await db.ReleaseLetterFiles.CountAsync(f => f.LetterId == letterId));
        }
        await SentAsync(requestId, letterId);
    }

    [Fact]
    public async Task A_letter_whose_stored_file_is_gone_says_so_and_hands_nothing_out()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        await SaveAsync(requestId, letterId, body: "A paragraph a court later orders removed.");
        await FinalAsync(requestId, letterId);
        Assert.True((await ReadAsync(requestId, letterId)).FileReady);

        // As a court order's text review does: the words go out of the row, and the file that was drawn with them goes
        // (CourtOrderTextRestoreTests holds that carrying out an order does both).
        await using (var db = CreateDb())
        {
            var letter = await db.ReleaseLetters.IgnoreQueryFilters().SingleAsync(l => l.Id == letterId);
            db.Entry(letter).Property(nameof(ReleaseLetter.Body)).CurrentValue = "[redacted]";
            db.ReleaseLetterFiles.Remove(await db.ReleaseLetterFiles.SingleAsync(f => f.LetterId == letterId));
            await db.SaveChangesAsync();
        }

        Assert.False((await ReadAsync(requestId, letterId)).FileReady);
        Assert.Equal("Letter record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetReleaseLetterFileQuery(requestId, letterId)))).Message);
    }

    // ---- The agency's wording ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_administrators_who_write_the_first_wording_of_a_letter_at_once_are_told_not_failed(bool review)
    {
        var read = (await Send(new GetReleaseLetterWordingsQuery())).Single(w => w.Kind == ReleaseLetters.NoRecords);
        await using var db = CreateDb();
        using var scope = Provider.CreateScope();
        // The other administrator's save runs whole after this one found no wording and before it saves its own.
        var meanwhile = new WhileAsked(scope.ServiceProvider.GetRequiredService<ITenantProvider>(),
            () => WordAsync(ReleaseLetters.NoRecords, "Thank you for writing to Alder Police.", null).GetAwaiter().GetResult());

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => review
            ? new MarkReleaseLetterWordingReviewedHandler(db, meanwhile).Handle(
                new MarkReleaseLetterWordingReviewedCommand(ReleaseLetters.NoRecords, true, read.Fingerprint), CancellationToken.None)
            : new SetReleaseLetterWordingHandler(db, meanwhile).Handle(
                new SetReleaseLetterWordingCommand(ReleaseLetters.NoRecords, "Good morning.", null, read.Fingerprint), CancellationToken.None));

        var kept = (await Send(new GetReleaseLetterWordingsQuery())).Single(w => w.Kind == ReleaseLetters.NoRecords);
        Assert.Equal(("Thank you for writing to Alder Police.", false), (kept.Opening, kept.Reviewed));
    }

    /// <summary>The tenant, with something that happens the first time a handler asks who the user is: once it has read what it changes.</summary>
    private sealed class WhileAsked(ITenantProvider inner, Action then) : ITenantProvider
    {
        private Action? _then = then;

        public Guid GetJurisdictionId() => inner.GetJurisdictionId();
        public Guid GetAgencyId() => inner.GetAgencyId();
        public void SetJurisdictionId(Guid jurisdictionId) => inner.SetJurisdictionId(jurisdictionId);

        public Guid GetUserId()
        {
            Interlocked.Exchange(ref _then, null)?.Invoke();
            return inner.GetUserId();
        }
    }

    [Fact]
    public async Task The_agency_sets_the_opening_and_closing_and_the_attorneys_review_is_of_that_exact_wording()
    {
        var requestId = await LogAsync();
        var letterId = await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));

        var wordings = await Send(new GetReleaseLetterWordingsQuery());
        Assert.Equal(ReleaseLetters.KindsFor(StateProfile.Texas), wordings.Select(w => w.Kind));
        var supplied = wordings.Single(w => w.Kind == ReleaseLetters.NoRecords);
        Assert.Equal((null, null, false), (supplied.Opening, supplied.Closing, supplied.Reviewed));
        Assert.Contains(supplied.RequiredStatements, s => s.Contains("has no information responsive to your request"));

        await WordAsync(ReleaseLetters.NoRecords, "Thank you for writing to Alder Police.", null);
        // The review is of the wording that was read: one of the supplied text, recorded after the agency's own was saved, is refused.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new MarkReleaseLetterWordingReviewedCommand(ReleaseLetters.NoRecords, true, supplied.Fingerprint)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new MarkReleaseLetterWordingReviewedCommand(ReleaseLetters.NoRecords, true)));
        Assert.False((await ReadAsync(requestId, letterId)).WordingReviewed);
        var own = (await Send(new GetReleaseLetterWordingsQuery())).Single(w => w.Kind == ReleaseLetters.NoRecords);
        await Send(new MarkReleaseLetterWordingReviewedCommand(ReleaseLetters.NoRecords, true, own.Fingerprint));
        var draft = await ReadAsync(requestId, letterId);
        Assert.True(draft.WordingReviewed);
        Assert.Equal("Thank you for writing to Alder Police.", draft.Preview.Paragraphs[0].Text);
        // The required statement stays, whatever the agency wrote around it.
        Assert.Contains(draft.Preview.Paragraphs, p => p.Source == "Required" && p.Text.Contains("has no information responsive to your request"));
        // Another letter's wording is not reviewed by this.
        Assert.False((await Send(new GetReleaseLetterWordingsQuery())).Single(w => w.Kind == ReleaseLetters.MoreTime).Reviewed);

        // A change of the text ends the review; the same text again does not.
        await WordAsync(ReleaseLetters.NoRecords, "Thank you for writing to Alder Police.", null);
        Assert.True((await ReadAsync(requestId, letterId)).WordingReviewed);
        await WordAsync(ReleaseLetters.NoRecords, "Thank you for writing to Alder Police.", "Call us with any question.");
        Assert.False((await ReadAsync(requestId, letterId)).WordingReviewed);

        // A final letter keeps the wording it was drawn with.
        await SaveAsync(requestId, letterId);
        await FinalAsync(requestId, letterId);
        await WordAsync(ReleaseLetters.NoRecords, "A later opening.", null);
        var final = await ReadAsync(requestId, letterId);
        Assert.Equal("Thank you for writing to Alder Police.", final.Preview.Paragraphs[0].Text);
        Assert.Equal("Call us with any question.", final.Preview.Paragraphs[^1].Text);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetReleaseLetterWordingCommand(ReleaseLetters.NoRecords, new string('x', ReleaseLetters.WordingMaxLength + 1), null, "read")));
    }
}
