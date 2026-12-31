using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// Undoing an accept (roadmap 1G.0, D16), through the ordinary commands as the person undoing: a change is put back while its fields
/// hold what it wrote and the report is not approved; a report it made is deleted while it is a draft nothing was added to.
/// </summary>
public sealed class UndoSuggestionTests : SuggestionHarness
{
    private static readonly DateTime Taken = new(2026, 12, 20, 20, 5, 0), Corrected = new(2026, 12, 20, 19, 45, 0);

    /// <summary>A report of the officer's whose time and place the supervisor accepted a change of.</summary>
    private async Task<(Guid Report, Guid Suggestion, Guid Oak, Guid Elm)> ChangedAsync()
    {
        var oak = await CreateLocationAsync("Oak", "Plano");
        var elm = await CreateLocationAsync("Elm", "Plano");
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0001") { Seq = "1" });
        var report = await StartAsync(Officer, "26-0001", oak);
        AsAdmin();
        await ImportAsync(connection, new Row("26-0001") { Seq = "2", Received = "12/20/2026 13:45", Address = "700 Elm St" });
        As(Supervisor);
        var suggestion = await StoredSuggestionAsync();
        await AcceptAsync(suggestion.Id, new SuggestedReportValues(LocationId: elm));
        return (report, suggestion.Id, oak, elm);
    }

    /// <summary>A draft the supervisor made by accepting a suggestion.</summary>
    private async Task<(Guid Report, Guid Suggestion)> MadeAsync()
    {
        await ImportAsync(await DispatchAsync(), Needed("26-0001"));
        As(Supervisor);
        var suggestion = await StoredSuggestionAsync();
        return ((await AcceptAsync(suggestion.Id)).IncidentId, suggestion.Id);
    }

    private async Task SaveAsync(Guid report, Func<IncidentDetails, IncidentDetails> details, DateTime? reportedOn = null)
    {
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, details(shown.Details), shown.LocationId, ExpectedVersion: shown.Version,
            When: new IncidentWhen(null, reportedOn ?? shown.ReportedOn)));
    }

    private async Task RefusedAsync(string code, Guid suggestion)
    {
        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Send(new UndoSuggestionCommand(suggestion)))).Code);
        Assert.Contains((await StoredSuggestionsAsync()), s => s.Id == suggestion && s.Status == InterfaceSuggestionStatus.Accepted);
    }

    [Fact]
    public async Task A_change_is_put_back_and_what_was_written_since_stays()
    {
        var (report, suggestion, oak, elm) = await ChangedAsync();
        Assert.Equal((Corrected, elm), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).LocationId));
        As(Officer);
        await SaveAsync(report, d => d with { Description = "Bicycle taken from the porch." });

        AsAdmin();
        await Send(new UndoSuggestionCommand(suggestion));

        var after = await ReportAsync(report);
        Assert.Equal((Taken, oak, "Bicycle taken from the porch.", UserA, false), (after.ReportedOnUtc, after.LocationId, after.Description, after.ModifiedBy, after.IsLocked));
        var stored = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Undone, UserA, Now, Supervisor), (stored.Status, stored.UndoneByUserId!.Value, stored.UndoneUtc!.Value, stored.AnsweredByUserId!.Value));
        var source = Assert.Single((await Send(new GetIncidentSourcesQuery(report)))!);
        Assert.Equal(("Sol Supervisor", "Avery Admin", Now), (source.AcceptedBy, source.UndoneBy, source.UndoneUtc));
        await using var db = CreateDb();
        Assert.Contains("Accepting a suggestion from an interface connection undone: reported on, location.",
            await HistoryAsync(report, UserA));

        // Once only, and it does not come back by itself.
        Assert.Equal("interface.suggestion.not-accepted", (await Assert.ThrowsAsync<DomainException>(() => Send(new UndoSuggestionCommand(suggestion)))).Code);
        Assert.Empty((await QueueAsync()).Items);
        Assert.Single((await QueueAsync(SuggestionQueueView.Undone)).Items);
    }

    [Fact]
    public async Task A_change_one_of_whose_fields_was_changed_since_is_not_undone()
    {
        var (report, suggestion, _, elm) = await ChangedAsync();
        As(Officer);
        var written = new DateTime(2026, 12, 20, 19, 50, 0, DateTimeKind.Utc);
        await SaveAsync(report, d => d, written);

        As(Supervisor);
        await RefusedAsync(UndoSuggestionHandler.ChangedSinceCode, suggestion);
        Assert.Equal((written, elm), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).LocationId));

        // Put back by hand to what the accept wrote, it is again what the accept wrote.
        As(Officer);
        await SaveAsync(report, d => d, DateTime.SpecifyKind(Corrected, DateTimeKind.Utc));
        As(Supervisor);
        await Send(new UndoSuggestionCommand(suggestion));
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task A_change_is_not_undone_while_the_report_is_reviewed_nor_once_it_is_approved_an_amendment_open_or_not()
    {
        var (report, suggestion, _, _) = await ChangedAsync();
        As(Officer);
        var review = await SubmitAsync(report);

        AsAdmin();
        await RefusedAsync("incident.review.pending", suggestion);
        await Send(new ApproveIncidentReportCommand(report, review));
        await RefusedAsync(UndoSuggestionHandler.ApprovedCode, suggestion);
        await Send(new StartIncidentAmendmentCommand(report, "Dispatch was right the first time."));
        await RefusedAsync(UndoSuggestionHandler.ApprovedCode, suggestion);
        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task A_change_is_not_undone_once_the_report_was_approved_with_it_even_when_it_is_returned_after_an_amendment()
    {
        var (report, suggestion, _, _) = await ChangedAsync();
        As(Officer);
        var review = await SubmitAsync(report);
        AsAdmin();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.ReportAmendmentMode, "RequiresReapproval"));
            await db.SaveChangesAsync();
        }
        Time.Advance(TimeSpan.FromMinutes(5));
        await Send(new ApproveIncidentReportCommand(report, review));
        As(Officer);
        await Send(new StartIncidentAmendmentCommand(report, "Say what was taken."));
        await SaveAsync(report, d => d with { Description = "Amended." });
        var again = await Send(new SubmitIncidentForReviewCommand(report));
        AsAdmin();
        await Send(new ReturnIncidentReportCommand(report, again, "Say more."));
        Assert.Equal(ReviewStatuses.Returned, (await ReportAsync(report)).ReviewStatus);

        await RefusedAsync(UndoSuggestionHandler.ApprovedCode, suggestion);
        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task A_change_is_not_undone_onto_a_place_deleted_since()
    {
        var (report, suggestion, oak, elm) = await ChangedAsync();
        await using (var db = CreateDb())
        {
            (await db.Locations.SingleAsync(l => l.Id == oak)).SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        AsAdmin();
        await RefusedAsync(UndoSuggestionHandler.PlaceGoneCode, suggestion);
        Assert.Equal(elm, (await ReportAsync(report)).LocationId);
    }

    [Fact]
    public async Task A_change_is_undone_by_who_may_not_read_locations()
    {
        var (report, suggestion, oak, _) = await ChangedAsync();
        // The place is the one the report had, not one they choose from the location index.
        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.LocationRead).ToHashSet());

        await Send(new UndoSuggestionCommand(suggestion));

        Assert.Equal((Taken, (Guid?)oak), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).LocationId));
    }

    [Fact]
    public async Task A_draft_only_renumbered_since_is_deleted_all_the_same()
    {
        var (report, suggestion) = await MadeAsync();
        AsAdmin();
        await Send(new CorrectIncidentNumberCommand(report, "26-777777", "The number was given out already."));

        await Send(new UndoSuggestionCommand(suggestion));
        Assert.True((await ReportAsync(report)).IsDeleted);
    }

    [Fact]
    public async Task A_change_is_not_undone_under_another_users_lock_nor_by_who_may_not_write_the_report()
    {
        var (report, suggestion, _, _) = await ChangedAsync();
        As(Officer);
        await OpenAsync(report);
        await Send(new AcquireIncidentLockCommand(report));

        As(Supervisor);
        await RefusedAsync("record.locked", suggestion);
        ActWith(new HashSet<string> { Permissions.InterfaceReview, Permissions.CallRead, Permissions.IncidentRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UndoSuggestionCommand(suggestion)));
        Assert.Equal((Corrected, (Guid?)Officer), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).LockedByUserId));
        Assert.Equal(InterfaceSuggestionStatus.Accepted, (await StoredSuggestionAsync()).Status);
    }

    [Fact]
    public async Task A_draft_it_made_is_deleted_as_any_draft_is_and_can_be_restored_as_any()
    {
        var (report, suggestion) = await MadeAsync();
        // Its deletion is the incident's own: it takes that permission.
        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentDelete).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UndoSuggestionCommand(suggestion)));
        Assert.False((await ReportAsync(report)).IsDeleted);

        AsAdmin();
        await Send(new UndoSuggestionCommand(suggestion));

        Assert.True((await ReportAsync(report)).IsDeleted);
        Assert.Equal(InterfaceSuggestionStatus.Undone, (await StoredSuggestionAsync()).Status);
        // The call needs a report again, but this suggestion was answered: it does not come back by itself.
        Assert.Empty((await QueueAsync()).Items);
        var undone = Assert.Single((await QueueAsync(SuggestionQueueView.Undone)).Items);
        Assert.Equal(((Guid?)null, "Avery Admin"), (undone.IncidentId, undone.UndoneBy));
        await using var db = CreateDb();
        Assert.Equal(UserA, (await db.InterfaceRecordSources.SingleAsync()).UndoneByUserId);
    }

    [Fact]
    public async Task A_draft_deleted_already_has_nothing_to_undo()
    {
        var (report, suggestion) = await MadeAsync();
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(report));

        Assert.Equal("Incident not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UndoSuggestionCommand(suggestion)))).Message);
    }

    public static TheoryData<string> Additions => ["opened", "saved", "narrative", "arrest", "footage", "evidence hold", "restriction", "other call", "lookup"];

    [Theory]
    [MemberData(nameof(Additions))]
    public async Task A_draft_something_was_added_to_is_not_deleted(string added)
    {
        var (report, suggestion) = await MadeAsync();
        switch (added)
        {
            case "opened":
                await OpenAsync(report);
                break;
            case "saved":
                await SaveAsync(report, d => d with { Description = "Now written." });
                break;
            case "narrative":
                await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report, "Initial", "The porch was empty."));
                break;
            case "arrest":
                await using (var db = CreateDb())
                {
                    var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, null, new DateTime(2026, 12, 20, 15, 0, 0), "AR-26-1");
                    db.Arrests.Add(arrest);
                    db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, report, arrest.Id, Officer));
                    await db.SaveChangesAsync();
                }
                break;
            case "footage":
                await using (var db = CreateDb())
                {
                    db.DigitalEvidenceReferences.Add(DigitalEvidenceReference.Add(
                        JurisdictionId, AgencyA, report, "BodyWornCamera", "AX-1", "Arrest", Now.AddDays(-1), null, Officer, Now));
                    await db.SaveChangesAsync();
                }
                break;
            case "evidence hold":
                await using (var db = CreateDb())
                {
                    db.EvidenceHolds.Add(EvidenceHold.OnReport(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, report,
                        new EvidenceHoldTerms(Modules.Records.Domain.Evidence.EvidenceHoldReason.LegalHold, null, null, null), new EvidencePerson(Officer, "Officer Lane", null), Now));
                    await db.SaveChangesAsync();
                }
                break;
            case "restriction":
                await RestrictAsync(report);
                break;
            case "lookup":
                await using (var db = CreateDb())
                {
                    db.Lookups.Add(Lookup.Ask(
                        new LookupAsking(Guid.NewGuid(), JurisdictionId, AgencyA, Officer, LookupKind.Vehicle, 1, AuditSubjects.Incident, report, null, null, Now),
                        new LookupSending(Guid.NewGuid(), "switch", "TX0430100", "TX-A100", "AR.1"), [1], [], [("national", "NCIC")]));
                    await db.SaveChangesAsync();
                }
                break;
            case "other call":
                await using (var db = CreateDb())
                {
                    var call = await db.CallsForService.IgnoreQueryFilters().SingleAsync();
                    var incident = await db.Incidents.SingleAsync(i => i.Id == report);
                    var other = CallForService.Receive(JurisdictionId, AgencyA, call.ConnectionId, 1,
                        new CallForServiceDetails { CallNumber = "26-0999", CallReceivedUtc = call.CallReceivedUtc, TypeReceived = "THEFT", TypeReceivedKey = call.TypeReceivedKey },
                        new CallUpdateStamp(null, null, Now, 0), Now);
                    db.CallsForService.Add(other);
                    db.CallIncidentLinks.Add(new CallIncidentLink(other, incident, Officer, Now));
                    await db.SaveChangesAsync();
                }
                break;
        }

        As(Supervisor);
        await RefusedAsync(UndoSuggestionHandler.AddedToCode, suggestion);
        Assert.False((await ReportAsync(report)).IsDeleted);
    }
}
