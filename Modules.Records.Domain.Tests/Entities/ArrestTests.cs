using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class ArrestTests
{
    private static readonly Guid TestJurisdictionId = Guid.NewGuid();
    private static readonly Guid TestAgencyId = Guid.NewGuid();
    private static readonly Guid TestUserId = Guid.NewGuid();
    private static readonly Guid TestNameId = Guid.NewGuid();

    private static Arrest CreateArrest(
        Guid? nameId = null,
        DateTime? arrestedAt = null,
        string? arrestNum = null,
        Guid? primaryIncidentId = null) =>
        new ArrestFactory().Create(
            TestJurisdictionId,
            TestAgencyId,
            nameId,
            arrestedAt ?? DateTime.UtcNow.AddDays(-1),
            arrestNum ?? "AR-2026-000001",
            primaryIncidentId);

    private static IModificationContext CreateContext(
        Guid? userId = null,
        bool canOverrideLocks = false,
        bool canModifyClosedRecords = false) =>
        new TestModificationContext(
            userId ?? TestUserId,
            canOverrideLocks,
            canModifyClosedRecords);

    private static ILifecyclePolicy<Arrest> DefaultPolicy() =>
        new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>());

    #region Constructor Tests

    [Fact]
    public void Constructor_WithRequiredFields_SetsProperties()
    {
        var arrestedAt = DateTime.UtcNow.AddDays(-1);

        var arrest = new Arrest(
            TestJurisdictionId,
            TestAgencyId,
            TestNameId,
            arrestedAt,
            "AR-2026-000001",
            null);

        Assert.NotEqual(Guid.Empty, arrest.Id);
        Assert.Equal(TestJurisdictionId, arrest.JurisdictionId);
        Assert.Equal(TestAgencyId, arrest.AgencyId);
        Assert.Equal(TestNameId, arrest.NameId);
        Assert.Equal(arrestedAt, arrest.ArrestedAt);
        Assert.Equal("AR-2026-000001", arrest.ArrestNum);
        Assert.Null(arrest.PrimaryIncidentId);
    }

    [Fact]
    public void Constructor_WithoutName_SetsNameIdToNull()
    {
        var arrest = CreateArrest(nameId: null);

        Assert.Null(arrest.NameId);
    }

    [Fact]
    public void Constructor_InitializesDraftStatus()
    {
        var arrest = CreateArrest();

        Assert.Equal(RecordStatus.Draft, arrest.Status);
    }

    [Fact]
    public void Constructor_IsNotDeleted_AndNotFinalized()
    {
        var arrest = CreateArrest();

        Assert.False(arrest.IsDeleted);
        Assert.False(arrest.IsFinalized);
    }

    [Fact]
    public void Constructor_RaisesArrestCreatedDomainEvent()
    {
        var primaryIncidentId = Guid.NewGuid();
        var arrestedAt = DateTime.UtcNow.AddDays(-2);

        var arrest = new Arrest(
            TestJurisdictionId,
            TestAgencyId,
            TestNameId,
            arrestedAt,
            "AR-001",
            primaryIncidentId);

        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestCreatedDomainEvent>());
        Assert.Equal(arrest.Id, evt.ArrestId);
        Assert.Equal(TestJurisdictionId, evt.JurisdictionId);
        Assert.Equal(TestNameId, evt.NameId);
        Assert.Equal(arrestedAt, evt.ArrestedAt);
        Assert.Equal("AR-001", evt.ArrestNum);
        Assert.Equal(primaryIncidentId, evt.PrimaryIncidentId);
        Assert.Null(evt.ArrestTypeId);
    }

    /// <summary>1.25 PR 8: a type given with the create is on the arrest and on its created event, which the change trail records.</summary>
    [Fact]
    public void ATypeGivenWithTheCreate_IsOnTheArrestAndItsCreatedEvent()
    {
        var arrestTypeId = Guid.NewGuid();
        var entered = AgencyLocalTime.FromLocal(new DateTime(2026, 11, 20, 14, 30, 0), TimeZoneInfo.Utc);

        foreach (var arrest in new[]
        {
            new ArrestFactory().Create(TestJurisdictionId, TestAgencyId, TestNameId, entered, timeUnknown: false, "AR-002", arrestTypeId: arrestTypeId),
            new ArrestFactory().Create(TestJurisdictionId, TestAgencyId, TestNameId, DateTime.UtcNow.AddDays(-1), "AR-003", arrestTypeId: arrestTypeId),
        })
        {
            Assert.Equal(arrestTypeId, arrest.ArrestTypeId);
            Assert.Equal(arrestTypeId, Assert.Single(arrest.DomainEvents.OfType<ArrestCreatedDomainEvent>()).ArrestTypeId);
        }
    }

    [Fact]
    public void Constructor_WithPrimaryIncidentId_SetsPrimaryIncidentId()
    {
        var primaryIncidentId = Guid.NewGuid();

        var arrest = CreateArrest(primaryIncidentId: primaryIncidentId);

        Assert.Equal(primaryIncidentId, arrest.PrimaryIncidentId);
    }

    [Fact]
    public void Constructor_ImplementsIMultiTenant()
    {
        var arrest = CreateArrest();

        Assert.IsAssignableFrom<IMultiTenant>(arrest);
        Assert.Equal(TestJurisdictionId, arrest.JurisdictionId);
        Assert.Equal(TestAgencyId, arrest.AgencyId);
    }

    #endregion

    #region Lifecycle Tests

    [Fact]
    public void Open_TransitionsFromDraftToOpen_RaisesEvent()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.ClearDomainEvents();

        arrest.Open(context, DefaultPolicy());

        Assert.Equal(RecordStatus.Open, arrest.Status);
        var evt = Assert.Single(arrest.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Arrest>>());
        Assert.Equal(RecordStatus.Draft, evt.PreviousStatus);
        Assert.Equal(RecordStatus.Open, evt.NewStatus);
    }

    [Fact]
    public void Close_TransitionsFromOpenToClosed_RaisesEvent()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.Open(context, DefaultPolicy());
        arrest.ClearDomainEvents();

        arrest.Close(context, DefaultPolicy());

        Assert.Equal(RecordStatus.Closed, arrest.Status);
        var evt = Assert.Single(arrest.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Arrest>>());
        Assert.Equal(RecordStatus.Open, evt.PreviousStatus);
        Assert.Equal(RecordStatus.Closed, evt.NewStatus);
    }

    [Fact]
    public void Archive_TransitionsFromClosedToArchived()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.Open(context, DefaultPolicy());
        arrest.Close(context, DefaultPolicy());
        arrest.Finalize();
        arrest.ClearDomainEvents();

        arrest.Archive(context, DefaultPolicy());

        Assert.Equal(RecordStatus.Archived, arrest.Status);
        var evt = Assert.Single(arrest.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Arrest>>());
        Assert.Equal(RecordStatus.Closed, evt.PreviousStatus);
        Assert.Equal(RecordStatus.Archived, evt.NewStatus);
    }

    /// <summary>
    /// 1.25 PR 6: an archived arrest cannot be finalized, and its incidents close only once it is final, so an arrest
    /// that is not final is not archived.
    /// </summary>
    [Fact]
    public void Archive_OfAnArrestNotYetFinal_IsRefused_AndChangesNothing()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.Open(context, DefaultPolicy());
        arrest.Close(context, DefaultPolicy());
        arrest.ClearDomainEvents();

        var refused = Assert.Throws<DomainException>(() => arrest.Archive(context, DefaultPolicy()));

        Assert.Equal(Arrest.ArchiveNotFinalCode, refused.Code);
        Assert.Equal(RecordStatus.Closed, arrest.Status);
        Assert.Empty(arrest.DomainEvents);
    }

    [Fact]
    public void Open_FromClosed_ThrowsDomainException()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.Open(context, DefaultPolicy());
        arrest.Close(context, DefaultPolicy());

        Assert.Throws<DomainException>(() => arrest.Open(context, DefaultPolicy()));
    }

    [Fact]
    public void Close_FromDraft_ThrowsDomainException()
    {
        var arrest = CreateArrest();
        var context = CreateContext();

        Assert.Throws<DomainException>(() => arrest.Close(context, DefaultPolicy()));
    }

    [Fact]
    public void Archive_FromArchivedState_DoesNotRaiseEvent()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.Open(context, DefaultPolicy());
        arrest.Close(context, DefaultPolicy());
        arrest.Finalize();
        arrest.Archive(context, DefaultPolicy());
        arrest.ClearDomainEvents();

        // Transitioning to Archived from Archived should throw
        Assert.ThrowsAny<Exception>(() => arrest.Archive(context, DefaultPolicy()));
    }

    #endregion

    #region Finalize Tests

    [Fact]
    public void Finalize_SetsIsFinalizedToTrue()
    {
        var arrest = CreateArrest();
        Assert.False(arrest.IsFinalized);

        arrest.Finalize();

        Assert.True(arrest.IsFinalized);
    }

    [Fact]
    public void Finalize_CanBeCalledMultipleTimes()
    {
        var arrest = CreateArrest();

        arrest.Finalize();
        arrest.Finalize();

        Assert.True(arrest.IsFinalized);
    }

    /// <summary>Roadmap 1.4 PR 4c: finalising is recorded by its own event, raised only when the arrest becomes final.</summary>
    [Fact]
    public void Finalize_RaisesArrestFinalizedDomainEvent_Once()
    {
        var arrest = CreateArrest();
        arrest.ClearDomainEvents();

        arrest.Finalize();
        arrest.Finalize();

        var evt = Assert.Single(arrest.DomainEvents);
        var finalized = Assert.IsType<ArrestFinalizedDomainEvent>(evt);
        Assert.Equal((arrest.Id, arrest.JurisdictionId, arrest.AgencyId), (finalized.ArrestId, finalized.JurisdictionId, finalized.AgencyId));
        Assert.Equal(arrest.Id, finalized.AggregateId);
    }

    #endregion

    #region UpdateDetails Tests

    [Fact]
    public void UpdateDetails_UpdatesAllFields()
    {
        var arrest = CreateArrest(nameId: null);
        var context = CreateContext();
        var newNameId = Guid.NewGuid();
        var newArrestedAt = DateTime.UtcNow.AddDays(-3);
        var newArrestTypeId = Guid.NewGuid();
        var newIncidentId = Guid.NewGuid();

        arrest.UpdateDetails(newNameId, newArrestedAt, newArrestTypeId, "AR-UPDATED", newIncidentId, context);

        Assert.Equal(newNameId, arrest.NameId);
        Assert.Equal(newArrestedAt, arrest.ArrestedAt);
        Assert.Equal(newArrestTypeId, arrest.ArrestTypeId);
        Assert.Equal("AR-UPDATED", arrest.ArrestNum);
        Assert.Equal(newIncidentId, arrest.PrimaryIncidentId);
    }

    [Fact]
    public void UpdateDetails_RaisesArrestDetailsUpdatedDomainEvent()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.ClearDomainEvents();

        arrest.UpdateDetails(TestNameId, DateTime.UtcNow.AddDays(-1), null, "AR-NEW", null, context);

        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestDetailsUpdatedDomainEvent>());
        Assert.Equal(arrest.Id, evt.ArrestId);
        Assert.Equal(TestNameId, evt.NameId);
        Assert.Equal("AR-NEW", evt.ArrestNum);
        Assert.Equal(context.UserId, evt.ModifiedBy);
    }

    [Fact]
    public void UpdateDetails_CanClearNameId()
    {
        var arrest = CreateArrest(nameId: TestNameId);
        var context = CreateContext();

        arrest.UpdateDetails(null, DateTime.UtcNow.AddDays(-1), null, "AR-001", null, context);

        Assert.Null(arrest.NameId);
    }

    #endregion

    #region SetLocation Tests

    [Fact]
    public void SetLocation_SetsLocationId()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        var locationId = Guid.NewGuid();

        arrest.SetLocation(locationId, context);

        Assert.Equal(locationId, arrest.LocationId);
    }

    [Fact]
    public void SetLocation_WithNull_ClearsLocationId()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        var locationId = Guid.NewGuid();
        arrest.SetLocation(locationId, context);

        arrest.SetLocation(null, context);

        Assert.Null(arrest.LocationId);
    }

    #endregion

    #region Delete Tests (roadmap 1.3, D31)

    [Fact]
    public void Delete_DeletesADraft_AndReleasesTheDeletersOwnLock()
    {
        var arrest = CreateArrest();
        arrest.AcquireLock(CreateContext(), TimeSpan.FromMinutes(10));

        arrest.Delete(TestUserId, TimeSpan.FromMinutes(10));

        Assert.True(arrest.IsDeleted);
        Assert.False(arrest.IsLocked);
        Assert.Single(arrest.DomainEvents.OfType<ArrestSoftDeletedDomainEvent>());
    }

    [Fact]
    public void Delete_RefusesAnArrestPastDraft()
    {
        var context = CreateContext();
        var open = CreateArrest();
        open.Open(context, DefaultPolicy());
        var closed = CreateArrest();
        closed.Open(context, DefaultPolicy());
        closed.Close(context, DefaultPolicy());
        var archived = CreateArrest();
        archived.Open(context, DefaultPolicy());
        archived.Finalize();
        archived.Close(context, DefaultPolicy());
        archived.Archive(context, DefaultPolicy());

        foreach (var arrest in new[] { open, closed, archived })
        {
            arrest.ClearDomainEvents();
            var refused = Assert.Throws<DomainException>(() => arrest.Delete(TestUserId, TimeSpan.FromMinutes(10)));
            Assert.Equal(Arrest.DeleteNotDraftCode, refused.Code);
            Assert.False(arrest.IsDeleted);
            Assert.Empty(arrest.DomainEvents.OfType<ArrestSoftDeletedDomainEvent>());
        }
    }

    [Fact]
    public void Delete_RefusesADraftUnderAnotherUsersLiveLock_AndIsANoOpOnceDeleted()
    {
        var arrest = CreateArrest();
        arrest.AcquireLock(CreateContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));

        Assert.Equal("record.locked", Assert.Throws<DomainException>(() => arrest.Delete(TestUserId, TimeSpan.FromMinutes(10))).Code);
        Assert.False(arrest.IsDeleted);

        // Past Draft the refusal is that, not the lock: the lock lapses, the status does not.
        var open = CreateArrest();
        open.Open(CreateContext(), DefaultPolicy());
        open.AcquireLock(CreateContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));
        Assert.Equal(Arrest.DeleteNotDraftCode, Assert.Throws<DomainException>(() => open.Delete(TestUserId, TimeSpan.FromMinutes(10))).Code);

        var deleted = CreateArrest();
        deleted.Delete(TestUserId, TimeSpan.FromMinutes(10));
        deleted.ClearDomainEvents();
        deleted.Delete(TestUserId, TimeSpan.FromMinutes(10));
        Assert.Empty(deleted.DomainEvents);
    }

    /// <summary>
    /// 1.25 PR 12b: an arrest's photos change under its NIBRS data's rules: freely as a draft nobody else edits, under the
    /// editor's own lock once open.
    /// </summary>
    [Fact]
    public void EnsureCanChangePhotos_FreeOnADraft_TheEditorsLockOnceOpen()
    {
        var draft = CreateArrest();
        draft.EnsureCanChangePhotos(CreateContext());
        draft.AcquireLock(CreateContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));
        Assert.StartsWith("record.lock", Assert.Throws<DomainException>(() => draft.EnsureCanChangePhotos(CreateContext())).Code);

        var open = CreateArrest();
        open.Open(CreateContext(), DefaultPolicy());
        Assert.Equal("record.lock.required", Assert.Throws<DomainException>(() => open.EnsureCanChangePhotos(CreateContext())).Code);
        open.AcquireLock(CreateContext(), TimeSpan.FromMinutes(10));
        open.EnsureCanChangePhotos(CreateContext());
    }

    [Fact]
    public void Restore_IsNotRestricted_SoAnArrestDeletedPastDraftBeforeTheRuleComesBack()
    {
        var arrest = CreateArrest();
        arrest.Open(CreateContext(), DefaultPolicy());
        arrest.SoftDelete(TestUserId);

        arrest.Restore(TestUserId);

        Assert.False(arrest.IsDeleted);
        Assert.Equal(RecordStatus.Open, arrest.Status);
    }

    [Fact]
    public void SoftDelete_MarksRecordAsDeleted()
    {
        var arrest = CreateArrest();

        arrest.SoftDelete(TestUserId);

        Assert.True(arrest.IsDeleted);
    }

    [Fact]
    public void SoftDelete_RaisesArrestSoftDeletedDomainEvent()
    {
        var arrest = CreateArrest();
        arrest.ClearDomainEvents();

        arrest.SoftDelete(TestUserId);

        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestSoftDeletedDomainEvent>());
        Assert.Equal(arrest.Id, evt.ArrestId);
        Assert.Equal(TestUserId, evt.UserId);
    }

    [Fact]
    public void Restore_ClearsDeletedState()
    {
        var arrest = CreateArrest();
        arrest.SoftDelete(TestUserId);

        arrest.Restore(TestUserId);

        Assert.False(arrest.IsDeleted);
    }

    [Fact]
    public void Restore_RaisesArrestRestoredDomainEvent()
    {
        var arrest = CreateArrest();
        arrest.SoftDelete(TestUserId);
        arrest.ClearDomainEvents();

        arrest.Restore(TestUserId);

        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestRestoredDomainEvent>());
        Assert.Equal(arrest.Id, evt.ArrestId);
        Assert.Equal(TestUserId, evt.UserId);
    }

    #endregion

    #region Lock Tests

    [Fact]
    public void AcquireLock_SetsLockedState()
    {
        var arrest = CreateArrest();
        var context = CreateContext();

        arrest.AcquireLock(context, TimeSpan.FromMinutes(10));

        Assert.True(arrest.IsLocked);
        Assert.Equal(TestUserId, arrest.LockedByUserId);
    }

    [Fact]
    public void ReleaseLock_ClearsLockedState()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.AcquireLock(context, TimeSpan.FromMinutes(10));

        arrest.ReleaseLock(context);

        Assert.False(arrest.IsLocked);
        Assert.Null(arrest.LockedByUserId);
    }

    [Fact]
    public void AcquireLock_RaisesLockAcquiredDomainEvent()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.ClearDomainEvents();

        arrest.AcquireLock(context, TimeSpan.FromMinutes(10));

        var evt = Assert.Single(arrest.DomainEvents.OfType<LockAcquiredDomainEvent<Arrest>>());
        Assert.Equal(arrest.Id, evt.AggregateId);
        Assert.Equal(TestUserId, evt.UserId);
    }

    [Fact]
    public void ReleaseLock_RaisesLockReleasedDomainEvent()
    {
        var arrest = CreateArrest();
        var context = CreateContext();
        arrest.AcquireLock(context, TimeSpan.FromMinutes(10));
        arrest.ClearDomainEvents();

        arrest.ReleaseLock(context);

        var evt = Assert.Single(arrest.DomainEvents.OfType<LockReleasedDomainEvent<Arrest>>());
        Assert.Equal(arrest.Id, evt.AggregateId);
        Assert.Equal(TestUserId, evt.UserId);
    }

    #endregion

    #region Test Infrastructure

    private sealed class TestModificationContext : IModificationContext
    {
        public Guid UserId { get; }
        public bool CanOverrideLocks { get; }
        public bool CanModifyClosedRecords { get; }
        public bool IsSystem => false;

        public TestModificationContext(Guid userId, bool canOverrideLocks, bool canModifyClosedRecords)
        {
            UserId = userId;
            CanOverrideLocks = canOverrideLocks;
            CanModifyClosedRecords = canModifyClosedRecords;
        }
    }

    #endregion
}
