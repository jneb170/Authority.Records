using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Entities.Interfaces;
using Pr23 = Infrastructure.IntegrationTests.Suggestions.ImagePr23;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The image of PR 23's first part on what this release writes (roadmap 1G.0 PR 23, second part, automatic acceptance A26 and A27): a rollback puts it back on
/// batches it knows no table for. It reads every suggestion and decision of them, and takes up nothing that waits for its count. Proved with a frozen copy of its
/// model and of the two readers by which it decides (<see cref="Pr23.ImagePr23Db"/>), never with a reader written for the test.
/// </summary>
public sealed class ImagePr23ReadsTests : AcceptanceBatchHarness
{
    private Pr23.ImagePr23Db Image()
    {
        using var db = CreateDb();
        return new Pr23.ImagePr23Db(new DbContextOptionsBuilder<Pr23.ImagePr23Db>().UseSqlite(db.Database.GetDbConnection()).Options);
    }

    private async Task<List<Guid>> ItTakesUpAsync()
    {
        await using var image = Image();
        return await image.DueAsync(Now, InterfaceSuggestion.AcceptTimeout);
    }

    [Fact]
    public async Task It_takes_up_nothing_of_a_file_that_waits_for_its_count_and_reads_what_was_decided_of_it()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var id = await UploadAsync(connection, [.. Calls(4), Call(5) with { Badge = "" }]);

        // Its engine would accept this kind here, and nothing of the file is asked of it.
        await using (var image = Image())
            Assert.True(await image.AcceptsAsync(connection.Id, connection.AgencyId, InterfaceAcceptanceKinds.ReportDraft));
        Assert.Empty(await ItTakesUpAsync());

        await using (var image = Image())
        {
            var suggestions = await image.Suggestions.AsNoTracking().ToListAsync();
            Assert.Equal(5, suggestions.Count);
            Assert.All(suggestions, s => Assert.Equal((Pr23.InterfaceSuggestionKind.NewReport, Pr23.InterfaceSuggestionStatus.Waiting, false), (s.Kind, s.Status, s.AskedLive)));
            Assert.Equal(Pr23.InterfaceNoDraftReason.OfficerNotMatched, Assert.Single(suggestions, s => s.NoDraftReason is not null).NoDraftReason);
            var decisions = await image.Decisions.AsNoTracking().ToListAsync();
            Assert.Equal(5, decisions.Count);
            Assert.All(decisions, d => Assert.Equal((id, "On"), (d.BatchId, d.Position)));
            Assert.Equal(4, decisions.Count(d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept));
        }
    }

    [Fact]
    public async Task What_a_person_confirmed_it_may_take_up_and_no_more()
    {
        var connection = await DraftsOnAskingAboveAsync(2);
        var confirmed = await UploadAsync(connection, Calls(3));
        await UploadAsync(connection, Calls(3, from: 10));
        AsAdmin();
        await Send(new ConfirmInterfaceFileCountCommand(confirmed, 3, 0));

        var takes = await ItTakesUpAsync();

        Assert.Equal((await StoredSuggestionsAsync()).Where(s => s.AcceptanceBatchId == confirmed).Select(s => s.Id).Order(), takes.Order());
    }

    [Fact]
    public async Task What_a_stop_left_it_leaves_after_acceptance_was_started_again_here()
    {
        var connection = await StoppedByTheHourAsync();
        AsAdmin();
        await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.VolumeWasRight));

        await using (var image = Image())
        {
            Assert.True(await image.AcceptsAsync(connection.Id, connection.AgencyId, InterfaceAcceptanceKinds.ReportDraft));
            Assert.Equal(Pr23.InterfaceConnectionStatus.Live, (await image.Connections.AsNoTracking().SingleAsync(c => c.Id == connection.Id)).Status);
        }
        Assert.Empty(await ItTakesUpAsync());
    }
}
