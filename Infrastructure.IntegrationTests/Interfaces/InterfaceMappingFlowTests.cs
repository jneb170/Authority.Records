using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The mapping, the crosswalk and the sample through the real pipeline on SQLite (roadmap 1G.0 PR 4, D2, D9, D32, D35,
/// D37): a mapped connection tests only with a live mapping; versions put live, kept, copied back; the second person; the
/// crosswalk's answers and its unmatched list; the sample kept encrypted, opened only with interface.content, previewed in
/// the agency's time zone and cleared when the mapping goes live or after thirty days; another agency's never found; and the
/// inbound worker holding, skipping and listing by the live mapping.
/// </summary>
public sealed class InterfaceMappingFlowTests : InterfaceMessageHarness
{
    private static readonly InterfaceMessageType Type = InterfaceMessageTypes.TestItemIn;
    private const string KindList = "test-item-kind";

    /// <summary>A person's name in a sample or a message (the harness's <see cref="InterfaceMessageHarness.Secret"/> holds a comma).</summary>
    private const string Name = "Quillfeather";

    private readonly SaveHook _hook = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.ConfigureDbContext<SqliteTestAppDbContext>(options => options.AddInterceptors(_hook));
    }

    /// <summary>
    /// Runs <see cref="Before"/> once, as the next save that adds or changes a crosswalk entry starts: another writer (a person
    /// answering, or the worker listing) getting there first.
    /// </summary>
    private sealed class SaveHook : SaveChangesInterceptor
    {
        public Func<Task>? Before { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Before is { } before && eventData.Context is { } context
                && context.ChangeTracker.Entries<InterfaceCrosswalkEntry>().Any(e => e.State is EntityState.Added or EntityState.Modified))
            {
                Before = null;
                await before();
            }
            return result;
        }
    }

    private static readonly InterfaceMappingLineDto[] Complete =
    [
        new("reference", InterfaceMappingChangeKind.Copy, ["Item Number"]),
        new("occurred", InterfaceMappingChangeKind.DateTime, ["When"], Pattern: InterfaceDatePattern.MonthDayYear24Hour),
        new("kind", InterfaceMappingChangeKind.Crosswalk, ["Type"]),
        new("title", InterfaceMappingChangeKind.CaseAndSpacing, ["Title"], Case: InterfaceLetterCase.Title, CollapseSpaces: true),
    ];

    public InterfaceMappingFlowTests()
    {
        UserNames[UserA] = "Avery Admin";
        UserNames[UserB] = "Blake Admin";
    }

    private static string Csv(params (string Reference, string Type)[] rows) =>
        "Item Number,When,Type,Title\n" + string.Concat(rows.Select(r => $"{r.Reference},7/4/2026 13:05,{r.Type},lost   DOG\n"));

    private async Task<InterfaceConnection> TestFileAsync(Guid? agencyId = null) =>
        await ConnectionAsync(agencyId: agencyId, connectorKey: TestFileConnector.ConnectorKey);

    private async Task<InterfaceMappingDto> DraftAsync(Guid connectionId, IReadOnlyList<InterfaceMappingLineDto>? lines = null, Guid? copyFrom = null)
    {
        var id = await Send(new CreateInterfaceMappingDraftCommand(connectionId, Type.Key, Type.Version, copyFrom));
        if (lines is not null)
        {
            var draft = await Send(new GetInterfaceMappingQuery(connectionId, id));
            await Send(new SaveInterfaceMappingDraftCommand(connectionId, id, lines, draft.Version.Revision));
        }
        return await Send(new GetInterfaceMappingQuery(connectionId, id));
    }

    private async Task<InterfaceMappingDto> LiveAsync(Guid connectionId, IReadOnlyList<InterfaceMappingLineDto>? lines = null, Guid? copyFrom = null)
    {
        var draft = await DraftAsync(connectionId, lines ?? (copyFrom is null ? Complete : null), copyFrom);
        await Send(new PutInterfaceMappingLiveCommand(connectionId, draft.Version.Id, draft.Version.Revision));
        return await Send(new GetInterfaceMappingQuery(connectionId, draft.Version.Id));
    }

    private Task<long> AnswerAsync(Guid connectionId, string theirs, InterfaceCrosswalkDisposition disposition, string? ours = null, long? revision = null) =>
        Send(new SetInterfaceCrosswalkEntryCommand(connectionId, KindList, theirs, disposition, ours, revision));

    private async Task<InterfaceCrosswalkEntryDto?> EntryAsync(Guid connectionId, string theirs) =>
        (await Send(new GetInterfaceCrosswalksQuery(connectionId))).Single().Entries.SingleOrDefault(e => e.TheirValue == theirs);

    private Task<InterfaceMappingSampleSummaryDto> UploadAsync(Guid connectionId, string content) =>
        Send(new UploadInterfaceMappingSampleCommand(connectionId, Type.Key, Type.Version, Encoding.UTF8.GetBytes(content)));

    // ---- set-up and versions ----

    [Fact]
    public async Task A_mapped_connection_starts_testing_only_once_a_mapping_is_live()
    {
        var id = await Send(new CreateInterfaceConnectionCommand(TestFileConnector.ConnectorKey, "Mapping bench"));
        var connection = await Send(new GetInterfaceConnectionQuery(id));
        Assert.Equal(["put a mapping live for Test item"], connection.OutstandingSteps);
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new StartTestingInterfaceConnectionCommand(id, connection.Version)));
        Assert.Equal("interface.connection.steps", refusal.Code);

        await LiveAsync(id);

        connection = await Send(new GetInterfaceConnectionQuery(id));
        Assert.Empty(connection.OutstandingSteps);
        await Send(new StartTestingInterfaceConnectionCommand(id, connection.Version));
        Assert.Equal(InterfaceConnectionStatus.Test, (await Send(new GetInterfaceConnectionQuery(id))).Status);
    }

    [Fact]
    public async Task Putting_a_version_live_keeps_the_one_before_and_rolling_back_is_a_copy_put_live()
    {
        var connection = await TestFileAsync();
        var first = await LiveAsync(connection.Id);
        Assert.Equal((1, InterfaceMappingStatus.Live, "Avery Admin"), (first.Version.Number, first.Version.Status, first.Version.WentLiveBy));

        var second = await LiveAsync(connection.Id, Complete[..1].Concat([new InterfaceMappingLineDto("note", InterfaceMappingChangeKind.Copy, ["Title"])]).ToList());
        var rollback = await LiveAsync(connection.Id, copyFrom: first.Version.Id);

        Assert.Equal((3, (int?)1), (rollback.Version.Number, rollback.Version.CopiedFromNumber));
        Assert.Equal(JsonSerializer.Serialize(first.Lines), JsonSerializer.Serialize(rollback.Lines));
        var versions = await Send(new GetInterfaceMappingsQuery(connection.Id));
        Assert.Equal([(3, InterfaceMappingStatus.Live), (2, InterfaceMappingStatus.Earlier), (1, InterfaceMappingStatus.Earlier)],
            versions.Select(v => (v.Number, v.Status)));
        Assert.All(versions.Skip(1), v => Assert.Equal(Now, v.EndedUtc));

        // A version that went live never changes: a change is a new draft.
        var stale = await Send(new GetInterfaceMappingQuery(connection.Id, second.Version.Id));
        Assert.Equal("interface.mapping.not-draft", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SaveInterfaceMappingDraftCommand(connection.Id, second.Version.Id, Complete, stale.Version.Revision)))).Code);
    }

    [Fact]
    public async Task One_draft_at_a_time_and_a_discarded_one_is_kept_with_its_number()
    {
        var connection = await TestFileAsync();
        var draft = await DraftAsync(connection.Id);

        Assert.Equal("interface.mapping.draft-open", (await Assert.ThrowsAsync<DomainException>(() => DraftAsync(connection.Id))).Code);
        await Send(new DiscardInterfaceMappingDraftCommand(connection.Id, draft.Version.Id, draft.Version.Revision));
        var next = await DraftAsync(connection.Id);

        Assert.Equal(2, next.Version.Number);
        Assert.Equal(InterfaceMappingStatus.Discarded, (await Send(new GetInterfaceMappingQuery(connection.Id, draft.Version.Id))).Version.Status);
    }

    [Fact]
    public async Task A_draft_is_checked_against_the_message_type_and_goes_live_only_when_complete()
    {
        var connection = await TestFileAsync();
        var draft = await DraftAsync(connection.Id);

        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new SaveInterfaceMappingDraftCommand(connection.Id, draft.Version.Id,
            [new("nickname", InterfaceMappingChangeKind.Copy, ["a"]), new("occurred", InterfaceMappingChangeKind.Copy, ["b"])], draft.Version.Revision)));
        Assert.Equal("interface.mapping.lines", refusal.Code);
        Assert.Equal("The mapping cannot be saved: nickname is not a field of Test item; Occurred: a date and time is made by the date and time change.",
            refusal.Message);

        await Send(new SaveInterfaceMappingDraftCommand(connection.Id, draft.Version.Id, [new("title", InterfaceMappingChangeKind.Copy, ["Title"])], draft.Version.Revision));
        draft = await Send(new GetInterfaceMappingQuery(connection.Id, draft.Version.Id));
        Assert.Equal(["Reference is required, and no line makes it"], draft.BeforeLive);
        Assert.Equal("interface.mapping.incomplete", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new PutInterfaceMappingLiveCommand(connection.Id, draft.Version.Id, draft.Version.Revision)))).Code);

        // The lines are data from the fixed list: a change the editor does not fill in is refused in plain words.
        Assert.Equal("reference: name one field of the source's.", (await Assert.ThrowsAsync<DomainException>(() => Send(new SaveInterfaceMappingDraftCommand(
            connection.Id, draft.Version.Id, [new("reference", InterfaceMappingChangeKind.Copy, [])], draft.Version.Revision)))).Message);

        // An empty line (null in the list) is a validation error, not our error.
        var empty = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SaveInterfaceMappingDraftCommand(
            connection.Id, draft.Version.Id, [Complete[0], null!], draft.Version.Revision)));
        Assert.Contains(empty.Errors, e => e.ErrorMessage == "A line is empty: remove it, or say what it makes.");
    }

    [Fact]
    public async Task A_change_from_a_stale_revision_is_refused()
    {
        var connection = await TestFileAsync();
        var draft = await DraftAsync(connection.Id, Complete);

        await Assert.ThrowsAsync<RecordVersionConflictException>(
            () => Send(new SaveInterfaceMappingDraftCommand(connection.Id, draft.Version.Id, Complete, draft.Version.Revision - 1)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(
            () => Send(new PutInterfaceMappingLiveCommand(connection.Id, draft.Version.Id, draft.Version.Revision + 1)));
    }

    [Fact]
    public async Task With_the_second_person_rule_on_the_last_editor_cannot_put_a_mapping_live()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, "On"));
        var connection = await TestFileAsync();
        var draft = await DraftAsync(connection.Id, Complete);
        Assert.True(draft.SecondPersonRequired);

        Assert.Equal("interface.second-person", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new PutInterfaceMappingLiveCommand(connection.Id, draft.Version.Id, draft.Version.Revision)))).Code);

        ActAs(UserB, AgencyA);
        await Send(new PutInterfaceMappingLiveCommand(connection.Id, draft.Version.Id, draft.Version.Revision));
        var live = await Send(new GetInterfaceMappingQuery(connection.Id, draft.Version.Id));
        Assert.Equal((InterfaceMappingStatus.Live, "Avery Admin", "Blake Admin"), (live.Version.Status, live.Version.LastEditedBy, live.Version.WentLiveBy));
    }

    [Fact]
    public async Task Putting_a_mapping_live_takes_interface_activate()
    {
        var connection = await TestFileAsync();
        var draft = await DraftAsync(connection.Id, Complete);

        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceContent });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(
            () => Send(new PutInterfaceMappingLiveCommand(connection.Id, draft.Version.Id, draft.Version.Revision)));
    }

    [Fact]
    public async Task A_connector_that_reads_messages_as_they_are_has_no_mapping_and_a_retired_connection_changes_no_more()
    {
        var loopback = await ConnectionAsync();
        Assert.Equal("interface.mapping.not-mapped", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new CreateInterfaceMappingDraftCommand(loopback.Id, "loopback-test-in", 1, null)))).Code);
        Assert.Empty(await Send(new GetInterfaceCrosswalksQuery(loopback.Id)));
        Assert.Empty((await Send(new GetInterfaceConnectionQuery(loopback.Id))).OutstandingSteps);

        var connection = await TestFileAsync();
        Assert.Equal("interface.mapping.message-type", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new CreateInterfaceMappingDraftCommand(connection.Id, Type.Key, 2, null)))).Code);
        await ChangeAsync(connection, c => c.Retire(UserA, Now));
        Assert.Equal("interface.connection.retired", (await Assert.ThrowsAsync<DomainException>(() => DraftAsync(connection.Id))).Code);
        Assert.Equal("interface.connection.retired", (await Assert.ThrowsAsync<DomainException>(
            () => AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.Unknown))).Code);
    }

    [Fact]
    public async Task Another_agencys_mapping_crosswalk_and_sample_are_never_found()
    {
        var connection = await TestFileAsync();
        var mapping = await LiveAsync(connection.Id);
        await AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.MapTo, "urgent");
        await UploadAsync(connection.Id, Csv(("A-1", "P1")));
        var theirs = await TestFileAsync(AgencyB);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMappingsQuery(connection.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMappingQuery(connection.Id, mapping.Version.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMappingQuery(theirs.Id, mapping.Version.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceCrosswalksQuery(connection.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.Unknown));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PreviewInterfaceMappingQuery(connection.Id, mapping.Version.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => UploadAsync(connection.Id, Csv(("B-1", "P1"))));

        // Nor by a query that forgets to ask whose: the sample holds a real item of A's (its own filters, as a key's).
        using (var scope = Provider.CreateScope())
            Assert.Empty(await scope.ServiceProvider.GetRequiredService<IApplicationDbContext>().InterfaceMappingSamples.ToListAsync());

        // Agency B's own connection sees none of A's.
        Assert.Empty(await Send(new GetInterfaceMappingsQuery(theirs.Id)));
        Assert.Empty((await Send(new GetInterfaceCrosswalksQuery(theirs.Id))).Single().Entries);
        Assert.Null(await Send(new GetInterfaceMappingSampleQuery(theirs.Id, Type.Key, Type.Version)));
    }

    // ---- crosswalk ----

    [Fact]
    public async Task A_crosswalk_answer_maps_to_one_of_our_codes_or_says_what_else_and_nothing_becomes_other()
    {
        var connection = await TestFileAsync();

        var revision = await AnswerAsync(connection.Id, " p1 ", InterfaceCrosswalkDisposition.MapTo, "URGENT");
        Assert.Equal("interface.crosswalk.our-value", (await Assert.ThrowsAsync<DomainException>(
            () => AnswerAsync(connection.Id, "P2", InterfaceCrosswalkDisposition.MapTo, "other"))).Code);
        Assert.Equal("interface.crosswalk.list", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new SetInterfaceCrosswalkEntryCommand(connection.Id, "race", "W", InterfaceCrosswalkDisposition.Unknown, null, null)))).Code);
        Assert.Equal("interface.crosswalk.disposition", (await Assert.ThrowsAsync<DomainException>(
            () => AnswerAsync(connection.Id, "P3", InterfaceCrosswalkDisposition.RejectRow))).Code); // an import project's answer
        await AnswerAsync(connection.Id, "TEST", InterfaceCrosswalkDisposition.SkipMessage);

        // Answered again from what the editor loaded; a stale or missing revision is a conflict.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.Unknown));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => AnswerAsync(connection.Id, "P9", InterfaceCrosswalkDisposition.Unknown, revision: 1));
        await AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.MapTo, "report-needed", revision);

        var crosswalk = Assert.Single(await Send(new GetInterfaceCrosswalksQuery(connection.Id)));
        Assert.Equal((KindList, "Kind of test item", 0), (crosswalk.ListKey, crosswalk.Name, crosswalk.Unmatched));
        Assert.Equal(["routine", "urgent", "report-needed"], crosswalk.OurCodes.Select(c => c.Value));
        Assert.DoesNotContain(InterfaceCrosswalkDisposition.RejectRow, crosswalk.Answers);
        var p1 = Assert.Single(crosswalk.Entries, e => e.TheirValue == "p1");
        Assert.Equal(("report-needed", "Report needed", "Avery Admin"), (p1.OurValue, p1.OurLabel, p1.AnsweredBy));
        Assert.Equal(2, crosswalk.Entries.Count);
    }

    // ---- sample ----

    [Fact]
    public async Task A_sample_is_kept_encrypted_and_opened_only_with_interface_content()
    {
        var connection = await TestFileAsync();
        var csv = Csv((Name, "P1"), ("A-2", "P2"));

        var summary = await UploadAsync(connection.Id, csv);
        Assert.Equal((Encoding.UTF8.GetByteCount(csv), 2, "Avery Admin", Now.AddDays(30)), (summary.SizeBytes, summary.ItemCount, summary.UploadedBy, summary.ExpiresUtc));

        await using (var db = CreateDb())
        {
            var stored = await db.InterfaceMappingSamples.IgnoreQueryFilters().SingleAsync();
            Assert.DoesNotContain("Quillfeather", Encoding.UTF8.GetString(stored.Protected), StringComparison.Ordinal);
            Assert.DoesNotContain("Item Number", Encoding.UTF8.GetString(stored.Protected), StringComparison.Ordinal);
        }

        var opened = await Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version));
        Assert.NotNull(opened);
        Assert.Equal(["Item Number", "When", "Type", "Title"], opened.Fields.Select(f => f.Name));
        Assert.Equal([Name, "A-2"], opened.Fields[0].Examples);
        Assert.Equal(["reference", "occurred", "kind", "title"], opened.Suggestions.Select(s => s.Line.To));

        // Configuring a connection does not open what another system sent.
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version)));
        var draft = await DraftAsync(connection.Id, Complete);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new PreviewInterfaceMappingQuery(connection.Id, draft.Version.Id)));
        await UploadAsync(connection.Id, Csv(("A-3", "P1"))); // storing one is configuring: it opens nothing
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task A_sample_the_connector_cannot_read_or_another_replaces_and_one_for_a_connector_with_no_mapping_is_refused()
    {
        var connection = await TestFileAsync();
        var refusal = await Assert.ThrowsAsync<DomainException>(
            () => UploadAsync(connection.Id, "<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><r><a>&x;</a></r>"));
        Assert.Equal(("interface.sample.unreadable", "The sample cannot be read: The file declares a document type (DTD), which this server never reads."),
            (refusal.Code, refusal.Message));

        // A sample is read within the sample's limits (1,000 items), not a message's (5,000).
        var tooMany = "ref,type\n" + string.Concat(Enumerable.Range(1, InterfaceFileLimits.Sample.MaxItems + 1).Select(n => $"A-{n},P1\n"));
        Assert.Equal("The sample cannot be read: The file has more than 1000 rows.",
            (await Assert.ThrowsAsync<DomainException>(() => UploadAsync(connection.Id, tooMany))).Message);

        await UploadAsync(connection.Id, Csv(("A-1", "P1")));
        var second = await UploadAsync(connection.Id, """[{"ref":"B-1"},{"ref":"B-2"},{"ref":"B-3"}]""");
        await using (var db = CreateDb())
            Assert.Equal(second.Id, (await db.InterfaceMappingSamples.IgnoreQueryFilters().SingleAsync()).Id);
        Assert.Equal(3, (await Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version)))!.Sample.ItemCount);

        var loopback = await ConnectionAsync();
        Assert.Equal("interface.mapping.not-mapped", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UploadInterfaceMappingSampleCommand(loopback.Id, "loopback-test-in", 1, "a"u8.ToArray())))).Code);
    }

    [Fact]
    public async Task A_preview_shows_what_the_worker_would_do_with_times_in_the_agencys_zone()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Denver"));
        var connection = await TestFileAsync();
        await AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.MapTo, "urgent");
        await UploadAsync(connection.Id, Csv(("A-1", "P1"), (Name, "P7")));
        var draft = await DraftAsync(connection.Id, Complete);

        var preview = await Send(new PreviewInterfaceMappingQuery(connection.Id, draft.Version.Id));

        Assert.Equal(("Held", InterfaceHeldCause.UnmatchedCode, 2), (preview.Outcome, preview.HeldCause, preview.ItemCount));
        var first = preview.Items[0];
        Assert.Equal(
            [("reference", "A-1"), ("occurred", "2026-07-04T19:05:00Z"), ("kind", "urgent"), ("length", null), ("title", "Lost Dog"), ("note", null)],
            first.Values.Select(v => (v.Field, v.Value)));
        Assert.Equal(new InterfaceUnmatchedValue(KindList, "P7"), Assert.Single(preview.Items[1].Unmatched));
        Assert.DoesNotContain("Quillfeather", preview.Reason + preview.Summary, StringComparison.Ordinal);

        // Over the whole sample, each value once with how many items carry it.
        Assert.Equal((1, 0, 1), (preview.ItemsWithProblems, preview.ItemsSkipped, preview.UnmatchedCodeCount));
        Assert.Equal(new InterfacePreviewUnmatchedDto(KindList, "P7", 1), Assert.Single(preview.UnmatchedCodes));

        // A preview changes nothing: the unmatched value is listed only when a message carries it.
        Assert.Null(await EntryAsync(connection.Id, "P7"));
        Assert.Equal("interface.sample.none", (await Assert.ThrowsAsync<DomainException>(async () =>
        {
            await using var db = CreateDb();
            db.InterfaceMappingSamples.RemoveRange(db.InterfaceMappingSamples.IgnoreQueryFilters());
            await db.SaveChangesAsync();
            await Send(new PreviewInterfaceMappingQuery(connection.Id, draft.Version.Id));
        })).Code);
    }

    [Fact]
    public async Task A_preview_counts_past_the_items_it_shows_and_lists_each_value_with_no_answer_once()
    {
        var connection = await TestFileAsync();
        await AnswerAsync(connection.Id, "TEST", InterfaceCrosswalkDisposition.SkipMessage);
        // 26 items of P7 in either case, then one of P9 and a test call to skip, all past the 25 items shown.
        await UploadAsync(connection.Id, Csv(
            [.. Enumerable.Range(1, 26).Select(n => ($"A-{n}", n % 2 == 0 ? "p7" : "P7")), ("B-1", "P9"), ("B-2", "TEST")]));
        var draft = await DraftAsync(connection.Id, Complete);

        var preview = await Send(new PreviewInterfaceMappingQuery(connection.Id, draft.Version.Id));

        Assert.Equal((28, 25, 27, 1, 2), (preview.ItemCount, preview.Items.Count, preview.ItemsWithProblems, preview.ItemsSkipped, preview.UnmatchedCodeCount));
        Assert.Equal([new InterfacePreviewUnmatchedDto(KindList, "P7", 26), new InterfacePreviewUnmatchedDto(KindList, "P9", 1)], preview.UnmatchedCodes);

        // Once P7 is answered, the one item left with a problem is shown, though 26 come before it.
        await AnswerAsync(connection.Id, "P7", InterfaceCrosswalkDisposition.MapTo, "urgent");
        var after = await Send(new PreviewInterfaceMappingQuery(connection.Id, draft.Version.Id));
        Assert.Equal([.. Enumerable.Range(1, 24), 27], after.Items.Select(i => i.Number));
    }

    [Fact]
    public async Task A_version_names_our_fields_with_the_changes_that_make_each_and_the_sample_by_size_only()
    {
        var connection = await TestFileAsync();
        var draft = await DraftAsync(connection.Id);

        Assert.Null(draft.Sample);
        Assert.Equal(Type.Fields.Select(f => (f.Key, f.Name, f.Kind, f.Required)), draft.Fields.Select(f => (f.Key, f.Name, f.Kind, f.Required)));
        var fields = draft.Fields.ToDictionary(f => f.Key);
        Assert.Equal([InterfaceMappingChangeKind.DateTime], fields["occurred"].Changes);
        Assert.Equal([InterfaceMappingChangeKind.Copy, InterfaceMappingChangeKind.CaseAndSpacing, InterfaceMappingChangeKind.Constant, InterfaceMappingChangeKind.Crosswalk],
            fields["kind"].Changes);
        Assert.Equal((KindList, 3), (fields["kind"].CodeListKey, fields["kind"].Codes.Count));
        Assert.DoesNotContain(InterfaceMappingChangeKind.Units, fields["title"].Changes);

        // Without interface.content the sample is still there to see, by size and count.
        await UploadAsync(connection.Id, Csv((Name, "P1")));
        ActWith(new HashSet<string> { Permissions.InterfaceRead });
        var sample = (await Send(new GetInterfaceMappingQuery(connection.Id, draft.Version.Id))).Sample;
        Assert.Equal((1, "Avery Admin"), (sample!.ItemCount, sample.UploadedBy));
    }

    [Fact]
    public async Task The_sample_is_deleted_when_its_mapping_goes_live_or_thirty_days_after_it_was_uploaded()
    {
        var connection = await TestFileAsync();
        await UploadAsync(connection.Id, Csv(("A-1", "P1")));
        await LiveAsync(connection.Id);
        Assert.Null(await Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version)));

        await UploadAsync(connection.Id, Csv(("A-2", "P1")));
        Time.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        await RunCleanerAsync();
        Assert.NotNull(await Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version)));
        Time.Advance(TimeSpan.FromMinutes(1));
        await RunCleanerAsync();
        Assert.Null(await Send(new GetInterfaceMappingSampleQuery(connection.Id, Type.Key, Type.Version)));
    }

    // ---- the inbound worker by the live mapping ----

    [Fact]
    public async Task A_message_on_a_mapped_connection_waits_for_its_live_mapping()
    {
        var connection = await TestFileAsync();
        var id = (await ReceiveAsync(connection, Csv(("A-1", "P1")), type: Type)).MessageId;

        await RunWorkerAsync();

        var message = await MessageAsync(id);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.NoMapping), (message.Outcome, message.HeldCause));
        Assert.Equal("No mapping of Test item is live on the connection.", message.OutcomeReason);
        Assert.Null(Assert.Single(message.AttemptHistory).MappingVersion);
    }

    [Fact]
    public async Task An_unmatched_code_holds_the_message_and_goes_on_the_list_once_per_message()
    {
        var connection = await TestFileAsync();
        await LiveAsync(connection.Id);
        await AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.MapTo, "urgent");

        var first = (await ReceiveAsync(connection, Csv(("A-1", "P1"), (Name, "x9"), ("A-3", "X9")), type: Type)).MessageId;
        Time.Advance(TimeSpan.FromSeconds(1)); // So it is read second.
        var second = (await ReceiveAsync(connection, Csv(("A-4", "X9")), type: Type)).MessageId;
        Assert.Equal(2, await RunWorkerAsync());

        var held = await MessageAsync(first);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.UnmatchedCode), (held.Outcome, held.HeldCause));
        Assert.Equal("2 codes in Kind have no answer in the crosswalk yet; the values are on the connection's unmatched list.", held.OutcomeReason);
        Assert.Equal("3 items read; held for Kind.", held.Summary);
        Assert.Equal(1, Assert.Single(held.AttemptHistory).MappingVersion);
        AssertHoldsNothingOfTheContent(held.OutcomeReason);
        AssertHoldsNothingOfTheContent(held.Summary);
        AssertNoLogLineHoldsTheContent();

        var unmatched = await Send(new GetInterfaceCrosswalksQuery(connection.Id, UnmatchedOnly: true));
        var entry = Assert.Single(Assert.Single(unmatched).Entries);
        Assert.Equal(("x9", false, InterfaceCrosswalkDisposition.NoneYet, 2), (entry.TheirValue, entry.ValueHidden, entry.Disposition, entry.TimesHeld));
        Assert.Equal(1, unmatched[0].Unmatched);
        Assert.Equal(InterfaceHeldCause.UnmatchedCode, (await MessageAsync(second)).HeldCause);

        // A value no one has answered came from a message: without interface.content it is counted, not shown. An answer is.
        ActWith(new HashSet<string> { Permissions.InterfaceRead });
        var crosswalk = Assert.Single(await Send(new GetInterfaceCrosswalksQuery(connection.Id)));
        Assert.Equal(1, crosswalk.Unmatched);
        var hidden = Assert.Single(crosswalk.Entries, e => e.Disposition == InterfaceCrosswalkDisposition.NoneYet);
        Assert.Equal(((string?)null, true, 2), (hidden.TheirValue, hidden.ValueHidden, hidden.TimesHeld));
        var answered = Assert.Single(crosswalk.Entries, e => e.Disposition == InterfaceCrosswalkDisposition.MapTo);
        Assert.Equal(("P1", false), (answered.TheirValue, answered.ValueHidden));
    }

    [Fact]
    public async Task A_skip_answer_skips_the_message_and_a_message_wholly_mapped_waits_for_what_applies_it()
    {
        var connection = await TestFileAsync();
        await LiveAsync(connection.Id);
        await AnswerAsync(connection.Id, "TEST", InterfaceCrosswalkDisposition.SkipMessage);
        await AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.MapTo, "urgent");
        await AnswerAsync(connection.Id, "NR", InterfaceCrosswalkDisposition.NotRecorded);

        var skipped = (await ReceiveAsync(connection, Csv(("A-1", "test")), type: Type)).MessageId;
        var mapped = (await ReceiveAsync(connection, Csv(("A-2", "P1"), ("A-3", "NR")), type: Type)).MessageId;
        var missing = (await ReceiveAsync(connection, Csv(("", "P1")), type: Type)).MessageId;
        Assert.Equal(3, await RunWorkerAsync());

        var skip = await MessageAsync(skipped);
        Assert.Equal((InterfaceMessageOutcome.Skipped, "A crosswalk answer said to skip it.", "1 item read and skipped."),
            (skip.Outcome, skip.OutcomeReason, skip.Summary));
        Assert.Equal((InterfaceAttemptResult.Skipped, (int?)1), (skip.AttemptHistory.Single().Result, skip.AttemptHistory.Single().MappingVersion));

        var done = await MessageAsync(mapped);
        Assert.Equal((InterfaceMessageOutcome.Held, InterfaceHeldCause.NotApplied), (done.Outcome, done.HeldCause));
        Assert.Equal("2 items mapped: Reference, Occurred, Kind, Title.", done.Summary);
        Assert.Equal("It was read and mapped, and nothing applies a Test item message in this release.", done.OutcomeReason);

        var required = await MessageAsync(missing);
        Assert.Equal((InterfaceHeldCause.RequiredFieldMissing, "Reference is required and came out empty in 1 item."), (required.HeldCause, required.OutcomeReason));
        Assert.Equal(0, Assert.Single(await Send(new GetInterfaceCrosswalksQuery(connection.Id))).Unmatched); // "test" was answered as TEST
    }

    [Fact]
    public async Task An_unmatched_list_at_its_cap_takes_no_more_and_the_message_is_still_held()
    {
        var connection = await TestFileAsync();
        await LiveAsync(connection.Id);
        await using (var db = CreateDb())
        {
            for (var n = 0; n < InboundMessageWorker.UnmatchedListCap; n++)
                db.InterfaceCrosswalkEntries.Add(InterfaceCrosswalkEntry.Unmatched(JurisdictionId, AgencyA, InterfaceCrosswalkOwnerKind.Connection,
                    connection.Id, KindList, $"C{n}", Now));
            await db.SaveChangesAsync();
        }

        var id = (await ReceiveAsync(connection, Csv(("A-1", "NEW")), type: Type)).MessageId;
        await RunWorkerAsync();

        Assert.Equal(InterfaceHeldCause.UnmatchedCode, (await MessageAsync(id)).HeldCause);
        Assert.Null(await EntryAsync(connection.Id, "NEW"));
        Assert.Contains(Logs.Lines, l => l.Contains("a new one is not listed", StringComparison.Ordinal));
    }
    [Fact]
    public async Task A_person_answering_while_the_worker_lists_the_value_leaves_the_answer_and_the_messages_outcome()
    {
        var connection = await TestFileAsync();
        await LiveAsync(connection.Id);
        await ReceiveAsync(connection, Csv(("A-1", "X9")), type: Type);
        await RunWorkerAsync();
        Time.Advance(TimeSpan.FromSeconds(1));
        var second = (await ReceiveAsync(connection, Csv(("A-2", "X9")), type: Type)).MessageId;

        // As the worker saves "held once more", someone answers the value.
        _hook.Before = async () =>
        {
            await using var db = CreateDb();
            var entry = await db.InterfaceCrosswalkEntries.IgnoreQueryFilters().SingleAsync(e => e.MatchKey == "X9");
            entry.Answer(InterfaceCrosswalkDisposition.MapTo, "urgent", Guid.NewGuid(), Now);
            await db.SaveChangesAsync();
        };
        Assert.Equal(1, await RunWorkerAsync());

        Assert.Null(_hook.Before);
        Assert.Equal(InterfaceHeldCause.UnmatchedCode, (await MessageAsync(second)).HeldCause); // read before the answer
        var entry = Assert.Single(Assert.Single(await Send(new GetInterfaceCrosswalksQuery(connection.Id))).Entries);
        Assert.Equal((InterfaceCrosswalkDisposition.MapTo, "urgent", 1), (entry.Disposition, entry.OurValue, entry.TimesHeld));
        Assert.Contains(Logs.Lines, l => l.Contains("the unmatched list could not be updated", StringComparison.Ordinal));
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task A_value_the_worker_lists_while_a_person_adds_it_is_a_conflict_to_read_again()
    {
        var connection = await TestFileAsync();
        await LiveAsync(connection.Id);

        _hook.Before = async () =>
        {
            await using var db = CreateDb();
            db.InterfaceCrosswalkEntries.Add(InterfaceCrosswalkEntry.Unmatched(JurisdictionId, AgencyA, InterfaceCrosswalkOwnerKind.Connection,
                connection.Id, KindList, "y7", Now));
            await db.SaveChangesAsync();
        };
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => AnswerAsync(connection.Id, "Y7", InterfaceCrosswalkDisposition.Unknown));

        var listed = await EntryAsync(connection.Id, "y7");
        Assert.NotNull(listed);
        Assert.Equal((InterfaceCrosswalkDisposition.NoneYet, 0L), (listed.Disposition, listed.Revision));
        await AnswerAsync(connection.Id, "Y7", InterfaceCrosswalkDisposition.Unknown, revision: listed.Revision); // read again, then answered
    }

    [Fact]
    public async Task Two_changes_to_one_connection_at_once_end_with_a_conflict_for_the_second()
    {
        var connection = await TestFileAsync();

        _hook.Before = async () =>
        {
            await using var db = CreateDb();
            db.TouchConcurrencyToken(await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connection.Id));
            await db.SaveChangesAsync();
        };
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.Unknown));
        Assert.Null(await EntryAsync(connection.Id, "P1"));
    }

    [Fact]
    public async Task Answering_a_crosswalk_takes_interface_content_so_no_answer_tells_what_a_message_carried()
    {
        var connection = await TestFileAsync();
        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.Unknown));
    }

    [Fact]
    public async Task A_value_no_one_answered_goes_with_the_content_that_brought_it_and_an_answered_one_stays()
    {
        var connection = await TestFileAsync();
        await LiveAsync(connection.Id);
        await AnswerAsync(connection.Id, "P1", InterfaceCrosswalkDisposition.MapTo, "urgent");
        await ReceiveAsync(connection, Csv(("A-1", "X9")), type: Type);
        await RunWorkerAsync();
        Assert.NotNull(await EntryAsync(connection.Id, "X9"));

        Time.Advance(TimeSpan.FromDays(ConfigurationKeys.DefaultInterfaceContentDays) - TimeSpan.FromMinutes(1));
        await RunCleanerAsync();
        Assert.NotNull(await EntryAsync(connection.Id, "X9"));

        Time.Advance(TimeSpan.FromMinutes(2));
        await RunCleanerAsync();
        Assert.Null(await EntryAsync(connection.Id, "X9"));
        Assert.NotNull(await EntryAsync(connection.Id, "P1"));
        Assert.Contains(Logs.Lines, l => l.Contains("1 unanswered crosswalk values deleted", StringComparison.Ordinal));
    }
}
