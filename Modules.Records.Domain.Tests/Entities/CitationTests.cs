using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class CitationTests
{
    private static readonly Guid TestJurisdictionId = Guid.NewGuid();
    private static readonly Guid TestAgencyId = Guid.NewGuid();
    private static readonly Guid TestUserId = Guid.NewGuid();

    [Fact]
    public void Constructor_InitializesDraftCitation()
    {
        var citation = CreateCitation();

        Assert.Equal(RecordStatus.Draft, citation.Status);
        Assert.False(citation.IsIssued);
    }

    [Fact]
    public void AcquireAndReleaseLock_RaiseGenericLockEvents()
    {
        var citation = CreateCitation();
        var context = new UserModificationContext(TestUserId);
        citation.ClearDomainEvents();

        citation.AcquireLock(context, TimeSpan.FromMinutes(10));
        citation.ReleaseLock(context);

        var acquired = Assert.Single(citation.DomainEvents.OfType<LockAcquiredDomainEvent<Citation>>());
        var released = Assert.Single(citation.DomainEvents.OfType<LockReleasedDomainEvent<Citation>>());

        Assert.Equal(citation.Id, acquired.AggregateId);
        Assert.Equal(TestUserId, acquired.UserId);
        Assert.Equal(citation.Id, released.AggregateId);
        Assert.Equal(TestUserId, released.UserId);
    }

    [Fact]
    public void Issue_RaisesCitationIssuedDomainEvent()
    {
        var citation = CreateCitation();
        var context = new UserModificationContext(TestUserId);
        citation.ClearDomainEvents();

        citation.IssueComplete(context);

        Assert.True(citation.IsIssued);

        var issued = Assert.Single(citation.DomainEvents.OfType<CitationIssuedDomainEvent>());
        Assert.Equal(citation.Id, issued.CitationId);
        Assert.Equal(TestUserId, issued.IssuedByUserId);
    }

    [Fact]
    public void Close_ChangesStatus_WhenPolicyAllows()
    {
        var citation = CreateCitation();
        var context = new UserModificationContext(TestUserId);
        var policy = new DefaultLifecyclePolicy<Citation>(new DefaultClosePolicy<Citation>());

        citation.Open(context, policy);
        citation.ClearDomainEvents();
        citation.Close(context, policy);

        Assert.Equal(RecordStatus.Closed, citation.Status);
        var evt = Assert.Single(citation.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Citation>>());
        Assert.Equal(RecordStatus.Open, evt.PreviousStatus);
        Assert.Equal(RecordStatus.Closed, evt.NewStatus);
    }

    [Fact]
    public void RecordCourtAppearanceChange_RaisesBothOldAndNewValues()
    {
        var citation = CreateCitation();
        citation.ClearDomainEvents();
        var was = new DateTime(2026, 12, 1, 9, 0, 0);
        var now = new DateTime(2026, 12, 8, 9, 0, 0);

        citation.RecordCourtAppearanceChange(was, now, previousDemandedEarlierHearing: false, demandedEarlierHearing: true, previousTimeZoneId: null);

        var evt = Assert.Single(citation.DomainEvents.OfType<CitationCourtAppearanceChangedDomainEvent>());
        Assert.Equal(citation.Id, evt.CitationId);
        Assert.Equal(citation.Id, evt.AggregateId);
        Assert.Equal(was, evt.PreviousAppearance);
        Assert.Equal(now, evt.Appearance);
        Assert.False(evt.PreviousDemandedEarlierHearing);
        Assert.True(evt.DemandedEarlierHearing);
    }

    [Fact]
    public void RecordCourtAppearanceChange_CarriesTheZoneOfEachTime()
    {
        var citation = new Citation(TestJurisdictionId, TestAgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-100",
            TimeZoneInfo.FindSystemTimeZoneById("America/Denver"));
        citation.ClearDomainEvents();

        citation.RecordCourtAppearanceChange(
            new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 8, 9, 0, 0), false, false, previousTimeZoneId: "America/Chicago");

        var evt = Assert.Single(citation.DomainEvents.OfType<CitationCourtAppearanceChangedDomainEvent>());
        Assert.Equal("America/Chicago", evt.PreviousCourtAppearanceTimeZoneId);
        Assert.Equal("America/Denver", evt.CourtAppearanceTimeZoneId);
    }

    [Fact]
    public void RecordCourtAppearanceChange_KeepsAnUnknownOldZoneUnknown()
    {
        var citation = new Citation(TestJurisdictionId, TestAgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-100",
            TimeZoneInfo.FindSystemTimeZoneById("America/Denver"));
        citation.ClearDomainEvents();

        citation.RecordCourtAppearanceChange(
            new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 8, 9, 0, 0), false, false, previousTimeZoneId: null);

        var evt = Assert.Single(citation.DomainEvents.OfType<CitationCourtAppearanceChangedDomainEvent>());
        Assert.Null(evt.PreviousCourtAppearanceTimeZoneId);
        Assert.Equal("America/Denver", evt.CourtAppearanceTimeZoneId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordCourtAppearanceChange_RaisesNothing_WhenNeitherChanged(bool demanded)
    {
        var citation = CreateCitation();
        citation.ClearDomainEvents();
        var appearance = new DateTime(2026, 12, 1, 9, 0, 0);

        citation.RecordCourtAppearanceChange(appearance, appearance, demanded, demanded, null);
        citation.RecordCourtAppearanceChange(null, null, demanded, demanded, null);

        Assert.Empty(citation.DomainEvents);
    }

    [Fact]
    public void RecordCourtAppearanceChange_RaisesForTheDemandAlone()
    {
        var citation = CreateCitation();
        citation.ClearDomainEvents();
        var appearance = new DateTime(2026, 12, 1, 9, 0, 0);

        citation.RecordCourtAppearanceChange(appearance, appearance, previousDemandedEarlierHearing: true, demandedEarlierHearing: false, previousTimeZoneId: null);

        var evt = Assert.Single(citation.DomainEvents.OfType<CitationCourtAppearanceChangedDomainEvent>());
        Assert.Equal(appearance, evt.Appearance);
        Assert.False(evt.DemandedEarlierHearing);
    }

    // Roadmap 1.3, D31: only a draft (pending) citation can be deleted, as only a draft incident can.

    [Fact]
    public void Delete_DraftCitation_SoftDeletesAndRaisesEvent()
    {
        var citation = CreateCitation();
        citation.ClearDomainEvents();

        citation.Delete(new UserModificationContext(TestUserId), TimeSpan.FromMinutes(10));

        Assert.True(citation.IsDeleted);
        Assert.Single(citation.DomainEvents.OfType<CitationSoftDeletedDomainEvent>());
    }

    [Theory]
    [InlineData(RecordStatus.Open)]
    [InlineData(RecordStatus.Closed)]
    public void Delete_CitationPastDraft_IsRefused(RecordStatus status)
    {
        var citation = CreateCitation();
        var context = new UserModificationContext(TestUserId);
        var policy = new DefaultLifecyclePolicy<Citation>(new DefaultClosePolicy<Citation>());
        citation.Open(context, policy);
        if (status == RecordStatus.Closed)
            citation.Close(context, policy);
        citation.ClearDomainEvents();

        var ex = Assert.Throws<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => citation.Delete(context, TimeSpan.FromMinutes(10)));

        Assert.Equal("citation.delete.not-draft", ex.Code);
        Assert.False(citation.IsDeleted);
        Assert.Empty(citation.DomainEvents);
    }

    [Fact]
    public void Delete_IssuedCitation_IsRefused()
    {
        var citation = CreateCitation();
        var context = new UserModificationContext(TestUserId);
        citation.IssueComplete(context);

        var ex = Assert.Throws<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => citation.Delete(context, TimeSpan.FromMinutes(10)));

        Assert.Equal("citation.delete.not-draft", ex.Code);
        Assert.False(citation.IsDeleted);
    }

    [Fact]
    public void Delete_WhileAnotherUserHoldsActiveLock_IsRefused()
    {
        var citation = CreateCitation();
        citation.AcquireLock(new UserModificationContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));

        var ex = Assert.Throws<Modules.Records.Domain.Common.Exceptions.DomainException>(
            () => citation.Delete(new UserModificationContext(TestUserId), TimeSpan.FromMinutes(10)));

        Assert.Equal("record.locked", ex.Code);
        Assert.False(citation.IsDeleted);
    }

    private static Citation CreateCitation() =>
        new(TestJurisdictionId, TestAgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-100");
}
