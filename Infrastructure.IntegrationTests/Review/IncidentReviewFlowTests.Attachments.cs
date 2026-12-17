using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Review;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Roadmap 1.8, A3, through the attachment requests: a report's files change as the report does. While it waits for
/// review nothing changes them, and a refused upload leaves no stored file; once approved, only the user's own amendment
/// lets a file in, and the user is then among the report's contributors.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    private const string Photo = "ScenePhotograph";
    private static readonly Guid SecondOfficer = Guid.NewGuid();

    private readonly MemoryRecordFileStore _files = new();

    [Fact]
    public async Task No_file_on_a_report_waiting_for_review_changes_and_a_refused_upload_leaves_no_file()
    {
        var incident = await CreateDraftAsync(Officer);
        await using var uploads = new TestUploads();
        ActAsOfficer();
        var kept = await AddFileAsync(uploads, AttachmentOwnerTypes.Incident, incident.Id, "Front door");
        var removed = await AddFileAsync(uploads, AttachmentOwnerTypes.Incident, incident.Id, "Back door");
        ActAsSergeant();
        await Send(new RemoveAttachmentCommand(removed.Id, "Added in error."));
        ActAsOfficer();
        await Send(new SubmitIncidentForReviewCommand(incident.Id));

        Assert.Equal("incident.review.pending", (await Assert.ThrowsAsync<DomainException>(() =>
            AddFileAsync(uploads, AttachmentOwnerTypes.Incident, incident.Id, "Side gate"))).Code);
        Assert.Equal(2, _files.Files.Count);
        Assert.Equal("incident.review.pending", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateAttachmentDetailsCommand(kept.Id, Photo, "Front door, pry marks", null, null, kept.Version)))).Code);
        ActAsSergeant();
        Assert.Equal("incident.review.pending", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RemoveAttachmentCommand(kept.Id, "Added in error.")))).Code);
        Assert.Equal("incident.review.pending", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RestoreAttachmentCommand(removed.Id)))).Code);
    }

    [Fact]
    public async Task An_approved_report_takes_a_file_only_in_the_users_amendment_and_the_user_becomes_a_contributor()
    {
        var incident = await ApprovedAsync();
        await using var uploads = new TestUploads();
        _directory.Add(SecondOfficer, AgencyA);
        ActAs(SecondOfficer, AgencyA, RoleNames.Officer);

        Assert.Equal("incident.amendment.required", (await Assert.ThrowsAsync<DomainException>(() =>
            AddFileAsync(uploads, AttachmentOwnerTypes.Incident, incident.Id, "Later photo"))).Code);
        Assert.Empty(_files.Files);
        Assert.DoesNotContain(SecondOfficer, await ContributorsAsync(incident.Id));

        await Send(new StartIncidentAmendmentCommand(incident.Id, "Add the photo the DA asked for."));
        var added = await AddFileAsync(uploads, AttachmentOwnerTypes.Incident, incident.Id, "Later photo");

        Assert.Equal("INC-A1", added.Reference);
        Assert.Contains(SecondOfficer, await ContributorsAsync(incident.Id));
        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.NotNull(Assert.Single(stored.Amendments).FirstChangedAtUtc);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
    }

    [Fact]
    public async Task No_file_on_an_arrest_waiting_for_review_changes_and_an_approved_one_needs_the_users_amendment()
    {
        // Where arrests are reviewed (the helper says so for the agency).
        var approved = await ApprovedArrestAsync();
        var pending = await CreateDraftArrestAsync(Officer);
        await using var uploads = new TestUploads();
        ActAsOfficer();
        await Send(new SubmitArrestForReviewCommand(pending.Id));
        Assert.Equal("arrest.review.pending", (await Assert.ThrowsAsync<DomainException>(() =>
            AddFileAsync(uploads, AttachmentOwnerTypes.Arrest, pending.Id, "Booking photo"))).Code);
        Assert.Empty(_files.Files);

        // Past its draft, the arrest's files change under its lock, which an approved arrest gives only in an amendment.
        Assert.Equal("record.lock.required", (await Assert.ThrowsAsync<DomainException>(() =>
            AddFileAsync(uploads, AttachmentOwnerTypes.Arrest, approved.Id, "Booking photo"))).Code);
        Assert.Equal("arrest.amendment.required", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AcquireArrestLockCommand(approved.Id)))).Code);

        await Send(new StartArrestAmendmentCommand(approved.Id, "Add the photo of the injury at booking."));
        Assert.Equal("ARR-A1", (await AddFileAsync(uploads, AttachmentOwnerTypes.Arrest, approved.Id, "Booking photo")).Reference);
        Assert.Single(_files.Files);
    }

    private async Task<AttachmentDto> AddFileAsync(TestUploads uploads, string ownerType, Guid ownerId, string title) =>
        await Send(new AddAttachmentCommand(ownerType, ownerId, await uploads.BufferAsync(TestUploads.Jpeg()), Photo, title));

    private async Task<IReadOnlyCollection<Guid>> ContributorsAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
        return await IncidentReviewSupport.GetContributorsAsync(db, incident, CancellationToken.None);
    }
}
