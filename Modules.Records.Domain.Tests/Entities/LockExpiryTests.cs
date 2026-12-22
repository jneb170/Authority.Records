using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Issue #127: a lock past its timeout is not held, whether or not the cleanup sweep has cleared
/// it yet. Covers every lockable record type. A timeout of zero stands in for "the timeout has
/// passed", as the other lock tests do.
/// </summary>
public sealed class LockExpiryTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Expired = TimeSpan.Zero;

    private static IModificationContext User(Guid id, bool canOverrideLocks = false) =>
        new UserModificationContext(id, canOverrideLocks);

    // ---- One case per lockable record type ------------------------------------------------

    public sealed record LockCase(
        string Name,
        Func<object> Create,
        Action<object, IModificationContext, TimeSpan> Acquire)
    {
        public override string ToString() => Name;
    }

    private static Incident NewIncident() =>
        new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "L-1", Description = "Theft" }
        });

    public static TheoryData<LockCase> Cases => new()
    {
        new LockCase("Incident",
            NewIncident,
            (r, c, t) => ((Incident)r).AcquireLock(c, t)),
        new LockCase("Arrest",
            () => new ArrestFactory().Create(JurisdictionId, AgencyId, null, DateTime.UtcNow.AddDays(-1), "AR-1", null),
            (r, c, t) => ((Arrest)r).AcquireLock(c, t)),
        new LockCase("Citation",
            () => new Citation(JurisdictionId, AgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-1"),
            (r, c, t) => ((Citation)r).AcquireLock(c, t)),
        new LockCase("Name",
            () => new Name(JurisdictionId, AgencyId, "Person", "Doe", "Jane", null,
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null),
            (r, c, t) => ((Name)r).AcquireLock(c, t)),
        new LockCase("Location",
            () => new LocationFactory().Create(JurisdictionId, "Main St", "Springfield"),
            (r, c, t) => ((Location)r).AcquireLock(c, t, AgencyId)),
        new LockCase("Narrative",
            () => new Narrative(JurisdictionId, "Initial Report", "On arrival..."),
            (r, c, t) => ((Narrative)r).AcquireLock(c, t, AgencyId)),
    };

    // The lock API lives on LockableAggregateRoot<T>; reach it without knowing T.
    private static bool IsLocked(object r) => (bool)Prop(r, "IsLocked")!;
    private static Guid? LockedBy(object r) => (Guid?)Prop(r, "LockedByUserId");
    private static object? Prop(object r, string name) => r.GetType().GetProperty(name)!.GetValue(r);
    private static object? Call(object r, string name, params object[] args) =>
        r.GetType().GetMethod(name, args.Select(a => a.GetType()).ToArray())!.Invoke(r, args);
    private static bool IsLockActive(object r, TimeSpan t) => (bool)Call(r, "IsLockActive", t)!;
    private static Guid? ActiveHolder(object r, TimeSpan t) => (Guid?)Call(r, "GetActiveLockHolder", t);
    private static bool IsLockedByAnother(object r, Guid u, TimeSpan t) => (bool)Call(r, "IsLockedByAnother", u, t)!;
    private static IEnumerable<object> Events(object r) => (IEnumerable<object>)Prop(r, "DomainEvents")!;

    [Theory]
    [MemberData(nameof(Cases))]
    public void LiveLock_IsActive_AndNamesItsHolder(LockCase c)
    {
        var record = c.Create();
        var owner = Guid.NewGuid();
        c.Acquire(record, User(owner), Timeout);

        Assert.True(IsLockActive(record, Timeout));
        Assert.Equal(owner, ActiveHolder(record, Timeout));
        Assert.True(IsLockedByAnother(record, Guid.NewGuid(), Timeout));
        Assert.False(IsLockedByAnother(record, owner, Timeout));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ExpiredLock_IsNotHeld_EvenBeforeTheSweepClearsIt(LockCase c)
    {
        var record = c.Create();
        var owner = Guid.NewGuid();
        c.Acquire(record, User(owner), Timeout);

        // The stored columns are untouched (only the sweep or a release clears them) ...
        Assert.True(IsLocked(record));
        Assert.Equal(owner, LockedBy(record));

        // ... but past the timeout nobody holds the lock.
        Assert.False(IsLockActive(record, Expired));
        Assert.Null(ActiveHolder(record, Expired));
        Assert.False(IsLockedByAnother(record, Guid.NewGuid(), Expired));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnotherUser_CanAcquireOverAnExpiredLock(LockCase c)
    {
        var record = c.Create();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        c.Acquire(record, User(first), Timeout);

        c.Acquire(record, User(second), Expired);

        Assert.Equal(second, LockedBy(record));
        Assert.True(IsLockActive(record, Timeout));
        Assert.Equal(second, ActiveHolder(record, Timeout));
        Assert.Equal(2, Events(record).Count(e => e.GetType().IsGenericType
            && e.GetType().GetGenericTypeDefinition() == typeof(LockAcquiredDomainEvent<>)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnotherUser_CannotAcquireOverALiveLock(LockCase c)
    {
        var record = c.Create();
        var first = Guid.NewGuid();
        c.Acquire(record, User(first), Timeout);

        var ex = Assert.Throws<DomainException>(() => c.Acquire(record, User(Guid.NewGuid()), Timeout));

        Assert.Equal("record.locked", ex.Code);
        Assert.Equal(first, LockedBy(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Owner_CanReacquireTheirOwnLiveLock(LockCase c)
    {
        var record = c.Create();
        var owner = Guid.NewGuid();
        c.Acquire(record, User(owner), Timeout);

        c.Acquire(record, User(owner), Timeout);

        Assert.Equal(owner, ActiveHolder(record, Timeout));
    }

    [Fact]
    public void RenewLock_ByOwner_RestartsTheExpiryWindow()
    {
        var incident = NewIncident();
        var owner = User(Guid.NewGuid());
        incident.AcquireLock(owner, Timeout);
        var before = incident.LockedAtUtc;

        incident.RenewLock(owner);

        Assert.True(incident.LockedAtUtc >= before);
        Assert.True(incident.IsLockActive(Timeout));
    }

    [Fact]
    public void RenewLock_AfterAnotherUserTookOverTheExpiredLock_Throws()
    {
        var incident = NewIncident();
        var first = User(Guid.NewGuid());
        incident.AcquireLock(first, Timeout);
        incident.AcquireLock(User(Guid.NewGuid()), Expired);

        var ex = Assert.Throws<DomainException>(() => incident.RenewLock(first));
        Assert.Equal("record.lock.required", ex.Code);
    }

    [Fact]
    public void ReleaseLock_ByFormerOwner_AfterTakeover_IsRefused()
    {
        var incident = NewIncident();
        var first = User(Guid.NewGuid());
        var second = Guid.NewGuid();
        incident.AcquireLock(first, Timeout);
        incident.AcquireLock(User(second), Expired);

        var ex = Assert.Throws<DomainException>(() => incident.ReleaseLock(first));
        Assert.Equal("record.lock.release.denied", ex.Code);
        Assert.Equal(second, incident.LockedByUserId);
    }

    [Fact]
    public void LockTimeout_IsActive_IsFreeFromTheMomentTheTimeoutPasses()
    {
        var lockedAt = new DateTime(2026, 11, 2, 22, 0, 0, DateTimeKind.Utc);
        var timeout = TimeSpan.FromSeconds(600);

        Assert.True(LockTimeout.IsActive(lockedAt, timeout, lockedAt.AddSeconds(599)));
        Assert.False(LockTimeout.IsActive(lockedAt, timeout, lockedAt.AddSeconds(600)));
        Assert.False(LockTimeout.IsActive(lockedAt, timeout, lockedAt.AddMinutes(11)));
        Assert.False(LockTimeout.IsActive(null, timeout, lockedAt));
    }
}
