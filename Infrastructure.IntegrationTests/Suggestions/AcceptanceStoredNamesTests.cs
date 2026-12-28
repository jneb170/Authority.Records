using Infrastructure.IntegrationTests.Suggestions.ImageBefore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Persistence;
using Current = Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Two releases on one database (roadmap 1G.0 PR 22, automatic acceptance A26 and A27). The image before must read every row this one
/// writes, because a rollback puts it back on them: proved with a frozen copy of its model (<see cref="ImageBeforeDb"/>), never with a
/// reader written for the test. And this release must read what a later one stored (a stop, a rule on trial, a kind, a status, a reason or
/// a field it does not know) without failing, accepting nothing on it and writing none of it back.
/// </summary>
public sealed class AcceptanceStoredNamesTests : SuggestionHarness
{
    private static readonly Row First = new("26-0001") { Seq = "1" }, Second = new("26-0001") { Seq = "2", Received = "12/20/2026 13:45" };

    private static readonly DateTime Taken = new(2026, 12, 20, 20, 5, 0), Corrected = new(2026, 12, 20, 19, 45, 0);

    private async Task<InterfaceConnection> OnAsync()
    {
        var connection = await DispatchAsync();
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft);
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        return connection;
    }

    /// <summary>The database as the image before reads it.</summary>
    private ImageBeforeDb Before()
    {
        using var db = CreateDb();
        return new ImageBeforeDb(new DbContextOptionsBuilder<ImageBeforeDb>().UseSqlite(db.Database.GetDbConnection()).Options);
    }

    private async Task SqlAsync(FormattableString sql)
    {
        await using var db = CreateDb();
        Assert.True(await db.Database.ExecuteSqlInterpolatedAsync(sql) > 0, "The statement changed no row.");
    }

    private async Task<string?> TextAsync(string table, string column, Guid id)
    {
        await using var db = CreateDb();
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT \"{column}\" FROM \"{table}\" WHERE \"Id\" = @id";
        var parameter = command.CreateParameter();
        (parameter.ParameterName, parameter.Value) = ("@id", id);
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync() as string;
    }

    // ---- the image before, on what this release writes ----

    [Fact]
    public async Task The_image_before_reads_a_draft_a_correction_and_a_report_left_for_every_reason_there_is()
    {
        // What the engine does by itself here: a draft, then a correction of it, each with its source row.
        var connection = await OnAsync();
        AsAdmin();
        await ImportAsync(connection, First with { Badge = "412", Dispo = "RPT" });
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync());
        AsAdmin();
        await ImportAsync(connection, Second with { Badge = "412", Dispo = "RPT" });
        await MakeDraftsAsync();
        Assert.Equal(Corrected, (await ReportAsync(report.Id)).ReportedOnUtc);
        // A second call, which waits; it is left for each reason in turn, and once while its report is being edited.
        AsAdmin();
        await ImportAsync(connection, new Row("26-0002") { Seq = "1", Address = "12 Elm St", Dispo = "RPT" });
        var waiting = Assert.Single(await StoredSuggestionsAsync(), s => s.Status == Current.InterfaceSuggestionStatus.Waiting);

        var known = Enum.GetNames<ImageBefore.InterfaceNoDraftReason>();
        foreach (var reason in Enum.GetValues<Current.InterfaceNoDraftReason>())
        {
            await using (var db = CreateDb())
            {
                var suggestion = await db.InterfaceSuggestions.IgnoreQueryFilters().SingleAsync(s => s.Id == waiting.Id);
                suggestion.LeaveToPerson(reason);
                await db.SaveChangesAsync();
            }
            await using var before = Before();
            var read = await before.Suggestions.AsNoTracking().ToListAsync();
            var left = read.Single(s => s.Id == waiting.Id);
            // A reason it knows is the reason it shows; a newer one is "not made" to it, never a name it cannot read.
            Assert.Equal(known.Contains(reason.ToString()) ? reason.ToString() : nameof(ImageBefore.InterfaceNoDraftReason.NotMade), left.NoDraftReason.ToString());
            Assert.Equal(reason, (await StoredSuggestionsAsync()).Single(s => s.Id == waiting.Id).Reason);
        }
        // Every reason of this release that the image before lacks went through the loop: the list above is not empty by accident.
        Assert.Equal(
            ["CallAboutChild", "CallMayRepeat", "CorrectedOften", "LargeChange", "NumberInUse", "ReportRestricted"],
            Enum.GetNames<Current.InterfaceNoDraftReason>().Except(known).Order());

        // And a correction that waits while the officer has the report open: the engine looks again, with a column of its own.
        As(Officer);
        await Send(new AcquireIncidentLockCommand(report.Id));
        AsAdmin();
        await ImportAsync(connection, Second with { Badge = "412", Dispo = "RPT", Seq = "3", Received = "12/20/2026 13:50" });
        await MakeDraftsAsync();
        Assert.Single(await StoredSuggestionsAsync(), s => s.LockedSinceUtc is not null && s.Status == Current.InterfaceSuggestionStatus.Waiting);

        await using var image = Before();
        var all = await image.Suggestions.AsNoTracking().ToListAsync();
        Assert.Equal(4, all.Count);
        Assert.Equal(2, all.Count(s => s.Status == ImageBefore.InterfaceSuggestionStatus.Accepted));
        var sources = await image.Sources.AsNoTracking().ToListAsync();
        Assert.Equal(2, sources.Count);
        Assert.Equal([ImageBefore.InterfaceReportField.ReportedOn], sources.SelectMany(s => s.Changes).Select(c => c.Field));
    }

    [Fact]
    public async Task What_the_image_before_writes_over_a_newer_reason_is_what_the_queue_then_says()
    {
        var connection = await OnAsync();
        AsAdmin();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        await RestrictAsync(report);
        AsAdmin();
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        var left = await StoredSuggestionAsync();
        Assert.Equal((Current.InterfaceNoDraftReason.ReportRestricted, nameof(Current.InterfaceNoDraftReason.ReportRestricted)), (left.Reason, left.LeftReason));
        As(Supervisor);
        Assert.Equal(Current.InterfaceNoDraftReason.ReportRestricted, Assert.Single((await QueueAsync()).Items).NoDraft);

        // The image before leaves it for a reason of its own: it writes its column and does not know the other.
        await using (var before = Before())
        {
            var theirs = await before.Suggestions.SingleAsync(s => s.Id == left.Id);
            theirs.NoDraftReason = ImageBefore.InterfaceNoDraftReason.ReportLocked;
            await before.SaveChangesAsync();
        }
        Assert.Equal(Current.InterfaceNoDraftReason.ReportLocked, (await StoredSuggestionAsync()).Reason);
        Assert.Equal(Current.InterfaceNoDraftReason.ReportLocked, Assert.Single((await QueueAsync()).Items).NoDraft);

        // Or clears it, as its "ask again" does: the newer reason does not come back from the column it never read.
        await using (var before = Before())
        {
            var theirs = await before.Suggestions.SingleAsync(s => s.Id == left.Id);
            theirs.NoDraftReason = null;
            await before.SaveChangesAsync();
        }
        Assert.Null((await StoredSuggestionAsync()).Reason);
        Assert.Null(Assert.Single((await QueueAsync()).Items).NoDraft);
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
    }

    // ---- this release, on what a later one stored ----

    [Theory]
    [InlineData("stopped")]
    [InlineData("on trial")]
    [InlineData("a position not known")]
    public async Task A_stop_or_a_position_of_a_later_release_accepts_nothing_here(string stored)
    {
        var connection = await OnAsync();
        switch (stored)
        {
            case "stopped":
                // A later release stopped it, for a reason this one has no word for; that release keeps the old column false with it.
                await SqlAsync($"""UPDATE "InterfaceConnections" SET "AcceptanceStoppedUtc" = {Now}, "AcceptanceStopReason" = 'TooManyAtOnce', "AcceptsAutomatically" = 0 WHERE "Id" = {connection.Id}""");
                break;
            case "on trial":
                await SqlAsync($"""UPDATE "InterfaceConnectionAcceptances" SET "Position" = 'Trial' WHERE "ConnectionId" = {connection.Id}""");
                await SqlAsync($"""UPDATE "InterfaceConnections" SET "AcceptsAutomatically" = 0 WHERE "Id" = {connection.Id}""");
                break;
            default:
                await SqlAsync($"""UPDATE "InterfaceConnectionAcceptances" SET "Position" = 'OnForSome' WHERE "ConnectionId" = {connection.Id}""");
                await SqlAsync($"""UPDATE "InterfaceConnections" SET "AcceptsAutomatically" = 0 WHERE "Id" = {connection.Id}""");
                break;
        }

        AsAdmin();
        await ImportAsync(connection, First with { Badge = "412", Dispo = "RPT" });
        await MakeDraftsAsync();

        Assert.Empty(await ReportsAsync());
        var waits = await StoredSuggestionAsync();
        Assert.Equal((Current.InterfaceSuggestionStatus.Waiting, null, null), (waits.Status, waits.Reason, waits.DraftDueUtc));
        // The page reads it and says what it can.
        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        Assert.Equal(stored == "stopped", shown.Stopped);
        Assert.All(shown.Kinds, k => Assert.Equal(stored switch
        {
            "stopped" => InterfaceAcceptancePosition.On,
            "on trial" => InterfaceAcceptancePosition.Trial,
            _ => InterfaceAcceptancePosition.Off,
        }, k.Position));
        // And the start-up step, which compares the column with the rules, leaves all of it alone.
        Assert.Equal(0, await AsTheHost(() => AcceptanceCarryOver.RunAsync(Provider, Logs.Factory.CreateLogger("carry"), Time)));
        Assert.Equal(stored switch { "stopped" => "On", "on trial" => "Trial", _ => "OnForSome" },
            Assert.Single((await StoredRulesAsync(connection.Id)).Select(r => r.Position).Distinct()));
        if (stored == "stopped")
            Assert.Equal("TooManyAtOnce", await TextAsync("InterfaceConnections", "AcceptanceStopReason", connection.Id));
    }

    [Fact]
    public async Task A_rule_of_a_kind_a_later_release_added_is_kept_and_not_shown_and_the_known_ones_are_set_beside_it()
    {
        var connection = await OnAsync();
        var rule = (await StoredRulesAsync(connection.Id))[0];
        await SqlAsync($"""
            INSERT INTO "InterfaceConnectionAcceptances" ("Id", "JurisdictionId", "AgencyId", "ConnectionId", "Kind", "Position", "OptionsJson", "Revision", "ChangedAtUtc")
            SELECT {Guid.NewGuid()}, "JurisdictionId", "AgencyId", "ConnectionId", 'report-place', 'On', {"{\"closest-within-feet\":50}"}, 4, "ChangedAtUtc"
            FROM "InterfaceConnectionAcceptances" WHERE "Id" = {rule.Id}
            """);

        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        Assert.Equal([InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptanceKinds.ReportCorrection], shown.Kinds.Select(k => k.Kind));
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft, on: false);
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft);

        var place = Assert.Single(await StoredRulesAsync(connection.Id), r => r.Kind == "report-place");
        Assert.Equal(("On", 4, "{\"closest-within-feet\":50}"), (place.Position, place.Revision, place.OptionsJson));
        // The corrections of this release still go in beside it.
        AsAdmin();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Theory]
    [InlineData("Kind", "PersonOfCall")]
    [InlineData("Status", "OnTrial")]
    public async Task A_suggestion_of_a_kind_or_in_a_status_of_a_later_release_is_nobodys_here(string column, string name)
    {
        var connection = await OnAsync();
        AsAdmin();
        await ImportAsync(connection, First with { Badge = "412", Dispo = "RPT" });
        var due = await StoredSuggestionAsync();
        Assert.NotNull(due.DraftDueUtc);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync($"UPDATE \"InterfaceSuggestions\" SET \"{column}\" = {{0}} WHERE \"Id\" = {{1}}", name, due.Id));

        // The engine's pass does not take it, the queue does not list it, and it cannot be answered.
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Empty(await ReportsAsync());
        As(Supervisor);
        foreach (var view in Enum.GetValues<SuggestionQueueView>())
            Assert.Empty((await QueueAsync(view)).Items);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RejectSuggestionCommand(due.Id, 1, Current.InterfaceSuggestionRejection.NoReportNeeded)));
        // Dispatch says the call again: nothing is written on the row. Beside one of ours in a status this release cannot read, no second
        // suggestion is made, so nothing is drafted; one of a kind it does not know is about something else, and the call's report is
        // suggested and drafted as for any call.
        AsAdmin();
        await ImportAsync(connection, First with { Badge = "412", Dispo = "RPT", Seq = "2", Nature = "ALARM" });
        await MakeDraftsAsync();

        Assert.Equal(name, await TextAsync("InterfaceSuggestions", column, due.Id));
        await using (var db = CreateDb())
            Assert.Equal(column == "Status" ? 1 : 2, await db.InterfaceSuggestions.IgnoreQueryFilters().CountAsync());
        Assert.Equal(column == "Status" ? 0 : 1, (await ReportsAsync()).Count);
        // Read whole, with no filter, it comes as the stand-in and not as an error.
        await using var all = CreateDb();
        var read = await all.InterfaceSuggestions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == due.Id);
        Assert.True(read.Kind == Current.InterfaceSuggestionKind.Unknown || read.Status == Current.InterfaceSuggestionStatus.Unknown);
    }

    [Theory]
    [InlineData(Current.InterfaceSuggestionStatus.Rejected, "Status", "DecidedTogether")]
    [InlineData(Current.InterfaceSuggestionStatus.Undone, "Status", "DecidedTogether")]
    [InlineData(Current.InterfaceSuggestionStatus.Rejected, "Kind", "TimeOfReport")]
    [InlineData(Current.InterfaceSuggestionStatus.Undone, "Kind", "TimeOfReport")]
    public async Task What_a_person_decided_in_a_later_releases_word_still_keeps_dispatchs_next_correction_from_the_report(
        Current.InterfaceSuggestionStatus decided, string column, string word)
    {
        var connection = await OnAsync();
        AsAdmin();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, Second);
        var first = await StoredSuggestionAsync();
        if (decided == Current.InterfaceSuggestionStatus.Rejected)
        {
            As(Supervisor);
            await Send(new RejectSuggestionCommand(first.Id, first.Revision, Current.InterfaceSuggestionRejection.ReportStands));
        }
        else
        {
            await MakeDraftsAsync();
            Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
            As(Supervisor);
            await Send(new UndoSuggestionCommand(first.Id));
        }
        // Dispatch's next word is due when the software is rolled back, and the decision is stored in a word this release does not know.
        AsAdmin();
        await ImportAsync(connection, Second with { Seq = "3", Received = "12/20/2026 13:50" });
        Assert.Single(await StoredSuggestionsAsync(), s => s.DraftDueUtc is not null);
        await (column == "Kind"
            ? SqlAsync($"UPDATE \"InterfaceSuggestions\" SET \"Kind\" = {word} WHERE \"Id\" = {first.Id}")
            : SqlAsync($"UPDATE \"InterfaceSuggestions\" SET \"Status\" = {word} WHERE \"Id\" = {first.Id}"));

        Assert.Equal(1, await MakeDraftsAsync());

        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
        var waiting = Assert.Single(await StoredSuggestionsAsync(), s => s.Id != first.Id);
        Assert.Equal((Current.InterfaceSuggestionStatus.Waiting, Current.InterfaceNoDraftReason.DecidedBefore), (waiting.Status, waiting.Reason));
    }

    [Fact]
    public async Task Corrections_a_later_release_wrote_as_a_kind_of_its_own_count_toward_the_three_in_a_day()
    {
        var connection = await OnAsync();
        AsAdmin();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        foreach (var (seq, received) in new[] { ("2", "12/20/2026 13:45"), ("3", "12/20/2026 13:40"), ("4", "12/20/2026 13:35") })
        {
            await ImportAsync(connection, First with { Seq = seq, Received = received });
            Assert.Equal(1, await MakeDraftsAsync());
        }
        var held = (await ReportAsync(report)).ReportedOnUtc;
        await ImportAsync(connection, First with { Seq = "5", Received = "12/20/2026 13:45" });
        await using (var db = CreateDb())
            Assert.Equal(3, await db.Database.ExecuteSqlRawAsync("UPDATE \"InterfaceSuggestions\" SET \"Kind\" = 'TimeOfReport' WHERE \"Status\" = 'Accepted'"));

        Assert.Equal(1, await MakeDraftsAsync());

        Assert.Equal(held, (await ReportAsync(report)).ReportedOnUtc);
        Assert.Equal(Current.InterfaceNoDraftReason.CorrectedOften,
            Assert.Single(await StoredSuggestionsAsync(), s => s.Status == Current.InterfaceSuggestionStatus.Waiting).Reason);
    }

    [Fact]
    public async Task A_rejection_or_a_refusal_a_later_release_named_is_shown_as_another_reason_and_not_written_back()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        await ImportAsync(connection, First with { Dispo = "RPT" });
        var suggestion = await StoredSuggestionAsync();
        As(Supervisor);
        await Send(new RejectSuggestionCommand(suggestion.Id, 1, Current.InterfaceSuggestionRejection.NoReportNeeded));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"InterfaceSuggestions\" SET \"Rejection\" = 'HandledByPhone', \"LastRefusal\" = 'HeldForTrial' WHERE \"Id\" = {0}", suggestion.Id));

        var listed = Assert.Single((await QueueAsync(SuggestionQueueView.Rejected)).Items);
        Assert.Equal(Current.InterfaceSuggestionRejection.AnotherReason, listed.Rejection);

        // Something else of the row is saved here: the two names stay as the later release wrote them.
        await using (var db = CreateDb())
        {
            var stored = await db.InterfaceSuggestions.IgnoreQueryFilters().SingleAsync(s => s.Id == suggestion.Id);
            Assert.Equal((Current.InterfaceSuggestionRejection.AnotherReason, Current.InterfaceSuggestionRefusal.AnotherReason), (stored.Rejection, stored.LastRefusal));
            db.Entry(stored).Property(x => x.DraftTries).CurrentValue = 2;
            await db.SaveChangesAsync();
        }
        Assert.Equal("HandledByPhone", await TextAsync("InterfaceSuggestions", "Rejection", suggestion.Id));
        Assert.Equal("HeldForTrial", await TextAsync("InterfaceSuggestions", "LastRefusal", suggestion.Id));
    }

    [Fact]
    public async Task A_source_row_that_names_a_field_of_a_later_release_is_listed_and_its_undo_is_refused_here()
    {
        var connection = await OnAsync();
        AsAdmin();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
        Guid sourceId;
        string json;
        await using (var db = CreateDb())
        {
            var source = await db.InterfaceRecordSources.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => !s.MadeRecord);
            sourceId = source.Id;
            json = source.ChangesJson.Replace("\"ReportedOn\"", "\"PlaceAsText\"", StringComparison.Ordinal);
            Assert.NotEqual(source.ChangesJson, json);
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE \"InterfaceRecordSources\" SET \"ChangesJson\" = {0} WHERE \"Id\" = {1}", json, sourceId));
        }

        await using (var db = CreateDb())
        {
            var source = await db.InterfaceRecordSources.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == sourceId);
            Assert.True(source.HasUnknownField);
            Assert.Equal(Current.InterfaceReportField.Unknown, Assert.Single(source.Changes).Field);
        }
        // The pages that list what a report took from dispatch still open.
        As(Supervisor);
        Assert.NotEmpty((await QueueAsync(SuggestionQueueView.Accepted)).Items);
        var change = Assert.Single(await StoredSuggestionsAsync(), s => s.Kind == Current.InterfaceSuggestionKind.ReportChange);
        Assert.Equal(InterfaceRecordSource.NewerReleaseCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new UndoSuggestionCommand(change.Id)))).Code);

        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
        Assert.Equal(json, await TextAsync("InterfaceRecordSources", "ChangesJson", sourceId));
        Assert.Equal(Current.InterfaceSuggestionStatus.Accepted, (await StoredSuggestionsAsync()).Single(s => s.Id == change.Id).Status);
    }
}
