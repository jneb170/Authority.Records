using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Entities.Interfaces;
using Pr22 = Infrastructure.IntegrationTests.Suggestions.ImagePr22;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The image of PR 22 on what this release writes (roadmap 1G.0 PR 23, automatic acceptance A26 and A27): a rollback puts it back on a
/// rule on trial, a connection stopped for any reason there is, and suggestions that have decisions it knows no table for. Proved with
/// a frozen copy of its model at its merge commit (<see cref="Pr22.ImagePr22Db"/>), with the readers by which that image decides
/// whether to accept, never with a reader written for the test.
/// </summary>
public sealed class ImagePr22ReadsTests : AcceptanceStopHarness
{
    /// <summary>The database as the image of PR 22 reads it.</summary>
    private Pr22.ImagePr22Db Image()
    {
        using var db = CreateDb();
        return new Pr22.ImagePr22Db(new DbContextOptionsBuilder<Pr22.ImagePr22Db>().UseSqlite(db.Database.GetDbConnection()).Options);
    }

    private async Task<(bool Drafts, bool Corrections)> ItAcceptsAsync(InterfaceConnection connection)
    {
        await using var image = Image();
        return (await image.AcceptsAsync(connection.Id, connection.AgencyId, InterfaceAcceptanceKinds.ReportDraft),
            await image.AcceptsAsync(connection.Id, connection.AgencyId, InterfaceAcceptanceKinds.ReportCorrection));
    }

    [Fact]
    public async Task It_reads_a_trial_as_off_and_the_suggestion_a_trial_decided_about_and_what_it_deletes_takes_the_decision()
    {
        var connection = await DispatchAsync();
        await PositionAsync(connection, InterfaceAcceptanceKinds.ReportDraft, InterfaceAcceptancePosition.Trial);
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        await SystemSendsAsync(connection, Call(1));
        var decision = Assert.Single(await DecisionsAsync());
        Assert.Equal((InterfaceAcceptanceOutcomes.WouldAccept, nameof(InterfaceAcceptancePosition.Trial)), (decision.Outcome, decision.Position));

        await using (var image = Image())
        {
            // The rule on trial is a rule that accepts nothing there; the kind beside it, on, is still on.
            var rules = await image.Rules.AsNoTracking().Where(r => r.ConnectionId == connection.Id).ToListAsync();
            Assert.Equal(
                [(InterfaceAcceptanceKinds.ReportCorrection, Pr22.InterfaceAcceptancePosition.On, true), (InterfaceAcceptanceKinds.ReportDraft, Pr22.InterfaceAcceptancePosition.Trial, false)],
                rules.OrderBy(r => r.Kind, StringComparer.Ordinal).Select(r => (r.Kind, r.PositionNow, r.IsOn)));
            Assert.Equal((false, true), await ItAcceptsAsync(connection));

            // The suggestion the trial decided about waits there as any other: every name on it is one that image stores itself.
            var suggestion = Assert.Single(await image.Suggestions.AsNoTracking().ToListAsync());
            Assert.Equal(
                (decision.SuggestionId, Pr22.InterfaceSuggestionKind.NewReport, Pr22.InterfaceSuggestionStatus.Waiting, null, null, null, null),
                (suggestion.Id, suggestion.Kind, suggestion.Status, suggestion.Rejection, suggestion.LastRefusal, suggestion.NoDraftReason, suggestion.LeftReason));

            // That image deletes a suggestion with its call (the agency's own period) and knows no table of decisions: the database
            // takes the decision with it, so the delete is not refused there.
            Assert.Equal(1, await image.Suggestions.Where(s => s.Id == suggestion.Id).ExecuteDeleteAsync());
        }
        Assert.Empty(await DecisionsAsync());
    }

    [Fact]
    public async Task It_honours_a_stop_for_every_reason_there_is_and_accepts_again_once_a_person_started_it_here()
    {
        var connection = await DispatchAsync();
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportDraft);
        await RuleAsync(connection, InterfaceAcceptanceKinds.ReportCorrection);
        Assert.Equal((true, true), await ItAcceptsAsync(connection));

        foreach (var reason in InterfaceAcceptanceStopReasons.All)
        {
            AsAdmin();
            await using (var db = CreateDb())
            {
                var stored = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connection.Id);
                var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters().Where(r => r.ConnectionId == connection.Id).ToListAsync();
                Assert.True(stored.StopAcceptance(rules, reason, "a limit was reached", Time.GetUtcNow().UtcDateTime));
                await db.SaveChangesAsync();
            }

            await using (var image = Image())
            {
                // Its own converter reads the connection (the status is a name it fails on when it does not know it), and finds it stopped.
                var read = await image.Connections.AsNoTracking().SingleAsync(c => c.Id == connection.Id);
                Assert.Equal(
                    (Pr22.InterfaceConnectionStatus.Live, true, reason, false),
                    (read.Status, read.AcceptanceIsStopped, read.AcceptanceStopReason, read.AcceptsAutomatically));
            }
            Assert.Equal((false, false), await ItAcceptsAsync(connection));

            AsAdmin();
            await Send(new ResumeInterfaceAcceptanceCommand(connection.Id, InterfaceAcceptanceResumeReasons.CauseFixed));
            Assert.Equal((true, true), await ItAcceptsAsync(connection));
        }
    }

    [Fact]
    public async Task It_reads_every_suggestion_and_rule_of_a_connection_the_hours_limit_stopped()
    {
        var connection = await StoppedByTheHourAsync();
        var decisions = await DecisionsAsync();
        Assert.Equal(6, decisions.Count);

        await using var image = Image();
        var suggestions = await image.Suggestions.AsNoTracking().Where(s => s.ConnectionId == connection.Id).ToListAsync();
        // Five drafts made and the sixth call waiting, each with a decision of this release beside it; none in a status it left out.
        Assert.Equal(
            [(Pr22.InterfaceSuggestionStatus.Waiting, 1), (Pr22.InterfaceSuggestionStatus.Accepted, 5)],
            suggestions.GroupBy(s => s.Status).OrderBy(g => g.Key).Select(g => (g.Key, g.Count())));
        Assert.All(suggestions, s => Assert.Equal(Pr22.InterfaceSuggestionKind.NewReport, s.Kind));
        Assert.Equal(decisions.Select(d => d.SuggestionId).Order(), suggestions.Select(s => s.Id).Order());
        Assert.True((await image.Connections.AsNoTracking().SingleAsync(c => c.Id == connection.Id)).AcceptanceIsStopped);
        Assert.Equal((false, false), await ItAcceptsAsync(connection));
    }
}
