using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Post-MVP item 1, PR 2, through the arrest review requests: the arresting officer answers for the arrest as its writer
/// does, so they cannot approve it and find it in their queue when it is returned; the officers are part of what the
/// review fixes while it waits. The transporting and assisting officers are not authors.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    /// <summary>Names <paramref name="userId"/> in <paramref name="role"/> on the arrest, as the page's save would have stored it.</summary>
    private async Task NameArrestOfficerAsync(Arrest arrest, string role, Guid userId, string name)
    {
        await using var db = CreateDb();
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(arrest), role, userId, name, null, 0,
            arrest.CreatedBy, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_supervisor_named_as_the_arresting_officer_cannot_approve_the_arrest_but_one_who_only_drove_can()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        await NameArrestOfficerAsync(arrest, OfficerOfRecordRoles.Arresting, Sergeant, "Sam Sergeant");
        await NameArrestOfficerAsync(arrest, OfficerOfRecordRoles.Transporting, OtherSergeant, "Otto Sergeant");
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));

        ActAsSergeant();
        // Not in their queue either: the queue offers nothing the approval would refuse.
        Assert.DoesNotContain(arrest.Id, (await Send(new GetArrestsAwaitingReviewQuery())).Items.Select(i => i.ArrestId));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveArrestReportCommand(arrest.Id, reviewId)));
        Assert.Equal("arrest.review.self-approval", refused.Code);

        // The supervisor who only took the arrestee in is no author of it.
        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Contains(arrest.Id, (await Send(new GetArrestsAwaitingReviewQuery())).Items.Select(i => i.ArrestId));
        await Send(new ApproveArrestReportCommand(arrest.Id, reviewId));
        Assert.Equal(RecordStatus.Open, (await StoredArrestAsync(arrest.Id)).Status);
    }

    [Fact]
    public async Task An_arrest_returned_for_changes_is_in_its_arresting_officers_queue_and_its_officers_wait_with_it()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        await NameArrestOfficerAsync(arrest, OfficerOfRecordRoles.Arresting, NamedOfficer, "Nora Named");
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));

        // Nothing about the officers changes while the arrest waits.
        var waiting = await Assert.ThrowsAsync<DomainException>(() =>
            NameArrestOfficerAsync(arrest, OfficerOfRecordRoles.Transporting, Officer, "Oscar Officer"));
        Assert.Equal("arrest.review.pending", waiting.Code);

        ActAsSergeant();
        await Send(new ReturnArrestReportCommand(arrest.Id, reviewId, "Add the booking number."));

        // Neither typed nor submitted it, and answers for it.
        ActAs(NamedOfficer, AgencyA, RoleNames.Officer);
        Assert.Contains(arrest.Id, (await Send(new GetArrestsReturnedToMeQuery())).Items.Select(i => i.ArrestId));
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Officer);
        Assert.DoesNotContain(arrest.Id, (await Send(new GetArrestsReturnedToMeQuery())).Items.Select(i => i.ArrestId));

        await using var db = CreateDb();
        Assert.Equal([OfficerOfRecordRoles.Arresting], await db.OfficersOfRecord.Where(o => o.OwnerId == arrest.Id).Select(o => o.Role).ToListAsync());
    }
}
