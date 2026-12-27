using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Dispatch's correction written on a report with nobody's accept (roadmap 1G.0, D17): the call number and when it was reported, by no
/// user, and only on a report nobody has approved, submitted, finished or is editing.
/// </summary>
public sealed class IncidentDispatchCorrectionTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);
    private static readonly Guid Officer = Guid.NewGuid(), Sergeant = Guid.NewGuid();
    private static readonly DateTime Taken = new(2026, 12, 20, 20, 5, 0, DateTimeKind.Utc), Corrected = new(2026, 12, 20, 19, 45, 0, DateTimeKind.Utc);

    private static UserModificationContext By(Guid user) => new(user);

    private static DefaultLifecyclePolicy<Incident> Lifecycle() => new(new DefaultClosePolicy<Incident>());

    private static Incident Draft()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(), AgencyId = Guid.NewGuid(), TimeZone = Chicago, ReportedOnUtc = Taken,
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "L-7", Description = "Bicycle taken.", CFSNum = "26-0001" },
        });
        incident.ClearDomainEvents();
        return incident;
    }

    private static void Correct(Incident incident, string number = "26-0002", DateTime? at = null) =>
        incident.CorrectFromDispatch(number, at ?? Corrected, Chicago, LockTimeout);

    private static string Refused(Incident incident, string number = "26-0002", DateTime? at = null)
    {
        var code = Assert.Throws<DomainException>(() => Correct(incident, number, at)).Code;
        Assert.Equal(("26-0001", (DateTime?)Taken), (incident.CFSNum, incident.ReportedOnUtc));
        return code;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void It_writes_the_number_and_the_time_and_names_nobody(bool open)
    {
        var incident = Draft();
        if (open)
            incident.Open(By(Officer), Lifecycle());
        incident.ClearDomainEvents();
        var modifiedBy = incident.ModifiedBy;

        Correct(incident);

        Assert.Equal(("26-0002", (DateTime?)Corrected, (short?)-360, "Bicycle taken.", "L-7", "26-000001"),
            (incident.CFSNum, incident.ReportedOnUtc, incident.ReportedOnOffsetMinutes, incident.Description, incident.LocalNum, incident.IncidentNum));
        Assert.Equal(modifiedBy, incident.ModifiedBy);
        Assert.False(incident.IsLocked);
        var updated = Assert.Single(incident.DomainEvents.OfType<IncidentDetailsUpdatedDomainEvent>());
        Assert.Equal((null, Corrected, "26-0002"), (updated.ModifiedBy, updated.ReportedOnUtc, updated.Details.CFSNum));
    }

    [Fact]
    public void A_report_somebody_is_editing_waits_until_the_lock_is_over()
    {
        var incident = Draft();
        incident.AcquireLock(By(Officer), LockTimeout);

        Assert.Equal("record.locked", Refused(incident));
        // A lock past its time is free, as it is for the next person.
        incident.CorrectFromDispatch("26-0002", Corrected, Chicago, TimeSpan.Zero);
        Assert.Equal("26-0002", incident.CFSNum);
    }

    [Fact]
    public void A_report_in_review_or_ever_approved_is_not_corrected()
    {
        var incident = Draft();
        incident.SubmitForReview(By(Officer), 0, 0, LockTimeout);
        Assert.Equal("incident.review.pending", Refused(incident));

        incident.ApproveReport(incident.PendingReview!.Id, By(Sergeant), ReportReviewPolicy.Defaults, Lifecycle(), [Officer], 0, null);
        Assert.Equal(Incident.ApprovedForDispatchCode, Refused(incident));

        // Not under an amendment either: a person who opened one is changing it.
        incident.StartAmendment(By(Officer), "Add the serial number.", LockTimeout);
        Assert.Equal(Incident.ApprovedForDispatchCode, Refused(incident));
    }

    [Fact]
    public void A_returned_report_can_be_corrected()
    {
        var incident = Draft();
        incident.SubmitForReview(By(Officer), 0, 0, LockTimeout);
        incident.ReturnReport(incident.PendingReview!.Id, By(Sergeant), [Officer], "Fix the time.");

        Correct(incident);

        Assert.Equal((DateTime?)Corrected, incident.ReportedOnUtc);
    }

    [Fact]
    public void A_closed_or_voided_or_deleted_report_is_not_corrected()
    {
        var closed = Draft();
        closed.Open(By(Officer), Lifecycle());
        closed.Close(By(Officer), Lifecycle());
        Assert.Equal(Incident.FinishedForDispatchCode, Refused(closed));

        var voided = Draft();
        voided.Open(By(Officer), Lifecycle());
        voided.Void("Duplicate report.", By(Sergeant), LockTimeout);
        Assert.Equal(Incident.FinishedForDispatchCode, Refused(voided));

        var deleted = Draft();
        deleted.Delete(By(Officer), LockTimeout);
        Assert.Equal(Incident.FinishedForDispatchCode, Refused(deleted));
    }

    [Fact]
    public void A_value_the_report_cannot_hold_is_refused_as_its_own_page_refuses_it()
    {
        var incident = Draft();
        incident.UpdateDetails(incident.Details, new DateTime(2026, 12, 20, 19, 50, 0, DateTimeKind.Utc), By(Officer));

        Assert.Equal(Incident.ReportedBeforeStartCode, Refused(incident));
        Assert.Equal("incident.cfsnum.length", Refused(incident, new string('9', IncidentDetails.MaxNumberLength + 1), Taken));
    }
}
