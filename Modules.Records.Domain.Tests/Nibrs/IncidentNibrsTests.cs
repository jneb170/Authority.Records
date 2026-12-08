using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using static Modules.Records.Domain.Tests.Nibrs.NibrsTestIncident;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>The offense, victim and offender segments on <see cref="Incident"/>: what a save accepts and rejects.</summary>
public sealed class IncidentNibrsTests
{
    // ---------------------------------------------------------------------
    // Offenses
    // ---------------------------------------------------------------------

    [Fact]
    public void AddOffense_StoresCodesAndRaisesEvent()
    {
        var incident = Create();

        var offense = incident.AddOffense("13a", Offense(weapons: ["12A", "40"]), Context);

        Assert.Equal("13A", offense.OffenseCode);
        Assert.Equal("C", offense.AttemptedCompleted);
        Assert.Equal(["N"], offense.OffenderSuspectedOfUsingCodes);
        Assert.Equal([new NibrsWeapon("12", true), new NibrsWeapon("40")], offense.WeaponList);
        Assert.Equal("12A,40", offense.Weapons);

        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
        Assert.Equal((IncidentNibrsSegments.Offense, IncidentNibrsChanges.Added, "13A"), (evt.Segment, evt.Change, evt.Label));
        Assert.Equal(UserId, evt.UserId);
    }

    [Fact]
    public void AddOffense_AllowsBlankRequiredFields_SoADraftCanBeSaved()
    {
        var incident = Create();

        var offense = incident.AddOffense("220", new IncidentOffenseDetails(), Context);

        Assert.Null(offense.AttemptedCompleted);
        Assert.Null(offense.LocationType);
    }

    [Fact]
    public void AddOffense_SameCodeTwice_Throws_Error262()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(weapons: ["40"]), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddOffense("13B", Offense(), Context));
        Assert.Equal("nibrs.offense.duplicate", ex.Code);
        Assert.Contains("262", ex.Message);
    }

    [Theory]
    [InlineData("90D", "nibrs.offense.group-b")]      // error 264
    [InlineData("26H", "nibrs.offense.federal-only")] // error 250
    [InlineData("90A", "nibrs.offense.unknown-code")] // retired Bad Checks
    [InlineData("XYZ", "nibrs.offense.unknown-code")]
    public void AddOffense_CodeAnAgencyCannotReport_Throws(string code, string expectedError)
    {
        var ex = Assert.Throws<DomainException>(() => Create().AddOffense(code, Offense(), Context));
        Assert.Equal(expectedError, ex.Code);
    }

    [Fact]
    public void AddOffense_MoreThanTen_Throws()
    {
        var incident = Create();
        foreach (var code in new[] { "09A", "100", "11A", "120", "13A", "200", "210", "220", "23H", "240" })
            incident.AddOffense(code, Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddOffense("290", Offense(), Context));
        Assert.Equal("nibrs.offense.too-many", ex.Code);
    }

    [Theory]
    [InlineData(new[] { "A", "A" }, "nibrs.value.duplicate")]          // error 206
    [InlineData(new[] { "A", "N" }, "nibrs.value.mutually-exclusive")] // error 207A
    [InlineData(new[] { "A", "C", "D", "R" }, "nibrs.value.too-many")]
    [InlineData(new[] { "Z" }, "nibrs.value.invalid")]                 // error 204
    public void AddOffense_BadSuspectedOfUsing_Throws(string[] values, string expectedError)
    {
        var details = Offense() with { OffenderSuspectedOfUsing = values };

        var ex = Assert.Throws<DomainException>(() => Create().AddOffense("13B", details, Context));
        Assert.Equal(expectedError, ex.Code);
    }

    [Fact]
    public void AddOffense_BiasNoneWithAnotherBias_Throws_Error207B()
    {
        var ex = Assert.Throws<DomainException>(() => Create().AddOffense("13B", Offense(bias: ["88", "12"]), Context));
        Assert.Equal("nibrs.value.mutually-exclusive", ex.Code);
    }

    [Fact]
    public void AddOffense_GangNoneWithJuvenileGang_Throws_Error207C()
    {
        var ex = Assert.Throws<DomainException>(() => Create().AddOffense("13A", Offense(activities: ["N", "J"]), Context));
        Assert.Equal("nibrs.value.mutually-exclusive", ex.Code);
    }

    [Fact]
    public void AddOffense_WeaponNoneWithAnotherWeapon_Throws_Error207D()
    {
        var ex = Assert.Throws<DomainException>(() => Create().AddOffense("13A", Offense(weapons: ["99", "20"]), Context));
        Assert.Equal("nibrs.value.mutually-exclusive", ex.Code);
    }

    [Fact]
    public void AddOffense_AutomaticKnife_Throws_Error255()
    {
        var details = Offense() with { Weapons = [new NibrsWeapon("20", Automatic: true)] };

        var ex = Assert.Throws<DomainException>(() => Create().AddOffense("13A", details, Context));
        Assert.Equal("nibrs.weapon.automatic-not-firearm", ex.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void AddOffense_PremisesOutOfRange_Throws_Error202(int premises)
    {
        var ex = Assert.Throws<DomainException>(() => Create().AddOffense("220", Offense(location: "14", premises: premises), Context));
        Assert.Equal("nibrs.offense.premises-range", ex.Code);
    }

    [Fact]
    public void UpdateOffense_RejectedValue_LeavesOffenseUnchanged()
    {
        var incident = Create();
        var offense = incident.AddOffense("13A", Offense(weapons: ["20"]), Context);

        Assert.Throws<DomainException>(() =>
            incident.UpdateOffense(offense.Id, "13A", Offense(location: "13", weapons: ["99", "20"]), Context));

        Assert.Equal("20", offense.LocationType);
        Assert.Equal("20", offense.Weapons);
    }

    [Fact]
    public void UpdateOffense_Reclassify_KeepsVictimsConnected()
    {
        var incident = Create();
        var offense = incident.AddOffense("13B", Offense(weapons: ["40"]), Context);
        var victim = incident.AddVictim(Person(["13B"]), Context);

        incident.UpdateOffense(offense.Id, "13A", Offense(weapons: ["12"]), Context);

        Assert.Equal("13A", offense.OffenseCode);
        Assert.Equal(["13A"], victim.OffenseCodeList);
    }

    [Fact]
    public void UpdateOffense_ReclassifyToACodeAlreadyReported_Throws()
    {
        var incident = Create();
        incident.AddOffense("13A", Offense(), Context);
        var simple = incident.AddOffense("13B", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.UpdateOffense(simple.Id, "13A", Offense(), Context));
        Assert.Equal("nibrs.offense.duplicate", ex.Code);
    }

    [Fact]
    public void RemoveOffense_DisconnectsVictims()
    {
        var incident = Create();
        var robbery = incident.AddOffense("120", Offense(), Context);
        incident.AddOffense("13A", Offense(), Context);
        var victim = incident.AddVictim(Person(["120", "13A"]), Context);

        incident.RemoveOffense(robbery.Id, Context);

        Assert.Single(incident.Offenses);
        Assert.Equal(["13A"], victim.OffenseCodeList);
    }

    // ---------------------------------------------------------------------
    // Victims
    // ---------------------------------------------------------------------

    [Fact]
    public void AddVictim_NumbersVictimsInOrder_AndKeepsNumbersAfterRemoval()
    {
        var incident = Create();
        incident.AddOffense("23H", Offense(), Context);
        var first = incident.AddVictim(NonPerson("B", "23H"), Context);
        var second = incident.AddVictim(Person(["23H"]), Context);

        incident.RemoveVictim(first.Id, Context);
        var third = incident.AddVictim(Person(["23H"], age: "40"), Context);

        Assert.Equal((2, 3), (second.SequenceNumber, third.SequenceNumber));
        Assert.Equal("003", third.SequenceLabel);
        Assert.Equal([second.Id, third.Id], incident.Victims.Select(v => v.Id));
    }

    [Fact]
    public void AddVictim_ConnectedToOffenseNotOnIncident_Throws_Error466()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13A"]), Context));
        Assert.Equal("nibrs.victim.offense-missing", ex.Code);
    }

    [Fact]
    public void AddVictim_RelatedToOffenderNotOnIncident_Throws_Error070()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13B"], relationships: [(1, "AQ")]), Context));
        Assert.Equal("nibrs.victim.offender-missing", ex.Code);
    }

    [Fact]
    public void AddVictim_RelatedToUnknownOffender_Throws_Error468()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);
        incident.AddUnknownOffender(Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13B"], relationships: [(0, "RU")]), Context));
        Assert.Equal("nibrs.victim.relationship-unknown-offender", ex.Code);
    }

    [Fact]
    public void AddVictim_SameOffenderRelatedTwice_Throws_Error406()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);
        incident.AddOffender(Offender(), Context);

        var ex = Assert.Throws<DomainException>(() =>
            incident.AddVictim(Person(["13B"], relationships: [(1, "AQ"), (1, "FR")]), Context));
        Assert.Equal("nibrs.value.duplicate", ex.Code);
    }

    [Fact]
    public void AddVictim_SamePersonTwice_Throws()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);
        var nameId = Guid.NewGuid();
        incident.AddVictim(Person(["13B"]) with { NameId = nameId }, Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13B"]) with { NameId = nameId }, Context));
        Assert.Equal("nibrs.victim.duplicate-name", ex.Code);
    }

    [Theory]
    [InlineData("1", "nibrs.age.invalid")]
    [InlineData("3025", "nibrs.age.invalid")]  // error 410
    [InlineData("0030", "nibrs.age.invalid")]  // error 422
    public void AddVictim_BadAge_Throws(string age, string expectedError)
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13B"], age: age), Context));
        Assert.Equal(expectedError, ex.Code);
    }

    [Fact]
    public void AddVictim_TypeRequired()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13B"], type: ""), Context));
        Assert.Equal("nibrs.victim.type-required", ex.Code);
    }

    [Theory]
    [InlineData("10,01")] // 10 = Unknown is alone
    [InlineData("30,31")] // negligent manslaughter takes one
    [InlineData("01,20")] // categories cannot be mixed
    public void AddVictim_IncompatibleCircumstances_Throws_Error456(string values)
    {
        var circumstances = values.Split(',');
        var incident = Create();
        incident.AddOffense("13A", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() =>
            incident.AddVictim(Person(["13A"], circumstances: circumstances), Context));
        Assert.Equal("nibrs.value.mutually-exclusive", ex.Code);
    }

    [Fact]
    public void AddVictim_InjuryNoneWithAnotherInjury_Throws()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(Person(["13B"], injuries: ["N", "M"]), Context));
        Assert.Equal("nibrs.value.mutually-exclusive", ex.Code);
    }

    [Fact]
    public void AddVictim_OfficerFromAnotherAgency_RequiresNineCharacterOri()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);
        var details = Person(["13B"], type: "L") with { OfficerOtherOri = "TX123" };

        var ex = Assert.Throws<DomainException>(() => incident.AddVictim(details, Context));
        Assert.Equal("nibrs.victim.ori-invalid", ex.Code);
    }

    // ---------------------------------------------------------------------
    // Offenders
    // ---------------------------------------------------------------------

    [Fact]
    public void AddOffender_NumbersFromOne()
    {
        var incident = Create();

        var first = incident.AddOffender(Offender(), Context);
        var second = incident.AddOffender(Offender(age: "00", sex: "U", race: "U"), Context);

        Assert.Equal(("01", "02"), (first.SequenceLabel, second.SequenceLabel));
        Assert.True(second.HasAllUnknownDescriptors);
        Assert.True(first.HasKnownAgeSexAndRace);
    }

    [Fact]
    public void AddOffender_AgeRangeIsKept()
    {
        var offender = Create().AddOffender(Offender(age: "2530"), Context);

        Assert.Equal("2530", offender.Age);
        Assert.Equal(27, offender.ParsedAge!.Years);
    }

    [Fact]
    public void AddOffender_InfantAge_Throws()
    {
        var ex = Assert.Throws<DomainException>(() => Create().AddOffender(Offender(age: "NB"), Context));
        Assert.Equal("nibrs.age.invalid", ex.Code);
    }

    [Fact]
    public void AddUnknownOffender_IsNumberedZero_AndBlocksNumberedOffenders_Error555()
    {
        var incident = Create();

        var unknown = incident.AddUnknownOffender(Context);
        Assert.True(unknown.IsUnknown);
        Assert.Equal("00", unknown.SequenceLabel);

        var ex = Assert.Throws<DomainException>(() => incident.AddOffender(Offender(), Context));
        Assert.Equal("nibrs.offender.unknown-exists", ex.Code);
    }

    [Fact]
    public void AddUnknownOffender_WhenOffendersExist_Throws_Error555()
    {
        var incident = Create();
        incident.AddOffender(Offender(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.AddUnknownOffender(Context));
        Assert.Equal("nibrs.offender.unknown-with-others", ex.Code);
    }

    [Fact]
    public void UpdateOffender_UnknownOffenderWithDescriptors_Throws_Error552()
    {
        var incident = Create();
        var unknown = incident.AddUnknownOffender(Context);

        var ex = Assert.Throws<DomainException>(() => incident.UpdateOffender(unknown.Id, Offender(), Context));
        Assert.Equal("nibrs.offender.unknown-has-data", ex.Code);
    }

    [Fact]
    public void RemoveOffender_RemovesVictimRelationshipsToThem()
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(), Context);
        var first = incident.AddOffender(Offender(), Context);
        incident.AddOffender(Offender(), Context);
        var victim = incident.AddVictim(Person(["13B"], relationships: [(1, "AQ"), (2, "ST")]), Context);

        incident.RemoveOffender(first.Id, Context);

        Assert.Equal([new NibrsRelationship(2, "ST")], victim.RelationshipList);
    }

    // ---------------------------------------------------------------------
    // Lock and lifecycle
    // ---------------------------------------------------------------------

    [Fact]
    public void OpenedIncident_RequiresTheEditorsLock()
    {
        var incident = Create();
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        var ex = Assert.Throws<DomainException>(() => incident.AddOffense("13B", Offense(), Context));
        Assert.Equal("record.lock.required", ex.Code);

        incident.AcquireLock(Context, TimeSpan.FromMinutes(10));
        incident.AddOffense("13B", Offense(), Context);
        Assert.Single(incident.Offenses);
    }

    [Fact]
    public void VoidedIncident_CannotChange()
    {
        var incident = Create();
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        incident.Void("Duplicate report", Context, TimeSpan.FromMinutes(10));

        var ex = Assert.Throws<DomainException>(() => incident.AddOffender(Offender(), Context));
        Assert.Equal("record.voided", ex.Code);
    }

    [Fact]
    public void Changes_BumpTheIncidentVersion_ForOptimisticConcurrency()
    {
        var incident = Create();
        var before = incident.Version;

        incident.AddOffender(Offender(), Context);

        Assert.True(incident.Version > before);
        Assert.Equal(RecordStatus.Draft, incident.Status);
    }

    // ---------------------------------------------------------------------
    // Name merge
    // ---------------------------------------------------------------------

    private static (Incident Incident, IncidentVictim Victim, IncidentOffender Offender) WithLinkedSegments(Guid nameId)
    {
        var incident = Create();
        incident.AddOffense("13B", Offense(weapons: ["40"]), Context);
        var victim = incident.AddVictim(Person(["13B"]) with { NameId = nameId }, Context);
        var offender = incident.AddOffender(Offender() with { NameId = nameId }, Context);
        incident.ClearDomainEvents();
        return (incident, victim, offender);
    }

    [Fact]
    public void MoveNibrsNameLinks_MovesTheVictimAndOffender_AndKeepsTheirDescriptors()
    {
        var (retired, survivor, mergeId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, offender) = WithLinkedSegments(retired);
        var before = incident.Version;

        var moved = incident.MoveNibrsNameLinks(retired, survivor, mergeId, UserId, TimeSpan.FromMinutes(10));

        Assert.Equal((victim.Id, offender.Id, 0), (moved.VictimId, moved.OffenderId, moved.Left));
        Assert.Equal(survivor, victim.NameId);
        Assert.Equal(survivor, offender.NameId);
        Assert.Equal(("30", "F", "W"), (victim.Age, victim.Sex, victim.Race));
        Assert.True(incident.Version > before);
        var events = incident.DomainEvents.OfType<NameLinkMovedDomainEvent>().ToList();
        Assert.Equal([NameLinkRecordTypes.IncidentVictim, NameLinkRecordTypes.IncidentOffender], events.Select(e => e.RecordType));
        Assert.All(events, e => Assert.Equal((retired, survivor, (Guid?)mergeId), (e.FromNameId, e.ToNameId, e.MergeId)));
    }

    [Fact]
    public void MoveNibrsNameLinks_LeavesAVictim_WhenTheTargetIsAlreadyAVictim()
    {
        var (retired, survivor) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, offender) = WithLinkedSegments(retired);
        incident.AddVictim(Person(["13B"]) with { NameId = survivor }, Context);

        var moved = incident.MoveNibrsNameLinks(retired, survivor, null, UserId, TimeSpan.FromMinutes(10));

        Assert.Equal((null, offender.Id, 1), (moved.VictimId, moved.OffenderId, moved.Left));
        Assert.Equal(retired, victim.NameId);
        Assert.Equal(survivor, offender.NameId);
    }

    [Fact]
    public void MoveNibrsNameLinks_MovesAVoidedIncident_ButNotOneAnotherUserHasOpen()
    {
        var (retired, survivor) = (Guid.NewGuid(), Guid.NewGuid());
        var (voided, voidedVictim, _) = WithLinkedSegments(retired);
        voided.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        voided.Void("Duplicate report", Context, TimeSpan.FromMinutes(10));

        voided.MoveNibrsNameLinks(retired, survivor, null, Guid.NewGuid(), TimeSpan.FromMinutes(10));
        Assert.Equal(survivor, voidedVictim.NameId);

        var (locked, lockedVictim, _) = WithLinkedSegments(retired);
        locked.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        locked.AcquireLock(Context, TimeSpan.FromMinutes(10));

        var ex = Assert.Throws<DomainException>(() =>
            locked.MoveNibrsNameLinks(retired, survivor, null, Guid.NewGuid(), TimeSpan.FromMinutes(10)));
        Assert.Equal("record.locked", ex.Code);
        Assert.Equal(retired, lockedVictim.NameId);
    }

    // The wrong person the segments were prefilled from, and the right one.
    private static readonly NibrsNameDescriptors WrongPersonVictim = new("30", "F", "W", null);
    private static readonly NibrsNameDescriptors WrongPersonOffender = new("25", "M", "B", null);
    private static readonly NibrsNameDescriptors RightPerson = new("45", "M", "B", "N");

    [Fact]
    public void MoveVictimNameLink_MovesOnlyThatVictim_AndReplacesThePreviousPersonsDescriptors()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, offender) = WithLinkedSegments(wrong);

        incident.MoveVictimNameLink(victim.Id, wrong, right, WrongPersonVictim, RightPerson, "Wrong person chosen", Context, TimeSpan.FromMinutes(10));

        Assert.Equal(right, victim.NameId);
        Assert.Equal(("45", "M", "B", "N"), (victim.Age, victim.Sex, victim.Race, victim.Ethnicity));
        Assert.Equal(wrong, offender.NameId);
        Assert.Equal(["13B"], victim.Details.OffenseCodes);
        var moved = Assert.Single(incident.DomainEvents.OfType<NameLinkMovedDomainEvent>());
        Assert.Equal((NameLinkRecordTypes.IncidentVictim, victim.Id, wrong, right, (Guid?)null, "Wrong person chosen"),
            (moved.RecordType, moved.RecordId, moved.FromNameId, moved.ToNameId, moved.MergeId, moved.Reason));
        var changed = Assert.Single(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
        Assert.Equal((IncidentNibrsSegments.Victim, victim.Id, IncidentNibrsChanges.Updated), (changed.Segment, changed.ItemId, changed.Change));
    }

    [Fact]
    public void MoveVictimNameLink_KeepsDescriptorsTheOfficerEntered()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, _) = WithLinkedSegments(wrong);

        // The wrong person's record has no age and a different sex and race, so 30/F/W were entered by hand.
        incident.MoveVictimNameLink(victim.Id, wrong, right, new NibrsNameDescriptors(null, "M", "B", null),
            RightPerson with { Ethnicity = null }, "Wrong person chosen", Context, TimeSpan.FromMinutes(10));

        Assert.Equal(right, victim.NameId);
        Assert.Equal(("30", "F", "W"), (victim.Age, victim.Sex, victim.Race));
        Assert.Empty(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
    }

    [Fact]
    public void MoveOffenderNameLink_MovesOnlyThatOffender_AndReplacesThePreviousPersonsDescriptors()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, offender) = WithLinkedSegments(wrong);

        incident.MoveOffenderNameLink(offender.Id, wrong, right, WrongPersonOffender, RightPerson, "Wrong person chosen", Context, TimeSpan.FromMinutes(10));

        Assert.Equal(right, offender.NameId);
        Assert.Equal(("45", "M", "B", "N"), (offender.Age, offender.Sex, offender.Race, offender.Ethnicity));
        Assert.Equal(wrong, victim.NameId);
        Assert.Equal(NameLinkRecordTypes.IncidentOffender, Assert.Single(incident.DomainEvents.OfType<NameLinkMovedDomainEvent>()).RecordType);
    }

    [Fact]
    public void MoveVictimNameLink_IsRefused_WhenTheLinkIsStale()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, _) = WithLinkedSegments(wrong);

        var ex = Assert.Throws<DomainException>(() =>
            incident.MoveVictimNameLink(victim.Id, Guid.NewGuid(), right, null, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10)));

        Assert.Equal("name.link.stale", ex.Code);
        Assert.Equal(wrong, victim.NameId);
    }

    [Fact]
    public void MoveVictimNameLink_And_MoveOffenderNameLink_AreRefused_WhenTheTargetIsAlreadyInThatSegment()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, offender) = WithLinkedSegments(wrong);
        incident.AddVictim(Person(["13B"]) with { NameId = right }, Context);
        incident.AddOffender(Offender() with { NameId = right }, Context);

        var victimEx = Assert.Throws<DomainException>(() =>
            incident.MoveVictimNameLink(victim.Id, wrong, right, null, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10)));
        var offenderEx = Assert.Throws<DomainException>(() =>
            incident.MoveOffenderNameLink(offender.Id, wrong, right, null, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10)));

        Assert.Equal(("name.link.duplicate", "name.link.duplicate"), (victimEx.Code, offenderEx.Code));
        Assert.Equal((wrong, wrong), (victim.NameId, offender.NameId));
    }

    [Fact]
    public void MoveVictimNameLink_IsRefused_WhileAnotherUserHasTheIncidentOpen()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, _) = WithLinkedSegments(wrong);
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        incident.AcquireLock(Context, TimeSpan.FromMinutes(10));

        var ex = Assert.Throws<DomainException>(() =>
            incident.MoveVictimNameLink(victim.Id, wrong, right, null, RightPerson, "Wrong person", new UserModificationContext(Guid.NewGuid()), TimeSpan.FromMinutes(10)));

        Assert.Equal("record.locked", ex.Code);
        Assert.Equal(wrong, victim.NameId);
    }

    [Fact]
    public void MoveVictimNameLink_And_MoveOffenderNameLink_AreRefused_OnAVoidedIncident()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, offender) = WithLinkedSegments(wrong);
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        incident.Void("Duplicate report", Context, TimeSpan.FromMinutes(10));

        var victimEx = Assert.Throws<DomainException>(() =>
            incident.MoveVictimNameLink(victim.Id, wrong, right, null, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10)));
        var offenderEx = Assert.Throws<DomainException>(() =>
            incident.MoveOffenderNameLink(offender.Id, wrong, right, null, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10)));

        Assert.Equal(("record.voided", "record.voided"), (victimEx.Code, offenderEx.Code));
        Assert.Equal((wrong, wrong), (victim.NameId, offender.NameId));
    }

    [Fact]
    public void A_relink_that_changes_descriptors_on_an_open_incident_needs_the_reviewers_lock()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, _) = WithLinkedSegments(wrong);
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        var ex = Assert.Throws<DomainException>(() =>
            incident.MoveVictimNameLink(victim.Id, wrong, right, WrongPersonVictim, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10)));
        Assert.Equal("name.link.edit-required", ex.Code);
        Assert.Equal((wrong, "30"), (victim.NameId, victim.Age));

        incident.AcquireLock(Context, TimeSpan.FromMinutes(10));
        incident.MoveVictimNameLink(victim.Id, wrong, right, WrongPersonVictim, RightPerson, "Wrong person", Context, TimeSpan.FromMinutes(10));
        Assert.Equal((right, "45"), (victim.NameId, victim.Age));
    }

    [Fact]
    public void A_relink_that_leaves_descriptors_as_reported_needs_no_lock()
    {
        var (wrong, right) = (Guid.NewGuid(), Guid.NewGuid());
        var (incident, victim, _) = WithLinkedSegments(wrong);
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        // The right person's record has no age, sex, race or ethnicity, so the reported ones stay.
        incident.MoveVictimNameLink(victim.Id, wrong, right, WrongPersonVictim, new NibrsNameDescriptors(null, null, null, null),
            "Wrong person", Context, TimeSpan.FromMinutes(10));

        Assert.Equal(right, victim.NameId);
        Assert.Equal(("30", "F", "W"), (victim.Age, victim.Sex, victim.Race));
        Assert.Empty(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
    }

    [Theory]
    [InlineData("M", "M", null, "M")]   // the new person has no value: the reported one stays
    [InlineData(null, "M", null, null)] // nothing to fill from
    [InlineData(null, "M", "F", "F")]   // blank: the new person's
    [InlineData("M", "M", "F", "F")]    // the previous person's carried over: the new person's
    [InlineData("m ", "M", "F", "F")]   // compared without case or spaces
    [InlineData("U", "M", "F", "U")]    // entered by the officer: kept
    [InlineData("U", null, "F", "U")]   // the previous person had no value: kept
    public void NibrsNameDescriptors_Refill(string? reported, string? previous, string? next, string? expected) =>
        Assert.Equal(expected, NibrsNameDescriptors.Refill(reported, previous, next));

    // ---------------------------------------------------------------------
    // The offense's property answer (roadmap 1.10N, D8 and D16)
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("1")]
    [InlineData("8")]
    [InlineData(" 8 ")]
    public void SetOffensePropertyLoss_StoresTheAnswerAndMarksTheOffenseChanged(string answer)
    {
        var incident = Create();
        var offense = incident.AddOffense("220", Offense(attemptedCompleted: "A", methodOfEntry: "F"), Context);
        incident.ClearDomainEvents();

        incident.SetOffensePropertyLoss(offense.Id, answer, null, Context);

        Assert.Equal(answer.Trim(), incident.Offenses.Single().PropertyLoss);
        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
        Assert.Equal((IncidentNibrsSegments.Offense, offense.Id, IncidentNibrsChanges.Updated, "220 property loss"),
            (evt.Segment, evt.ItemId, evt.Change, evt.Label));
    }

    [Fact]
    public void SetOffensePropertyLoss_TheSameAnswerAgainChangesNothing_AndNullClearsIt()
    {
        var incident = Create();
        var offense = incident.AddOffense("23H", Offense(attemptedCompleted: "A"), Context);
        incident.SetOffensePropertyLoss(offense.Id, "1", null, Context);
        incident.ClearDomainEvents();

        incident.SetOffensePropertyLoss(offense.Id, "1", null, Context);
        Assert.Empty(incident.DomainEvents);

        incident.SetOffensePropertyLoss(offense.Id, "  ", null, Context);
        Assert.Null(incident.Offenses.Single().PropertyLoss);
        Assert.Single(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
    }

    [Theory]
    [InlineData("7")] // the other loss types come from the report's property
    [InlineData("2")]
    [InlineData("N")]
    [InlineData("18")]
    public void SetOffensePropertyLoss_RefusesAnythingButNoneOrUnknown(string answer)
    {
        var incident = Create();
        var offense = incident.AddOffense("220", Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.SetOffensePropertyLoss(offense.Id, answer, null, Context));

        Assert.Equal(Incident.PropertyLossCodeRefusal, ex.Code);
        Assert.Null(incident.Offenses.Single().PropertyLoss);
    }

    [Theory]
    [InlineData("13A")]
    [InlineData("11A")]
    [InlineData("520")]
    public void SetOffensePropertyLoss_RefusesAnAnswerOnAnOffenseThatDoesNotUseProperty(string code)
    {
        var incident = Create();
        var offense = incident.AddOffense(code, Offense(), Context);

        var ex = Assert.Throws<DomainException>(() => incident.SetOffensePropertyLoss(offense.Id, "1", null, Context));

        Assert.Equal(Incident.PropertyLossNotUsedRefusal, ex.Code);
        Assert.Contains("076", ex.Message);
        // Clearing is always allowed.
        incident.SetOffensePropertyLoss(offense.Id, null, null, Context);
    }

    [Fact]
    public void SetOffensePropertyLoss_AcceptsAnAnswerTheOffensesDe7DoesNotAllow_TheCheckReportsIt()
    {
        // A completed 23H takes no None (081); that is a finding, as every conditional rule is, never a refusal.
        var incident = Create();
        var offense = incident.AddOffense("23H", Offense(attemptedCompleted: "C"), Context);

        incident.SetOffensePropertyLoss(offense.Id, "1", null, Context);

        Assert.Equal("1", incident.Offenses.Single().PropertyLoss);
    }

    [Fact]
    public void SetOffensePropertyLoss_UnknownOffense_IsNotFound()
    {
        var incident = Create();

        var ex = Assert.Throws<DomainException>(() => incident.SetOffensePropertyLoss(Guid.NewGuid(), "1", null, Context));

        Assert.Equal(Incident.OffenseNotFoundCode, ex.Code);
    }

    [Fact]
    public void SetOffensePropertyLoss_OnAnOpenedIncident_RequiresTheEditorsLock()
    {
        var incident = Create();
        var offense = incident.AddOffense("220", Offense(), Context);
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        var ex = Assert.Throws<DomainException>(() => incident.SetOffensePropertyLoss(offense.Id, "1", null, Context));
        Assert.Equal("record.lock.required", ex.Code);

        incident.AcquireLock(Context, TimeSpan.FromMinutes(10));
        incident.SetOffensePropertyLoss(offense.Id, "1", null, Context);
        Assert.Equal("1", incident.Offenses.Single().PropertyLoss);
    }

    [Fact]
    public void ReclassifyingToAnOffenseThatDoesNotUseProperty_ClearsTheAnswer()
    {
        var incident = Create();
        var offense = incident.AddOffense("120", Offense(attemptedCompleted: "A"), Context);
        incident.SetOffensePropertyLoss(offense.Id, "1", null, Context);

        incident.UpdateOffense(offense.Id, "13A", Offense(weapons: ["12"]), Context);

        Assert.Null(incident.Offenses.Single().PropertyLoss);
    }

    [Theory]
    [InlineData("120", "23H")] // a property offense to another
    [InlineData("220", "220")] // the offense save itself never touches the answer (D16)
    public void ReclassifyingToAnOffenseThatUsesProperty_OrSavingTheOffense_KeepsTheAnswer(string from, string to)
    {
        var incident = Create();
        var offense = incident.AddOffense(from, Offense(attemptedCompleted: "A"), Context);
        incident.SetOffensePropertyLoss(offense.Id, "8", null, Context);

        incident.UpdateOffense(offense.Id, to, Offense(attemptedCompleted: "C"), Context);

        Assert.Equal("8", incident.Offenses.Single().PropertyLoss);
    }
}

public sealed class IncidentNibrsDrugTests
{
    // ---------------------------------------------------------------------
    // Drug types not seized (roadmap 1.10N, D10)
    // ---------------------------------------------------------------------

    [Fact]
    public void SetOffensePropertyLoss_StoresTheDrugTypesNotSeizedInCodeOrder()
    {
        var incident = Create();
        var offense = incident.AddOffense("35A", Offense(attemptedCompleted: "C"), Context);
        incident.ClearDomainEvents();

        incident.SetOffensePropertyLoss(offense.Id, "1", ["x", " E ", "A"], Context);

        Assert.Equal("A,E,X", incident.Offenses.Single().DrugTypesNotSeized);
        Assert.Equal(["A", "E", "X"], incident.Offenses.Single().DrugTypesNotSeizedCodes);
        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
        // The event names the offense, never the drugs.
        Assert.Equal((IncidentNibrsSegments.Offense, offense.Id, "35A property loss"), (evt.Segment, evt.ItemId, evt.Label));
    }

    [Fact]
    public void SetOffensePropertyLoss_ReplacesTheDrugTypes_TheSameAgainChangesNothing_AndClearingClearsBoth()
    {
        var incident = Create();
        var offense = incident.AddOffense("35A", Offense(attemptedCompleted: "C"), Context);
        incident.SetOffensePropertyLoss(offense.Id, "1", ["E", "A"], Context);
        incident.ClearDomainEvents();

        incident.SetOffensePropertyLoss(offense.Id, "1", ["A", "E"], Context);
        Assert.Empty(incident.DomainEvents);

        incident.SetOffensePropertyLoss(offense.Id, "1", ["D"], Context);
        Assert.Equal("D", incident.Offenses.Single().DrugTypesNotSeized);

        incident.SetOffensePropertyLoss(offense.Id, "1", null, Context);
        Assert.Null(incident.Offenses.Single().DrugTypesNotSeized);
        Assert.Equal("1", incident.Offenses.Single().PropertyLoss);

        incident.SetOffensePropertyLoss(offense.Id, "1", ["D"], Context);
        incident.SetOffensePropertyLoss(offense.Id, null, [], Context);
        Assert.Null(incident.Offenses.Single().PropertyLoss);
        Assert.Null(incident.Offenses.Single().DrugTypesNotSeized);
    }

    [Theory]
    [InlineData("35A", "8")]  // unknown: nothing to say was not seized
    [InlineData("35A", null)]
    [InlineData("35B", "1")]  // equipment, not drugs (365)
    [InlineData("220", "1")]
    public void SetOffensePropertyLoss_RefusesDrugTypesOnAnythingButA35aAnsweredNone(string code, string? answer)
    {
        var incident = Create();
        var offense = incident.AddOffense(code, Offense(attemptedCompleted: "C"), Context);

        var ex = Assert.Throws<DomainException>(() => incident.SetOffensePropertyLoss(offense.Id, answer, ["E"], Context));

        Assert.Equal(Incident.DrugsNotSeizedNotAllowedRefusal, ex.Code);
        Assert.Null(incident.Offenses.Single().PropertyLoss);
        Assert.Null(incident.Offenses.Single().DrugTypesNotSeized);
    }

    [Theory]
    [InlineData(new[] { "X" }, Incident.DrugsNotSeizedOverThreeRefusal)]
    [InlineData(new[] { "E", "X" }, Incident.DrugsNotSeizedOverThreeRefusal)]
    [InlineData(new[] { "U", "U" }, "nibrs.value.duplicate")]       // U once (306)
    [InlineData(new[] { "E", "e" }, "nibrs.value.duplicate")]
    [InlineData(new[] { "A", "B", "C", "D" }, "nibrs.value.too-many")]
    [InlineData(new[] { "Q" }, "nibrs.value.invalid")]
    public void SetOffensePropertyLoss_RefusesDrugTypesTheFbiWouldReject(string[] drugs, string code)
    {
        var incident = Create();
        var offense = incident.AddOffense("35A", Offense(attemptedCompleted: "C"), Context);

        var ex = Assert.Throws<DomainException>(() => incident.SetOffensePropertyLoss(offense.Id, "1", drugs, Context));

        Assert.Equal(code, ex.Code);
        Assert.Null(incident.Offenses.Single().PropertyLoss);
    }

    [Theory]
    [InlineData("35B")] // still uses property: the answer stays, the drug types go
    [InlineData("13A")] // no property: both go
    public void ReclassifyingA35a_ClearsTheDrugTypesNotSeized(string to)
    {
        var incident = Create();
        var offense = incident.AddOffense("35A", Offense(attemptedCompleted: "C"), Context);
        incident.SetOffensePropertyLoss(offense.Id, "1", ["E"], Context);

        incident.UpdateOffense(offense.Id, to, Offense(attemptedCompleted: "C", weapons: to == "13A" ? new[] { "12" } : null), Context);

        Assert.Null(incident.Offenses.Single().DrugTypesNotSeized);
        Assert.Equal(to == "35B" ? "1" : null, incident.Offenses.Single().PropertyLoss);
    }

    [Fact]
    public void SavingA35a_KeepsTheDrugTypesNotSeized()
    {
        var incident = Create();
        var offense = incident.AddOffense("35A", Offense(attemptedCompleted: "C"), Context);
        incident.SetOffensePropertyLoss(offense.Id, "1", ["E"], Context);

        incident.UpdateOffense(offense.Id, "35A", Offense(attemptedCompleted: "C", location: "13"), Context);

        Assert.Equal("E", incident.Offenses.Single().DrugTypesNotSeized);
    }

    // ---------------------------------------------------------------------
    // The drug types reported first (roadmap 1.10N, D7)
    // ---------------------------------------------------------------------

    [Fact]
    public void SetNibrsDrugPriority_StoresTheChoiceInItsOrderAndMarksThePropertyChanged()
    {
        var incident = Create();
        incident.ClearDomainEvents();

        incident.SetNibrsDrugPriority([" e", "A"], Context);

        Assert.Equal("E,A", incident.NibrsDrugPriority);
        Assert.Equal(["E", "A"], incident.NibrsDrugPriorityCodes);
        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentNibrsSegmentChangedDomainEvent>());
        Assert.Equal((IncidentNibrsSegments.Property, incident.Id, IncidentNibrsChanges.Updated), (evt.Segment, evt.ItemId, evt.Change));
        // The audit trail names the change, not the drugs.
        Assert.Equal("Drugs reported first: chosen", evt.Label);
    }

    [Fact]
    public void SetNibrsDrugPriority_TheSameChoiceAgainChangesNothing_AndNoneClearsIt()
    {
        var incident = Create();
        incident.SetNibrsDrugPriority(["E", "A"], Context);
        incident.ClearDomainEvents();

        incident.SetNibrsDrugPriority(["E", "A"], Context);
        Assert.Empty(incident.DomainEvents);

        // The order is the choice: A then E is a different one.
        incident.SetNibrsDrugPriority(["A", "E"], Context);
        Assert.Equal("A,E", incident.NibrsDrugPriority);

        incident.SetNibrsDrugPriority([" "], Context);
        Assert.Null(incident.NibrsDrugPriority);
        incident.SetNibrsDrugPriority(["A"], Context);
        incident.SetNibrsDrugPriority(null, Context);
        Assert.Null(incident.NibrsDrugPriority);
    }

    [Theory]
    [InlineData("X")]      // reported by itself
    [InlineData("A,X")]
    [InlineData("Q")]
    [InlineData("E,E")]
    [InlineData("A,B,C")]  // two occurrences before X
    public void SetNibrsDrugPriority_RefusesAnythingButUpToTwoDifferentDrugTypes(string drugs)
    {
        var incident = Create();

        var ex = Assert.Throws<DomainException>(() => incident.SetNibrsDrugPriority(drugs.Split(','), Context));

        Assert.Equal(Incident.DrugPriorityRefusal, ex.Code);
        Assert.Null(incident.NibrsDrugPriority);
    }

    [Fact]
    public void SetNibrsDrugPriority_OnAnOpenedIncident_RequiresTheEditorsLock_AndIsSavedSeparately()
    {
        var incident = Create();
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        var ex = Assert.Throws<DomainException>(() => incident.SetNibrsDrugPriority(["E"], Context));
        Assert.Equal("record.lock.required", ex.Code);

        incident.AcquireLock(Context, TimeSpan.FromMinutes(10));
        incident.SetNibrsDrugPriority(["E"], Context);
        Assert.Equal("E", incident.NibrsDrugPriority);
        // Its own command, so it does not move the content version the incident's editor began from (1.25 PR 5).
        Assert.True(incident.IsSavedSeparately(nameof(Incident.NibrsDrugPriority)));
    }
}
