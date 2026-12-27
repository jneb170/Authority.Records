using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.WorkNotices;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.OwnLists;
using static Modules.Records.Domain.Entities.WorkNoticeKinds;

namespace Infrastructure.IntegrationTests.Home;

/// <summary>
/// The home page's notifications (roadmap 4.4) through the real pipeline and the records' own events: who is told what, what settles a
/// notice, a second and a late delivery, and what drops out without a word when its reader may no longer see the record.
/// </summary>
public sealed class WorkNoticesTests : FieldContactHarness
{
    private readonly Clock _clock = new();
    private readonly CapturingAuditWriter _audit = new();

    /// <summary>The real time, for the records stamp their events with it, moved ahead by what a test says.</summary>
    private sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<TimeProvider>(_ => _clock);
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
    }

    private async Task<MyNoticesDto> ListAsync(Guid user, int? take = null)
    {
        As(user);
        return await Send(new GetMyNoticesQuery(take));
    }

    private async Task<List<string>> KindsAsync(Guid user) => [.. (await ListAsync(user)).Items.Select(i => i.Kind)];

    private async Task<List<WorkNotice>> RowsAsync()
    {
        await using var db = CreateDb();
        return await db.WorkNotices.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    private bool _reviewed;

    /// <summary>The agency reviews reports, supplements and arrests, and asks for nothing more on a report.</summary>
    private async Task ReviewEverythingAsync()
    {
        if (_reviewed)
            return;
        _reviewed = true;
        await using (var db = CreateDb()) // the harness starts with none
            await db.AgencyConfigurations.IgnoreQueryFilters().Where(c => c.Key == ConfigurationKeys.ReportApprovalRequired).ExecuteDeleteAsync();
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, string.Join(',', ReportApprovalTypes.All));
        await SetAsync(ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None);
    }

    private async Task<Guid> DraftAsync(string? number = null)
    {
        await ReviewEverythingAsync();
        As(Officer);
        return await CreateIncidentAsync(open: false, number);
    }

    private async Task<Guid> SubmitAsync(Guid incidentId, Guid? by = null)
    {
        As(by ?? Officer);
        return await Send(new SubmitIncidentForReviewCommand(incidentId));
    }

    private async Task ReturnAsync(Guid incidentId, Guid reviewId, Guid? by = null)
    {
        As(by ?? Supervisor);
        await Send(new ReturnIncidentReportCommand(incidentId, reviewId, "Add the store manager's statement."));
    }

    private async Task<Guid> ReturnedAsync(string? number = null)
    {
        var incident = await DraftAsync(number);
        await ReturnAsync(incident, await SubmitAsync(incident));
        return incident;
    }

    /// <summary>Changes the case of a new report as the domain's own code does, so each step raises its events.</summary>
    private async Task<Guid> CaseAsync()
    {
        As(Officer);
        var incidentId = await CreateIncidentAsync();
        await using var db = CreateDb();
        if (await db.Cases.Where(c => c.IncidentId == incidentId).Select(c => (Guid?)c.Id).SingleOrDefaultAsync() is { } there)
            return there;
        var opened = CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == incidentId), Officer, DateTime.UtcNow);
        db.Cases.Add(opened);
        await db.SaveChangesAsync();
        return opened.Id;
    }

    private async Task OnCaseAsync(Guid caseId, Action<Case> act)
    {
        await using var db = CreateDb();
        act(await db.Cases.SingleAsync(c => c.Id == caseId));
        await db.SaveChangesAsync();
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<Guid> TaskAsync(Guid caseId, Guid assignee, Guid by)
    {
        await using var db = CreateDb();
        var task = (await db.Cases.SingleAsync(c => c.Id == caseId)).AssignTask(
            "VideoReview", "Pull the store video from the back door.", assignee, Today.AddDays(5), by, DateTime.UtcNow, Today);
        db.CaseTasks.Add(task);
        await db.SaveChangesAsync();
        return task.Id;
    }

    private async Task OnTaskAsync(Guid taskId, Action<CaseTask> act)
    {
        await using var db = CreateDb();
        act(await db.CaseTasks.SingleAsync(t => t.Id == taskId));
        await db.SaveChangesAsync();
    }

    // ---- Who is told what ----

    [Fact]
    public async Task A_returned_report_is_told_to_its_writer_and_settled_when_it_comes_back()
    {
        var incident = await DraftAsync("26-000512");
        var first = await SubmitAsync(incident);
        Assert.Empty(await KindsAsync(Supervisor)); // a first submission is the review queue's to show
        await ReturnAsync(incident, first);

        var told = Assert.Single((await ListAsync(Officer)).Items);
        Assert.Equal((Returned, PinnedRecordTypes.Incident, incident, "26-000512", "Sam Sergeant", null),
            (told.Kind, told.RecordType, told.RecordId, told.Identifier, told.ByName, told.DueOn));
        Assert.Empty(await KindsAsync(Supervisor));
        Assert.Empty(await KindsAsync(Colleague));

        // Sent in again: done with for the officer, and the supervisor who returned it hears that it is back.
        var second = await SubmitAsync(incident);
        Assert.Empty(await KindsAsync(Officer));
        var back = Assert.Single((await ListAsync(Supervisor)).Items);
        Assert.Equal((BackForReview, incident, "Oscar Officer"), (back.Kind, back.RecordId, back.ByName));

        // Another supervisor decides it: nothing is waiting for the first one any more.
        As(SecondSupervisor);
        await Send(new ApproveIncidentReportCommand(incident, second));
        Assert.Empty(await KindsAsync(Supervisor));
        Assert.Equal([Approved], await KindsAsync(Officer));
        Assert.Equal(2, (await RowsAsync()).Count); // one row each, saying the last of it
    }

    [Fact]
    public async Task The_officer_who_answers_for_the_report_is_told_too_and_nobody_of_their_own_act()
    {
        var incident = await DraftAsync();
        await using (var db = CreateDb())
        {
            db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(
                await db.Incidents.SingleAsync(i => i.Id == incident), OfficerOfRecordRoles.Reporting, Colleague, "Olga Officer", null, 0, Officer, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await ReturnAsync(incident, await SubmitAsync(incident));

        Assert.Equal([Returned], await KindsAsync(Officer));
        Assert.Equal([Returned], await KindsAsync(Colleague));
        Assert.Empty(await KindsAsync(Supervisor));

        // Whoever of them sends it in settles it for both.
        await SubmitAsync(incident, Colleague);
        Assert.Empty(await KindsAsync(Officer));
        Assert.Empty(await KindsAsync(Colleague));
    }

    [Fact]
    public async Task An_arrest_and_a_field_contact_that_were_returned_are_told_as_a_report_is()
    {
        await ReviewEverythingAsync();
        As(Officer);
        var arrest = await ArrestAsync(await CreateNameAsync("Quellinger", "Marcus"));
        var review = await Send(new SubmitArrestForReviewCommand(arrest));
        As(Supervisor);
        await Send(new ReturnArrestReportCommand(arrest, review, "The place is missing."));
        var contact = await SubmittedAsync();
        As(Supervisor);
        await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Say why you stopped them.")));

        var told = (await ListAsync(Officer)).Items;
        Assert.Equal([(Returned, RestrictableRecordTypes.FieldContact, contact.Id), (Returned, PinnedRecordTypes.Arrest, arrest)],
            told.Select(t => (t.Kind, t.RecordType, t.RecordId)));
        Assert.Equal($"#{told[0].RecordNumber}", told[0].Identifier);
        // As their pages say it: the arrest names who returned it, the contact only that its reviewer did.
        Assert.Equal([null, "Sam Sergeant"], told.Select(t => t.ByName));
        // Ids and codes only: nobody's name, and nothing the reviewer wrote.
        Assert.All(await RowsAsync(), row => Assert.Equal(row.RecordId, row.AboutId));
        Assert.DoesNotContain("Quellinger", string.Join('|', told));

        As(Officer);
        var again = await Send(new SubmitArrestForReviewCommand(arrest));
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
        Assert.Empty(await KindsAsync(Officer));
        Assert.Equal([BackForReview], await KindsAsync(Supervisor));
        await Send(new ApproveArrestReportCommand(arrest, again));
        Assert.Empty(await KindsAsync(Supervisor));
        Assert.Equal([Approved], await KindsAsync(Officer));
    }

    [Fact]
    public async Task A_reviewer_who_submitted_an_officers_contact_is_told_too_when_another_returns_it()
    {
        As(Officer);
        var contact = await CreateAsync(await EntryAsync());
        As(Supervisor);
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
        As(SecondSupervisor);
        await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Say why you stopped them.")));

        Assert.Equal([Returned], await KindsAsync(Officer));
        Assert.Equal([Returned], await KindsAsync(Supervisor));
        Assert.Empty(await KindsAsync(SecondSupervisor));
    }

    [Fact]
    public async Task A_supplement_is_told_on_its_report_and_drops_out_when_it_is_deleted()
    {
        await ReviewEverythingAsync();
        As(Officer);
        var incident = await CreateIncidentAsync();
        var (first, second) = (await SupplementAsync(incident, "Canvass"), await SupplementAsync(incident, "Video"));
        foreach (var supplement in new[] { first, second })
        {
            As(Officer);
            var review = await Send(new SubmitSupplementForReviewCommand(incident, supplement));
            As(Supervisor);
            await Send(new ReturnSupplementCommand(incident, supplement, review, "Say who was home."));
        }
        var told = (await ListAsync(Officer)).Items;
        Assert.Equal([(SupplementReturned, incident), (SupplementReturned, incident)], told.Select(t => (t.Kind, t.RecordId)));

        // Each has a notice of its own: one sent in again leaves the other's.
        As(Officer);
        var again = await Send(new SubmitSupplementForReviewCommand(incident, first));
        Assert.Equal([SupplementReturned], await KindsAsync(Officer));
        Assert.Equal([SupplementBackForReview], await KindsAsync(Supervisor));
        await Send(new ApproveSupplementCommand(incident, first, again));
        Assert.Empty(await KindsAsync(Supervisor));
        Assert.Equal([SupplementApproved, SupplementReturned], await KindsAsync(Officer));

        As(Supervisor);
        await Send(new SoftDeleteNarrativeCommand(second));
        Assert.Equal([SupplementApproved], await KindsAsync(Officer));

        async Task<Guid> SupplementAsync(Guid incidentId, string title)
        {
            var number = await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, title, "Nobody saw anything.", AsSupplement: true));
            await using var db = CreateDb();
            return await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
        }
    }

    [Fact]
    public async Task An_answer_to_a_request_to_reopen_is_told_to_whoever_asked()
    {
        var incident = await DraftAsync();
        var by = Supervisor;
        await Publish(new IncidentReopenRequestDeclinedDomainEvent(incident, Guid.NewGuid(), by, Officer));
        Assert.Equal([ReopenDeclined], await KindsAsync(Officer));
        // A colleague who asks too takes nothing from the one who has not read their answer yet.
        await Publish(new IncidentReopenRequestedDomainEvent(incident, Guid.NewGuid(), Colleague, "The owner called."));
        Assert.Equal([ReopenDeclined], await KindsAsync(Officer));
        await Publish(new IncidentReopenRequestedDomainEvent(incident, Guid.NewGuid(), Officer, "A witness came forward."));
        Assert.Empty(await KindsAsync(Officer));
        await Publish(new IncidentReopenRequestApprovedDomainEvent(incident, Guid.NewGuid(), by, Officer, ReopenedDirectly: false));
        Assert.Equal([ReopenApproved], await KindsAsync(Officer));
        Assert.Empty(await KindsAsync(by));
    }

    [Fact]
    public async Task A_case_is_told_to_the_investigator_who_has_it_now_and_its_request_to_whoever_asked()
    {
        var caseId = await CaseAsync();
        await OnCaseAsync(caseId, c => c.Assign(Officer, null, null, Supervisor, DateTime.UtcNow));
        Assert.Equal([(CaseAssigned, PinnedRecordTypes.Case, caseId)], (await ListAsync(Officer)).Items.Select(i => (i.Kind, i.RecordType, i.RecordId)));

        // Another unit is no news to who has it; another investigator is, to them alone.
        await ClearAsync(Officer);
        await OnCaseAsync(caseId, c => c.Assign(Officer, Guid.NewGuid(), null, Supervisor, DateTime.UtcNow));
        Assert.Empty(await KindsAsync(Officer));
        await OnCaseAsync(caseId, c => c.Assign(Supervisor, null, "She worked the last one.", SecondSupervisor, DateTime.UtcNow));
        await OnCaseAsync(caseId, c => c.Assign(Officer, null, "Back again.", SecondSupervisor, DateTime.UtcNow));
        Assert.Equal([CaseAssigned], await KindsAsync(Officer));
        Assert.Empty(await KindsAsync(Supervisor));

        // One who took the case themselves needs no telling.
        await OnCaseAsync(caseId, c => c.Assign(Supervisor, null, "Mine.", Supervisor, DateTime.UtcNow));
        Assert.Empty(await KindsAsync(Officer));
        Assert.Empty(await KindsAsync(Supervisor));

        await OnCaseAsync(caseId, c => c.RequestSuspension(CaseDispositions.LeadsExhausted, "Nothing left to follow.", Supervisor, DateTime.UtcNow, openTaskCount: 0));
        await OnCaseAsync(caseId, c => c.ReturnClosureRequest("Ask the pawn shops first.", SecondSupervisor, DateTime.UtcNow));
        Assert.Equal([CaseRequestReturned], await KindsAsync(Supervisor));
        await OnCaseAsync(caseId, c => c.RequestSuspension(CaseDispositions.LeadsExhausted, "Asked them all.", Supervisor, DateTime.UtcNow, openTaskCount: 0));
        Assert.Empty(await KindsAsync(Supervisor));
        await OnCaseAsync(caseId, c => c.ApproveClosureRequest(null, SecondSupervisor, false, false, 0, DateTime.UtcNow));
        Assert.Equal([CaseRequestApproved], await KindsAsync(Supervisor));
    }

    [Fact]
    public async Task A_task_is_told_with_the_day_it_is_due_now_until_it_moves_or_is_done()
    {
        var caseId = await CaseAsync();
        var task = await TaskAsync(caseId, Officer, Supervisor);
        var told = Assert.Single((await ListAsync(Officer)).Items);
        Assert.Equal((TaskAssigned, caseId, Today.AddDays(5)), (told.Kind, told.RecordId, told.DueOn));

        await OnTaskAsync(task, t => t.Change(Officer, Today.AddDays(2), Supervisor, DateTime.UtcNow, Today));
        var later = Assert.Single((await ListAsync(Officer)).Items);
        Assert.Equal((told.HappenedAtUtc, Today.AddDays(2)), (later.HappenedAtUtc, later.DueOn));

        await OnTaskAsync(task, t => t.Change(Colleague, Today.AddDays(2), SecondSupervisor, DateTime.UtcNow, Today));
        Assert.Empty(await KindsAsync(Officer));
        // Handed on by another supervisor, it is still from the one the case names.
        Assert.Equal([(TaskAssigned, "Sam Sergeant")], (await ListAsync(Colleague)).Items.Select(i => (i.Kind, i.ByName)));

        await using (var db = CreateDb())
        {
            var done = (await db.Cases.SingleAsync(c => c.Id == caseId)).CompleteTask(
                await db.CaseTasks.SingleAsync(t => t.Id == task), DateTime.UtcNow, "Got it.", null, Colleague, DateTime.UtcNow);
            db.CaseActivities.Add(done);
            await db.SaveChangesAsync();
        }
        Assert.Empty(await KindsAsync(Colleague));
        var finished = Assert.Single((await ListAsync(Supervisor)).Items);
        Assert.Equal((TaskDone, caseId, "Olga Officer", null), (finished.Kind, finished.RecordId, finished.ByName, finished.DueOn));

        var other = await TaskAsync(caseId, Officer, Supervisor);
        Assert.Equal([TaskAssigned], await KindsAsync(Officer));
        await OnTaskAsync(other, t => t.Cancel("The video is gone.", Supervisor, DateTime.UtcNow));
        Assert.Empty(await KindsAsync(Officer));
    }

    // ---- Twice, late, and in another agency's scope ----

    [Fact]
    public async Task An_event_delivered_again_or_too_late_changes_nothing()
    {
        var incident = await DraftAsync();
        var review = await SubmitAsync(incident);
        await ReturnAsync(incident, review);
        var returned = Assert.Single(await RowsAsync());
        var again = new IncidentReviewReturnedDomainEvent(incident, review, Supervisor, Officer) { OccurredOnUtc = returned.HappenedAtUtc };

        await ClearAsync(Officer);
        await Publish(again);
        Assert.Empty(await KindsAsync(Officer));

        // Sent in again before "returned" is delivered: it asks for nothing any more, so nobody is told.
        await SubmitAsync(incident);
        await using (var db = CreateDb())
            await db.WorkNotices.IgnoreQueryFilters().ExecuteDeleteAsync();
        await Publish(again);
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task The_outbox_tells_the_same_with_nobody_signed_in_and_in_another_agencys_scope()
    {
        var incident = await DraftAsync();
        var review = await SubmitAsync(incident);
        await ReturnAsync(incident, review);
        var told = Assert.Single(await RowsAsync());
        var e = new IncidentReviewReturnedDomainEvent(incident, review, Supervisor, Officer) { OccurredOnUtc = told.HappenedAtUtc };
        foreach (var (user, agency) in new[] { (Guid.Empty, Guid.Empty), (UserB, AgencyB) })
        {
            await using (var db = CreateDb())
                await db.WorkNotices.IgnoreQueryFilters().ExecuteDeleteAsync();
            ActAs(user, agency);
            using (SystemAccess.Begin())
                await Publish(e);
            var row = Assert.Single(await RowsAsync());
            Assert.Equal((AgencyA, Officer, Returned, incident), (row.AgencyId, row.UserId, row.Kind, row.RecordId));
        }
        Assert.Equal([Returned], await KindsAsync(Officer));
    }

    // ---- What the reader may see now ----

    [Fact]
    public async Task A_notice_about_a_record_the_reader_may_not_see_drops_out_without_a_word()
    {
        var (sealedOne, deleted, open) = (await ReturnedAsync(), await ReturnedAsync(), await ReturnedAsync("26-000777"));
        await SealAsync(PinnedRecordTypes.Incident, sealedOne);
        As(Supervisor);
        await Send(new SoftDeleteIncidentCommand(deleted));

        _audit.Clear();
        var list = await ListAsync(Officer);
        Assert.Equal([open], list.Items.Select(i => i.RecordId));
        Assert.Equal(1, list.TotalCount);
        // The audit row names what was shown, and says nothing of the rest.
        var row = Assert.Single(_audit.Entries, e => e.RequestName?.Contains(nameof(GetMyNoticesQuery)) == true);
        Assert.DoesNotContain(sealedOne.ToString(), System.Text.Json.JsonSerializer.Serialize(row));

        // Nor may somebody whose role reads no incidents have one, and a lifted seal brings the notice back.
        ActWith(OfficerWithout(Permissions.IncidentRead));
        Assert.Empty((await Send(new GetMyNoticesQuery())).Items);
        await SealAsync(PinnedRecordTypes.Incident, sealedOne, sealedNow: false);
        Assert.Equal([open, sealedOne], (await ListAsync(Officer)).Items.Select(i => i.RecordId));
    }

    [Fact]
    public async Task One_about_an_arrest_a_case_or_a_field_contact_drops_out_as_one_about_a_report_does()
    {
        var caseId = await CaseAsync();
        await OnCaseAsync(caseId, c => c.Assign(Officer, null, null, Supervisor, DateTime.UtcNow));
        await ReviewEverythingAsync();
        As(Officer);
        var arrest = await ArrestAsync(await CreateNameAsync("Quellinger", "Marcus"));
        var review = await Send(new SubmitArrestForReviewCommand(arrest));
        As(Supervisor);
        await Send(new ReturnArrestReportCommand(arrest, review, "The place is missing."));
        var contact = await SubmittedAsync();
        As(Supervisor);
        await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Say why you stopped them.")));

        Assert.Equal([contact.Id, arrest, caseId], (await ListAsync(Officer)).Items.Select(i => i.RecordId));

        Guid incident;
        await using (var db = CreateDb())
            incident = await db.Cases.Where(c => c.Id == caseId).Select(c => c.IncidentId).SingleAsync();
        foreach (var (type, record, gone) in new[]
                 {
                     (RestrictableRecordTypes.FieldContact, contact.Id, contact.Id),
                     (PinnedRecordTypes.Arrest, arrest, arrest),
                     (PinnedRecordTypes.Incident, incident, caseId), // a case is out of sight with its report
                 })
        {
            await SealAsync(type, record);
            var list = await ListAsync(Officer);
            Assert.DoesNotContain(gone, list.Items.Select(i => i.RecordId));
            Assert.Equal((2, 2), (list.Items.Count, list.TotalCount));
            await SealAsync(type, record, sealedNow: false);
        }
        // Nor without the read of it, which is how a module that is switched off takes them too (AgencyModulesTests).
        foreach (var (permission, gone) in new[]
                 {
                     (Permissions.FieldContactRead, contact.Id), (Permissions.ArrestRead, arrest), (Permissions.CaseRead, caseId),
                 })
        {
            ActWith(OfficerWithout(permission));
            var list = await Send(new GetMyNoticesQuery());
            Assert.DoesNotContain(gone, list.Items.Select(i => i.RecordId));
            Assert.Equal((2, 2), (list.Items.Count, list.TotalCount));
        }
    }

    [Fact]
    public async Task They_are_the_readers_own_in_the_agency_they_work_in()
    {
        await ReturnedAsync();
        Assert.Equal(1, (await ListAsync(Officer)).TotalCount);
        Assert.Equal(0, (await ListAsync(Colleague)).TotalCount);
        ActAs(Officer, AgencyB);
        Assert.Equal(0, (await Send(new GetMyNoticesQuery())).TotalCount);

        // Nobody clears another's, nor one's own from another agency.
        await Send(new ClearMyNoticesCommand(DateTime.UtcNow.AddDays(1)));
        await ClearAsync(Colleague);
        var mine = Assert.Single((await ListAsync(Officer)).Items);
        As(Colleague);
        await Send(new ClearMyNoticesCommand(mine.HappenedAtUtc, mine.Id));
        Assert.Equal([Returned], await KindsAsync(Officer));
    }

    // ---- Clearing, and how long they stay ----

    [Fact]
    public async Task One_or_all_are_cleared_but_not_what_came_since()
    {
        var (first, second, third) = (await ReturnedAsync(), await ReturnedAsync(), await ReturnedAsync());
        var list = (await ListAsync(Officer, take: 2));
        Assert.Equal([third, second], list.Items.Select(i => i.RecordId));
        Assert.Equal(3, list.TotalCount);

        await Send(new ClearMyNoticesCommand(list.Items[0].HappenedAtUtc, list.Items[0].Id));
        Assert.Equal([second, first], (await ListAsync(Officer)).Items.Select(i => i.RecordId));

        // The second one was approved while the user was still looking at "returned": that stays.
        var review = await SubmitAsync(second);
        As(Supervisor);
        await Send(new ApproveIncidentReportCommand(second, review));
        As(Officer);
        await Send(new ClearMyNoticesCommand(list.Items[1].HappenedAtUtc, list.Items[1].Id));
        await Send(new ClearMyNoticesCommand(list.Items[1].HappenedAtUtc));
        Assert.Equal([(Approved, second)], (await ListAsync(Officer)).Items.Select(i => (i.Kind, i.RecordId)));
    }

    [Fact]
    public async Task They_go_after_the_agencys_days_from_the_list_at_once_and_from_the_database_at_the_next_pass()
    {
        await SetAsync(ConfigurationKeys.WorkNoticeDays, "7");
        await ReturnedAsync();
        await ClearAsync(Officer);
        await ReturnedAsync();
        _clock.Ahead = TimeSpan.FromDays(6.9);
        Assert.Equal((1, 7), ((await ListAsync(Officer)).TotalCount, (await Send(new GetMyNoticesQuery())).KeptDays));
        Assert.Equal(0, await CleanAsync());

        _clock.Ahead = TimeSpan.FromDays(7.1);
        Assert.Equal(0, (await ListAsync(Officer)).TotalCount);
        Assert.Equal(2, await CleanAsync());
        Assert.Empty(await RowsAsync());
    }

    [Fact]
    public async Task The_oldest_go_beyond_a_hundred()
    {
        var incident = await DraftAsync();
        await using (var db = CreateDb())
        {
            for (var i = 0; i < WorkNotice.MaxPerUser; i++)
                db.WorkNotices.Add(new WorkNotice(JurisdictionId, AgencyA, Officer, Approved, PinnedRecordTypes.Incident, incident, Guid.NewGuid(),
                    Supervisor, DateTime.UtcNow.AddHours(-1 - i)));
            await db.SaveChangesAsync();
        }
        var oldest = (await RowsAsync()).MinBy(r => r.HappenedAtUtc)!;
        await ReturnAsync(incident, await SubmitAsync(incident));

        var rows = await RowsAsync();
        Assert.Equal(WorkNotice.MaxPerUser, rows.Count);
        Assert.DoesNotContain(rows, r => r.Id == oldest.Id);
        Assert.Contains(rows, r => r.Kind == Returned);
    }

    private async Task ClearAsync(Guid user)
    {
        As(user);
        await Send(new ClearMyNoticesCommand(DateTime.UtcNow));
    }

    private async Task<int> CleanAsync()
    {
        ActAs(Guid.Empty, Guid.Empty);
        using var cleaner = new OwnListCleaner(Provider, Options.Create(new OwnListCleanerOptions()), _clock, NullLogger<OwnListCleaner>.Instance);
        return await cleaner.RunOnceAsync(CancellationToken.None);
    }
}
