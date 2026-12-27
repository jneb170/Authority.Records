using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Records' check of an approved incident report (post-MVP item 14, <c>Documents/specs/records-review.md</c>), end to end
/// through the real handlers, authorization, the save-time freeze and audit. Every state is asserted three ways at once
/// (<see cref="StandsAsync"/>): the report's own reading, the two lists and the mark, so the query and the reading of
/// <c>RecordsCheckDue</c> cannot drift apart.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid OtherClerk = Guid.NewGuid();

    private void ActAsClerk() => ActAs(Clerk, AgencyA, RoleNames.Records);

    /// <summary>The check on, from a day long before any report here was approved.</summary>
    private Task RecordsCheckOnAsync() => SetAsync(ConfigurationKeys.RecordsReviewFrom, "2020-01-01");

    /// <summary>
    /// The report stands at <paramref name="state"/> for a records clerk, by its own reading, by both lists and by the mark
    /// the NIBRS queue and the release page carry. Leaves the clerk acting.
    /// </summary>
    private async Task<IncidentRecordsCheckDto> StandsAsync(Guid incidentId, string state)
    {
        ActAsClerk();
        var check = await Send(new GetIncidentRecordsCheckQuery(incidentId));
        Assert.Equal(state, check.State);

        var toCheck = await Send(new GetReportsForRecordsCheckQuery(RecordsCheckLists.ToCheck, PageSize: 200));
        var withOfficer = await Send(new GetReportsForRecordsCheckQuery(RecordsCheckLists.WithOfficer, PageSize: 200));
        Assert.Equal(state == RecordsCheckStates.Due && !check.BeingChanged, toCheck.Items.Any(i => i.IncidentId == incidentId));
        Assert.Equal(state == RecordsCheckStates.WithOfficer, withOfficer.Items.Any(i => i.IncidentId == incidentId));
        Assert.Equal((toCheck.TotalCount, withOfficer.TotalCount), (withOfficer.ToCheckCount, toCheck.WithOfficerCount));

        await using var db = CreateDb();
        var marks = await RecordsCheckMarks.ForAsync(db, AgencyA, [incidentId], TimeProvider.System, CancellationToken.None);
        Assert.Equal(
            state is RecordsCheckStates.Due or RecordsCheckStates.WithOfficer ? state : null,
            marks.GetValueOrDefault(incidentId)?.State);
        return check;
    }

    private async Task CheckAsync(Guid incidentId)
    {
        ActAsClerk();
        var check = await Send(new GetIncidentRecordsCheckQuery(incidentId));
        await Send(new CheckIncidentForRecordsCommand(incidentId, check.BasisUtc!.Value, check.Last?.Id));
    }

    /// <summary>The acting user answers the send-back their page shows.</summary>
    private async Task AnswerAsync(Guid incidentId, string answer, string note)
    {
        var check = await Send(new GetIncidentRecordsCheckQuery(incidentId));
        await Send(new AnswerRecordsCheckCommand(incidentId, answer, note, check.Last?.Id));
    }

    private async Task SendBackAsync(Guid incidentId, string note = "The victim's date of birth is missing.")
    {
        ActAsClerk();
        var check = await Send(new GetIncidentRecordsCheckQuery(incidentId));
        await Send(new SendIncidentBackFromRecordsCommand(incidentId, check.BasisUtc!.Value, note, check.Last?.Id));
    }

    /// <summary>The acting user amends the approved report: says why, changes its description and lets go of it.</summary>
    private async Task AmendAsync(Incident incident, string description, bool release = true)
    {
        await Send(new StartIncidentAmendmentCommand(incident.Id, "Correct the wording."));
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, description)));
        if (release)
            await Send(new ReleaseIncidentLockCommand(incident.Id));
    }

    // ---- Nothing waits for the check, and nothing made from the report carries it ----

    [Fact]
    public async Task The_release_page_carries_the_mark_and_the_copy_and_the_NIBRS_reading_are_the_same_with_and_without_a_check()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        // A records clerk prepares the copy and reads the NIBRS section, as Records does.
        async Task<(ReleaseCopyDto Copy, string Nibrs)> ReadAsync(Guid copyId)
        {
            ActAsClerk();
            return ((await Send(new GetReleaseCopyQuery(copyId)))!, JsonSerializer.Serialize(await Send(new GetIncidentNibrsQuery(incident.Id))));
        }
        ActAsClerk();
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incident.Id]));
        var copy = await Send(new CreateReleaseCopyCommand(request.Id, incident.Id, ReleaseCopies.Report));

        var (due, nibrsDue) = await ReadAsync(copy);
        Assert.Equal((RecordsCheckStates.Due, (DateTime?)null), (due.RecordsCheckState, due.RecordsSentBackAtUtc));

        await SendBackAsync(incident.Id);
        var (sentBack, _) = await ReadAsync(copy);
        Assert.Equal(RecordsCheckStates.WithOfficer, sentBack.RecordsCheckState);
        Assert.NotNull(sentBack.RecordsSentBackAtUtc);

        await CheckAsync(incident.Id);
        var (done, nibrsDone) = await ReadAsync(copy);
        Assert.Null(done.RecordsCheckState);
        Assert.Null(done.RecordsSentBackAtUtc);

        // Nothing but the mark differs: the copy's content and version, and the report's NIBRS reading, are as they were.
        Assert.Equal(due.Version, done.Version);
        Assert.Equal(JsonSerializer.Serialize(due.Sections), JsonSerializer.Serialize(done.Sections));
        Assert.Equal((due.Undecided, due.Refusal), (done.Undecided, done.Refusal));
        Assert.Equal(nibrsDue, nibrsDone);

        // Off means off: no mark for a report that would be due.
        var other = await ApprovedAsync();
        ActAsClerk();
        var otherRequest = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The other report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [other.Id]));
        var otherCopy = await Send(new CreateReleaseCopyCommand(otherRequest.Id, other.Id, ReleaseCopies.Report));
        Assert.Equal(RecordsCheckStates.Due, (await Send(new GetReleaseCopyQuery(otherCopy)))!.RecordsCheckState);
        await SetAsync(ConfigurationKeys.RecordsReviewFrom, ConfigurationKeys.DefaultRecordsReviewFrom);
        ActAsClerk();
        Assert.Null((await Send(new GetReleaseCopyQuery(otherCopy)))!.RecordsCheckState);
    }

    /// <summary>No file is stored in these tests: the release copy's builder asks for the agency's logo and finds none.</summary>
    private sealed class NoStoredFiles : IMugshotStorageService
    {
        public Task<MugshotStorageSaveResult> SaveAsync(Guid jurisdictionId, Guid mugshotId, byte[] content, string fileName,
            string contentType, CancellationToken cancellationToken) =>
            Task.FromResult(new MugshotStorageSaveResult($"{jurisdictionId:N}/{mugshotId:N}", content.LongLength));

        public Task<Stream?> OpenReadAsync(string storagePath, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    // ---- Off, and what the check covers ----

    [Fact]
    public async Task Off_by_default_nothing_is_listed_marked_or_done()
    {
        var incident = await ApprovedAsync();

        ActAsClerk();
        var check = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        Assert.False(check.On);
        Assert.Equal(RecordsCheckStates.NotCovered, check.State);
        Assert.False(check.Actions.CanCheck);
        var list = await Send(new GetReportsForRecordsCheckQuery());
        Assert.False(list.On);
        Assert.Empty(list.Items);
        Assert.False((await Send(new GetReportsSentBackByRecordsToMeQuery())).On);
        Assert.Equal("records-review.off", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, DateTime.UtcNow))));
        Assert.Equal("records-review.off", await RefusedAsync(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, DateTime.UtcNow, "Note."))));

        await using var db = CreateDb();
        Assert.Empty(await RecordsCheckMarks.ForAsync(db, AgencyA, [incident.Id], TimeProvider.System, CancellationToken.None));
        Assert.False(await db.IncidentRecordsChecks.IgnoreQueryFilters().AnyAsync());
    }

    [Fact]
    public async Task An_approved_report_is_due_until_Records_checks_it_and_the_check_is_no_change_to_the_report()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        var before = await StoredAsync(incident.Id);
        int contributorsBefore;
        await using (var db = CreateDb())
            contributorsBefore = await db.IncidentContributors.CountAsync(c => c.IncidentId == incident.Id);

        var due = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal(before.ApprovedAtUtc, due.BasisUtc);
        Assert.Equal(RecordsCheckChangeKinds.Approved, Assert.Single(due.NewSinceLast).Kind);
        Assert.True(due.Actions.CanCheck);
        Assert.True(due.Actions.CanSendBack);
        Assert.False(due.Actions.CanAnswer);

        await CheckAsync(incident.Id);

        var done = await StandsAsync(incident.Id, RecordsCheckStates.Checked);
        Assert.Equal((RecordsCheckOutcomes.Checked, Clerk), (done.Last!.Outcome, done.Last.ByUserId));
        Assert.Empty(done.NewSinceLast);
        Assert.False(done.Actions.CanCheck);
        Assert.Equal("records-review.checked", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, done.BasisUtc!.Value))));

        // Sent back and answered too, the report itself never moves: its version, review, lock, amendments and contributors.
        await SendBackAsync(incident.Id);
        ActAsOfficer();
        await AnswerAsync(incident.Id, RecordsCheckAnswers.NothingToChange, "It was never given.");

        var after = await StoredAsync(incident.Id);
        Assert.Equal(
            (before.ModifiedBy, before.ModifiedAt, before.ContentVersion, before.ReviewStatus, before.Status, before.LockedByUserId, before.LockedAtUtc, before.ApprovedAtUtc),
            (after.ModifiedBy, after.ModifiedAt, after.ContentVersion, after.ReviewStatus, after.Status, after.LockedByUserId, after.LockedAtUtc, after.ApprovedAtUtc));
        Assert.Empty(after.Amendments);
        Assert.Equal(before.Reviews.Count, after.Reviews.Count);
        await using var check = CreateDb();
        Assert.Equal(contributorsBefore, await check.IncidentContributors.CountAsync(c => c.IncidentId == incident.Id));
        Assert.Equal(3, await check.IncidentRecordsChecks.CountAsync(c => c.IncidentId == incident.Id));
    }

    [Fact]
    public async Task A_draft_a_report_in_review_and_one_approved_before_the_day_are_not_covered()
    {
        await RecordsCheckOnAsync();
        var draft = await CreateDraftAsync(Officer);
        await StandsAsync(draft.Id, RecordsCheckStates.NotCovered);

        var (pending, reviewId) = await SubmittedAsync();
        await StandsAsync(pending.Id, RecordsCheckStates.NotCovered);
        ActAsClerk();
        Assert.Equal("records-review.not-covered", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(pending.Id, DateTime.UtcNow))));

        // Approved, but the agency starts checking on a later day: older reports are never listed.
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(pending.Id, reviewId));
        await SetAsync(ConfigurationKeys.RecordsReviewFrom, "2999-01-01");
        await StandsAsync(pending.Id, RecordsCheckStates.NotCovered);

        await RecordsCheckOnAsync();
        await StandsAsync(pending.Id, RecordsCheckStates.Due);
    }

    [Fact]
    public async Task A_closed_report_is_covered_and_an_archived_or_voided_one_is_not()
    {
        await RecordsCheckOnAsync();
        var closed = await ClosedReportAsync();
        await StandsAsync(closed.Id, RecordsCheckStates.Due);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.Admin);
        await Send(new ArchiveIncidentCommand(closed.Id));
        await StandsAsync(closed.Id, RecordsCheckStates.NotCovered);

        var voided = await ApprovedAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.Admin);
        await Send(new VoidIncidentCommand(voided.Id, "Duplicate of another report."));
        await StandsAsync(voided.Id, RecordsCheckStates.NotCovered);
    }

    [Fact]
    public async Task With_approval_of_incident_reports_off_nothing_is_ever_due()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, "None");
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();
        await Send(new OpenIncidentCommand(incident.Id));

        await StandsAsync(incident.Id, RecordsCheckStates.NotCovered);
    }

    // ---- Amendments ----

    [Fact]
    public async Task An_amendment_brings_the_report_back_when_it_changes_something_and_not_while_it_is_being_changed()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        // Taken for editing with a reason, nothing changed: still checked, though nobody can act on it meanwhile.
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incident.Id, "Correct the wording."));
        var open = await StandsAsync(incident.Id, RecordsCheckStates.Checked);
        Assert.True(open.BeingChanged);

        // Changed: due, but in no list and not to be checked while the officer still holds it.
        ActAsOfficer();
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary of a business, corrected")));
        var changing = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.True(changing.BeingChanged);
        Assert.False(changing.Actions.CanCheck);
        Assert.Equal("records-review.being-changed",
            await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, changing.BasisUtc!.Value))));

        ActAsOfficer();
        await Send(new ReleaseIncidentLockCommand(incident.Id));
        var due = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        var change = Assert.Single(due.NewSinceLast);
        Assert.Equal((RecordsCheckChangeKinds.Amended, Officer, "Correct the wording."), (change.Kind, change.ByUserId, change.Reason));

        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    [Fact]
    public async Task An_amendment_that_changed_nothing_never_makes_the_report_due()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incident.Id, "Opened by mistake."));
        await Send(new ReleaseIncidentLockCommand(incident.Id));

        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    [Fact]
    public async Task An_amendment_whose_lock_lapsed_is_listed_and_one_continued_after_a_check_brings_the_report_back()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        // The officer changes the report and closes the page: the lock is never released and the amendment never ends.
        ActAsOfficer();
        await AmendAsync(incident, "Burglary of a business, first correction", release: false);
        await using (var db = CreateDb())
        {
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.LockedAtUtc, DateTime.UtcNow.AddDays(-1)));
        }
        var lapsed = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.False(lapsed.BeingChanged);
        var stored = await StoredAsync(incident.Id);
        Assert.Null(Assert.Single(stored.Amendments).EndedAtUtc);

        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);

        // Days later the same person goes on in the same amendment: its first change is old, its last one is new.
        await using (var db = CreateDb())
        {
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.LockedAtUtc, DateTime.UtcNow));
        }
        ActAsOfficer();
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary of a business, second correction")));
        await Send(new ReleaseIncidentLockCommand(incident.Id));

        var again = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal(RecordsCheckChangeKinds.Amended, Assert.Single(again.NewSinceLast).Kind);
        var amendment = Assert.Single((await StoredAsync(incident.Id)).Amendments);
        Assert.True(amendment.LastChangedAtUtc > amendment.FirstChangedAtUtc);
    }

    [Fact]
    public async Task Where_an_amendment_needs_approval_again_the_report_is_due_when_it_is_approved_again()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        ActAsOfficer();
        await AmendAsync(incident, "Burglary of a business, corrected");
        await StandsAsync(incident.Id, RecordsCheckStates.NotCovered);

        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));

        var due = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Contains(due.NewSinceLast, c => c.Kind == RecordsCheckChangeKinds.Approved);
    }

    // ---- Supplements ----

    [Fact]
    public async Task A_supplement_brings_the_report_back_when_it_is_approved()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        ActAsSergeant();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Spoke to the witness again.", AsSupplement: true));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.AsNoTracking().Where(l => l.OwnerId == incident.Id && l.IsSupplement).Select(l => l.NarrativeId).SingleAsync();
        // Written and waiting for its own approval, it is not yet part of the record Records checks.
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
        ActAsSergeant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);

        ActAsLieutenant();
        await Send(new ApproveSupplementCommand(incident.Id, narrativeId, reviewId));

        var due = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal((RecordsCheckChangeKinds.SupplementApproved, Lieutenant), (Assert.Single(due.NewSinceLast).Kind, due.NewSinceLast[0].ByUserId));
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    [Fact]
    public async Task Where_supplements_need_no_approval_one_added_or_changed_brings_the_report_back()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        ActAsSergeant();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Spoke to the witness again.", AsSupplement: true));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.AsNoTracking().Where(l => l.OwnerId == incident.Id && l.IsSupplement).Select(l => l.NarrativeId).SingleAsync();
        var added = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.All(added.NewSinceLast, c => Assert.Equal(RecordsCheckChangeKinds.SupplementAdded, c.Kind));
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);

        ActAsSergeant();
        await EditSupplementAsync(narrativeId, "Spoke to the witness a third time.");
        var changed = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal(RecordsCheckChangeKinds.SupplementChanged, Assert.Single(changed.NewSinceLast).Kind);

        // Taking the supplement for editing and changing nothing is no change.
        await CheckAsync(incident.Id);
        ActAsSergeant();
        await Send(new Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock.AcquireNarrativeLockCommand(narrativeId));
        await Send(new Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock.ReleaseNarrativeLockCommand(narrativeId));
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    // ---- Sent back ----

    [Fact]
    public async Task Sent_back_the_report_stays_approved_goes_to_its_officer_with_the_note_and_returns_when_they_answer()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();

        ActAsClerk();
        var due = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SendIncidentBackFromRecordsCommand(incident.Id, due.BasisUtc!.Value, " ")));
        await SendBackAsync(incident.Id, "The victim's date of birth is missing.");

        var waiting = await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
        Assert.Equal("The victim's date of birth is missing.", waiting.Last!.Note);
        Assert.False(waiting.Actions.CanSendBack);
        Assert.True(waiting.Actions.CanCheck); // Records may take the request back.
        Assert.Equal("records-review.with-officer",
            await RefusedAsync(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, waiting.BasisUtc!.Value, "Again."))));
        Assert.Equal(ReviewStatuses.Approved, (await StoredAsync(incident.Id)).ReviewStatus);
        var listed = Assert.Single((await Send(new GetReportsForRecordsCheckQuery(RecordsCheckLists.WithOfficer))).Items, i => i.IncidentId == incident.Id);
        Assert.Equal((RecordsCheckOutcomes.SentBack, Clerk, "The victim's date of birth is missing."), (listed.LastOutcome, listed.LastByUserId, listed.LastNote));

        // Its officer has it on their own list, with the note. Nobody else does: not a colleague, not its approver.
        ActAsOfficer();
        var mine = Assert.Single((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);
        Assert.Equal((incident.Id, "The victim's date of birth is missing."), (mine.IncidentId, mine.LastNote));
        var asOfficer = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        Assert.True(asOfficer.Actions.CanAnswer);
        Assert.NotNull(asOfficer.Actions.HowToCorrect);
        Assert.False(asOfficer.Actions.CanCheck);
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Officer);
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);
        Assert.Equal("records-review.not-yours",
            await RefusedAsync(() => Send(new AnswerRecordsCheckCommand(incident.Id, RecordsCheckAnswers.Fixed, "Done."))));
        ActAsSergeant();
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);

        // A reader who neither checks nor answers sees that it was sent back, not what the note says.
        ActAs(Dispatcher, AgencyA, RoleNames.Analyst);
        var asReader = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        Assert.Equal(RecordsCheckStates.WithOfficer, asReader.State);
        Assert.Null(asReader.Last!.Note);
        Assert.True(asReader.Last.NoteHidden);

        ActAsOfficer();
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new AnswerRecordsCheckCommand(incident.Id, "Maybe", "Words.")));
        await AnswerAsync(incident.Id, RecordsCheckAnswers.NothingToChange, "The victim would not give it.");
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);
        Assert.Equal("records-review.not-with-officer",
            await RefusedAsync(() => Send(new AnswerRecordsCheckCommand(incident.Id, RecordsCheckAnswers.Fixed, "Again."))));

        var back = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal((RecordsCheckOutcomes.Answered, RecordsCheckAnswers.NothingToChange, "The victim would not give it."), (back.Last!.Outcome, back.Last.Answer, back.Last.Note));
        var row = Assert.Single((await Send(new GetReportsForRecordsCheckQuery())).Items, i => i.IncidentId == incident.Id);
        Assert.Equal(RecordsCheckDueReasons.Answered, row.DueReason);
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    [Fact]
    public async Task Sent_back_a_change_returns_the_report_by_itself_and_Records_may_take_a_request_back()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        var incident = await ApprovedAsync();

        // An amendment.
        await SendBackAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
        ActAsOfficer();
        await AmendAsync(incident, "Burglary of a business, corrected");
        var amended = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal(RecordsCheckDueReasons.Changed, Assert.Single((await Send(new GetReportsForRecordsCheckQuery())).Items, i => i.IncidentId == incident.Id).DueReason);
        Assert.False(amended.Actions.CanAnswer);
        ActAsOfficer();
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);

        // A supplement.
        await SendBackAsync(incident.Id, "Still no date of birth.");
        await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
        ActAsOfficer();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Her date of birth is 2 March 1990.", AsSupplement: true));
        await StandsAsync(incident.Id, RecordsCheckStates.Due);

        // Sent back once more, Records takes the request back by checking the report.
        await SendBackAsync(incident.Id, "One more thing.");
        await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
        ActAsOfficer();
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);

        // And a report already checked may still be sent back.
        await SendBackAsync(incident.Id, "On second thought.");
        await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
    }

    [Fact]
    public async Task A_check_made_on_an_older_reading_is_refused()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        var incident = await ApprovedAsync();
        ActAsClerk();
        var read = await Send(new GetIncidentRecordsCheckQuery(incident.Id));

        ActAsSergeant();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Spoke to the witness again.", AsSupplement: true));

        ActAsClerk();
        Assert.Equal("records-review.changed", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, read.BasisUtc!.Value))));
        Assert.Equal("records-review.changed",
            await RefusedAsync(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, read.BasisUtc!.Value, "Note."))));
        // A time no read gave, later than anything on the report, is refused as well: the basis is the read's own value.
        var never = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal("records-review.changed", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, never))));
        Assert.Equal("records-review.changed",
            await RefusedAsync(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, never, "Note."))));
        await using (var db = CreateDb())
            Assert.False(await db.IncidentRecordsChecks.AnyAsync(c => c.IncidentId == incident.Id));

        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    /// <summary>
    /// Two clerks work the same list, oldest first, so both may have the same report open. A step moves nothing on the report, so
    /// the basis alone cannot tell an older page from a new one: the latest step the page showed does.
    /// </summary>
    [Fact]
    public async Task A_step_from_a_page_read_before_a_colleagues_step_is_refused()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        ActAsClerk();
        var before = await Send(new GetIncidentRecordsCheckQuery(incident.Id));

        // A colleague sends it back; the first clerk's page still offers "Records checked".
        ActAs(OtherClerk, AgencyA, RoleNames.Records);
        await Send(new SendIncidentBackFromRecordsCommand(incident.Id, before.BasisUtc!.Value, "The victim's date of birth is missing.", before.Last?.Id));
        ActAsClerk();
        Assert.Equal("records-review.changed", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, before.BasisUtc!.Value, before.Last?.Id))));
        var first = await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
        Assert.Equal(before.BasisUtc, first.BasisUtc);

        // The officer answers: a clerk who has not read the answer neither checks the report nor sends it back again.
        ActAsOfficer();
        await AnswerAsync(incident.Id, RecordsCheckAnswers.NothingToChange, "She would not give it.");
        ActAsClerk();
        Assert.Equal("records-review.changed", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, first.BasisUtc!.Value, first.Last!.Id))));
        Assert.Equal("records-review.changed",
            await RefusedAsync(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, first.BasisUtc!.Value, "Ask her again.", first.Last!.Id))));

        // Sent back again with another note: the officer's page of the first note does not answer the second.
        await SendBackAsync(incident.Id, "The time it occurred is missing too.");
        ActAsOfficer();
        Assert.Equal("records-review.changed",
            await RefusedAsync(() => Send(new AnswerRecordsCheckCommand(incident.Id, RecordsCheckAnswers.Fixed, "Added.", first.Last!.Id))));
        Assert.Equal("records-review.changed", await RefusedAsync(() => Send(new AnswerRecordsCheckCommand(incident.Id, RecordsCheckAnswers.Fixed, "Added."))));
        await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer);
        await using (var db = CreateDb())
            Assert.Equal(3, await db.IncidentRecordsChecks.CountAsync(c => c.IncidentId == incident.Id));

        ActAsOfficer();
        await AnswerAsync(incident.Id, RecordsCheckAnswers.Fixed, "Added the time.");
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    /// <summary>What somebody else does between a step's reads and its save, once.</summary>
    private readonly BeforeAStepIsSaved _meanwhile = new();

    private sealed class BeforeAStepIsSaved : SaveChangesInterceptor
    {
        public Func<Task>? Work { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Work is { } once && eventData.Context!.ChangeTracker.Entries<IncidentRecordsCheck>().Any(e => e.State == EntityState.Added))
            {
                Work = null;
                await once();
            }
            return result;
        }
    }

    /// <summary>
    /// Two clerks at the same moment: each read the report before the other's step was saved, so neither page was out of
    /// date. The one saved second is refused and leaves nothing, so a check never overrides a send-back nobody saw.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_two_steps_taken_at_the_same_moment_the_second_is_refused(bool theCheckIsSecond)
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        ActAsClerk();
        var read = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        IRequest check = new CheckIncidentForRecordsCommand(incident.Id, read.BasisUtc!.Value, null);
        IRequest sendBack = new SendIncidentBackFromRecordsCommand(incident.Id, read.BasisUtc!.Value, "The victim's date of birth is missing.");

        _meanwhile.Work = async () =>
        {
            ActAs(OtherClerk, AgencyA, RoleNames.Records);
            await Send(theCheckIsSecond ? sendBack : check);
            ActAsClerk();
        };
        Assert.Equal("records-review.changed", await RefusedAsync(() => Send(theCheckIsSecond ? check : sendBack)));

        Assert.Null(_meanwhile.Work);
        var after = await StandsAsync(incident.Id, theCheckIsSecond ? RecordsCheckStates.WithOfficer : RecordsCheckStates.Checked);
        Assert.Equal(OtherClerk, Assert.Single(after.History).ByUserId);
        await using var db = CreateDb();
        Assert.Equal(1, (await db.IncidentRecordsChecks.SingleAsync(c => c.IncidentId == incident.Id)).StepNumber);
    }

    /// <summary>
    /// The writer of a supplement is not a writer of the report (specification, point 7): whoever in Records adds one may
    /// check the report with it, as whoever amends it may.
    /// </summary>
    [Fact]
    public async Task Whoever_adds_a_supplement_to_an_approved_report_may_check_it()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident); // a supplement needs no approval
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "The lab's report came in.", AsSupplement: true));

        var due = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.Equal((RecordsCheckChangeKinds.SupplementAdded, (Guid?)Clerk), (Assert.Single(due.NewSinceLast).Kind, due.NewSinceLast[0].ByUserId));
        Assert.True(due.Actions.CanCheck);
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    /// <summary>
    /// A closed report sent back is reopened to be corrected, and then is not approved, so the check does not cover it: whoever
    /// corrects it still reads what Records asked for, until it is approved again.
    /// </summary>
    [Fact]
    public async Task Reopened_for_the_correction_the_report_keeps_Records_note_until_it_is_approved_again()
    {
        await RecordsCheckOnAsync();
        var incident = await ClosedReportAsync();
        await SendBackAsync(incident.Id, "The victim's date of birth is missing.");
        Assert.False((await StandsAsync(incident.Id, RecordsCheckStates.WithOfficer)).BeingCorrected);

        ActAsSergeant();
        await Send(new ReopenIncidentCommand(incident.Id, "Records asked for a correction."));
        Assert.True((await StandsAsync(incident.Id, RecordsCheckStates.NotCovered)).BeingCorrected);
        ActAsOfficer();
        var reopened = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        Assert.True(reopened.BeingCorrected);
        Assert.Equal("The victim's date of birth is missing.", reopened.Last!.Note);
        Assert.False(reopened.Actions.CanAnswer);
        Assert.Equal("records-review.not-with-officer",
            await RefusedAsync(() => Send(new AnswerRecordsCheckCommand(incident.Id, RecordsCheckAnswers.Fixed, "Done.", reopened.Last.Id))));

        await Send(new AcquireIncidentLockCommand(incident.Id));
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary of a business, corrected")));
        await Send(new ReleaseIncidentLockCommand(incident.Id));
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        Assert.True((await Send(new GetIncidentRecordsCheckQuery(incident.Id))).BeingCorrected);
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));

        Assert.False((await StandsAsync(incident.Id, RecordsCheckStates.Due)).BeingCorrected);

        // A report that Records checked and that is reopened later is nobody's correction.
        await CheckAsync(incident.Id);
        ActAsOfficer();
        await Send(new CloseIncidentCommand(incident.Id));
        ActAsSergeant();
        await Send(new ReopenIncidentCommand(incident.Id, "A new lead."));
        Assert.False((await StandsAsync(incident.Id, RecordsCheckStates.NotCovered)).BeingCorrected);
    }

    // ---- Who may check ----

    [Fact]
    public async Task Its_writers_its_submitter_and_its_approver_do_not_check_it_but_see_it_listed_with_why()
    {
        await RecordsCheckOnAsync();
        // A colleague changes the draft before it is submitted: a writer who neither made nor submitted it.
        var colleague = Guid.NewGuid();
        var incident = await CreateDraftAsync(Officer);
        ActAs(colleague, AgencyA, RoleNames.Officer, RoleNames.Records);
        await Send(new AcquireIncidentLockCommand(incident.Id));
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary of a business, with the colleague's part")));
        await Send(new ReleaseIncidentLockCommand(incident.Id));
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        await using (var db = CreateDb())
            Assert.NotNull((await db.IncidentContributors.AsNoTracking().SingleAsync(c => c.IncidentId == incident.Id && c.UserId == colleague)).WroteAtUtc);

        foreach (var (user, roles, word) in new[]
                 {
                     (Officer, new[] { RoleNames.Officer, RoleNames.Records }, "wrote"),
                     (colleague, new[] { RoleNames.Officer, RoleNames.Records }, "wrote"),
                     (Sergeant, new[] { RoleNames.Supervisor, RoleNames.Records }, "approved"),
                 })
        {
            ActAs(user, AgencyA, roles);
            var check = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
            Assert.Equal(RecordsCheckStates.Due, check.State);
            Assert.False(check.Actions.CanCheck);
            Assert.False(check.Actions.CanSendBack);
            Assert.Contains(word, check.Actions.CannotCheckReason);
            Assert.Equal("records-review.own-report", await RefusedAsync(() => Send(new CheckIncidentForRecordsCommand(incident.Id, check.BasisUtc!.Value))));
            Assert.Equal("records-review.own-report",
                await RefusedAsync(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, check.BasisUtc!.Value, "Note."))));
            var row = Assert.Single((await Send(new GetReportsForRecordsCheckQuery())).Items, i => i.IncidentId == incident.Id);
            Assert.Contains(word, row.CannotCheckReason);
        }

        // Another clerk sees no reason and checks it.
        ActAs(OtherClerk, AgencyA, RoleNames.Records);
        Assert.Null(Assert.Single((await Send(new GetReportsForRecordsCheckQuery())).Items, i => i.IncidentId == incident.Id).CannotCheckReason);
        var free = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        await Send(new CheckIncidentForRecordsCommand(incident.Id, free.BasisUtc!.Value));
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    [Fact]
    public async Task Where_the_agency_allows_self_approval_a_writer_may_check_their_own_report()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);

        ActAs(Officer, AgencyA, RoleNames.Officer, RoleNames.Records);
        var check = await Send(new GetIncidentRecordsCheckQuery(incident.Id));
        Assert.True(check.Actions.CanCheck);
        await Send(new CheckIncidentForRecordsCommand(incident.Id, check.BasisUtc!.Value));

        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    [Fact]
    public async Task Records_corrects_a_report_by_an_amendment_and_the_same_person_then_checks_it()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);

        ActAsClerk();
        await AmendAsync(incident, "Burglary of a business, spelling corrected");
        var due = await StandsAsync(incident.Id, RecordsCheckStates.Due);
        Assert.True(due.Actions.CanCheck);
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);

        // The clerk is on the report as someone who changed it, but not as one of its writers.
        await using var db = CreateDb();
        var row = await db.IncidentContributors.AsNoTracking().SingleAsync(c => c.IncidentId == incident.Id && c.UserId == Clerk);
        Assert.Null(row.WroteAtUtc);
    }

    [Fact]
    public async Task Where_an_amendment_needs_approval_again_whoever_amended_the_report_is_still_not_one_of_its_writers()
    {
        await RecordsCheckOnAsync();
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var incident = await ApprovedAsync();

        // The clerk's first change sends the report back for approval; the second is saved while it waits for it.
        ActAsClerk();
        await AmendAsync(incident, "Burglary of a business, spelling corrected", release: false);
        Assert.Equal(ReviewStatuses.Amended, (await StoredAsync(incident.Id)).ReviewStatus);
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary of a business, spelling corrected twice")));
        await Send(new ReleaseIncidentLockCommand(incident.Id));
        await using (var db = CreateDb())
            Assert.Null((await db.IncidentContributors.AsNoTracking().SingleAsync(c => c.IncidentId == incident.Id && c.UserId == Clerk)).WroteAtUtc);

        // The officer submits it and it is approved again: the clerk who corrected it checks it.
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        Assert.True((await StandsAsync(incident.Id, RecordsCheckStates.Due)).Actions.CanCheck);
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }

    /// <summary>A report a court has sealed is on nobody's list and counted for nobody, but for whoever may open sealed records.</summary>
    [Fact]
    public async Task A_sealed_report_leaves_both_lists_their_counts_and_the_officers_own()
    {
        await RecordsCheckOnAsync();
        var due = await ApprovedAsync();
        var sentBack = await ApprovedAsync();
        await SendBackAsync(sentBack.Id);
        await using (var db = CreateDb())
        {
            foreach (var id in new[] { due.Id, sentBack.Id })
                db.Set<RestrictedRecord>().Add(RestrictedRecord.HeldForCourtOrder(id, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, DateTime.UtcNow));
            await db.SaveChangesAsync();
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordId == due.Id || r.RecordId == sentBack.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Restrictions, (int)RecordRestrictions.Sealed));
        }

        ActAsClerk();
        foreach (var list in RecordsCheckLists.All)
        {
            var read = await Send(new GetReportsForRecordsCheckQuery(list));
            Assert.Empty(read.Items);
            Assert.Empty(read.Officers);
            Assert.Equal((0, 0, 0), (read.TotalCount, read.ToCheckCount, read.WithOfficerCount));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIncidentRecordsCheckQuery(sentBack.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CheckIncidentForRecordsCommand(due.Id, DateTime.UtcNow)));
        ActAsOfficer();
        Assert.Empty((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);
    }

    [Fact]
    public async Task Without_the_permission_or_from_another_agency_nothing_is_listed_or_done()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        ActAsClerk();
        var basis = (await Send(new GetIncidentRecordsCheckQuery(incident.Id))).BasisUtc!.Value;

        // The supervisor who approves reports does not hold Records' check; nor does an administrator by default.
        foreach (var roles in new[] { new[] { RoleNames.Supervisor }, new[] { RoleNames.Admin }, new[] { RoleNames.Officer } })
        {
            ActAs(OtherSergeant, AgencyA, roles);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReportsForRecordsCheckQuery()));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CheckIncidentForRecordsCommand(incident.Id, basis)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, basis, "Note.")));
        }

        // Another agency's records unit, with its own check on: the report is not found and not listed.
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.RecordsReviewFrom, "2020-01-01"));
            await db.SaveChangesAsync();
        }
        ActAs(Guid.NewGuid(), AgencyB, RoleNames.Records);
        var theirs = await Send(new GetReportsForRecordsCheckQuery());
        Assert.True(theirs.On);
        Assert.Empty(theirs.Items);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIncidentRecordsCheckQuery(incident.Id)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CheckIncidentForRecordsCommand(incident.Id, basis)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SendIncidentBackFromRecordsCommand(incident.Id, basis, "Note.")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new AnswerRecordsCheckCommand(incident.Id, RecordsCheckAnswers.Fixed, "Done.")));

        await StandsAsync(incident.Id, RecordsCheckStates.Due);
    }

    // ---- The setting ----

    /// <summary>The day starts at midnight where the agency is, on the day its clocks change too (8 March 2026, 1 November 2026).</summary>
    [Theory]
    [InlineData("2026-03-08", "2026-03-08T06:00:00Z")]
    [InlineData("2026-03-09", "2026-03-09T05:00:00Z")]
    [InlineData("2026-11-02", "2026-11-02T06:00:00Z")]
    public async Task The_day_starts_at_midnight_in_the_agencys_time_zone(string day, string startsAt)
    {
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Chicago");
        await SetAsync(ConfigurationKeys.RecordsReviewFrom, day);
        var incident = await ApprovedAsync();
        var start = DateTime.Parse(startsAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        async Task ApprovedAtAsync(DateTime at)
        {
            await using var db = CreateDb();
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ApprovedAtUtc, at));
        }

        await ApprovedAtAsync(start.AddSeconds(-1));
        await StandsAsync(incident.Id, RecordsCheckStates.NotCovered);
        await ApprovedAtAsync(start);
        await StandsAsync(incident.Id, RecordsCheckStates.Due);
    }

    [Fact]
    public async Task On_typed_where_the_check_already_runs_keeps_its_day_and_the_reports_still_waiting()
    {
        await RecordsCheckOnAsync();
        var incident = await ApprovedAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "On"));
        async Task<string> StoredDayAsync()
        {
            await using var db = CreateDb();
            return await db.AgencyConfigurations.AsNoTracking().Where(c => c.Key == ConfigurationKeys.RecordsReviewFrom).Select(c => c.Value).SingleAsync();
        }
        Assert.Equal("2020-01-01", await StoredDayAsync());
        await StandsAsync(incident.Id, RecordsCheckStates.Due);

        // Set to start later, "On" brings it forward to today.
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "2090-01-01"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "On"));
        var today = DateOnly.ParseExact(await StoredDayAsync(), "yyyy-MM-dd");
        Assert.InRange(today.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber, -1, 1);
    }

    [Fact]
    public async Task Switched_on_the_check_starts_today_a_past_day_is_refused_and_off_keeps_the_rows()
    {
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "On"));
        string stored;
        await using (var db = CreateDb())
            stored = await db.AgencyConfigurations.AsNoTracking().Where(c => c.Key == ConfigurationKeys.RecordsReviewFrom).Select(c => c.Value).SingleAsync();
        var day = DateOnly.ParseExact(stored, "yyyy-MM-dd");
        // Today where the agency is: within a day of the UTC date either way.
        Assert.InRange(day.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber, -1, 1);

        // A report approved from then on is due, and is checked.
        var incident = await ApprovedAsync();
        await CheckAsync(incident.Id);
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);

        // An earlier day would list reports nobody meant to: refused. The day it holds may be saved again.
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "2020-01-01")));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "soon")));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, stored));

        // Off: nothing is shown, and the row made while it was on is kept.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "Off"));
        ActAsClerk();
        Assert.False((await Send(new GetIncidentRecordsCheckQuery(incident.Id))).On);
        Assert.False((await Send(new GetReportsForRecordsCheckQuery())).On);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.IncidentRecordsChecks.CountAsync(c => c.IncidentId == incident.Id));

        // On again: from that day, and what was checked is still checked.
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.RecordsReviewFrom, "On"));
        await StandsAsync(incident.Id, RecordsCheckStates.Checked);
    }
}
