using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Issue #127, second half: a permitted user can take over a live lock another user holds, with a
/// reason, and the takeover is recorded with the previous holder. Covers every lockable record type.
/// </summary>
public sealed class LockTakeoverTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid TakerAgencyId = Guid.NewGuid();
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Expired = TimeSpan.Zero;

    private static IModificationContext User(Guid id, bool canOverrideLocks = false) =>
        new UserModificationContext(id, canOverrideLocks);

    public sealed record TakeoverCase(
        string Name,
        Func<object> Create,
        Action<object, IModificationContext, TimeSpan> Acquire,
        Action<object, IModificationContext, string, TimeSpan> TakeOver)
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

    public static TheoryData<TakeoverCase> Cases => new()
    {
        new TakeoverCase("Incident",
            NewIncident,
            (r, c, t) => ((Incident)r).AcquireLock(c, t),
            (r, c, reason, t) => ((Incident)r).TakeOverLock(c, reason, t)),
        new TakeoverCase("Arrest",
            () => new ArrestFactory().Create(JurisdictionId, AgencyId, null, DateTime.UtcNow.AddDays(-1), "AR-1", null),
            (r, c, t) => ((Arrest)r).AcquireLock(c, t),
            (r, c, reason, t) => ((Arrest)r).TakeOverLock(c, reason, t)),
        new TakeoverCase("Citation",
            () => new Citation(JurisdictionId, AgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-1"),
            (r, c, t) => ((Citation)r).AcquireLock(c, t),
            (r, c, reason, t) => ((Citation)r).TakeOverLock(c, reason, t)),
        new TakeoverCase("Name",
            () => new Name(JurisdictionId, AgencyId, "Person", "Doe", "Jane", null,
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null),
            (r, c, t) => ((Name)r).AcquireLock(c, t),
            (r, c, reason, t) => ((Name)r).TakeOverLock(c, reason, t)),
        new TakeoverCase("Location",
            () => new LocationFactory().Create(JurisdictionId, "Main St", "Springfield"),
            (r, c, t) => ((Location)r).AcquireLock(c, t, AgencyId),
            (r, c, reason, t) => ((Location)r).TakeOverLock(c, reason, t, TakerAgencyId)),
        new TakeoverCase("Narrative",
            () => new Narrative(JurisdictionId, "Initial Report", "On arrival..."),
            (r, c, t) => ((Narrative)r).AcquireLock(c, t, AgencyId),
            (r, c, reason, t) => ((Narrative)r).TakeOverLock(c, reason, t, TakerAgencyId)),
    };

    private static Guid? LockedBy(object r) => (Guid?)Prop(r, "LockedByUserId");
    private static DateTime? LockedAt(object r) => (DateTime?)Prop(r, "LockedAtUtc");
    private static object? Prop(object r, string name) => r.GetType().GetProperty(name)!.GetValue(r);
    private static IEnumerable<object> Events(object r) => (IEnumerable<object>)Prop(r, "DomainEvents")!;

    private static IReadOnlyList<object> Overrides(object r) => Events(r)
        .Where(e => e.GetType().IsGenericType
            && e.GetType().GetGenericTypeDefinition() == typeof(LockOverriddenDomainEvent<>))
        .ToList();

    private static void ClearEvents(object r) => ((AggregateRoot)r).ClearDomainEvents();

    [Theory]
    [MemberData(nameof(Cases))]
    public void PermittedUser_TakesOverALiveLock_AndTheEventNamesThePreviousHolder(TakeoverCase c)
    {
        var record = c.Create();
        var officer = Guid.NewGuid();
        var supervisor = Guid.NewGuid();
        c.Acquire(record, User(officer), Timeout);
        var officerLockedAt = LockedAt(record);
        ClearEvents(record);
        var before = DateTime.UtcNow;

        c.TakeOver(record, User(supervisor, canOverrideLocks: true), "  Officer went off shift with the report open.  ", Timeout);

        Assert.Equal(supervisor, LockedBy(record));
        Assert.True(LockedAt(record) >= before);

        var raised = Assert.Single(Overrides(record));
        Assert.Equal(typeof(LockOverriddenDomainEvent<>).MakeGenericType(record.GetType()), raised.GetType());
        Assert.Equal(supervisor, (Guid)Prop(raised, "UserId")!);
        Assert.Equal(officer, (Guid)Prop(raised, "PreviousHolderUserId")!);
        Assert.Equal(officerLockedAt, (DateTime?)Prop(raised, "PreviousLockedAtUtc"));
        Assert.Equal("Officer went off shift with the report open.", (string)Prop(raised, "Reason")!);
        Assert.Equal(LockedAt(record), (DateTime)Prop(raised, "OverriddenAtUtc")!);
        Assert.Equal(((AggregateRoot)record).Id, ((DomainEvent)raised).AggregateId);

        // The takeover is the only event: no LockAcquired or LockReleased alongside it.
        Assert.Single(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void UserWithoutThePermission_CannotTakeOver(TakeoverCase c)
    {
        var record = c.Create();
        var officer = Guid.NewGuid();
        c.Acquire(record, User(officer), Timeout);
        ClearEvents(record);

        var ex = Assert.Throws<DomainException>(() =>
            c.TakeOver(record, User(Guid.NewGuid()), "Need the record", Timeout));

        Assert.Equal("record.lock.takeover.denied", ex.Code);
        Assert.Equal(officer, LockedBy(record));
        Assert.Empty(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Takeover_NeedsAReason(TakeoverCase c)
    {
        var record = c.Create();
        var officer = Guid.NewGuid();
        c.Acquire(record, User(officer), Timeout);
        ClearEvents(record);
        var supervisor = User(Guid.NewGuid(), canOverrideLocks: true);

        foreach (var blank in new[] { "", "   ", null! })
        {
            var ex = Assert.Throws<DomainException>(() => c.TakeOver(record, supervisor, blank, Timeout));
            Assert.Equal("record.lock.takeover.reason", ex.Code);
        }

        var tooLong = new string('x', LockTakeoverRules.ReasonMaxLength + 1);
        var longEx = Assert.Throws<DomainException>(() => c.TakeOver(record, supervisor, tooLong, Timeout));
        Assert.Equal("record.lock.takeover.reason", longEx.Code);

        Assert.Equal(officer, LockedBy(record));
        Assert.Empty(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void UnlockedRecord_CannotBeTakenOver(TakeoverCase c)
    {
        var record = c.Create();
        ClearEvents(record);

        var ex = Assert.Throws<DomainException>(() =>
            c.TakeOver(record, User(Guid.NewGuid(), canOverrideLocks: true), "Need the record", Timeout));

        Assert.Equal("record.lock.takeover.free", ex.Code);
        Assert.Null(LockedBy(record));
        Assert.Empty(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ExpiredLock_IsFree_SoItIsAcquiredNotTakenOver(TakeoverCase c)
    {
        var record = c.Create();
        var officer = Guid.NewGuid();
        c.Acquire(record, User(officer), Timeout);

        var ex = Assert.Throws<DomainException>(() =>
            c.TakeOver(record, User(Guid.NewGuid(), canOverrideLocks: true), "Need the record", Expired));

        Assert.Equal("record.lock.takeover.free", ex.Code);
        Assert.Equal(officer, LockedBy(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void OwnLock_CannotBeTakenOver(TakeoverCase c)
    {
        var record = c.Create();
        var supervisor = User(Guid.NewGuid(), canOverrideLocks: true);
        c.Acquire(record, supervisor, Timeout);
        ClearEvents(record);

        var ex = Assert.Throws<DomainException>(() => c.TakeOver(record, supervisor, "Need the record", Timeout));

        Assert.Equal("record.lock.takeover.own", ex.Code);
        Assert.Empty(Events(record));
    }

    [Fact]
    public void FormerHolder_CannotSaveRenewOrRelease_AfterTakeover()
    {
        var incident = NewIncident();
        var officer = User(Guid.NewGuid());
        var supervisorId = Guid.NewGuid();
        incident.AcquireLock(officer, Timeout);
        incident.TakeOverLock(User(supervisorId, canOverrideLocks: true), "Officer off shift", Timeout);

        var save = Assert.Throws<DomainException>(() => incident.UpdateDetails(
            new IncidentDetails { IncidentNum = "26-000001", LocalNum = "L-1", Description = "Edited" },
            occurredOn: null,
            officer));
        Assert.StartsWith("record.lock.", save.Code);

        var renew = Assert.Throws<DomainException>(() => incident.RenewLock(officer));
        Assert.Equal("record.lock.required", renew.Code);

        var release = Assert.Throws<DomainException>(() => incident.ReleaseLock(officer));
        Assert.Equal("record.lock.release.denied", release.Code);

        Assert.Equal(supervisorId, incident.LockedByUserId);
        Assert.Equal("Theft", incident.Details.Description);
    }

    [Fact]
    public void FormerHolder_CannotSaveAnOpenArrest_AfterTakeover()
    {
        var arrest = new ArrestFactory().Create(JurisdictionId, AgencyId, null, DateTime.UtcNow.AddDays(-1), "AR-1", null);
        typeof(Arrest).GetProperty(nameof(Arrest.Status))!.SetValue(arrest, RecordStatus.Open);
        var officer = User(Guid.NewGuid());
        var supervisorId = Guid.NewGuid();
        arrest.AcquireLock(officer, Timeout);
        arrest.TakeOverLock(User(supervisorId, canOverrideLocks: true), "Officer off shift", Timeout);

        var ex = Assert.Throws<DomainException>(() =>
            arrest.UpdateDetails(null, DateTime.UtcNow.AddDays(-1), null, "AR-OFFICER", null, officer));
        Assert.StartsWith("record.lock.", ex.Code);
        Assert.Equal("AR-1", arrest.ArrestNum);

        arrest.UpdateDetails(null, DateTime.UtcNow.AddDays(-1), null, "AR-SERGEANT", null, User(supervisorId));
        Assert.Equal("AR-SERGEANT", arrest.ArrestNum);
    }

    [Fact]
    public void NewHolder_CanSave_AfterTakeover()
    {
        var incident = NewIncident();
        incident.AcquireLock(User(Guid.NewGuid()), Timeout);
        // The ambient context the new holder saves with carries no override permission.
        var supervisorId = Guid.NewGuid();
        incident.TakeOverLock(User(supervisorId, canOverrideLocks: true), "Officer off shift", Timeout);

        incident.UpdateDetails(
            new IncidentDetails { IncidentNum = "26-000001", LocalNum = "L-1", Description = "Edited" },
            occurredOn: null,
            User(supervisorId));

        Assert.Equal("Edited", incident.Details.Description);
    }

    [Fact]
    public void LocationAndNarrativeTakeover_RecordTheNewHoldersAgency()
    {
        var location = new LocationFactory().Create(JurisdictionId, "Main St", "Springfield");
        location.AcquireLock(User(Guid.NewGuid()), Timeout, AgencyId);
        location.TakeOverLock(User(Guid.NewGuid(), canOverrideLocks: true), "Off shift", Timeout, TakerAgencyId);
        Assert.Equal(TakerAgencyId, location.LockedByAgencyId);

        var narrative = new Narrative(JurisdictionId, "Initial Report", "On arrival...");
        narrative.AcquireLock(User(Guid.NewGuid()), Timeout, AgencyId);
        narrative.TakeOverLock(User(Guid.NewGuid(), canOverrideLocks: true), "Off shift", Timeout, TakerAgencyId);
        Assert.Equal(TakerAgencyId, narrative.LockedByAgencyId);
    }

    [Fact]
    public void ArchivedRecord_CannotBeTakenOver()
    {
        var incident = NewIncident();
        incident.AcquireLock(User(Guid.NewGuid()), Timeout);
        typeof(Incident).GetProperty(nameof(Incident.Status))!.SetValue(incident, RecordStatus.Archived);

        var ex = Assert.Throws<DomainException>(() =>
            incident.TakeOverLock(User(Guid.NewGuid(), canOverrideLocks: true), "Off shift", Timeout));
        Assert.Equal("record.archived", ex.Code);
    }

    [Fact]
    public void ClosedRecord_CannotBeTakenOver_EvenWithTheOverridePermission()
    {
        var incident = NewIncident();
        incident.AcquireLock(User(Guid.NewGuid()), Timeout);
        typeof(Incident).GetProperty(nameof(Incident.Status))!.SetValue(incident, RecordStatus.Closed);

        var ex = Assert.Throws<DomainException>(() =>
            incident.TakeOverLock(User(Guid.NewGuid(), canOverrideLocks: true), "Off shift", Timeout));
        Assert.Equal("record.closed.lock", ex.Code);
    }
}
