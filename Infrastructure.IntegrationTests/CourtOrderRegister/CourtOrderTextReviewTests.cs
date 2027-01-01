using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The free-text review of a court order (roadmap 1.20 PR 5a, D23): which texts a person has to read, who may read them, and that
/// the order waits for every one of them, takes out what was marked, and nothing else.
/// </summary>
public sealed class CourtOrderTextReviewTests : CourtOrderExecutorHarness
{
    private readonly TestFieldKeys _keys = new();
    private readonly AuditWriterSwitch _writer = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
        services.AddScoped<IAuditWriter>(sp => _writer.Around(
            new ScopedAuditWriter(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<AuditDisplayNameCache>())));
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    private async Task DescribeAsync(Guid incidentId, string description)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, description));
    }

    private async Task<Record> WithoutTextArrestAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        return r;
    }

    private async Task<CourtOrderTextDto> OnlyTextAsync(Guid orderId)
    {
        var review = await TextsAsync(orderId);
        Assert.Equal(0, review.HiddenUnread);
        return Assert.Single(review.Texts);
    }

    private static string[] Marked(CourtOrderTextDto text) => [.. text.Suggested.Select(s => text.Text.Substring(s.Start, s.Length))];

    private async Task RedactAsync(Guid orderId, CourtOrderTextDto text, params string[] words) =>
        await Send(new RedactCourtOrderTextCommand(
            orderId, (await TextsAsync(orderId)).ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion, words.SelectMany(w => PlacesOf(text.Text, w)).ToList()));

    private async Task ConfirmTextAsync(Guid orderId, CourtOrderTextDto text) =>
        await Send(new ConfirmCourtOrderTextCommand(orderId, (await TextsAsync(orderId)).ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));

    private static async Task RefusedAsync(string code, Func<Task> act) => Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(act)).Code);

    /// <summary>The refusal says how many texts wait at which line, and nothing any of them says.</summary>
    private async Task WaitsForAsync(Guid orderId, string lines)
    {
        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, refused.Code);
        Assert.EndsWith($"Texts to read: {lines}", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Quillfeather", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_order_waits_for_the_texts_that_stay_and_then_leaves_the_mark_where_the_person_was()
    {
        var r = await WithoutTextArrestAsync();
        // Written as a person writes it, so that the outbox and the read models have it too.
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Arrest of the heron man",
            "Marlowe Quillfeather, the heron man, hid in the shed. The door was open."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Scene", "The lock was cut."));
        await DescribeAsync(r.IncidentId, "The heron man was seen at 2 a.m.");
        await DeliverOutboxAsync();
        Assert.True((await TracesAsync(["heron man"])).Count >= 4, "The incident, the narrative, its read model and its events say it.");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await WaitsForAsync(orderId, "Line 1: 5.");

        var review = await TextsAsync(orderId);
        Assert.Equal((5, 0), (review.Texts.Count, review.HiddenUnread));
        Assert.All(review.Texts, t => Assert.Equal((1, (string?)null, true, false), (t.Line, t.Decision, t.CanRedact, t.CanDeleteRequest)));
        Assert.All(review.Texts, t => Assert.Equal([new CourtOrderTextRecordDto("Incidents", r.IncidentId)], t.Records));
        Assert.Equal(["Marlowe Quillfeather"], review.Texts.SelectMany(Marked));
        var before = await VersionsAsync(r.IncidentId);

        await ReadTextsAsync(orderId, "The heron man", "Marlowe Quillfeather, the heron man,", "the heron man");
        // Decided, and nothing is changed yet.
        Assert.Equal(before, await VersionsAsync(r.IncidentId));
        review = await TextsAsync(orderId);
        Assert.Equal([CourtOrderTexts.NoReference, CourtOrderTexts.NoReference, CourtOrderTexts.Redact, CourtOrderTexts.Redact, CourtOrderTexts.Redact],
            review.Texts.Select(t => t.Decision).Order(StringComparer.Ordinal));
        Assert.All(review.Texts, t => Assert.Equal(UserA, t.ReviewedByUserId));
        Assert.Contains(review.Texts, t => t.Text.StartsWith("Marlowe", StringComparison.Ordinal) && t.Marked.SequenceEqual([new CourtOrderTextSpan(0, 36)]));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(["heron man"]));
        await using var db = CreateDb();
        Assert.Equal("[redacted] was seen at 2 a.m.", await db.Incidents.Where(i => i.Id == r.IncidentId).Select(i => i.Description).SingleAsync());
        foreach (var texts in new[]
                 {
                     await db.Narratives.Select(n => new { n.Title, n.Content }).ToListAsync(),
                     await db.NarrativeReadModels.Select(n => new { n.Title, n.Content }).ToListAsync(),
                 })
            Assert.Equal(new[] { new { Title = "Arrest of [redacted]", Content = "[redacted] hid in the shed. The door was open." }, new { Title = "Scene", Content = "The lock was cut." } },
                texts.OrderBy(t => t.Title));
        // Nobody who has the report open can save it back as it was.
        var after = await VersionsAsync(r.IncidentId);
        Assert.NotEqual(before.Content, after.Content);
        Assert.NotEqual(before.Row, after.Row);

        // The decisions are gone with the order, which counts what was changed: the incident's text, and one of its narratives.
        Assert.Empty(await db.CourtOrderTextReviews.ToListAsync());
        Assert.Equal((1, 1), await CountAsync(orderId, "Narratives"));
        await RefusedAsync("court-order.status", () => TextsAsync(orderId));

        // The journal can take the same out again after a restore, and holds no word of it.
        await using var accounts = CreateAccountsDb();
        var entry = await accounts.CourtOrderJournalEntries.SingleAsync();
        Assert.DoesNotContain("heron", entry.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CourtOrderJournalEntry.FormatWithTexts, entry.Format);
        using var journal = JsonDocument.Parse(entry.Content);
        Assert.Equal(5, journal.RootElement.GetProperty("texts").GetArrayLength());
    }

    private async Task<(Guid Content, string Row)> VersionsAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var i = await db.Incidents.AsNoTracking().SingleAsync(x => x.Id == incidentId);
        return (i.ContentVersion, Convert.ToHexString(i.RowVersion));
    }

    private async Task<(int Found, int Cleared)> CountAsync(Guid orderId, string store)
    {
        await using var db = CreateDb();
        var count = await db.CourtOrderStoreCounts.SingleAsync(c => c.OrderId == orderId && c.Store == store);
        return (count.Found, count.Cleared);
    }

    /// <summary>Somebody read it and it says nothing of the person: the report is left exactly as it was.</summary>
    [Fact]
    public async Task A_text_that_was_confirmed_is_left_as_it_is_and_so_is_its_report()
    {
        var r = await ArrestAsync(); // the incident's own description
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.AggregateId == r.IncidentId && m.Type.Contains("IncidentCreated")));
        var text = await OnlyTextAsync(orderId);
        await ConfirmTextAsync(orderId, text);

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(text.Text, await after.Incidents.Where(i => i.Id == r.IncidentId).Select(i => i.Description).SingleAsync());
        // Its earlier events stay: they say what the report still says.
        Assert.Equal(1, await after.OutboxMessages.CountAsync(m => m.AggregateId == r.IncidentId && m.Type.Contains("IncidentCreated")));
        Assert.False(await after.CourtOrderStoreCounts.AnyAsync(c => c.OrderId == orderId && c.Store == "Narratives"));
    }

    [Fact]
    public async Task What_the_person_is_written_as_is_marked_and_anybody_elses_is_not()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new SaveNameAliasCommand(r.NameId, null, null, "Wexcombe", "Mo", null));
        const string text = "Quillfeather, also Mo Wexcombe, born 04/12/1990, met Benedek Bystander at bystander@example.org. QUILLFEATHER left "
            + "and wrote from marlowe.quillfeather@example.org. 12/01/26Marlowe2 ran.";
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", text));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var content = Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Content");
        Assert.Equal(["Quillfeather", "Mo Wexcombe", "04/12/1990", "QUILLFEATHER", "marlowe.quillfeather@example.org", "Marlowe"], Marked(content));
        Assert.Empty(Marked(Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Title")));

        // A mark on a number or another name says that it is this person's: a clerk who may not read name records is shown what the order itself
        // says of them, and no more.
        ActWith(Clerk.Where(p => p != Permissions.NameRead).ToHashSet());
        content = Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Content");
        Assert.Equal(["Quillfeather", "QUILLFEATHER", "marlowe.quillfeather@example.org", "Marlowe"], Marked(content).Except(["04/12/1990"]));
    }

    /// <summary>A run of 17 characters that passes a VIN's check digit is nobody's, unless the person's name is in it.</summary>
    [Fact]
    public async Task A_run_that_looks_like_a_vin_is_marked_only_with_the_persons_name_in_it()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new SaveNameAliasCommand(r.NameId, null, null, "Reyes", "Marlowe", null));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Tags Reyes-000000000005 and Marsh-000000000004 were read."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(["Reyes-000000000005"], Marked(Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Content")));
    }

    /// <summary>
    /// A run of digits that passes for a card's number is nobody's, unless the person's own number is in it: a wider look for cards takes no mark
    /// off a number of theirs that stands beside another.
    /// </summary>
    [Fact]
    public async Task A_run_that_looks_like_a_card_is_marked_only_with_the_persons_number_in_it()
    {
        var r = await WithoutTextArrestAsync();
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.DriversLicenseNumber, "44179902"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report",
            "Licence and call 44179902 \u2013 26000124, card 4111\u20131111\u20131111\u20131111."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Equal(["44179902 \u2013 26000124"], Marked(Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Content")));
    }

    /// <summary>What only a record the clerk cannot open says of the person is not given away by a mark on a report they can.</summary>
    [Fact]
    public async Task A_mark_says_nothing_of_a_record_the_clerk_may_not_open()
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "Quillfeather, whom some call Odo Larkspur, ran.");
        var other = await ArrestAsync("AR-26-CO2", "Larkspur", "Odo");
        await WithoutTextAsync(other.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.ArrestRecord, other.ArrestId));
        Assert.Equal(["Quillfeather", "Odo Larkspur"], Marked(await OnlyTextAsync(orderId)));

        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, other.ArrestId, RestrictionCategories.Sensitive, "Officer involved."));
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        Assert.Equal(["Quillfeather"], Marked((await TextsAsync(orderId)).Texts.Single(t => t.Records.Contains(new CourtOrderTextRecordDto("Incidents", r.IncidentId)))));
    }

    /// <summary>Two people read the same order: the second is told that the first has decided, and does not undo it unseen.</summary>
    [Fact]
    public async Task A_decision_replaces_only_the_one_that_was_seen()
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "Quillfeather ran.");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var both = await OnlyTextAsync(orderId);
        Assert.Null(both.DecisionVersion);
        async Task<byte[]> OrderVersionAsync()
        {
            await using var db = CreateDb();
            return await db.CourtOrders.Where(o => o.Id == orderId).Select(o => o.RowVersion).SingleAsync();
        }
        var version = await OrderVersionAsync();
        await RedactAsync(orderId, both, "Quillfeather");
        // Whoever is carrying the order out at that moment read another version of it, and is refused.
        Assert.NotEqual(version, await OrderVersionAsync());

        ActAs(UserB, AgencyA);
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => ConfirmTextAsync(orderId, both));
        var seen = await OnlyTextAsync(orderId);
        Assert.Equal((CourtOrderTexts.Redact, (Guid?)UserA), (seen.Decision, seen.ReviewedByUserId));
        await ConfirmTextAsync(orderId, seen);
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => RedactAsync(orderId, seen, "Quillfeather"));
        Assert.Equal((CourtOrderTexts.NoReference, (Guid?)UserB), ((await OnlyTextAsync(orderId)).Decision, (await OnlyTextAsync(orderId)).ReviewedByUserId));
    }

    /// <summary>A case says how its incident's description begins, so it is written again when that is redacted, though nothing joins it to the arrest.</summary>
    [Fact]
    public async Task What_is_taken_out_of_a_report_is_gone_from_its_case()
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "The heron man ran.");
        var caseId = await Send(new OpenCaseCommand(r.IncidentId));
        await DeliverOutboxAsync();
        await using (var db = CreateDb())
            Assert.Equal("The heron man ran.", await db.CaseReadModels.Where(c => c.Id == caseId).Select(c => c.IncidentSummary).SingleAsync());
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "The heron man");
        await CarryOutAsync(orderId);

        Assert.DoesNotContain("CaseReadModels.IncidentSummary", await TracesAsync(["heron man"]));
        await using var after = CreateDb();
        Assert.Equal("[redacted] ran.", await after.CaseReadModels.Where(c => c.Id == caseId).Select(c => c.IncidentSummary).SingleAsync());
    }

    /// <summary>The copy of the report that was given out before says it as it was, so its file goes, and so does what we sent another system of it. What dispatch sent does too: the order says that it found that and did not clear it.</summary>
    [Fact]
    public async Task What_still_says_the_text_as_it_was_goes_or_is_counted_as_not_cleared()
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "The heron man ran.");
        var copy = await DraftReleaseCopyAsync(r.IncidentId, key => !key.StartsWith("arrest", StringComparison.Ordinal));
        await IssueReleaseCopyAsync(copy);
        var (call, message) = await CallAsync(r.IncidentId, "The heron man is on the roof.");
        await PlantAsync("InterfaceMessages", ("Id", message));
        await PlantAsync("InterfaceMessageContents", ("MessageId", message));
        await PlantAsync("InterfaceMessageRecords", ("MessageId", message), ("RecordType", InterfaceMessageRecord.CallForServiceType), ("RecordId", call));
        await PlantAsync("InterfaceSentContents", ("MessageId", Guid.NewGuid()), ("RecordType", RestrictableRecordTypes.Incident), ("RecordId", r.IncidentId));
        await PlantAsync("InterfaceSentContents", ("MessageId", Guid.NewGuid()), ("RecordType", RestrictableRecordTypes.Incident), ("RecordId", Guid.NewGuid()));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "The heron man");
        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal(0, await db.ReleaseCopyFiles.CountAsync());
        Assert.NotEqual(r.IncidentId, (await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().SingleAsync()).RecordId);
        Assert.Equal((1, 1), await CountAsync(orderId, "InterfaceSentContents"));
        Assert.Equal(ReleaseCopies.Issued, await db.ReleaseCopies.Select(c => c.Status).SingleAsync());
        Assert.Equal((1, 1), await CountAsync(orderId, "ReleaseCopyFiles"));
        Assert.Equal((1, 0), await CountAsync(orderId, "InterfaceMessageContents"));
    }

    /// <summary>Where a protected person can be found is read under a permission of its own, here as anywhere.</summary>
    [Fact]
    public async Task A_text_kept_apart_asks_for_its_own_permission()
    {
        var r = await WithoutTextArrestAsync();
        var order = await PlantAsync("ProtectionOrders", ("RecordNumber", 9001L), ("ArrestId", r.ArrestId));
        await PlantAsync("ProtectionOrderPlaces", ("ProtectionOrderId", order), ("Description", "The shelter on Elm Street."));
        await PlantAsync("ProtectionOrderConditionLines", ("ProtectionOrderId", order), ("Details", "Stay away."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal(["ProtectionOrderConditionLines", "ProtectionOrderPlaces"], (await TextsAsync(orderId)).Texts.Select(t => t.Store));

        ActWith(Clerk.Where(p => p != Permissions.ProtectionOrderConfidential).ToHashSet());
        var review = await TextsAsync(orderId);
        Assert.Equal(("ProtectionOrderConditionLines", 1), (Assert.Single(review.Texts).Store, review.HiddenUnread));
    }

    [Fact]
    public async Task A_text_changed_since_it_was_read_is_asked_for_again()
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "Quillfeather ran.");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var read = await OnlyTextAsync(orderId);
        await RedactAsync(orderId, read, "Quillfeather");
        await DescribeAsync(r.IncidentId, "Yesterday Quillfeather ran.");

        await WaitsForAsync(orderId, "Line 1: 1.");
        var now = await OnlyTextAsync(orderId);
        Assert.Equal((read.ItemId, (string?)null), (now.ItemId, now.Decision));
        Assert.Empty(now.Marked);
        // What was read first is no answer to what it says now.
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => ConfirmTextAsync(orderId, read));
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => RedactAsync(orderId, read, "Quillfeather"));

        await RedactAsync(orderId, now, "Quillfeather");
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Equal("Yesterday [redacted] ran.", await db.Incidents.Select(i => i.Description).SingleAsync());
    }

    /// <summary>What is typed after the last look and before the commit was read by nobody: nothing at all is done.</summary>
    [Theory]
    [InlineData("a new text")]
    [InlineData("the text that was read")]
    public async Task A_text_that_changes_while_the_order_is_carried_out_undoes_it(string what)
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "Quillfeather ran.");
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Scene", "The lock was cut."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");
        Executor.BeforeCommit = async db =>
        {
            if (what == "a new text")
                await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.VoidReason, "Quillfeather again."));
            else
                await db.Narratives.Where(n => n.Title == "Scene").ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, "Quillfeather cut the lock."));
        };

        Assert.Equal("court-order.busy", (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Code);
        await using var after = CreateDb();
        Assert.True(await after.Arrests.AnyAsync(a => a.Id == r.ArrestId));

        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);
    }

    /// <summary>A decision is about the scope that was confirmed: with another, other records may go, and other things may name them.</summary>
    [Fact]
    public async Task A_scope_that_changed_asks_for_every_text_again()
    {
        var r = await ArrestAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await RefusedAsync("court-order.status", () => TextsAsync(orderId)); // nobody has confirmed which records go
        await ConfirmAsync(orderId);
        var shown = await TextsAsync(orderId);
        await ConfirmTextAsync(orderId, Assert.Single(shown.Texts));

        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        await RefusedAsync("court-order.status", () => TextsAsync(orderId));
        var citation = await CitationAsync(r.NameId, "CT-26-CO1");
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.CitationRecord, citation, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await ConfirmAsync(orderId);

        Assert.Null((await OnlyTextAsync(orderId)).Decision);
        await WaitsForAsync(orderId, "Line 1: 1.");
        await RefusedAsync("court-order.scope.stale", () =>
            Send(new ConfirmCourtOrderTextCommand(orderId, shown.ScopeVersion, shown.Texts[0].ItemId, shown.Texts[0].Digest, null)));
        await ConfirmTextAsync(orderId, await OnlyTextAsync(orderId));
        await CarryOutAsync(orderId);
    }

    /// <summary>Marking what an earlier order took out changes nothing. The clerk is told so at once, where the order would else wait for the text again.</summary>
    [Fact]
    public async Task A_mark_that_was_already_there_is_not_marked_again()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", $"The door was open. {CourtOrderTexts.Mark} ran."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var content = Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Content");

        await RefusedAsync(CourtOrderTexts.InvalidCode, () => RedactAsync(orderId, content, CourtOrderTexts.Mark));
        // With a word beside it the text does change.
        await RedactAsync(orderId, content, $"{CourtOrderTexts.Mark} ran");
        Assert.Equal(CourtOrderTexts.Redact, Assert.Single((await TextsAsync(orderId)).Texts, t => t.Field == "Content").Decision);
    }

    [Fact]
    public async Task A_decision_names_a_text_of_this_order_and_nothing_else()
    {
        var r = await ArrestAsync();
        var other = await ArrestAsync("AR-26-OTHER", "Fennimore", "Fenn");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var text = await OnlyTextAsync(orderId);

        // Another incident's description, as this order would name it if it waited for it.
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => ConfirmTextAsync(
            orderId, text with { ItemId = CourtOrderTextReview.IdOf(orderId, "Incidents", other.IncidentId, "Description") }));
        await RefusedAsync(CourtOrderTexts.InvalidCode, async () => await Send(new RedactCourtOrderTextCommand(
            orderId, (await TextsAsync(orderId)).ScopeVersion, text.ItemId, text.Digest, null, [new CourtOrderTextSpan(0, 5000)])));
        await RefusedAsync(CourtOrderTexts.InvalidCode, async () => await Send(new DeleteCourtOrderTextRequestCommand(
            orderId, (await TextsAsync(orderId)).ScopeVersion, text.ItemId, text.Digest, null)));
        await using var db = CreateDb();
        Assert.Empty(await db.CourtOrderTextReviews.ToListAsync());

        // Another agency's clerk finds no such order.
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => TextsAsync(orderId));
    }

    /// <summary>The audit row of a review names the order alone (D21, and the owner's ruling on Q9), and holds no text and no place in one.</summary>
    [Fact]
    public async Task The_trail_says_that_the_order_was_worked_on_and_not_what_was_read()
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "Quillfeather ran.");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();
        var text = await OnlyTextAsync(orderId);
        await RedactAsync(orderId, text, "Quillfeather");
        var decided = await OnlyTextAsync(orderId);
        await ConfirmTextAsync(orderId, decided);

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
        Assert.Contains(rows, x => x.RequestName == nameof(GetCourtOrderTextReviewQuery));
        Assert.Contains(rows, x => x.RequestName == nameof(RedactCourtOrderTextCommand));
        Assert.Contains(rows, x => x.RequestName == nameof(ConfirmCourtOrderTextCommand));
        Assert.All(rows, x => Assert.Equal([orderId], Named(x)));
        var said = JsonSerializer.Serialize(rows);
        Assert.All((string[])[r.IncidentId.ToString(), r.ArrestId.ToString(), text.ItemId.ToString(), text.Digest, decided.DecisionVersion.ToString()!, "Quillfeather"],
            s => Assert.DoesNotContain(s, said, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 1.3 D22 and 1.27: that a restricted report was opened, and that a victim was seen by their true name, is always in the trail, on a row of
    /// the report's own. D25: nothing there says that an order reached it.
    /// </summary>
    [Fact]
    public async Task What_the_review_opens_of_a_restricted_or_protected_report_is_on_the_reports_own_trail()
    {
        var restricted = await WithoutTextArrestAsync();
        await DescribeAsync(restricted.IncidentId, "Quillfeather ran.");
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, restricted.IncidentId, RestrictionCategories.Sensitive, "Officer involved."));
        var protecting = await ArrestAsync("AR-26-CO2", "Fennimore", "Odo");
        await WithoutTextAsync(protecting.IncidentId);
        await DescribeAsync(protecting.IncidentId, "Alma Pseudovictim saw Fennimore.");
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, protecting.IncidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var plain = await ArrestAsync("AR-26-CO3", "Larkspur", "Ida");
        await WithoutTextAsync(plain.IncidentId);
        await DescribeAsync(plain.IncidentId, "Larkspur ran.");
        var orderId = await ConfirmedAsync(
            (CourtOrders.ArrestRecord, restricted.ArrestId), (CourtOrders.ArrestRecord, protecting.ArrestId), (CourtOrders.ArrestRecord, plain.ArrestId));
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();
        // Only the reports' own rows fail: the order's would refuse the review by itself. An open that was logged a moment ago is not logged again.
        _writer.Fails = e => e.EventType == nameof(GetIncidentByIdQuery);
        await Assert.ThrowsAsync<AuditUnavailableException>(() => TextsAsync(orderId));
        ActAs(UserB, AgencyA);
        _writer.Fails = e => e.EventType == IRestrictedRecordAccessLog.Opened;
        await Assert.ThrowsAsync<AuditUnavailableException>(() => TextsAsync(orderId));
        _writer.Fails = _ => false;
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();

        // The three descriptions, and the reason for the restriction.
        Assert.Equal(["Incidents", "Incidents", "Incidents", "RecordRestrictionLedger"],
            (await TextsAsync(orderId)).Texts.Select(t => t.Store).Order(StringComparer.Ordinal));

        await using var after = CreateDb();
        var rows = await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync();
        var opened = Assert.Single(rows, x => x.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Equal((restricted.IncidentId, nameof(GetIncidentByIdQuery), (Guid?)UserB),
            (Assert.Single(Named(opened))!.Value, opened.RequestName!, opened.UserId));
        var seen = Assert.Single(rows, x => x.EventType == nameof(GetIncidentByIdQuery));
        Assert.Equal(2, seen.Subjects.Count);
        Assert.Contains((Guid?)protecting.IncidentId, Named(seen));
        var order = Assert.Single(rows, x => x.RequestName == nameof(GetCourtOrderTextReviewQuery));
        Assert.Equal([orderId], Named(order));
        Assert.Equal(3, rows.Count);
        Assert.All([opened, seen], x =>
        {
            Assert.NotEqual(order.CorrelationId, x.CorrelationId);
            var said = JsonSerializer.Serialize(x);
            Assert.DoesNotContain("ourt order", said, StringComparison.Ordinal);
            Assert.DoesNotContain(orderId.ToString(), said, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>What a clerk could not open where it stands is not shown to them here: it waits for one who can, and is only counted.</summary>
    [Theory]
    [InlineData("the incident is restricted")]
    [InlineData("the arrest is restricted")]
    [InlineData("a victim has a pseudonym")]
    public async Task A_text_the_clerk_may_not_open_is_only_counted(string because)
    {
        var r = await WithoutTextArrestAsync();
        await DescribeAsync(r.IncidentId, "Quillfeather ran.");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var text = await OnlyTextAsync(orderId);
        var without = Permissions.RestrictedSensitive;
        switch (because)
        {
            case "the incident is restricted":
                await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, r.IncidentId, RestrictionCategories.Sensitive, "Officer involved."));
                break;
            case "the arrest is restricted":
                await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Officer involved."));
                break;
            default:
                var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
                var involvement = await Send(new LinkNameInvolvementCommand(
                    InvolvementOwnerTypes.Incident, r.IncidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
                await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
                without = Permissions.RecordsPseudonym;
                break;
        }

        ActAs(UserB, AgencyA);
        ActWith(Clerk.Where(p => p != without).ToHashSet());
        var review = await TextsAsync(orderId);
        Assert.Empty(review.Texts);
        Assert.True(review.HiddenUnread >= 1);
        // Which line it waits at is told where they can open the line's record, and otherwise no more than the review says.
        await WaitsForAsync(orderId, because == "the arrest is restricted" ? $"At records you cannot open: {review.HiddenUnread}." : $"Line 1: {review.HiddenUnread}.");
        // It answers as one that is not there.
        var refused = await Assert.ThrowsAsync<DomainException>(() => ConfirmTextAsync(orderId, text));
        Assert.Equal("That text is not one this order waits for.", refused.Message);

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await ReadTextsAsync(orderId, "Quillfeather");
        // Somebody who could not read them can still carry out what was read.
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Where(p => p != without).ToHashSet());
        Assert.Equal(0, (await TextsAsync(orderId)).HiddenUnread);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Equal("[redacted] ran.", await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == r.IncidentId).Select(i => i.Description).SingleAsync());
    }

    /// <summary>
    /// An arrest that proved an adult's keeps the names of the relatives of the child it was thought to be about, and anybody who reads arrests can open
    /// it: its page keeps those names from whoever may not see juveniles' records (juvenile custody, D4), and so does this.
    /// </summary>
    [Fact]
    public async Task A_childs_relatives_on_an_arrest_that_stays_are_shown_only_to_who_may_see_juveniles_records()
    {
        var r = await WithoutTextArrestAsync();
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("Answer", ArrestCustodyAnswers.ReleasedToAdult), ("MagistrateName", "Hon. R. Ortiz"),
            ("ParentName", "Quillon Parentname"), ("ParentNote", "Quillon called back."), ("ReleasedToName", "Quillon Adultname"));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        async Task<(IReadOnlyList<string> Shown, int Hidden)> CustodyAsync() => await TextsAsync(orderId) is var review
            ? ([.. review.Texts.Where(t => t.Store == "ArrestCustodies").Select(t => t.Field).Order()], review.HiddenUnread) : default;

        ActWith(Clerk);
        Assert.Equal(["MagistrateName", "ParentName", "ParentNote", "ReleasedToName"], (await CustodyAsync()).Shown);
        ActWith(Clerk.Where(p => p != Permissions.RestrictedJuvenile).ToHashSet());
        var (shown, hidden) = await CustodyAsync();
        Assert.Equal("MagistrateName", Assert.Single(shown));
        Assert.Equal(3, hidden);
    }

    private const string Coat = "In the lining of Quillfeather's coat.";

    /// <summary>
    /// What happened to a piece of evidence is written once, and what it says of the person in typed words is taken out all the same (PR 4d, second
    /// part). Who holds the item now is the exception: the item and its chain have to say the same, so it is confirmed and not changed. The agency's own
    /// people are named in a chain as who handled the evidence, and stay in it by name (the owner, 9 December 2026): the review does not list them, and
    /// nothing is written over them, also where one of them has the name of the person the order is about.
    /// </summary>
    [Fact]
    public async Task A_custody_entry_is_redacted_and_who_holds_the_item_now_is_only_confirmed()
    {
        var r = await WithoutTextArrestAsync();
        var property = await PlantAsync("PropertyItems", ("RecordNumber", 9001L), ("Status", RecordStatus.Open));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-26-1"), ("Notes", Coat), ("IntakeCopy_Description", "Quillfeather's coat"),
            ("HolderPartyPersonName", "Marlowe Quillfeather"), ("SubmittedByName", "Ofc. Quillfeather"));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Reason", Coat), ("RecordedByName", "Ofc. Quillfeather"),
            ("FromUserName", "Ofc. Quillfeather"), ("ToUserName", "Tech Quillfeather"), ("WitnessName", "Sgt. Quillfeather"));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        // Whoever has no evidence permission is not shown either.
        ActWith(Clerk.Where(p => p != Permissions.EvidenceRead).ToHashSet());
        var hidden = await TextsAsync(orderId);
        Assert.Equal((0, 4), (hidden.Texts.Count, hidden.HiddenUnread));
        ActWith(Clerk);

        var texts = (await TextsAsync(orderId)).Texts;
        // Who holds it moves only with an event, and the chain says it too. The rest can be marked.
        Assert.Equal(
            [("EvidenceCustodyEvents", "Reason", true), ("EvidenceItems", "HolderPartyPersonName", false), ("EvidenceItems", "IntakeCopy_Description", true),
                ("EvidenceItems", "Notes", true)],
            texts.Select(t => (t.Store, t.Field, t.CanRedact)));
        foreach (var text in texts.Where(t => !t.CanRedact))
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => RedactAsync(orderId, text, "Quillfeather"));
            Assert.Contains("chain of custody", refused.Message, StringComparison.Ordinal);
            await ConfirmTextAsync(orderId, text);
        }
        foreach (var text in texts.Where(t => t.CanRedact))
            await RedactAsync(orderId, text, "Quillfeather");
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await using var db = CreateDb();
        Assert.Equal("In the lining of [redacted]'s coat.", await db.EvidenceItems.Select(i => i.Notes).SingleAsync());
        Assert.Equal("In the lining of [redacted]'s coat.", await db.EvidenceCustodyEvents.Select(e => e.Reason).SingleAsync());
        Assert.Equal(("[redacted]'s coat", "Marlowe Quillfeather", "Ofc. Quillfeather"),
            await db.EvidenceItems.Select(i => ValueTuple.Create(i.IntakeCopy.Description, i.HolderPartyPersonName, i.SubmittedByName)).SingleAsync());
        Assert.Equal(("Ofc. Quillfeather", "Ofc. Quillfeather", "Tech Quillfeather", "Sgt. Quillfeather"),
            await db.EvidenceCustodyEvents.Select(e => ValueTuple.Create(e.RecordedByName, e.FromUserName, e.ToUserName, e.WitnessName)).SingleAsync());
    }

    /// <summary>One text is typed for every item of a request to dispose of evidence, so with a sealed report's item on it the text may be about that one.</summary>
    [Fact]
    public async Task What_was_typed_on_a_disposal_with_a_sealed_reports_item_is_read_by_a_custodian_of_records_alone()
    {
        var r = await WithoutTextArrestAsync();
        var other = (await ArrestAsync("AR-26-CO2")).IncidentId;
        async Task<Guid> ItemAsync(Guid incident, string tag) => await PlantAsync("EvidenceItems", ("PropertyItemId", Guid.NewGuid()),
            ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", incident), ("Status", EvidenceStatus.InStorage), ("TagNumber", tag));
        var (item, beside) = (await ItemAsync(r.IncidentId, "E-26-1"), await ItemAsync(other, "E-26-2"));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", 9002L));
        foreach (var on in new[] { item, beside })
            await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", on));
        var signOff = await PlantAsync("EvidenceSignOffs", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("DocumentReference", "Letter about both coats"));
        var decision = await PlantAsync("EvidenceDispositionDecisions", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("Note", "Both coats may go."));
        var burned = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("DispositionRequestId", request), ("Reason", "Both coats were burned."));
        var moved = await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Reason", "Moved to the vault."), ("Sequence", 2));
        var terms = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Reason", "Both coats are moth-eaten."), ("Version", 1));
        // Of a request with this item alone.
        var alone = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", 9003L));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", alone), ("EvidenceItemId", item), ("State", EvidenceDispositionItemState.Removed));
        var ownTerms = await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", alone), ("Reason", "It is moth-eaten."), ("Version", 1));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        // Nothing is sealed: whoever carries orders out reads them all, the words of both requests among them (PR 4d, second part).
        ActWith(Clerk.Where(p => p != Permissions.RestrictedSealed).ToHashSet());
        Assert.Equal((6, 0), ((await TextsAsync(orderId)).Texts.Count, (await TextsAsync(orderId)).HiddenUnread));

        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(other, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        var review = await TextsAsync(orderId);
        // What was typed on the request with the sealed report's item is kept back, its terms too. So are the terms of the request with this item
        // alone: a request's own words belong to no report here, and where the agency holds a sealed record such a text is a custodian's to read (D18).
        Assert.Equal(("Moved to the vault.", 5), (Assert.Single(review.Texts).Text, review.HiddenUnread));
        // What was typed on the request itself, once an order's reach leads to one.
        await using (var db = CreateDb())
        {
            (string Store, Guid Row)[] all =
            [
                ("EvidenceDispositionRequests", request), ("EvidenceDispositionTerms", terms), ("EvidenceSignOffs", signOff), ("EvidenceDispositionDecisions", decision),
                ("EvidenceCustodyEvents", burned), ("EvidenceCustodyEvents", moved), ("EvidenceDispositionRequests", alone), ("EvidenceDispositionTerms", ownTerms),
            ];
            var withheld = await CourtOrderTextReading.WithheldOnRequestsAsync(db, Provider.GetRequiredService<ICurrentUserContext>(),
                all.Select(t => new CourtOrderText(Guid.Empty, t.Store, t.Row, "Reason", "", "", null, false, false, [], [], false)).ToList(), CancellationToken.None);
            Assert.Equal(all[..5].ToHashSet(), withheld);
        }

        ActWith(Clerk);
        Assert.Equal((6, 0), ((await TextsAsync(orderId)).Texts.Count, (await TextsAsync(orderId)).HiddenUnread));
    }

    /// <summary>
    /// A request that gives an item back names whom it goes to, and what is typed on it may too. Its own page keeps all of it from somebody whom the screens keep the
    /// name of that victim from (1.27), and so does the review: they learn that there is more to read, which somebody else has to.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the request goes back to somebody else by now, and its first terms were for her
    public async Task What_was_typed_on_a_return_to_a_victim_with_a_pseudonym_is_not_read_by_whom_her_name_is_kept_from(bool earlierAlone)
    {
        var r = await WithoutTextArrestAsync();
        var hers = await CreateIncidentAsync();
        await WithoutTextAsync(hers);
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, hers, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", Guid.NewGuid()), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId),
            ("Status", EvidenceStatus.Disposed), ("TagNumber", "E-26-1"));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", 9002L), ("Kind", EvidenceDispositionKind.ReturnToOwner), ("Status", EvidenceDispositionStatus.Denied),
            ("RecipientNameId", earlierAlone ? await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1)) : victim), ("TermsVersion", 1));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("State", EvidenceDispositionItemState.Removed));
        await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", request), ("Version", 1), ("RecipientNameId", victim),
            ("RecipientName", "Pseudovictim, Alma"), ("Reason", "It is Alma's."));
        await PlantAsync("EvidenceDispositionDecisions", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item), ("Note", "Alma can wait."));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("Reason", "Moved to the vault."), ("Sequence", 1));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        ActWith(Clerk.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());
        var review = await TextsAsync(orderId);
        Assert.Equal(("Moved to the vault.", 3), (Assert.Single(review.Texts).Text, review.HiddenUnread));

        ActWith(Clerk);
        review = await TextsAsync(orderId);
        Assert.Equal(
            ["Alma can wait.", "It is Alma's.", "Moved to the vault.", "Pseudovictim, Alma"],
            review.Texts.Select(t => t.Text).Order(StringComparer.Ordinal));
        Assert.Equal(0, review.HiddenUnread);
    }

    /// <summary>Dispatch's own words are kept under a key of their own: they are opened to be read, and what is left is kept as it was.</summary>
    [Fact]
    public async Task A_calls_remarks_are_opened_redacted_and_kept_under_the_key_again()
    {
        var r = await WithoutTextArrestAsync();
        var context = CallRemarks.ProtectionContext((await CallAsync(r.IncidentId, "Quillfeather is on the roof.")).Call);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));

        ActWith(Clerk.Where(p => p != Permissions.CallRemarks).ToHashSet());
        Assert.Equal((0, 1), ((await TextsAsync(orderId)).Texts.Count, (await TextsAsync(orderId)).HiddenUnread));
        ActWith(Clerk);
        var text = await OnlyTextAsync(orderId);
        Assert.Equal(("CallRemarks", ""), (text.Store, string.Join(",", Marked(text).Except(["Quillfeather"]))));
        // Its own marks around it must stay: without them nothing could open it again.
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => RedactAsync(orderId, text, "\"Quillfeather"));
        await RedactAsync(orderId, text, "Quillfeather");
        // A plain digest of what a caller said can be guessed at by whoever has the database and not the key.
        var plain = CourtOrderTexts.Digest(text.Text);
        Assert.NotEqual(plain, text.Digest, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(await TracesAsync([plain, plain.ToLowerInvariant()]));
        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        var stored = await db.CallRemarks.Select(c => c.Protected).SingleAsync();
        Assert.DoesNotContain("roof", System.Text.Encoding.UTF8.GetString(stored), StringComparison.Ordinal);
        var kept = CallRemarksContent.FromJson(await _keys.Protector.RevealAsync(stored, context, CancellationToken.None));
        Assert.Equal(new CallRemarksContent("Benedek Bystander", null, null, "[redacted] is on the roof."), kept);
        await using var accounts = CreateAccountsDb();
        var left = CourtOrderTexts.Digest(System.Text.Encoding.UTF8.GetString(kept.ToJson()));
        Assert.All(await accounts.CourtOrderJournalEntries.ToListAsync(), e => Assert.DoesNotContain(left, e.Content, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A call of the incident, with what its caller said, and the id of a message it could have come in.</summary>
    private async Task<(Guid Call, Guid Message)> CallAsync(Guid incidentId, string remarks)
    {
        var call = await PlantAsync("CallsForService", ("CallNumber", "K-1"));
        await PlantAsync("CallIncidentLinks", ("CallId", call), ("IncidentId", incidentId));
        await PlantAsync("CallRemarks", ("CallId", call), ("Protected", await _keys.Protector.ProtectAsync(
            new CallRemarksContent("Benedek Bystander", null, null, remarks).ToJson(), CallRemarks.ProtectionContext(call), CancellationToken.None)));
        return (call, Guid.NewGuid());
    }

    private async Task<Guid> RequestAsync(string requester, params Guid[] incidents) =>
        (await Send(new LogReleaseRequestCommand(requester, null, null, ReleaseRequests.Media, ReleaseRequests.Email, "My own report, please.",
            DateTime.UtcNow.AddMinutes(-5), IncidentIds: incidents))).Id;

    private async Task DeleteRequestAsync(Guid orderId, CourtOrderTextDto text) =>
        await Send(new DeleteCourtOrderTextRequestCommand(orderId, (await TextsAsync(orderId)).ScopeVersion, text.ItemId, text.Digest, text.DecisionVersion));

    [Theory]
    [InlineData("Marlowe Quillfeather")]
    [InlineData("QUILLFEATHER, MARLOWE J.")]
    public async Task A_request_the_person_made_about_a_removed_record_goes_whole(string requester)
    {
        var r = await WithoutTextArrestAsync();
        var request = await RequestAsync(requester, r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        var text = await OnlyTextAsync(orderId);
        Assert.Equal(("ReleaseRequests", "Description", true), (text.Store, text.Field, text.CanDeleteRequest));

        await DeleteRequestAsync(orderId, text);
        // Somebody can still say otherwise.
        var decided = await OnlyTextAsync(orderId);
        Assert.Equal((text.ItemId, (string?)CourtOrderTexts.DeleteRequest, true), (decided.ItemId, decided.Decision, decided.CanDeleteRequest));
        await ConfirmTextAsync(orderId, decided);
        Assert.Equal(CourtOrderTexts.NoReference, (await OnlyTextAsync(orderId)).Decision);
        await DeleteRequestAsync(orderId, await OnlyTextAsync(orderId));
        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync([request], MayNameIt));
        Assert.Equal((1, 1), await CountAsync(orderId, "ReleaseRequests"));
    }

    [Theory]
    [InlineData("Aaron Quillfeather")] // a relative
    [InlineData("Quillfeather")]
    [InlineData("Marlowe Fennimore")]
    [InlineData("Ann Attorney for Marlowe Quillfeather")]
    [InlineData("The Daily Example")]
    public async Task A_request_somebody_else_made_is_read_and_not_deleted(string requester)
    {
        var r = await WithoutTextArrestAsync();
        await RequestAsync(requester, r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        var text = await OnlyTextAsync(orderId);

        await RefusedAsync(CourtOrderTexts.InvalidCode, () => DeleteRequestAsync(orderId, text));
        await ConfirmTextAsync(orderId, text);
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.Equal(1, await db.ReleaseRequests.CountAsync());
        Assert.False(await db.ReleaseRequests.SelectMany(x => x.RecordLinks).AnyAsync());
    }

    /// <summary>A clerk corrects who made the request after somebody decided that the person did.</summary>
    [Fact]
    public async Task A_request_that_turns_out_to_be_somebody_elses_is_not_deleted()
    {
        var r = await WithoutTextArrestAsync();
        await RequestAsync("Marlowe Quillfeather", r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        await DeleteRequestAsync(orderId, await OnlyTextAsync(orderId));
        await using (var db = CreateDb())
            await db.ReleaseRequests.ExecuteUpdateAsync(s => s.SetProperty(x => x.RequesterName, "Aaron Quillfeather"));

        await WaitsForAsync(orderId, "Line 1: 1.");
        var text = await OnlyTextAsync(orderId);
        Assert.Null(text.Decision);
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => DeleteRequestAsync(orderId, text));
        await ConfirmTextAsync(orderId, text);
        await CarryOutAsync(orderId);
        await using var after = CreateDb();
        Assert.Equal("Aaron Quillfeather", await after.ReleaseRequests.Select(x => x.RequesterName).SingleAsync());
    }

    [Fact]
    public async Task A_request_that_is_also_about_a_report_that_stays_is_not_deleted()
    {
        var r = await WithoutTextArrestAsync();
        var other = await CreateIncidentAsync();
        var both = await RequestAsync("Marlowe Quillfeather", r.IncidentId, other);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        var text = await OnlyTextAsync(orderId);
        Assert.False(text.CanDeleteRequest);
        await RefusedAsync(CourtOrderTexts.InvalidCode, () => DeleteRequestAsync(orderId, text));

        // One that came to be about another report after somebody decided it should go.
        await using (var db = CreateDb())
            await db.ReleaseRequests.Where(x => x.Id == both).SelectMany(x => x.RecordLinks).Where(l => l.RecordId == other).ExecuteDeleteAsync();
        await DeleteRequestAsync(orderId, await OnlyTextAsync(orderId));
        await PlantAsync("ReleaseRequestRecordLinks", ("RequestId", both), ("RecordId", other), ("RecordType", InvolvementOwnerTypes.Incident));
        await WaitsForAsync(orderId, "Line 1: 1.");
        text = await OnlyTextAsync(orderId);
        Assert.Equal((false, (string?)null), (text.CanDeleteRequest, text.Decision));
        await ConfirmTextAsync(orderId, text);
        await CarryOutAsync(orderId);
        await using var after = CreateDb();
        Assert.Equal([other], await after.ReleaseRequests.SelectMany(x => x.RecordLinks).Select(l => l.RecordId).ToListAsync());
    }

    /// <summary>What was decided on one order about a report that another takes away: it named the report.</summary>
    [Fact]
    public async Task A_decision_about_a_report_that_goes_with_another_order_goes_with_it()
    {
        var r = await ArrestAsync();
        var waits = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ConfirmTextAsync(waits, await OnlyTextAsync(waits));
        var takes = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(takes);

        Assert.Empty(await TracesAsync([r.IncidentId], [.. MayNameIt, "CourtOrderSetAsides"]));
        await using var db = CreateDb();
        Assert.Empty(await db.CourtOrderTextReviews.ToListAsync());
    }

    /// <summary>One narrative on two reports is one text: what is taken out of it for the report that stays is gone from both.</summary>
    [Fact]
    public async Task A_narrative_the_removed_arrest_shares_with_a_report_that_stays_is_read()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, r.ArrestId, "Shared", "Quillfeather ran."));
        var other = await CreateIncidentAsync();
        await WithoutTextAsync(other);
        Guid narrative;
        await using (var db = CreateDb())
            narrative = await db.Narratives.Select(n => n.Id).SingleAsync();
        await PlantAsync("NarrativeLinks", ("NarrativeId", narrative), ("OwnerType", NarrativeOwnerTypes.Incident), ("OwnerId", other));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var texts = (await TextsAsync(orderId)).Texts;
        Assert.Equal(["Content", "Title"], texts.Select(t => t.Field));
        Assert.All(texts, t => Assert.Equal([new CourtOrderTextRecordDto("Incidents", other)], t.Records));
        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(("Shared", "[redacted] ran."), await after.Narratives.Select(n => ValueTuple.Create(n.Title, n.Content)).SingleAsync());
        Assert.Equal("[redacted] ran.", await after.NarrativeReadModels.Select(n => n.Content).SingleAsync());
    }

    /// <summary>
    /// A filing sends the narratives of the report's arrests (roadmap 1.8; the owner's ruling of 26 December 2026), so one that is redacted because
    /// the arrest the order removes shares it takes the packet that another case was sent with it. The filing stays, with what it says it sent.
    /// </summary>
    [Fact]
    public async Task A_packet_another_case_was_sent_goes_once_a_narrative_in_it_is_redacted()
    {
        var r = await WithoutTextArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, r.ArrestId, "Shared", "Quillfeather ran."));
        var other = await CreateIncidentAsync();
        await WithoutTextAsync(other);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, other, "Report", "Taken from the till."));
        var partner = await CreateNameAsync("Partner", "Pat", new DateTime(1988, 8, 8));
        Guid shared, theirs;
        await using (var db = CreateDb())
        {
            var number = await db.Incidents.Where(i => i.Id == other).Select(i => i.RecordNumber).SingleAsync();
            var arrest = await Send(new CreateArrestCommand(partner, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [number], "AR-26-CO9"));
            theirs = await db.Arrests.Where(a => a.RecordNumber == arrest).Select(a => a.Id).SingleAsync();
            shared = await db.Narratives.Where(n => n.Title == "Shared").Select(n => n.Id).SingleAsync();
        }
        await PlantAsync("NarrativeLinks", ("NarrativeId", shared), ("OwnerType", NarrativeOwnerTypes.Arrest), ("OwnerId", theirs));
        var filingId = await FileAsync(await OpenCaseAsync(other), partner, theirs);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(0, await after.CaseFilingPackets.CountAsync());
        Assert.Contains(shared, (await after.CaseFilings.Include(f => f.DisclosedItems).SingleAsync(f => f.Id == filingId)).DisclosedItems.Select(i => i.ItemId));
    }

    /// <summary>1.27: a narrative is shown under the pseudonyms of every report it is on, and the one the order removes is among them until it is gone.</summary>
    [Fact]
    public async Task A_shared_narrative_is_kept_from_whoever_may_not_know_the_removed_reports_victim()
    {
        var r = await WithoutTextArrestAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1990, 4, 2));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, r.IncidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Shared", "Alma Pseudovictim told us that Quillfeather ran."));
        Guid narrative;
        await using (var db = CreateDb())
            narrative = await db.Narratives.Select(n => n.Id).SingleAsync();
        var other = await CreateIncidentAsync();
        await WithoutTextAsync(other);
        await PlantAsync("NarrativeLinks", ("NarrativeId", narrative), ("OwnerType", NarrativeOwnerTypes.Incident), ("OwnerId", other));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        await using (var db = CreateDb())
            await db.AuditLogReadModels.ExecuteDeleteAsync();

        ActWith(Clerk.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());
        var hidden = await TextsAsync(orderId);
        Assert.Equal((0, 2), (hidden.Texts.Count, hidden.HiddenUnread));

        ActWith(Clerk);
        var texts = (await TextsAsync(orderId)).Texts;
        Assert.Equal(["Content", "Title"], texts.Select(t => t.Field));
        // It is said to be on the report that stays; who saw the victim's name is on the trail of the report that has the victim.
        Assert.All(texts, t => Assert.Equal([new CourtOrderTextRecordDto("Incidents", other)], t.Records));
        await using var after = CreateDb();
        var seen = Assert.Single(await after.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking()
            .Where(a => a.EventType == nameof(GetIncidentByIdQuery)).ToListAsync());
        Assert.Contains((Guid?)r.IncidentId, Named(seen));
    }

    /// <summary>Each kind of form says in its own way which version it read: none can put back what was taken out while it was open.</summary>
    [Fact]
    public async Task A_form_that_was_open_cannot_save_the_text_back()
    {
        var r = await WithoutTextArrestAsync();
        var file = await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        var property = await PlantAsync("PropertyItems", ("RecordNumber", 9001L), ("Status", RecordStatus.Open));
        var item = await PlantAsync("EvidenceItems", ("PropertyItemId", property), ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-26-1"), ("Notes", Coat));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", Coat));
        await using (var db = CreateDb())
            await db.Attachments.ExecuteUpdateAsync(s => s.SetProperty(a => a.Title, Coat));
        await using var before = CreateDb();
        var open = await before.Attachments.AsNoTracking().SingleAsync();
        var notes = await before.EvidenceItems.AsNoTracking().SingleAsync();
        var narrative = await before.Narratives.AsNoTracking().SingleAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new UpdateAttachmentDetailsCommand(file, open.TypeCode, open.Title, open.Description, null, open.Version)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateEvidenceNotesCommand(item, notes.Notes, notes.Version)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new UpdateNarrativeContentCommand(narrative.Id, narrative.Title, narrative.Content, narrative.ContentVersion)));

        const string left = "In the lining of [redacted]'s coat.";
        await using var after = CreateDb();
        Assert.Equal((left, left, left), (await after.Attachments.Select(a => a.Title).SingleAsync(), await after.EvidenceItems.Select(i => i.Notes).SingleAsync(),
            await after.Narratives.Select(n => n.Content).SingleAsync()));
    }

    /// <summary>The ids of a report's digital evidence differ, and two that name the person and nothing else would no longer.</summary>
    [Fact]
    public async Task Two_texts_that_have_to_differ_are_not_made_the_same()
    {
        var r = await WithoutTextArrestAsync();
        foreach (var id in new[] { "Quillfeather", "QUILLFEATHER" })
            await PlantAsync("DigitalEvidenceReferences", ("IncidentId", r.IncidentId), ("SystemCode", "Camera"), ("ExternalId", id));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather", "QUILLFEATHER");

        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Equal(CourtOrderTexts.InvalidCode, refused.Code);
        Assert.DoesNotContain("Quillfeather", refused.Message, StringComparison.OrdinalIgnoreCase);
        await using (var db = CreateDb())
            Assert.Equal(["QUILLFEATHER", "Quillfeather"], (await db.DigitalEvidenceReferences.Select(d => d.ExternalId).ToListAsync()).Order(StringComparer.Ordinal));
        await ConfirmTextAsync(orderId, (await TextsAsync(orderId)).Texts[0]);
        await CarryOutAsync(orderId);
    }
}
