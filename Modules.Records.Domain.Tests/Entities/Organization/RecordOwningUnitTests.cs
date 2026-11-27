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

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>
/// Roadmap 1.3, decision D9: an incident, arrest or citation is stamped once with its author's primary unit, and moved
/// to another unit only by an explicit change, which is refused while another user holds the record's lock and raises
/// the event the audit and the read model use. Covers each unit-owned record type.
/// </summary>
public sealed class RecordOwningUnitTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public sealed record OwnedCase(
        string RecordType, Func<IUnitOwned> Create, Action<IUnitOwned, IModificationContext> Lock, Action<IUnitOwned, IModificationContext> Archive)
    {
        public override string ToString() => RecordType;
    }

    public static TheoryData<OwnedCase> Cases => new()
    {
        new OwnedCase(InvolvementOwnerTypes.Incident,
            () => new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Jurisdiction,
                AgencyId = Agency,
                Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Theft" },
            }),
            (r, c) => ((Incident)r).AcquireLock(c, Timeout),
            (r, c) =>
            {
                var incident = (Incident)r;
                var policy = new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());
                incident.Open(c, policy);
                incident.Close(c, policy, approvalRequiredNow: false);
                incident.Archive(c, policy);
            }),
        new OwnedCase(InvolvementOwnerTypes.Arrest,
            () => new ArrestFactory().Create(Jurisdiction, Agency, null, DateTime.UtcNow.AddDays(-1), "AR-1"),
            (r, c) => ((Arrest)r).AcquireLock(c, Timeout),
            (r, c) =>
            {
                var arrest = (Arrest)r;
                var policy = new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>());
                arrest.Open(c, policy);
                arrest.Close(c, policy);
                // Only a final arrest is archived (1.25 PR 6, arrest.archive.not-final).
                arrest.Finalize();
                arrest.Archive(c, policy);
            }),
        new OwnedCase(InvolvementOwnerTypes.Citation,
            () => new Citation(Jurisdiction, Agency, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-1"),
            (r, c) => ((Citation)r).AcquireLock(c, Timeout),
            (r, c) =>
            {
                var citation = (Citation)r;
                var policy = new DefaultLifecyclePolicy<Citation>(new DefaultClosePolicy<Citation>());
                citation.Open(c, policy);
                citation.Close(c, policy);
                citation.Archive(c, policy);
            }),
    };

    private static IReadOnlyCollection<IDomainEvent> Events(IUnitOwned record) => ((AggregateRoot)record).DomainEvents;

    private static void Clear(IUnitOwned record) => ((AggregateRoot)record).ClearDomainEvents();

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_new_record_has_no_owning_unit_until_it_is_stamped_once(OwnedCase c)
    {
        var record = c.Create();
        Assert.Null(record.OwningUnitId);

        var first = Guid.NewGuid();
        record.StampOwningUnit(first);
        record.StampOwningUnit(Guid.NewGuid());

        Assert.Equal(first, record.OwningUnitId);
        Assert.DoesNotContain(Events(record), e => e is RecordOwningUnitChangedDomainEvent);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Moving_a_record_raises_the_change_naming_the_previous_and_new_units(OwnedCase c)
    {
        var record = c.Create();
        var user = new UserModificationContext(Guid.NewGuid());
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Clear(record);

        record.ChangeOwningUnit(first, "Patrol", user, Timeout);
        record.ChangeOwningUnit(second, "Traffic", user, Timeout);

        Assert.Equal(second, record.OwningUnitId);
        var changes = Events(record).OfType<RecordOwningUnitChangedDomainEvent>().ToList();
        Assert.Equal(2, changes.Count);
        Assert.Equal((((AggregateRoot)record).Id, Agency, c.RecordType, (Guid?)null, first, "Patrol"),
            (changes[0].RecordId, changes[0].AgencyId, changes[0].RecordType, changes[0].PreviousUnitId, changes[0].UnitId, changes[0].UnitName));
        Assert.Equal(((Guid?)first, second, "Traffic"), (changes[1].PreviousUnitId, changes[1].UnitId, changes[1].UnitName));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Moving_a_record_to_the_unit_it_has_records_nothing(OwnedCase c)
    {
        var record = c.Create();
        var unit = Guid.NewGuid();
        record.StampOwningUnit(unit);
        Clear(record);

        record.ChangeOwningUnit(unit, "Patrol", new UserModificationContext(Guid.NewGuid()), Timeout);

        Assert.Empty(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_record_another_user_has_open_cannot_be_moved(OwnedCase c)
    {
        var record = c.Create();
        var holder = new UserModificationContext(Guid.NewGuid());
        c.Lock(record, holder);
        var original = Guid.NewGuid();
        record.StampOwningUnit(original);
        Clear(record);

        var refused = Assert.Throws<DomainException>(() =>
            record.ChangeOwningUnit(Guid.NewGuid(), "Traffic", new UserModificationContext(Guid.NewGuid()), Timeout));

        Assert.Equal("record.locked", refused.Code);
        Assert.Equal(original, record.OwningUnitId);
        Assert.Empty(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_archived_record_stays_in_the_unit_it_was_archived_in(OwnedCase c)
    {
        var record = c.Create();
        var user = new UserModificationContext(Guid.NewGuid());
        var original = Guid.NewGuid();
        record.StampOwningUnit(original);
        c.Archive(record, user);
        Clear(record);

        var refused = Assert.Throws<DomainException>(() => record.ChangeOwningUnit(Guid.NewGuid(), "Traffic", user, Timeout));

        Assert.Equal("record.archived", refused.Code);
        Assert.Equal(original, record.OwningUnitId);
        Assert.Empty(Events(record));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Moving_a_record_carries_the_previous_unit_name_when_given(OwnedCase c)
    {
        var record = c.Create();
        record.StampOwningUnit(Guid.NewGuid());
        Clear(record);

        record.ChangeOwningUnit(Guid.NewGuid(), "Traffic", new UserModificationContext(Guid.NewGuid()), Timeout, "Patrol");

        Assert.Equal("Patrol", Assert.Single(Events(record).OfType<RecordOwningUnitChangedDomainEvent>()).PreviousUnitName);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_lock_holder_may_move_it_and_an_expired_lock_does_not_stop_anyone(OwnedCase c)
    {
        var holder = new UserModificationContext(Guid.NewGuid());

        var held = c.Create();
        c.Lock(held, holder);
        var unit = Guid.NewGuid();
        held.ChangeOwningUnit(unit, "Patrol", holder, Timeout);
        Assert.Equal(unit, held.OwningUnitId);

        var expired = c.Create();
        c.Lock(expired, holder);
        var other = Guid.NewGuid();
        expired.ChangeOwningUnit(other, "Traffic", new UserModificationContext(Guid.NewGuid()), TimeSpan.Zero);
        Assert.Equal(other, expired.OwningUnitId);
    }
}
