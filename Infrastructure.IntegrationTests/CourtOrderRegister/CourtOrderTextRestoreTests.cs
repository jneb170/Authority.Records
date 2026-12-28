using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Fees;
using Modules.Records.Application.Release.Letters;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore and the texts an order had redacted (roadmap 1.20 PR 5a, D23 and D29): the same is taken out again where
/// the journal can prove that it is the same text, and a text that somebody has gone on writing is left alone.
/// </summary>
public sealed class CourtOrderTextRestoreTests : CourtOrderRestoreHarness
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

    private const string Was = "The heron man, Marlowe Quillfeather, hid in the shed.";
    private const string Is = "[redacted] hid in the shed.";

    /// <summary>An arrest removed by an order, with the narrative of its incident redacted, and a backup from just before.</summary>
    private async Task<(Record Record, Guid OrderId)> RedactedAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", Was));
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "The heron man, Marlowe Quillfeather,");
        BackUp();
        await CarryOutAsync(orderId);
        Assert.Equal(Is, await ContentOfAsync());
        Assert.Empty(await TracesAsync(["heron man", r.ArrestId], MayNameIt));
        return (r, orderId);
    }

    private async Task<string> ContentOfAsync()
    {
        await using var db = CreateDb();
        var content = await db.Narratives.Select(n => n.Content).SingleAsync();
        Assert.Equal(content, await db.NarrativeReadModels.Select(n => n.Content).SingleAsync());
        return content;
    }

    private async Task WriteAsync(string content)
    {
        await using var db = CreateDb();
        await db.Narratives.ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, content));
        await db.NarrativeReadModels.ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, content));
    }

    [Fact]
    public async Task What_was_taken_out_is_taken_out_again_with_the_record_that_came_back()
    {
        var (r, orderId) = await RedactedAsync();
        await RestoreAsync();
        Assert.Equal(Was, await ContentOfAsync());

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Equal(Is, await ContentOfAsync());
        // The backup had the decisions as well: they are done with.
        Assert.Empty(await TracesAsync(["heron man", r.ArrestId], MayNameIt));
        await using (var db = CreateDb())
            Assert.Empty(await db.CourtOrderTextReviews.ToListAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        var row = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Contains("\"textsRedacted\":1", row.Payload, StringComparison.Ordinal);
        Assert.Contains("\"textsToRead\":0", row.Payload, StringComparison.Ordinal);

        var content = await ContentAsync();
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(content, await ContentAsync());
    }

    /// <summary>The record is gone, and a text alone is as it was before the order.</summary>
    [Fact]
    public async Task A_text_that_came_back_by_itself_is_redacted_again()
    {
        var (_, orderId) = await RedactedAsync();
        await WriteAsync(Was);

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        Assert.Equal(Is, await ContentOfAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Single(await AlertsAsync());
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>What a caller told dispatch is kept under a key: it is known again without a digest anybody could guess at.</summary>
    [Fact]
    public async Task A_calls_remarks_that_came_back_are_redacted_again()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var call = await PlantAsync("CallsForService", ("CallNumber", "K-1"));
        await PlantAsync("CallIncidentLinks", ("CallId", call), ("IncidentId", r.IncidentId));
        var context = CallRemarks.ProtectionContext(call);
        await PlantAsync("CallRemarks", ("CallId", call), ("Protected", await _keys.Protector.ProtectAsync(
            new CallRemarksContent("Benedek Bystander", null, null, "The heron man is on the roof.").ToJson(), context, CancellationToken.None)));
        async Task<string?> RemarksAsync()
        {
            await using var db = CreateDb();
            return CallRemarksContent.FromJson(await _keys.Protector.RevealAsync(await db.CallRemarks.Select(c => c.Protected).SingleAsync(), context, CancellationToken.None)).Remarks;
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "The heron man");
        BackUp();
        await CarryOutAsync(orderId);
        Assert.Equal("[redacted] is on the roof.", await RemarksAsync());
        await RestoreAsync();
        Assert.Equal("The heron man is on the roof.", await RemarksAsync());

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Equal("[redacted] is on the roof.", await RemarksAsync());
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
    }

    /// <summary>
    /// The stored PDF of a letter to a requester (roadmap 3.4) was drawn with the words that are taken out of it, so it goes with them, and goes
    /// again after a restore. A letter that said nothing of the person keeps its file.
    /// </summary>
    [Fact]
    public async Task A_letters_stored_file_goes_with_the_words_that_were_taken_out_of_it_and_goes_again()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var request = (await Send(new LogReleaseRequestCommand("Avery Quill", null, null, ReleaseRequests.Media, ReleaseRequests.Email, "The report about the shed.",
            DateTime.UtcNow.AddMinutes(-5), IncidentIds: [r.IncidentId]))).Id;
        var told = await FinalLetterAsync(request, "The heron man hid in the shed.");
        var plain = await FinalLetterAsync(request, "We looked under both spellings of the street.");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "The heron man");
        BackUp();
        await CarryOutAsync(orderId);
        await OnlyThePlainFileAsync();

        await RestoreAsync();
        await using (var db = CreateDb())
            Assert.Equal(2, await db.ReleaseLetterFiles.CountAsync());
        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());
        await OnlyThePlainFileAsync();
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        async Task OnlyThePlainFileAsync()
        {
            await using var db = CreateDb();
            Assert.Equal(plain, (await db.ReleaseLetterFiles.SingleAsync()).LetterId);
            // The letter stays, final and numbered, without the words and without a file to open.
            var letter = await db.ReleaseLetters.SingleAsync(l => l.Id == told);
            Assert.Equal(("[redacted] hid in the shed.", ReleaseLetters.Final), (letter.Body, letter.Status));
        }
    }

    /// <summary>
    /// A statement of estimated charges prints what was typed on its estimate, so its file goes with the words taken out of the estimate, and
    /// goes again after a restore. What was charged stays.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_statement_letters_file_goes_with_the_words_that_were_taken_out_of_its_estimate(bool onTheLine)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseFeeRates, ReleaseFeeRules.Texas.StateRates.ToString()));
        var request = (await Send(new LogReleaseRequestCommand("Avery Quill", null, null, ReleaseRequests.Media, ReleaseRequests.Email, "The report about the shed.",
            DateTime.UtcNow.AddMinutes(-5), IncidentIds: [r.IncidentId]))).Id;
        const string typed = "The heron man asks for color.";
        var estimate = await Send(new StartReleaseFeeStatementCommand(request, ReleaseFeeStatements.Estimate,
            [new(ReleaseFees.StandardPage, 600), new(ReleaseFees.Postage, 0, 3_15, Note: onTheLine ? typed : "Two boxes")], LessCostlyWay: onTheLine ? null : typed));
        await FinalLetterAsync(request, null, await Send(new StartReleaseFeeLetterCommand(request, estimate.Id, Guid.Parse(estimate.Version))));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "The heron man");
        BackUp();
        await CarryOutAsync(orderId);
        await NoFileAsync();

        await RestoreAsync();
        await using (var db = CreateDb())
            Assert.Equal(1, await db.ReleaseLetterFiles.CountAsync());
        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());
        await NoFileAsync();

        async Task NoFileAsync()
        {
            await using var db = CreateDb();
            Assert.Equal(0, await db.ReleaseLetterFiles.CountAsync());
            var left = await db.ReleaseFeeStatements.Include(s => s.Lines).SingleAsync();
            Assert.Equal("[redacted] asks for color.", onTheLine ? left.Lines.Single(l => l.Kind == ReleaseFees.Postage).Note : left.LessCostlyWay);
            Assert.Equal(63_15, left.TotalCents);
        }
    }

    /// <summary>A letter made final, with its file and its line in the output log, as the final step writes them.</summary>
    private async Task<Guid> FinalLetterAsync(Guid requestId, string? paragraph, Guid? started = null)
    {
        var letterId = started ?? await Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.NoRecords));
        await using var db = CreateDb();
        var letter = await db.ReleaseLetters.SingleAsync(l => l.Id == letterId);
        var request = await db.ReleaseRequests.SingleAsync(x => x.Id == requestId);
        var now = DateTime.UtcNow;
        letter.Edit(request, new ReleaseLetterEdit(letter.RecipientName, letter.Address, null, paragraph, null, null, null, null, false, UserA), DateOnly.FromDateTime(now), now);
        var file = ReleaseLetterFile.For(letter, System.Text.Encoding.UTF8.GetBytes(paragraph ?? "Nothing was found."), now);
        var output = RecordOutput.Print(letter.JurisdictionId, letter.AgencyId, 2026, 900 + letter.Sequence, RecordOutputs.ReleaseLetter, RecordOutputs.Pdf,
            AuditSubjects.ReleaseRequest, requestId, null, [letter.Kind], $"Requester of {request.DisplayNumber}", UserA, now);
        var fees = await ReleaseLetterFees.ReadAsync(db, letter, tracked: false, CancellationToken.None);
        letter.MakeFinal(request, StateProfile.Texas, new ReleaseLetterFinal("Opening.", "Closing.", "Dana Signwell", "Records", DateOnly.FromDateTime(now),
            output.Id, output.DisplayNumber, file.Sha256), now, UserA, now, fees?.Facts(request));
        db.RecordOutputs.Add(output);
        db.ReleaseLetterFiles.Add(file);
        await db.SaveChangesAsync();
        return letterId;
    }

    /// <summary>A request the person made went whole with the records it was about, so it goes whole again, and leaves no decision about its text.</summary>
    [Fact]
    public async Task A_request_that_was_deleted_and_came_back_is_deleted_again()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var request = (await Send(new LogReleaseRequestCommand("Marlowe Quillfeather", null, null, ReleaseRequests.Media, ReleaseRequests.Email,
            "My own report, please.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [r.IncidentId]))).Id;
        // With a letter to them (roadmap 3.4): its file, and its line in the output log, which is of the request.
        var letter = await FinalLetterAsync(request, null);
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        var review = await TextsAsync(orderId);
        // The request's own and the letter's: the letter's go with the request, so one decision is of all of them.
        var text = review.Texts.First(t => t.Store == "ReleaseRequests");
        await Send(new DeleteCourtOrderTextRequestCommand(orderId, review.ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));
        BackUp();
        await CarryOutAsync(orderId);
        Assert.Empty(await TracesAsync([request, letter], MayNameIt));
        Assert.Equal((0, 0, 0), await LettersLeftAsync());
        await RestoreAsync();
        await using (var db = CreateDb())
            Assert.Equal((1, 1), (await db.ReleaseRequests.CountAsync(), await db.CourtOrderTextReviews.CountAsync()));
        Assert.Equal((1, 1, 1), await LettersLeftAsync());

        Assert.Equal(new CourtOrderRestoreReport(Entries: 2, RemovedAgain: 2, Unresolved: 0, Held: 0, Damaged: 0), await CheckAsync());

        Assert.Empty(await TracesAsync([request, letter, r.IncidentId, r.ArrestId], MayNameIt));
        Assert.Equal((0, 0, 0), await LettersLeftAsync());
        await using (var db = CreateDb())
            Assert.Equal((0, 0), (await db.ReleaseRequests.CountAsync(), await db.CourtOrderTextReviews.CountAsync()));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());

        async Task<(int Letters, int Files, int Outputs)> LettersLeftAsync()
        {
            await using var db = CreateDb();
            return (await db.ReleaseLetters.CountAsync(), await db.ReleaseLetterFiles.CountAsync(),
                await db.RecordOutputs.CountAsync(o => o.OutputType == RecordOutputs.ReleaseLetter));
        }
    }

    /// <summary>A report goes on being written after an order: that is no restored backup, and nobody is told of one.</summary>
    [Fact]
    public async Task A_text_somebody_wrote_on_since_is_left_alone()
    {
        await RedactedAsync();
        await WriteAsync(Is + " The door was mended on Tuesday.");
        var content = await ContentAsync();

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        Assert.Equal(content, await ContentAsync());
        Assert.Empty(await AlertsAsync());
    }

    /// <summary>A backup from before the text was last changed has another text than the one that was read: a person has to read that.</summary>
    [Fact]
    public async Task An_older_state_of_a_text_is_not_guessed_at_and_somebody_is_told()
    {
        await RedactedAsync();
        await RestoreAsync();
        await WriteAsync("Quillfeather hid in the shed.");

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        Assert.Equal("Quillfeather hid in the shed.", await ContentOfAsync());
        var row = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Contains("somebody has to read it", row.Message, StringComparison.Ordinal);
        Assert.Contains("\"textsRedacted\":0", row.Payload, StringComparison.Ordinal);
        Assert.Contains("\"textsToRead\":1", row.Payload, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());
    }

    /// <summary>What the texts were read against is in the backup too: with the order confirmed there, they are asked for again.</summary>
    [Fact]
    public async Task A_removal_repeated_leaves_no_decision_about_its_texts_behind()
    {
        var (r, orderId) = await RedactedAsync();
        await RestoreAsync();
        await using (var db = CreateDb())
            Assert.NotEmpty(await db.CourtOrderTextReviews.Where(t => t.OrderId == orderId).ToListAsync());

        await CheckAsync();

        Assert.Empty(await TracesAsync([r.ArrestId], MayNameIt));
        await using var after = CreateDb();
        Assert.Empty(await after.CourtOrderTextReviews.ToListAsync());
    }
}
