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
/// Correct incident number (the owner's rulings of 14 December 2026, <c>Documents/rulings/web-incidents.md</c>): the
/// number is read only on every edit after the report is created, and a separate act changes it, with a reason, to a
/// number NIBRS can report.
/// </summary>
public sealed class IncidentNumberCorrectionTests
{
    private static readonly Guid Clerk = new("0c1e2d3f-0000-4000-8000-000000000001");
    private static readonly Guid Officer = new("0c1e2d3f-0000-4000-8000-000000000002");
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);
    private const string Original = "26-0001";

    private static Incident NewIncident() =>
        new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = new Guid("0c1e2d3f-0000-4000-8000-0000000000aa"),
            AgencyId = new Guid("0c1e2d3f-0000-4000-8000-0000000000bb"),
            Details = new IncidentDetails { IncidentNum = Original, LocalNum = "", Description = "Burglary", CFSNum = "" },
        });

    private static UserModificationContext As(Guid user) => new(user);

    private static DefaultLifecyclePolicy<Incident> Policy() => new(new DefaultClosePolicy<Incident>());

    private static Incident Opened()
    {
        var incident = NewIncident();
        incident.Open(As(Officer), Policy());
        incident.ClearDomainEvents();
        return incident;
    }

    [Fact]
    public void Correcting_replaces_the_number_and_keeps_the_old_one_with_the_reason()
    {
        var incident = Opened();

        incident.CorrectIncidentNumber("26-0002", "  State rejected the number (error 117)  ", As(Clerk), LockTimeout);

        Assert.Equal("26-0002", incident.IncidentNum);
        Assert.Equal("26-0002", incident.Details.IncidentNum);
        Assert.Equal(Original, incident.PreviousIncidentNum);
        Assert.Equal("State rejected the number (error 117)", incident.NumberCorrectionReason);
        Assert.Equal(Clerk, incident.NumberCorrectedByUserId);
        Assert.NotNull(incident.NumberCorrectedAtUtc);
        Assert.Equal(RecordStatus.Open, incident.Status);

        var corrected = Assert.Single(incident.DomainEvents.OfType<IncidentNumberCorrectedDomainEvent>());
        Assert.Equal(incident.Id, corrected.IncidentId);
        Assert.Equal(Clerk, corrected.UserId);
        Assert.Equal(Original, corrected.PreviousNumber);
        Assert.Equal("26-0002", corrected.NewNumber);
        Assert.Equal("State rejected the number (error 117)", corrected.Reason);
        // Nothing else the report says changed: no details event.
        Assert.Empty(incident.DomainEvents.OfType<IncidentDetailsUpdatedDomainEvent>());
    }

    [Fact]
    public void The_number_is_trimmed_and_put_in_capitals()
    {
        var incident = Opened();

        incident.CorrectIncidentNumber("  26-ab12 ", "Typed in lower case", As(Clerk), LockTimeout);

        Assert.Equal("26-AB12", incident.IncidentNum);
    }

    [Fact]
    public void A_second_correction_keeps_only_the_latest_on_the_record()
    {
        var incident = Opened();
        incident.CorrectIncidentNumber("26-0002", "First", As(Clerk), LockTimeout);

        incident.CorrectIncidentNumber("26-0003", "Second", As(Clerk), LockTimeout);

        Assert.Equal("26-0003", incident.IncidentNum);
        Assert.Equal("26-0002", incident.PreviousIncidentNum);
        Assert.Equal("Second", incident.NumberCorrectionReason);
        Assert.Equal(2, incident.DomainEvents.OfType<IncidentNumberCorrectedDomainEvent>().Count());
    }

    [Theory]
    [InlineData("", "incident.number.required")]
    [InlineData("   ", "incident.number.required")]
    [InlineData("26 0002", "incident.number.blank")]
    [InlineData("26/0002", "incident.number.characters")]
    [InlineData("26_0002", "incident.number.characters")]
    [InlineData("26-000É", "incident.number.characters")]
    [InlineData("26-0000000002", "incident.number.too-long")]
    [InlineData("26-0001", "incident.number.unchanged")]
    [InlineData(" 26-0001 ", "incident.number.unchanged")]
    public void A_number_NIBRS_cannot_report_or_the_same_number_is_refused(string number, string code)
    {
        var incident = Opened();

        var refused = Assert.Throws<DomainException>(() => incident.CorrectIncidentNumber(number, "Reason", As(Clerk), LockTimeout));

        Assert.Equal(code, refused.Code);
        Assert.Equal(Original, incident.IncidentNum);
        Assert.Null(incident.PreviousIncidentNum);
        Assert.Empty(incident.DomainEvents);
    }

    [Fact]
    public void Twelve_characters_is_the_longest_number()
    {
        var incident = Opened();

        incident.CorrectIncidentNumber("26-000000002", "Reason", As(Clerk), LockTimeout);

        Assert.Equal(12, incident.IncidentNum.Length);
    }

    [Theory]
    [InlineData("", "incident.number.reason-required")]
    [InlineData("   ", "incident.number.reason-required")]
    public void A_reason_is_required(string reason, string code)
    {
        var incident = Opened();

        Assert.Equal(code, Assert.Throws<DomainException>(() =>
            incident.CorrectIncidentNumber("26-0002", reason, As(Clerk), LockTimeout)).Code);
        Assert.Equal(Original, incident.IncidentNum);
    }

    [Fact]
    public void A_reason_longer_than_500_characters_is_refused()
    {
        var incident = Opened();

        Assert.Equal("incident.number.reason-too-long", Assert.Throws<DomainException>(() =>
            incident.CorrectIncidentNumber("26-0002", new string('x', 501), As(Clerk), LockTimeout)).Code);

        incident.CorrectIncidentNumber("26-0002", new string('x', 500), As(Clerk), LockTimeout);
        Assert.Equal(500, incident.NumberCorrectionReason!.Length);
    }

    [Fact]
    public void A_draft_and_a_closed_report_can_be_corrected()
    {
        var draft = NewIncident();
        draft.CorrectIncidentNumber("26-0002", "Wrong number on create", As(Clerk), LockTimeout);
        Assert.Equal("26-0002", draft.IncidentNum);

        var closed = Opened();
        closed.Close(As(Officer), Policy());
        closed.CorrectIncidentNumber("26-0003", "State rejected it", As(Clerk), LockTimeout);
        Assert.Equal("26-0003", closed.IncidentNum);
        Assert.Equal(RecordStatus.Closed, closed.Status);
    }

    [Fact]
    public void A_voided_report_is_not_corrected()
    {
        var incident = Opened();
        incident.Void("Duplicate", As(Officer), LockTimeout);

        AssertRefused(incident, "incident.number.voided");
    }

    [Fact]
    public void An_archived_report_is_not_corrected()
    {
        var incident = Opened();
        incident.Close(As(Officer), Policy());
        incident.Archive(As(Officer), Policy());

        AssertRefused(incident, "incident.number.archived");
    }

    [Fact]
    public void A_deleted_report_is_not_corrected()
    {
        var incident = NewIncident();
        incident.Delete(As(Officer), LockTimeout);

        AssertRefused(incident, "incident.number.deleted");
    }

    [Fact]
    public void A_report_waiting_for_review_is_not_corrected()
    {
        var incident = NewIncident();
        incident.SubmitForReview(As(Officer), nibrsErrors: 0, nibrsWarnings: 0, LockTimeout);

        AssertRefused(incident, "incident.review.pending");
    }

    [Fact]
    public void Another_users_lock_refuses_it_and_the_correctors_own_does_not()
    {
        var incident = Opened();
        incident.AcquireLock(As(Officer), LockTimeout);

        AssertRefused(incident, "record.locked");

        incident.ReleaseLock(As(Officer));
        incident.AcquireLock(As(Clerk), LockTimeout);
        incident.CorrectIncidentNumber("26-0002", "Reason", As(Clerk), LockTimeout);
        Assert.Equal("26-0002", incident.IncidentNum);
    }

    [Fact]
    public void A_save_of_the_details_keeps_the_number_and_refuses_a_new_one()
    {
        var incident = NewIncident();

        var refused = Assert.Throws<DomainException>(() => incident.UpdateDetails(
            new IncidentDetails { IncidentNum = "26-0009", LocalNum = "", Description = "Changed", CFSNum = "" }, null, As(Officer)));

        Assert.Equal("incident.number.read-only", refused.Code);
        Assert.Equal(Original, incident.IncidentNum);
        Assert.Equal("Burglary", incident.Description);

        incident.UpdateDetails(
            new IncidentDetails { IncidentNum = Original, LocalNum = "", Description = "Changed", CFSNum = "" }, null, As(Officer));
        Assert.Equal("Changed", incident.Description);
    }

    [Fact]
    public void A_number_stored_with_blanks_around_it_is_kept_by_a_save_that_sends_it_trimmed()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = new Guid("0c1e2d3f-0000-4000-8000-0000000000aa"),
            AgencyId = new Guid("0c1e2d3f-0000-4000-8000-0000000000bb"),
            Details = new IncidentDetails { IncidentNum = " 26-0001 ", LocalNum = "", Description = "Burglary", CFSNum = "" },
        });

        incident.UpdateDetails(
            new IncidentDetails { IncidentNum = "26-0001", LocalNum = "", Description = "Changed", CFSNum = "" }, null, As(Officer));

        Assert.Equal("Changed", incident.Description);
        Assert.Equal(" 26-0001 ", incident.IncidentNum);
    }

    [Fact]
    public void The_check_alone_refuses_what_the_correction_would_and_changes_nothing()
    {
        var incident = Opened();
        incident.EnsureIncidentNumberCorrectable(As(Clerk), LockTimeout);
        Assert.Equal(Original, incident.IncidentNum);
        Assert.Empty(incident.DomainEvents);

        incident.AcquireLock(As(Officer), LockTimeout);
        Assert.Equal("record.locked",
            Assert.Throws<DomainException>(() => incident.EnsureIncidentNumberCorrectable(As(Clerk), LockTimeout)).Code);
    }

    private static void AssertRefused(Incident incident, string code)
    {
        incident.ClearDomainEvents();
        var refused = Assert.Throws<DomainException>(() =>
            incident.CorrectIncidentNumber("26-0002", "Reason", As(Clerk), LockTimeout));
        Assert.Equal(code, refused.Code);
        Assert.Equal(Original, incident.IncidentNum);
        Assert.Empty(incident.DomainEvents.OfType<IncidentNumberCorrectedDomainEvent>());
    }
}
