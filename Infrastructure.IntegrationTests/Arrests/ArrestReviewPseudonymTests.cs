using Infrastructure.IntegrationTests.Attachments;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// Roadmap 1.27: an arrest's review comments and amendment reasons are shown under the pseudonyms of the incidents it is on (the owner's ruling
/// of 24 December 2026), and hold it there as its narratives do; a refusal that quotes a narrative's title gives it as its reader is shown it;
/// and whoever puts another primary incident in the place of one hidden from them is not told that it protects a victim.
/// </summary>
public sealed class ArrestReviewPseudonymTests : ArrestCustodyHarness, IAsyncLifetime
{
    private const string Written = "Ask Alma Pseudovictim for her statement.";
    private const string Shown = "Ask [A.B.] for her statement.";
    private static readonly IReadOnlySet<string> Holder = Permissions.All.ToHashSet();
    private static readonly IReadOnlySet<string> NonHolder = Permissions.All.Except([Permissions.RecordsPseudonym]).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();
    private readonly TestUploads _uploads = new();

    public ArrestReviewPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
    }

    public Task InitializeAsync() => ReviewedAsync($"{ReportApprovalTypes.Incident},{ReportApprovalTypes.Arrest}");

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private async Task ReviewedAsync(string types)
    {
        await using var db = CreateDb();
        // What a report needs before it is submitted is tested elsewhere.
        string[] keys = [ConfigurationKeys.IncidentRequiredFields, ConfigurationKeys.ReportApprovalRequired];
        await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && keys.Contains(c.Key)).ExecuteDeleteAsync();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ReportApprovalRequired, types));
        await db.SaveChangesAsync();
    }

    /// <summary>UserA's arrest, linked to a report on which Alma Pseudovictim is a victim with the pseudonym "A.B.".</summary>
    private async Task<(Guid ArrestId, Guid IncidentId)> OnTheReportAsync()
    {
        ActAs(UserA, AgencyA);
        var arrestId = await ArrestAsync();
        return (arrestId, await LinkedWithVictimAsync(arrestId, "Pseudovictim", "Alma", "A.B."));
    }

    /// <summary>UserA submits the arrest and UserB returns it, both seeing true names. UserA acts after.</summary>
    private async Task ReturnedAsync(Guid arrestId, string comments)
    {
        ActWith(Holder);
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrestId));
        ActAs(UserB, AgencyA);
        await Send(new ReturnArrestReportCommand(arrestId, reviewId, comments));
        ActAs(UserA, AgencyA);
    }

    /// <summary>UserB approves the arrest and UserA starts an amendment of it, both seeing true names.</summary>
    private async Task AmendedAsync(Guid arrestId, string note, string reason)
    {
        ActWith(Holder);
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrestId));
        ActAs(UserB, AgencyA);
        await Send(new ApproveArrestReportCommand(arrestId, reviewId, note));
        ActAs(UserA, AgencyA);
        await Send(new StartArrestAmendmentCommand(arrestId, reason));
    }

    /// <summary>UserB takes the open arrest's lock over from UserA, who sees true names, and gives it back. UserA acts after.</summary>
    private async Task TakenOverAsync(Guid arrestId, string reason)
    {
        ActWith(Holder);
        await Send(new AcquireArrestLockCommand(arrestId));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Supervisor, Holder);
        await Send(new TakeOverArrestLockCommand(arrestId, reason));
        await Send(new ReleaseArrestLockCommand(arrestId));
        ActAs(UserA, AgencyA);
    }

    /// <summary>As <see cref="TakenOverAsync"/>, the lock of a narrative of the arrest that names nobody.</summary>
    private async Task NarrativeTakenOverAsync(Guid arrestId, string reason)
    {
        ActWith(Holder);
        var narrativeId = await NarrativeAsync(NarrativeOwnerTypes.Arrest, arrestId, "Transport");
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Supervisor, Holder);
        await Send(new TakeOverNarrativeLockCommand(narrativeId, reason));
        ActAs(UserA, AgencyA);
    }

    private async Task<Guid> NarrativeAsync(string ownerType, Guid ownerId, string title)
    {
        var number = await Send(new CreateNarrativeCommand(ownerType, ownerId, title, "He followed her home."));
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }

    private IEnumerable<AuditAccessEntry> RowsShowingTheVictim(string request) =>
        _audit.Entries.Where(e => e.RequestName == request && e.Subjects.Any(s => s.RecordType == AuditSubjects.VictimPseudonym));

    // ---- Review comments and amendment reasons ----

    [Fact]
    public async Task A_return_comment_shows_the_pseudonym_in_the_review_and_the_returned_list()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await ReturnedAsync(arrestId, Written);

        ActWith(NonHolder);
        _audit.Clear();
        Assert.Equal(Shown, Assert.Single((await Send(new GetArrestReviewQuery(arrestId))).History).Comments);
        Assert.Equal(Shown, Assert.Single((await Send(new GetArrestsReturnedToMeQuery())).Items).ReturnComments);
        Assert.Empty(RowsShowingTheVictim(nameof(GetArrestReviewQuery)));
        Assert.Empty(RowsShowingTheVictim(nameof(GetArrestsReturnedToMeQuery)));

        // One who may see the name reads what was written, and both views say so in the audit log.
        ActWith(Holder);
        Assert.Equal(Written, Assert.Single((await Send(new GetArrestReviewQuery(arrestId))).History).Comments);
        Assert.Equal(Written, Assert.Single((await Send(new GetArrestsReturnedToMeQuery())).Items).ReturnComments);
        Assert.Single(RowsShowingTheVictim(nameof(GetArrestReviewQuery)));
        Assert.Single(RowsShowingTheVictim(nameof(GetArrestsReturnedToMeQuery)));
    }

    [Fact]
    public async Task An_approval_note_and_an_amendments_reason_show_the_pseudonym()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await AmendedAsync(arrestId, "Alma Pseudovictim was called.", Written);

        ActWith(NonHolder);
        var review = await Send(new GetArrestReviewQuery(arrestId));
        Assert.Equal("[A.B.] was called.", Assert.Single(review.History).Comments);
        Assert.Equal(Shown, Assert.Single(review.Amendments).Reason);

        ActWith(Holder);
        review = await Send(new GetArrestReviewQuery(arrestId));
        Assert.Equal("Alma Pseudovictim was called.", Assert.Single(review.History).Comments);
        Assert.Equal(Written, Assert.Single(review.Amendments).Reason);
    }

    /// <summary>On an approved report the reason of a lock takeover is an amendment's, so whoever lost the lock is told it as the review shows it.</summary>
    [Fact]
    public async Task The_notice_of_a_lock_taken_over_on_an_approved_arrest_gives_the_amendments_reason_as_the_review_does()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await AmendedAsync(arrestId, "Checked.", "Wrong booking time.");
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Supervisor, Holder);
        await Send(new TakeOverArrestLockCommand(arrestId, Written));
        ActAs(UserA, AgencyA);

        foreach (var (permissions, expected) in new[] { (NonHolder, Shown), (Holder, Written) })
        {
            ActWith(permissions);
            Assert.Equal(expected, (await Send(new GetArrestReviewQuery(arrestId))).Amendments.Single(a => a.UserId == UserB).Reason);
            Assert.Equal(expected, (await Send(new GetLockTakeoverNoticeQuery(arrestId)))!.Reason);
        }
    }

    /// <summary>Each arrest of the returned list goes by its own incidents.</summary>
    [Fact]
    public async Task The_returned_list_shows_each_arrests_comment_under_its_own_incidents()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await ReturnedAsync(arrestId, Written);
        var other = await ArrestAsync();
        await LinkedAsync(other);
        await ReturnedAsync(other, Written);

        ActWith(NonHolder);
        var returned = (await Send(new GetArrestsReturnedToMeQuery())).Items.ToDictionary(i => i.ArrestId, i => i.ReturnComments);
        Assert.Equal((Shown, Written), (returned[arrestId], returned[other]));
    }

    /// <summary>One who may see the names on their own reports alone sees this one's on UserB's arrest only if the report is theirs.</summary>
    [Fact]
    public async Task A_grant_that_does_not_cover_the_incident_shows_the_pseudonym()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await ReturnedAsync(arrestId, Written);
        var ownOnly = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };

        ActWith(Holder, ownOnly);
        Assert.Equal(Written, Assert.Single((await Send(new GetArrestReviewQuery(arrestId))).History).Comments);
        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        Assert.Equal(Shown, Assert.Single((await Send(new GetArrestReviewQuery(arrestId))).History).Comments);
    }

    /// <summary>Outside Texas an agency's screens may show true names (1.27).</summary>
    [Fact]
    public async Task With_true_names_on_its_screens_an_agency_shows_the_comment_as_written()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await ReturnedAsync(arrestId, Written);
        await StateIsAsync("OK");
        await SettingAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off);

        ActWith(NonHolder);
        Assert.Equal(Written, Assert.Single((await Send(new GetArrestReviewQuery(arrestId))).History).Comments);
        await UnlinkAsync(arrestId, byThePage: false);
    }

    /// <summary>
    /// Off the incident the comment would be read as written, so it holds the arrest there, as a narrative does. So would the reason of a lock
    /// takeover on a report not approved yet, which only the audit log keeps, withheld while the arrest is on the incident; and that of a
    /// narrative's lock, which whoever lost it is told.
    /// </summary>
    [Theory]
    [InlineData("comment", false)]
    [InlineData("comment", true)]
    [InlineData("amendment", true)]
    [InlineData("takeover", false)]
    [InlineData("takeover", true)]
    [InlineData("narrative takeover", false)]
    [InlineData("narrative takeover", true)]
    public async Task Only_one_who_may_see_the_name_takes_the_arrest_off_while_its_review_names_the_victim(string typed, bool byThePage)
    {
        var (arrestId, _) = await OnTheReportAsync();
        switch (typed)
        {
            case "comment": await ReturnedAsync(arrestId, Written); break;
            case "amendment": await AmendedAsync(arrestId, "Checked.", Written); break;
            case "narrative takeover": await NarrativeTakenOverAsync(arrestId, Written); break;
            default: await TakenOverAsync(arrestId, Written); break;
        }

        ActWith(NonHolder);
        var refused = await Assert.ThrowsAsync<DomainException>(() => UnlinkAsync(arrestId, byThePage));
        Assert.Equal((ArrestPseudonyms.HeldCode, ArrestPseudonyms.ReviewHeldMessage), (refused.Code, refused.Message));

        ActWith(Holder);
        await UnlinkAsync(arrestId, byThePage);
        await using var db = CreateDb();
        Assert.False(await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    [Fact]
    public async Task A_review_that_does_not_name_the_victim_holds_nothing()
    {
        var (arrestId, _) = await OnTheReportAsync();
        await TakenOverAsync(arrestId, "Off shift.");
        await ReturnedAsync(arrestId, "Add the arresting charge.");
        ActWith(NonHolder);
        await UnlinkAsync(arrestId, byThePage: true);
        await using var db = CreateDb();
        Assert.False(await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == arrestId));
    }

    // ---- A narrative being edited ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_arrest_refused_for_a_narrative_being_edited_gives_its_title_as_the_reader_is_shown_it(bool approve)
    {
        var (arrestId, _) = await OnTheReportAsync();
        var narrativeId = await NarrativeAsync(NarrativeOwnerTypes.Arrest, arrestId, "Statement of Alma Pseudovictim");
        var reviewId = approve ? await Send(new SubmitArrestForReviewCommand(arrestId)) : Guid.Empty;
        await LockedAsync(narrativeId);
        Task Refused() => approve ? Send(new ApproveArrestReportCommand(arrestId, reviewId)) : Send(new SubmitArrestForReviewCommand(arrestId));

        ActAs(UserB, AgencyA);
        ActWith(NonHolder);
        var verb = approve ? "approve" : "submit";
        await AssertRefusedAsync("arrest.review.narrative-being-edited",
            $"The narrative \"Statement of [A.B.]\" is being edited. Save or cancel it, then {verb} the arrest report.", Refused);
        ActWith(Holder);
        await AssertRefusedAsync("arrest.review.narrative-being-edited",
            $"The narrative \"Statement of Alma Pseudovictim\" is being edited. Save or cancel it, then {verb} the arrest report.", Refused);
    }

    [Theory]
    [InlineData("submit")]
    [InlineData("approve")]
    [InlineData("close")]
    public async Task An_incident_refused_for_a_narrative_being_edited_gives_its_title_as_the_reader_is_shown_it(string step)
    {
        var (_, incidentId) = await OnTheReportAsync();
        var narrativeId = await NarrativeAsync(NarrativeOwnerTypes.Incident, incidentId, "Statement of Alma Pseudovictim");
        var reviewId = Guid.Empty;
        if (step == "close")
            await ReviewedAsync(ReportApprovalTypes.Arrest);
        else
            await using (var db = CreateDb())
                await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(u => u
                    .SetProperty(i => i.Status, RecordStatus.Draft).SetProperty(i => i.ReviewStatus, ReviewStatuses.NotSubmitted));
        if (step == "approve")
            reviewId = await Send(new SubmitIncidentForReviewCommand(incidentId));
        await LockedAsync(narrativeId);
        Task Refused() => step switch
        {
            "submit" => Send(new SubmitIncidentForReviewCommand(incidentId)),
            "approve" => Send(new ApproveIncidentReportCommand(incidentId, reviewId)),
            _ => Send(new CloseIncidentCommand(incidentId, Force: true)),
        };

        ActAs(UserB, AgencyA);
        ActWith(NonHolder);
        await AssertRefusedAsync("incident.close.narrative-being-edited",
            "The narrative \"Statement of [A.B.]\" is being edited. Save or cancel it, then close the report.", Refused);
        ActWith(Holder);
        await AssertRefusedAsync("incident.close.narrative-being-edited",
            "The narrative \"Statement of Alma Pseudovictim\" is being edited. Save or cancel it, then close the report.", Refused);
    }

    private static async Task AssertRefusedAsync(string code, string message, Func<Task> send)
    {
        var refused = await Assert.ThrowsAsync<DomainException>(send);
        Assert.Equal((code, message), (refused.Code, refused.Message));
    }

    /// <summary>UserA is editing the narrative. By its row: once the report waits for review no request takes the lock, but one taken before may remain.</summary>
    private async Task LockedAsync(Guid narrativeId)
    {
        await using var db = CreateDb();
        await db.Narratives.Where(n => n.Id == narrativeId).ExecuteUpdateAsync(u => u
            .SetProperty(n => n.LockedByUserId, UserA).SetProperty(n => n.LockedAtUtc, DateTime.UtcNow).SetProperty(n => n.LockedByAgencyId, AgencyA));
    }

    // ---- A primary incident hidden from whoever puts another in its place ----

    /// <summary>
    /// Whoever cannot see the primary incident is shown none, and is told nothing of it when they choose one: the arrest stays on it by a link,
    /// whether or not it protects a victim and whatever the arrest holds, so what its pseudonyms hide stays hidden.
    /// </summary>
    [Theory]
    [InlineData(true, "restricted", "")]
    [InlineData(true, "restricted", "narrative")]
    [InlineData(true, "restricted", "file")]
    [InlineData(true, "restricted", "review")]
    [InlineData(true, "deleted", "narrative")]
    [InlineData(true, "out of scope", "narrative")]
    [InlineData(false, "restricted", "narrative")]
    [InlineData(false, "deleted", "narrative")]
    [InlineData(false, "out of scope", "narrative")]
    public async Task A_hidden_primary_incident_with_no_link_keeps_the_arrest_when_another_is_chosen(bool isProtected, string why, string holds)
    {
        ActAs(UserA, AgencyA);
        var arrestId = await ArrestAsync();
        var hidden = isProtected ? await LinkedWithVictimAsync(arrestId, "Pseudovictim", "Alma", "A.B.") : await LinkedAsync(arrestId);
        var narrativeId = await NarrativeAsync(NarrativeOwnerTypes.Arrest, arrestId, holds == "narrative" ? "Statement of Alma Pseudovictim" : "Transport");
        if (holds == "file")
            await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Arrest, arrestId, await _uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Statement"));
        if (holds == "review")
            await ReturnedAsync(arrestId, Written);
        await SavePageAsync(arrestId, hidden);
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, hidden));
        if (why == "deleted")
        {
            // Only a draft can be deleted.
            await using var draft = CreateDb();
            await draft.Incidents.Where(i => i.Id == hidden).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, RecordStatus.Draft));
            await Send(new SoftDeleteIncidentCommand(hidden));
        }
        if (why == "restricted")
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, hidden,
                await CreateNameAsync("YOUNG", "PAT", DateTime.UtcNow.Date.AddYears(-15)), await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));

        ActAs(UserB, AgencyA);
        var chosen = await CreateIncidentAsync(number: NextIncidentNumber("26-APC"));
        ActWith(NonHolder.Except([Permissions.IncidentDelete, Permissions.RestrictedJuvenile]).ToHashSet(), why == "out of scope"
            ? new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own }
            : new Dictionary<string, PermissionScope>());
        Assert.Null(await Send(new GetIncidentByIdQuery(hidden)));
        Assert.Null((await Send(new GetArrestByIdQuery(arrestId)))!.PrimaryIncidentId);
        Assert.Empty((await Send(new GetArrestNibrsQuery(arrestId)))!.Incidents);
        await SavePageAsync(arrestId, chosen);

        Assert.Equal(chosen, (await Send(new GetArrestByIdQuery(arrestId)))!.PrimaryIncidentId);
        Assert.Equal(chosen, Assert.Single((await Send(new GetArrestNibrsQuery(arrestId)))!.Incidents).IncidentId);
        Assert.Null(await Send(new GetIncidentByIdQuery(hidden)));
        if (isProtected && holds == "narrative")
            Assert.Equal("Statement of [Name withheld]", (await Send(new GetNarrativeByIdQuery(narrativeId)))!.Title);
        await using var db = CreateDb();
        var links = await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).ToDictionaryAsync(l => l.IncidentId, l => l.ReportAsArrestee);
        // On the hidden one as it was: not reported as its arrestee.
        Assert.Equal(new Dictionary<Guid, bool> { [hidden] = false, [chosen] = true }, links);
        // No part in the hidden one that would open it to them later (1.3 D44).
        Assert.False(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == hidden && g.UserId == UserB));
    }
}
