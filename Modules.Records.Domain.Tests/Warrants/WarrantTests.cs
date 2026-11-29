using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Warrants;
using Xunit;

namespace Modules.Records.Domain.Tests.Warrants;

/// <summary>The warrant aggregate (roadmap 1.16, PR 2): its facts, charges, bond, cautions, extradition, seal, delete and name moves.</summary>
public sealed class WarrantTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 27);
    private static readonly Guid Subject = Guid.NewGuid();
    private static readonly IModificationContext Context = new TestContext(User);

    private static WarrantDetails Details() => new()
    {
        TypeId = Guid.NewGuid(),
        WarrantNumber = "W-2026-00417",
        CourtCaseNumber = "CR-2026-118",
        IssuingCourtName = "County Court at Law No. 2",
        IssuingCourtOri = "tx0430000",
        IssuingState = "tx",
        JudgeName = "Hon. A. Synthetic",
        IssuedOn = Today.AddDays(-3),
        ReceivedOn = Today.AddDays(-2),
        SubjectNameId = Subject,
        SubjectNameAsOnWarrant = "SAMPLE, JOHN Q",
        Level = WarrantLevel.Felony,
        Charges = [new(Guid.NewGuid(), null, 1, "1299", "CR-2026-118")],
        BondKind = WarrantBondKind.Amount,
        BondAmount = 25_000m,
        BondTypeId = Guid.NewGuid(),
        CautionIds = [Guid.NewGuid()],
        Extradition = ExtraditionLimit.Full,
    };

    private static Warrant Create(WarrantDetails? details = null) =>
        new WarrantFactory().Create(Jurisdiction, Agency, details ?? Details(), Today, User);

    [Fact]
    public void Create_records_the_facts_as_written_and_raises_an_event_with_ids_only()
    {
        var warrant = Create();

        Assert.Equal(WarrantStatus.Active, warrant.WarrantStatus);
        Assert.Equal("TX", warrant.IssuingState);
        Assert.Equal("TX0430000", warrant.IssuingCourtOri);
        Assert.Equal(User, warrant.EnteredByUserId);
        Assert.Single(warrant.Charges);
        Assert.Equal(1, warrant.Charges[0].Sequence);
        var created = Assert.IsType<WarrantCreatedDomainEvent>(Assert.Single(warrant.DomainEvents));
        Assert.Equal(warrant.Id, created.WarrantId);
    }

    [Theory]
    [InlineData(ExtraditionLimit.Full, WarrantLevel.Felony, "01")]
    [InlineData(ExtraditionLimit.Limited, WarrantLevel.Felony, "02")]
    [InlineData(ExtraditionLimit.SurroundingStatesOnly, WarrantLevel.Felony, "03")]
    [InlineData(ExtraditionLimit.InStatePickupOnly, WarrantLevel.Felony, "04")]
    [InlineData(ExtraditionLimit.ArrangementsPending, WarrantLevel.Felony, "05")]
    [InlineData(ExtraditionLimit.PendingDetermination, WarrantLevel.Felony, "06")]
    [InlineData(ExtraditionLimit.Full, WarrantLevel.Misdemeanor, "A")]
    [InlineData(ExtraditionLimit.Limited, WarrantLevel.Misdemeanor, "B")]
    [InlineData(ExtraditionLimit.SurroundingStatesOnly, WarrantLevel.Misdemeanor, "C")]
    [InlineData(ExtraditionLimit.InStatePickupOnly, WarrantLevel.Misdemeanor, "D")]
    [InlineData(ExtraditionLimit.ArrangementsPending, WarrantLevel.Misdemeanor, "E")]
    [InlineData(ExtraditionLimit.PendingDetermination, WarrantLevel.Misdemeanor, "F")]
    public void The_extradition_code_comes_from_the_meaning_and_the_level(ExtraditionLimit limit, WarrantLevel level, string code)
    {
        var limits = ExtraditionCodes.NeedsLimitsText(limit) ? "Texas, Oklahoma and Louisiana only" : null;
        var warrant = Create(Details() with { Extradition = limit, ExtraditionLimits = limits, Level = level });
        Assert.Equal(code, warrant.ExtraditionCode());
    }

    [Fact]
    public void Limited_extradition_needs_its_limits_written()
    {
        Assert.Throws<DomainException>(() => Create(Details() with { Extradition = ExtraditionLimit.Limited }));
        Assert.Throws<DomainException>(() => Create(Details() with { Extradition = ExtraditionLimit.InStatePickupOnly }));
        Create(Details() with { Extradition = ExtraditionLimit.PendingDetermination });
    }

    [Fact]
    public void Dates_follow_each_other_and_the_issue_date_may_be_a_day_ahead()
    {
        Create(Details() with { IssuedOn = Today.AddDays(1), ReceivedOn = Today });
        Assert.Throws<DomainException>(() => Create(Details() with { IssuedOn = Today.AddDays(2), ReceivedOn = Today }));
        Assert.Throws<DomainException>(() => Create(Details() with { ReceivedOn = Today.AddDays(1) }));
        Assert.Throws<DomainException>(() => Create(Details() with { ReceivedOn = Today.AddDays(-10) }));
        Assert.Throws<DomainException>(() => Create(Details() with { ExpiresOn = Today.AddDays(-3) }));
        Assert.Throws<DomainException>(() => Create(Details() with { SubjectDateOfBirthOnWarrant = Today.AddDays(1) }));
    }

    [Fact]
    public void Required_facts_are_refused_when_missing()
    {
        Assert.Throws<DomainException>(() => Create(Details() with { TypeId = Guid.Empty }));
        Assert.Throws<DomainException>(() => Create(Details() with { WarrantNumber = " " }));
        Assert.Throws<DomainException>(() => Create(Details() with { IssuingCourtName = "" }));
        Assert.Throws<DomainException>(() => Create(Details() with { SubjectNameId = Guid.Empty }));
        Assert.Throws<DomainException>(() => Create(Details() with { SubjectNameAsOnWarrant = "" }));
        Assert.Throws<DomainException>(() => Create(Details() with { IssuingCourtOri = "TX04" }));
        Assert.Throws<DomainException>(() => Create(Details() with { IssuingState = "ZZ" }));
    }

    [Fact]
    public void Each_charge_is_chosen_or_written_with_a_four_digit_offense_code()
    {
        Assert.Throws<DomainException>(() => Create(Details() with { Charges = [] }));
        Assert.Throws<DomainException>(() => Create(Details() with { Charges = [new(null, null)] }));
        Assert.Throws<DomainException>(() => Create(Details() with { Charges = [new(Guid.NewGuid(), "Burglary")] }));
        Assert.Throws<DomainException>(() => Create(Details() with { Charges = [new(null, "Burglary", 0)] }));
        Assert.Throws<DomainException>(() => Create(Details() with { Charges = [new(null, "Burglary", 1, "12A9")] }));
        Assert.Throws<DomainException>(() => Create(Details() with
        {
            Charges = Enumerable.Range(0, Warrant.MaxCharges + 1).Select(_ => new WarrantChargeInput(null, "Theft")).ToList(),
        }));

        var warrant = Create(Details() with { Charges = [new(null, "Failure to appear", 2, "5015"), new(Guid.NewGuid(), null)] });
        Assert.Equal([1, 2], warrant.Charges.Select(c => c.Sequence));
    }

    [Fact]
    public void A_bond_amount_and_type_go_only_with_an_amount()
    {
        Assert.Throws<DomainException>(() => Create(Details() with { BondAmount = null }));
        Assert.Throws<DomainException>(() => Create(Details() with { BondAmount = 0m }));
        Assert.Throws<DomainException>(() => Create(Details() with { BondAmount = 10.005m }));
        Assert.Throws<DomainException>(() => Create(Details() with { BondKind = WarrantBondKind.NoBond }));

        var noBond = Create(Details() with { BondKind = WarrantBondKind.NoBond, BondAmount = null, BondTypeId = null });
        Assert.Null(noBond.BondAmount);
        Assert.Null(noBond.BondTypeId);
    }

    [Fact]
    public void Cautions_are_distinct_and_limited()
    {
        var caution = Guid.NewGuid();
        Assert.Throws<DomainException>(() => Create(Details() with { CautionIds = [caution, caution] }));
        Assert.Throws<DomainException>(() => Create(Details() with
        {
            CautionIds = Enumerable.Range(0, Warrant.MaxCautions + 1).Select(_ => Guid.NewGuid()).ToList(),
        }));
    }

    [Fact]
    public void Another_agency_must_be_named_when_it_owns_the_state_file_entry()
    {
        Assert.Throws<DomainException>(() => Create(Details() with { StateFileOwner = WarrantStateFileOwner.OtherAgency }));
        Assert.Throws<DomainException>(() => Create(Details() with { StateFileOwner = WarrantStateFileOwner.NotEntered }));
        Assert.Throws<DomainException>(() => Create(Details() with { OwnerAgencyName = "Dallas County Sheriff" }));

        var courtesy = Create(Details() with
        {
            StateFileOwner = WarrantStateFileOwner.OtherAgency, OwnerAgencyName = "Dallas County Sheriff", OwnerAgencyOri = "tx0570000",
        });
        Assert.Equal("TX0570000", courtesy.OwnerAgencyOri);
    }

    [Fact]
    public void Update_names_the_changed_fields_and_nothing_when_none_changed()
    {
        var warrant = Create();
        warrant.ClearDomainEvents();
        var details = Details() with { TypeId = warrant.TypeId, BondTypeId = warrant.BondTypeId, CautionIds = [.. warrant.Cautions.Select(c => c.CautionId)],
            Charges = [new(warrant.Charges[0].ChargeId, null, 1, "1299", "CR-2026-118")] };

        Assert.Empty(warrant.Update(details, Context, Today));
        Assert.Empty(warrant.DomainEvents);

        var changed = warrant.Update(details with { JudgeName = "Hon. B. Synthetic", Notes = "Paper copy in drawer 3" }, Context, Today);
        Assert.Equal(["JudgeName", "Notes"], changed.Order());
        Assert.Equal(User, warrant.FactsLastEditedByUserId);
        var updated = Assert.IsType<WarrantDetailsUpdatedDomainEvent>(Assert.Single(warrant.DomainEvents));
        Assert.Equal(changed, updated.ChangedFields);
    }

    [Fact]
    public void An_edit_needs_the_lock_when_another_user_holds_it()
    {
        var warrant = Create();
        warrant.AcquireLock(new TestContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));
        Assert.ThrowsAny<DomainException>(() => warrant.Update(Details() with { JudgeName = "Hon. C" }, Context, Today));
    }

    [Fact]
    public void Sealing_needs_a_reason_and_unsealing_clears_it()
    {
        var warrant = Create();
        Assert.Throws<DomainException>(() => warrant.Seal(" ", Context));

        warrant.Seal("Sealed indictment, co-defendants at large", Context);
        Assert.True(warrant.IsSealed);
        Assert.Contains(warrant.DomainEvents, e => e is WarrantSealedDomainEvent);

        warrant.Unseal(Context);
        Assert.False(warrant.IsSealed);
        Assert.Null(warrant.SealedReason);
        Assert.Contains(warrant.DomainEvents, e => e is WarrantUnsealedDomainEvent);
    }

    [Fact]
    public void A_warrant_entered_in_error_is_deleted_with_a_reason_and_restored()
    {
        var warrant = Create();
        Assert.Throws<DomainException>(() => warrant.SoftDelete(User, ""));
        Assert.Throws<InvalidOperationException>(() => warrant.SoftDelete(User));

        warrant.SoftDelete(User, "Entered twice");
        Assert.True(warrant.IsDeleted);
        Assert.Throws<DomainException>(() => warrant.Update(Details(), Context, Today));

        warrant.Restore(User);
        Assert.False(warrant.IsDeleted);
        Assert.Null(warrant.DeleteReason);
    }

    [Fact]
    public void Moving_the_subject_needs_the_named_person_and_refuses_while_another_user_edits()
    {
        var warrant = Create();
        var survivor = Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(() => warrant.MoveSubject(Guid.NewGuid(), survivor, null, User, TimeSpan.FromMinutes(10)));
        Assert.Throws<DomainException>(() => warrant.MoveSubject(Subject, Subject, null, User, TimeSpan.FromMinutes(10)));

        var other = Create();
        other.AcquireLock(new TestContext(Guid.NewGuid()), TimeSpan.FromMinutes(10));
        Assert.Throws<DomainException>(() => other.MoveSubject(Subject, survivor, null, User, TimeSpan.FromMinutes(10)));

        warrant.MoveSubject(Subject, survivor, Guid.NewGuid(), User, TimeSpan.FromMinutes(10));
        Assert.Equal(survivor, warrant.SubjectNameId);
        Assert.Contains(warrant.DomainEvents, e => e is WarrantSubjectMovedDomainEvent);
    }

    [Fact]
    public void A_relink_corrects_the_person_so_it_needs_a_reason_an_active_warrant_and_clears_the_check()
    {
        var other = Guid.NewGuid();
        var relinker = Guid.NewGuid();
        var warrant = Create();
        warrant.RecordSecondPartyCheck(Guid.NewGuid(), null);
        Assert.False(warrant.CheckPending());

        Assert.Throws<DomainException>(() => warrant.MoveSubject(Subject, other, null, relinker, TimeSpan.FromMinutes(10)));
        warrant.ClearDomainEvents();
        warrant.MoveSubject(Subject, other, null, relinker, TimeSpan.FromMinutes(10), "Wrong person chosen at entry");

        // A different person: the check no longer stands, and the relinker cannot make it (D17).
        Assert.True(warrant.CheckPending());
        Assert.Throws<DomainException>(() => warrant.RecordSecondPartyCheck(relinker, null));
        var moved = Assert.IsType<WarrantSubjectMovedDomainEvent>(Assert.Single(warrant.DomainEvents));
        Assert.Equal((Subject, other, "Wrong person chosen at entry"), (moved.FromNameId!.Value, moved.ToNameId!.Value, moved.Reason));

        // A closed warrant's facts are frozen; a merge (same person) still moves it.
        warrant.RecordStatus(new(WarrantStatusKind.Recalled, Today, Today, WarrantSource.Clerk), User, Today);
        var refused = Assert.Throws<DomainException>(() => warrant.MoveSubject(other, Subject, null, relinker, TimeSpan.FromMinutes(10), "Back again"));
        Assert.Equal("warrant.closed", refused.Code);
        warrant.MoveSubject(other, Subject, Guid.NewGuid(), relinker, TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void A_sealed_warrants_move_names_neither_person_the_merge_nor_the_reason()
    {
        var warrant = Create();
        warrant.Seal("Sealed by order of the court", Context);
        warrant.ClearDomainEvents();
        warrant.MoveSubject(Subject, Guid.NewGuid(), null, User, TimeSpan.FromMinutes(10), "Wrong person chosen at entry");
        warrant.MoveSubject(warrant.SubjectNameId, Guid.NewGuid(), Guid.NewGuid(), User, TimeSpan.FromMinutes(10));

        var events = warrant.DomainEvents.Cast<WarrantSubjectMovedDomainEvent>().ToList();
        Assert.All(events, e => Assert.True(e is { MergeId: null, FromNameId: null, ToNameId: null, Reason: null }));
        Assert.Equal([true, false], events.Select(e => e.Relinked));

        // The warrant itself keeps who, whom and why, for those who may see it.
        var relink = Assert.Single(warrant.SubjectRelinks);
        Assert.Equal((Subject, "Wrong person chosen at entry", User), (relink.FromNameId, relink.Reason, relink.RecordedByUserId));
    }

    [Fact]
    public void Links_and_the_seal_never_move_the_version_an_edit_began_with()
    {
        var warrant = Create();
        Assert.True(warrant.IsSavedSeparately(nameof(Warrant.IncidentId)));
        Assert.True(warrant.IsSavedSeparately(nameof(Warrant.IsSealed)));
        Assert.True(warrant.IsSavedSeparately(nameof(Warrant.WarrantStatus)));
        Assert.False(warrant.IsSavedSeparately(nameof(Warrant.WarrantNumber)));
    }

    [Fact]
    public void Events_carry_no_name_number_as_written_or_free_text()
    {
        var warrant = Create(Details() with { Notes = "Lives with his sister on Elm", CautionNote = "Carries a knife" });
        warrant.Update(Details() with { TypeId = warrant.TypeId, Notes = "Moved to Oak St" }, Context, Today);
        warrant.Seal("Sealed by order of the court", Context);

        foreach (var domainEvent in warrant.DomainEvents)
        {
            var json = JsonSerializer.Serialize(domainEvent, domainEvent.GetType());
            Assert.DoesNotContain("SAMPLE", json);
            Assert.DoesNotContain("W-2026", json);
            Assert.DoesNotContain("Elm", json);
            Assert.DoesNotContain("Oak", json);
            Assert.DoesNotContain("knife", json);
            Assert.DoesNotContain("Sealed by", json);
        }
    }

    [Fact]
    public void The_ncic_caution_codes_cannot_be_switched_off()
    {
        Assert.Equal(18, NcicCautionCodes.All.Count);
        Assert.True(PicklistItem.IsAlwaysOn(PicklistTypes.WarrantCaution, NcicCautionCodes.ArmedAndDangerous));
        Assert.False(PicklistItem.IsAlwaysOn(PicklistTypes.WarrantCaution, "LOCAL-DOG"));
    }

    [Fact]
    public void Texas_warrant_types_cite_their_statutes_and_other_states_get_none()
    {
        var texas = PicklistDefaults.For(PicklistTypes.WarrantType, StateProfile.Texas);
        Assert.Contains(texas, t => t.Value == TexasWarrantTypes.DirectiveToApprehend && t.Label.Contains("52.015"));
        // Every Texas type cites its statute, but the alias capias, a reissued capias with no article of its own.
        Assert.All(texas.Where(t => t.Value.StartsWith("TX:", StringComparison.Ordinal) && t.Value != TexasWarrantTypes.AliasCapias),
            t => Assert.Contains("(", t.Label));

        var other = PicklistDefaults.For(PicklistTypes.WarrantType, StateProfile.FromConfigValue("OK"));
        Assert.DoesNotContain(other, t => t.Value.StartsWith("TX:", StringComparison.Ordinal));
        Assert.DoesNotContain(other, t => t.Label.Contains("CCP") || t.Label.Contains("Code"));
    }

    private sealed class TestContext(Guid userId) : IModificationContext
    {
        public Guid UserId { get; } = userId;
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
