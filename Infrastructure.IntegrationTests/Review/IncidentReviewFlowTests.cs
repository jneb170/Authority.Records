using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Roadmap 1.1 end to end with the agency defaults (every incident report reviewed, no self-approval): through
/// the real handlers, authorization and validation behaviors, the save-time freeze, projections and audit, on
/// SQLite. Denials are written first.
/// </summary>
public sealed partial class IncidentReviewFlowTests : IDisposable
{
    private readonly RecordNumberCounter _numbers = new();
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid OtherSergeant = Guid.NewGuid();
    private static readonly Guid OtherAgencySergeant = Guid.NewGuid();
    private static readonly Guid Dispatcher = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Actor _actor = new();
    private readonly FakeDirectory _directory = new();

    public IncidentReviewFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_actor);
        services.AddSingleton<ICaseAssigneeDirectory>(_directory);
        services.AddScoped<ITenantProvider>(sp => new ActorTenantProvider(sp.GetRequiredService<Actor>()));
        services.AddScoped<IModificationContext>(sp => new UserModificationContext(sp.GetRequiredService<Actor>().UserId));
        services.AddScoped<ICurrentUserContext>(sp => new ActorUserContext(sp.GetRequiredService<Actor>()));
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddSingleton<IMugshotStorageService, NoStoredFiles>(); // a release copy's builder reads the agency's logo
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<AuditInterceptor>();
        services.AddScoped<ILifecyclePolicy<Incident>>(_ => new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
        services.AddScoped<IJurisdictionRulesService, Modules.Records.Infrastructure.Services.JurisdictionRulesService>();
        services.AddScoped<IArrestRepository, Shared.Infrastructure.Arrests.EfArrestRepository>();
        services.AddScoped<ICitationRepository, Shared.Infrastructure.Citations.EfCitationRepository>();
        services.AddScoped<Modules.Records.Domain.Services.IncidentCloseDomainService>();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(
            (sp, o) => o.UseSqlite(_connection).AddInterceptors(sp.GetRequiredService<AuditInterceptor>(), _meanwhile),
            ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        // Attachments (roadmap 1.8, A3): stored in memory, unscanned.
        services.AddSingleton<IRecordFileStore>(_files);
        services.AddSingleton<IAttachmentScanner, Shared.Infrastructure.Attachments.NoAttachmentScanner>();
        // Restricting a report asks after its lock holders' access; nobody here holds a lock on one that is restricted.
        services.AddScoped<IUserRecordAccess>(_ => new NoLockHolders());
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        // The reports here have no location or narrative: required fields are #123's, tested elsewhere.
        foreach (var agency in new[] { AgencyA, AgencyB })
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agency, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
        db.SaveChanges();

        _directory.Add(Officer, AgencyA);
        _directory.Add(Sergeant, AgencyA);
    }

    // ---- Denials ----

    [Fact]
    public async Task With_the_defaults_an_officer_cannot_open_a_report_directly()
    {
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new OpenIncidentCommand(incident.Id)));

        Assert.Equal("incident.review.required", ex.Code);
        Assert.Equal(RecordStatus.Draft, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task An_officer_cannot_approve_or_return()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Officer);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveIncidentReportCommand(incident.Id, reviewId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReturnIncidentReportCommand(incident.Id, reviewId, "No")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReportsAwaitingReviewQuery()));
    }

    [Fact]
    public async Task A_supervisor_cannot_approve_a_report_they_wrote()
    {
        var incident = await CreateDraftAsync(Sergeant);
        ActAsSergeant();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveIncidentReportCommand(incident.Id, reviewId)));
        Assert.Equal("incident.review.self-approval", ex.Code);

        // Nor submit-and-approve in one action, which needs the agency's self-approval mode.
        var other = await CreateDraftAsync(Sergeant);
        ActAsSergeant();
        var oneStep = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitIncidentForReviewCommand(other.Id, ApproveNow: true)));
        Assert.Equal("incident.review.self-approval", oneStep.Code);
    }

    [Fact]
    public async Task A_supervisor_who_changed_the_report_cannot_approve_it()
    {
        var incident = await CreateDraftAsync(Officer);
        ActAsSergeant();
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary, sergeant's wording")));

        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));

        ActAsSergeant();
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveIncidentReportCommand(incident.Id, reviewId)));
        Assert.Equal("incident.review.self-approval", ex.Code);

        // Another supervisor, who didn't touch it, can.
        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        Assert.Equal(RecordStatus.Open, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task A_supervisor_who_only_opened_a_narrative_for_editing_can_still_approve()
    {
        var incident = await CreateDraftAsync(Officer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Initial report", "Text"));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == incident.Id).Select(l => l.NarrativeId).SingleAsync();

        // Modify then cancel: a lock taken and released, no change to what the report says.
        ActAsSergeant();
        await Send(new Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock.AcquireNarrativeLockCommand(narrativeId));
        await Send(new Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock.ReleaseNarrativeLockCommand(narrativeId));

        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));

        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        Assert.Equal(RecordStatus.Open, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task A_reviewer_cannot_withdraw_someone_elses_submission()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAsSergeant();

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new WithdrawIncidentReviewCommand(incident.Id, reviewId)));
        Assert.Equal("incident.review.withdraw-denied", ex.Code);
    }

    [Fact]
    public async Task Another_agencys_supervisor_cannot_see_or_decide_the_report()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);

        Assert.Empty((await Send(new GetReportsAwaitingReviewQuery())).Items);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ApproveIncidentReportCommand(incident.Id, reviewId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetIncidentReviewQuery(incident.Id)));
    }

    // ---- The freeze ----

    [Fact]
    public async Task Nothing_about_a_pending_report_changes_through_any_command()
    {
        var (incident, _) = await SubmittedAsync();
        ActAsOfficer();

        var details = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "changed"))));
        Assert.Equal("incident.review.pending", details.Code);

        // A narrative is written without loading the incident: the save-time freeze refuses it.
        var narrative = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Late addition", "Text")));
        Assert.Equal("incident.review.pending", narrative.Code);

        ActAsSergeant();
        var supervisor = await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "changed"))));
        Assert.Equal("incident.review.pending", supervisor.Code);
    }

    // ---- The flow ----

    [Fact]
    public async Task Submit_and_approve_opens_the_report_with_its_case_and_audits_each_step()
    {
        var (incident, reviewId) = await SubmittedAsync();

        ActAsSergeant();
        var queue = await Send(new GetReportsAwaitingReviewQuery());
        var row = Assert.Single(queue.Items);
        Assert.Equal(incident.Id, row.IncidentId);
        Assert.Equal(reviewId, row.ReviewId);
        Assert.Equal(Officer, row.SubmittedByUserId);

        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId, "Thorough."));

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(RecordStatus.Open, stored.Status);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.Equal(Sergeant, stored.ApprovedByUserId);
        Assert.True(await db.Cases.AnyAsync(c => c.IncidentId == incident.Id));

        var readModel = await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id);
        Assert.Equal(ReviewStatuses.Approved, readModel.ReviewStatus);
        Assert.Equal(nameof(RecordStatus.Open), readModel.Status);

        var audit = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == incident.Id).ToListAsync();
        Assert.Contains(audit, a => a.ActionType == "ReviewSubmitted" && a.UserId == Officer);
        var approved = Assert.Single(audit, a => a.ActionType == "ReviewApproved");
        Assert.Equal(Sergeant, approved.UserId);
        Assert.DoesNotContain("Thorough", approved.Payload);

        Assert.Empty((await Send(new GetReportsAwaitingReviewQuery())).Items);
    }

    [Fact]
    public async Task A_returned_report_shows_its_comments_to_the_author_and_not_to_a_dispatcher()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAsSergeant();
        await Send(new ReturnIncidentReportCommand(incident.Id, reviewId, "Add the victim's statement."));

        ActAsOfficer();
        var returned = Assert.Single((await Send(new GetReportsReturnedToMeQuery())).Items);
        Assert.Equal("Add the victim's statement.", returned.ReturnComments);
        Assert.Equal(Sergeant, returned.ReturnedByUserId);
        var asAuthor = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Equal(ReviewStatuses.Returned, asAuthor.ReviewStatus);
        Assert.Equal("Add the victim's statement.", asAuthor.History.Single().Comments);
        Assert.True(asAuthor.Actions.CanSubmit);

        ActAs(Dispatcher, AgencyA, RoleNames.Analyst); // A reader who neither wrote nor reviews it (since 1.3 PR 6 a default dispatcher reads no report).
        var asReader = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Null(asReader.History.Single().Comments);
        Assert.True(asReader.History.Single().CommentsHidden);

        // The author fixes and resubmits; the history keeps both rounds.
        ActAsOfficer();
        await Send(new UpdateIncidentDetailsCommand(incident.Id, Details(incident, "Burglary with statement")));
        var second = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        Assert.NotEqual(reviewId, second);
        Assert.Empty((await Send(new GetReportsReturnedToMeQuery())).Items);

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(2, stored.Reviews.Count);
    }

    [Fact]
    public async Task The_page_flags_follow_the_rules()
    {
        var (incident, _) = await SubmittedAsync();

        ActAsOfficer();
        var asAuthor = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.False(asAuthor.Actions.CanApprove);
        Assert.False(asAuthor.Actions.CanReturn);
        Assert.True(asAuthor.Actions.CanWithdraw);
        Assert.False(asAuthor.Actions.CanSubmit);

        ActAsSergeant();
        var asReviewer = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.True(asReviewer.Actions.CanApprove);
        Assert.True(asReviewer.Actions.CanReturn);
        Assert.False(asReviewer.Actions.CanWithdraw);
    }

    [Fact]
    public async Task Reporting_officer_intake_gives_the_case_to_the_author_not_the_approver()
    {
        await SetAsync(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.ReportingOfficer);
        var (incident, reviewId) = await SubmittedAsync();

        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));

        await using var db = CreateDb();
        var caseRecord = await db.Cases.AsNoTracking().SingleAsync(c => c.IncidentId == incident.Id);
        Assert.Equal(Officer, caseRecord.PrimaryInvestigatorUserId);
    }

    [Fact]
    public async Task Self_approval_mode_lets_an_author_approve_in_one_action_and_records_it()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        var incident = await CreateDraftAsync(Sergeant);
        ActAsSergeant();

        await Send(new SubmitIncidentForReviewCommand(incident.Id, ApproveNow: true));

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(RecordStatus.Open, stored.Status);
        Assert.True(stored.ApprovalWasSelf);
        var approved = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "ReviewApproved");
        Assert.Equal("Warning", approved.Severity);
        Assert.StartsWith("Self-approved", approved.Message);
    }

    [Fact]
    public async Task Under_self_approval_a_supervisor_cannot_make_someone_elses_draft_official_alone()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        var incident = await CreateDraftAsync(Officer);

        ActAsSergeant();
        var flags = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.False(flags.Actions.CanApproveNow);
        var oneStep = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitIncidentForReviewCommand(incident.Id, ApproveNow: true)));
        Assert.Equal("incident.review.submitter-approval", oneStep.Code);
        Assert.Equal(RecordStatus.Draft, await StatusAsync(incident.Id));

        // Nor in two steps; and the report is not in their queue to decide.
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        Assert.Empty((await Send(new GetReportsAwaitingReviewQuery())).Items);
        var twoStep = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveIncidentReportCommand(incident.Id, reviewId)));
        Assert.Equal("incident.review.submitter-approval", twoStep.Code);

        // Another supervisor approves it, and it is not a self-approval.
        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        await using var db = CreateDb();
        Assert.False((await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id)).ApprovalWasSelf);
    }

    [Fact]
    public async Task Voiding_a_reopened_report_that_waits_for_review_withdraws_it_from_the_queue()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        ActAsOfficer();
        await Send(new CloseIncidentCommand(incident.Id));
        ActAsSergeant();
        await Send(new ReopenIncidentCommand(incident.Id, "Wrong victim address"));
        ActAsOfficer();
        await Send(new SubmitIncidentForReviewCommand(incident.Id));

        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Single((await Send(new GetReportsAwaitingReviewQuery())).Items);
        await Send(new Modules.Records.Application.Incidents.Commands.VoidIncident.VoidIncidentCommand(incident.Id, "Duplicate report"));

        Assert.Empty((await Send(new GetReportsAwaitingReviewQuery())).Items);
        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(RecordStatus.Voided, stored.Status);
        Assert.Null(stored.PendingReview);
        Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == incident.Id).Select(a => a.Message).ToListAsync(),
            m => m.Contains("withdrawn when the report was voided"));
    }

    [Fact]
    public async Task A_charge_cannot_be_linked_to_a_report_that_waits_for_review()
    {
        Guid chargeId;
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990001");
            db.Charges.Add(charge);
            await db.SaveChangesAsync();
            chargeId = charge.Id;
        }

        var (incident, _) = await SubmittedAsync();
        ActAsOfficer();
        var ex = await Assert.ThrowsAsync<DomainException>(() => AddChargeOnPageAsync(incident.Id, chargeId));
        Assert.Equal("incident.review.pending", ex.Code);
    }

    [Theory]
    [InlineData("arrest link")]
    [InlineData("citation link")]
    [InlineData("person on the report")]
    [InlineData("location on the report")]
    [InlineData("attachment")]
    public async Task The_save_time_freeze_refuses_each_kind_of_child_write(string child)
    {
        var (incident, _) = await SubmittedAsync();
        ActAsOfficer();

        await using var db = CreateDb();
        switch (child)
        {
            case "arrest link":
                db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, Guid.NewGuid(), Officer));
                break;
            case "citation link":
                db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident.Id, Guid.NewGuid(), Officer));
                break;
            case "location on the report":
                db.LocationInvolvements.Add(new LocationInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incident.Id,
                    Guid.NewGuid(), Guid.NewGuid(), null, 1, Officer));
                break;
            case "person on the report":
                db.NameInvolvements.Add(new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, incident.Id,
                    Guid.NewGuid(), Guid.NewGuid(), null, 1, Officer));
                break;
            case "attachment":
                db.Attachments.Add(FileOn(AttachmentOwnerTypes.Incident, incident.Id, Officer));
                break;
        }

        var ex = await Assert.ThrowsAsync<DomainException>(() => db.SaveChangesAsync());
        Assert.Equal("incident.review.pending", ex.Code);
    }

    [Theory]
    [InlineData(AttachmentOwnerTypes.Case)]
    [InlineData(AttachmentOwnerTypes.Citation)]
    public async Task A_file_whose_owner_is_not_the_report_is_not_frozen_by_it(string ownerType)
    {
        // Roadmap 1.8, A3: a case or citation is under no freeze. The owner id is the waiting report's own, so only the
        // owner type keeps the incident's freeze from taking the file for the report's.
        var (incident, _) = await SubmittedAsync();
        ActAsOfficer();

        await using (var db = CreateDb())
        {
            db.Attachments.Add(FileOn(ownerType, incident.Id, Officer));
            await db.SaveChangesAsync();
        }

        await using var check = CreateDb();
        Assert.Equal(1, await check.Attachments.IgnoreQueryFilters().CountAsync(a => a.OwnerId == incident.Id && a.OwnerType == ownerType));
    }

    /// <summary>A file on <paramref name="ownerId"/>, written straight to the context as a handler would add one.</summary>
    private Attachment FileOn(string ownerType, Guid ownerId, Guid userId, int sequence = 1) =>
        new AttachmentFactory().Create(JurisdictionId, AgencyA, ownerType, ownerId, sequence,
            new AttachmentDetails("ScenePhotograph", "Front door", null, null),
            new AttachmentFile("door.jpg", "image/jpeg", 2_048, new string('a', 64)), AttachmentScanStatuses.NotScanned, userId);

    [Fact]
    public async Task A_report_narrative_cannot_be_opened_for_editing_while_the_report_waits()
    {
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Report", "Rear door forced."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == incident.Id).Select(l => l.NarrativeId).SingleAsync();
        await Send(new SubmitIncidentForReviewCommand(incident.Id));

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock.AcquireNarrativeLockCommand(narrativeId)));
        Assert.Equal("incident.review.pending", ex.Code);

        ActAsSergeant(); // deleting a narrative is a supervisory act; frozen for a supervisor too
        var deleted = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative.SoftDeleteNarrativeCommand(narrativeId)));
        Assert.Equal("incident.review.pending", deleted.Code);
    }

    [Fact]
    public async Task Someone_who_submitted_a_returned_report_reads_its_comments_on_the_report()
    {
        var incident = await CreateDraftAsync(Officer);
        var clerk = Guid.NewGuid();
        ActAs(clerk, AgencyA, RoleNames.Records);
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ReturnIncidentReportCommand(incident.Id, reviewId, "Add the victim's statement."));

        ActAs(clerk, AgencyA, RoleNames.Records);
        var review = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Equal("Add the victim's statement.", review.History.Single().Comments);
    }

    [Fact]
    public async Task The_queue_leaves_out_reports_the_reviewer_wrote_or_changed()
    {
        var own = await CreateDraftAsync(Sergeant);
        ActAsSergeant();
        await Send(new SubmitIncidentForReviewCommand(own.Id));

        var changed = await CreateDraftAsync(Officer);
        ActAsSergeant();
        await Send(new UpdateIncidentDetailsCommand(changed.Id, Details(changed, "Burglary, sergeant's wording")));
        ActAsOfficer();
        await Send(new SubmitIncidentForReviewCommand(changed.Id));

        var (untouched, _) = await SubmittedAsync();

        ActAsSergeant();
        var mine = (await Send(new GetReportsAwaitingReviewQuery())).Items.Select(i => i.IncidentId).ToList();
        Assert.Equal([untouched.Id], mine);

        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var theirs = (await Send(new GetReportsAwaitingReviewQuery())).Items.Select(i => i.IncidentId).ToHashSet();
        Assert.Equal(new HashSet<Guid> { own.Id, changed.Id, untouched.Id }, theirs);
    }

    [Fact]
    public async Task A_draft_that_needs_no_review_is_opened_not_submitted()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();

        Assert.False((await Send(new GetIncidentReviewQuery(incident.Id))).Actions.CanSubmit);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitIncidentForReviewCommand(incident.Id)));
        Assert.Equal("incident.review.not-required", ex.Code);
    }

    [Fact]
    public async Task With_approval_off_the_report_opens_as_before()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();

        await Send(new OpenIncidentCommand(incident.Id));

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(RecordStatus.Open, stored.Status);
        Assert.Equal(ReviewStatuses.NotRequired, stored.ReviewStatus);
    }

    [Fact]
    public async Task A_reopened_report_is_approved_again_before_it_closes_and_force_does_not_skip_it()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        ActAsOfficer();
        await Send(new CloseIncidentCommand(incident.Id));
        ActAsSergeant();
        await Send(new ReopenIncidentCommand(incident.Id, "Wrong victim address"));

        ActAsOfficer();
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id, Force: true)));
        Assert.Equal("incident.review.not-approved", ex.Code);

        var again = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        // The sergeant who reopened it didn't change what it says, so they may approve it again: a one-supervisor
        // agency can still close a reopened report.
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, again));
        ActAsOfficer();
        await Send(new CloseIncidentCommand(incident.Id));
        Assert.Equal(RecordStatus.Closed, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task The_rebuild_reproduces_the_review_state()
    {
        var (incident, _) = await SubmittedAsync();

        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());

        await using var db = CreateDb();
        var readModel = await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id);
        Assert.Equal(ReviewStatuses.Pending, readModel.ReviewStatus);
    }

    // ---- Amendments after approval (PR 3a: recorded, not yet enforced) ----

    [Fact]
    public async Task A_charge_is_linked_to_an_approved_report_only_in_an_amendment_which_records_the_change()
    {
        var chargeId = await AddChargeAsync();
        var incident = await ApprovedAsync();
        ActAsOfficer();

        // The page save needs the report's lock, which an approved report gives only in an amendment.
        Assert.Equal("record.lock.required",
            (await Assert.ThrowsAsync<DomainException>(() => AddChargeOnPageAsync(incident.Id, chargeId))).Code);

        var amendmentId = await Send(new StartIncidentAmendmentCommand(incident.Id, "Add the burglary charge the DA asked for."));
        await AddChargeOnPageAsync(incident.Id, chargeId);

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        var amendment = Assert.Single(stored.Amendments);
        Assert.Equal(amendmentId, amendment.Id);
        Assert.Equal(Officer, amendment.UserId);
        Assert.NotNull(amendment.FirstChangedAtUtc);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == incident.Id).Select(a => a.Message).ToListAsync(),
            m => m.Contains("Amendment of the approved report started. Reason: Add the burglary charge the DA asked for."));
    }

    [Fact]
    public async Task The_freeze_holds_a_charge_link_saved_with_no_change_to_the_report()
    {
        // The page save writes the report too, which the freeze holds on its own; a charge link saved alone reaches the
        // freeze's own case for it: refused while the report waits for review, and after approval without an amendment;
        // saved and noted in one.
        var chargeId = await AddChargeAsync();
        var (pending, _) = await SubmittedAsync();
        ActAsOfficer();
        Assert.Equal("incident.review.pending", (await Assert.ThrowsAsync<DomainException>(() => SaveLinkAloneAsync(pending.Id, chargeId))).Code);

        var approved = await ApprovedAsync();
        ActAsOfficer();
        Assert.Equal("incident.amendment.required",
            (await Assert.ThrowsAsync<DomainException>(() => SaveLinkAloneAsync(approved.Id, chargeId))).Code);

        await Send(new StartIncidentAmendmentCommand(approved.Id, "Add the burglary charge."));
        await SaveLinkAloneAsync(approved.Id, chargeId);

        await using var db = CreateDb();
        Assert.False(await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == pending.Id));
        Assert.True(await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == approved.Id && l.ChargeId == chargeId));
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == approved.Id);
        Assert.NotNull(Assert.Single(stored.Amendments).FirstChangedAtUtc);
        Assert.True(stored.ChangedAfterApproval);
    }

    [Fact]
    public async Task Under_re_approval_a_child_change_in_an_amendment_sends_the_report_back_and_the_read_model_follows()
    {
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var chargeId = await AddChargeAsync();
        var incident = await ApprovedAsync();
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incident.Id, "Add the charge."));

        // The link alone, so the freeze loads the report itself to send it back (the page save holds it already).
        await SaveLinkAloneAsync(incident.Id, chargeId);

        await using var db = CreateDb();
        Assert.Equal(ReviewStatuses.Amended, (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id)).ReviewStatus);
        Assert.Equal(ReviewStatuses.Amended, (await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id)).ReviewStatus);
        Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == incident.Id).Select(a => a.Message).ToListAsync(),
            m => m.Contains("Changed in an amendment after approval"));
    }

    [Fact]
    public async Task An_approved_reports_own_narrative_is_not_added_even_in_an_amendment()
    {
        var incident = await ApprovedAsync();
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incident.Id, "Add the follow-up."));

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Spoke to the witness again.")));
        Assert.Equal("incident.narrative.approved", refused.Code);
    }

    [Fact]
    public async Task An_arrest_linked_to_an_approved_report_and_its_exceptional_clearance_need_no_amendment()
    {
        var incident = await ApprovedAsync();
        ActAsOfficer();

        await using (var db = CreateDb())
        {
            // A later arrest is a fact added to the record, audited by the link.
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident.Id, Guid.NewGuid(), Officer));
            await db.SaveChangesAsync();
        }

        using (var scope = _provider.CreateScope())
        {
            // A case closure clears the report exceptionally without its lock: a disposition, not an amendment.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tracked = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
            tracked.ClearExceptionally("A", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), conditionsConfirmed: true, reason: null,
                caseId: null, agencyToday: DateOnly.FromDateTime(DateTime.UtcNow),
                scope.ServiceProvider.GetRequiredService<IModificationContext>(), TimeSpan.FromMinutes(10));
            await db.SaveChangesAsync();
        }

        await using var check = CreateDb();
        var stored = await check.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Empty(stored.Amendments);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
    }

    // ---- Helpers ----

    private async Task<Incident> ApprovedAsync()
    {
        var (incident, reviewId) = await SubmittedAsync();
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        return incident;
    }

    private async Task<Guid> AddChargeAsync(string offenseName = "BURGLARY OF BUILDING")
    {
        await using var db = CreateDb();
        var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, offenseName, "Burglary", "A", "Property", "220",
            OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990001");
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return charge.Id;
    }

    /// <summary>
    /// The report's page saved with its stored details and one charge added. It sends no date or place, which would clear
    /// them: the reports here have none.
    /// </summary>
    private async Task AddChargeOnPageAsync(Guid incidentId, Guid chargeId)
    {
        IncidentDetails details;
        await using (var db = CreateDb())
            details = (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).Details;
        await Send(Versioned(new SaveIncidentPageCommand(incidentId, details, ChargeIdsToAdd: [chargeId])));
    }

    /// <summary>A charge link saved as the acting user, alone: no request, no change to the report itself.</summary>
    private async Task SaveLinkAloneAsync(Guid incidentId, Guid chargeId)
    {
        await using var db = CreateDb();
        db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, incidentId, chargeId, _actor.UserId));
        await db.SaveChangesAsync();
    }

    private async Task<(Incident Incident, Guid ReviewId)> SubmittedAsync()
    {
        var incident = await CreateDraftAsync(Officer);
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        return (incident, reviewId);
    }

    private async Task<Incident> CreateDraftAsync(Guid author)
    {
        ActAs(author, AgencyA, RoleNames.Officer);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = Details("Burglary of a business"),
        });

        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident;
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        await db.AgencyConfigurations.IgnoreQueryFilters().Where(c => c.AgencyId == AgencyA && c.Key == key).ExecuteDeleteAsync();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    private async Task<RecordStatus> StatusAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).Select(i => i.Status).SingleAsync();
    }

    private IncidentDetails Details(string description) => new()
    {
        IncidentNum = _numbers.Next("26-"),
        LocalNum = "",
        Description = description,
        CFSNum = "",
    };

    /// <summary>A save of <paramref name="incident"/>'s details: the number as it is, which a save cannot change.</summary>
    private static IncidentDetails Details(Incident incident, string description) => new()
    {
        IncidentNum = incident.IncidentNum,
        LocalNum = "",
        Description = description,
        CFSNum = "",
    };

    private void ActAsOfficer() => ActAs(Officer, AgencyA, RoleNames.Officer);
    private void ActAsSergeant() => ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);

    private void ActAs(Guid userId, Guid agencyId, params string[] roles)
    {
        _actor.UserId = userId;
        _actor.AgencyId = agencyId;
        _actor.Roles = roles.ToHashSet();
    }

    private AppDbContext CreateDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    /// <summary>The save at its record's present version (<see cref="TestRecordVersions"/>).</summary>
    private T Versioned<T>(T command) where T : class => TestRecordVersions.Current(_provider, command);

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class Actor
    {
        public Guid UserId { get; set; }
        public Guid AgencyId { get; set; }
        public HashSet<string> Roles { get; set; } = [];
    }

    private sealed class NoLockHolders : IUserRecordAccess
    {
        public Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(RecordAccess.For(agencyId, userId, static _ => false));
    }

    private sealed class ActorTenantProvider(Actor actor) : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => actor.AgencyId;
        public Guid GetUserId() => actor.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class ActorUserContext(Actor actor) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => actor.Roles.Contains(roleName);
        public bool IsDemoUser => false;
    }

    private sealed class FakeDirectory : ICaseAssigneeDirectory
    {
        private readonly Dictionary<Guid, Guid> _agencyByUser = [];

        public void Add(Guid userId, Guid agencyId) => _agencyByUser[userId] = agencyId;

        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CaseAssigneeDto>>(_agencyByUser
                .Where(x => x.Value == agencyId)
                .Select(x => new CaseAssigneeDto(x.Key, x.Key.ToString(), RoleNames.Investigator))
                .ToList());

        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default)
            => Task.FromResult(_agencyByUser.TryGetValue(userId, out var a) && a == agencyId);
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }
}
