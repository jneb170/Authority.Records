using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class ChargeTests
{
    private static readonly Guid TestJurisdictionId = Guid.NewGuid();
    private static readonly Guid TestAgencyId = Guid.NewGuid();
    private static readonly DateOnly V20 = new(2025, 9, 1);

    [Fact]
    public void Constructor_WithRequiredFields_SetsProperties()
    {
        var charge = CreateCharge();

        Assert.Equal(TestJurisdictionId, charge.JurisdictionId);
        Assert.Equal(TestAgencyId, charge.AgencyId);
        Assert.Equal(UsStates.Texas, charge.State);
        Assert.Equal("Assault Causing Bodily Injury", charge.OffenseName);
        Assert.Equal("13B", charge.UcrCode);
        Assert.Equal(OffenseLevel.ClassAMisdemeanor, charge.OffenseLevel);
        Assert.Equal("Misdemeanor", charge.ChargeLevel);
        Assert.Equal("Class A", charge.StateClass);
        Assert.Equal("PC", charge.StatuteCode);
        Assert.Equal("22.01(a)(1)", charge.StatuteCitation);
        Assert.True(charge.IsAgencyDefined);
        Assert.Null(charge.EffectiveFrom);
        Assert.True(charge.IsActive);
        Assert.False(charge.IsDeleted);
    }

    [Fact]
    public void Constructor_RaisesCreatedDomainEvent()
    {
        var charge = CreateCharge();

        var evt = Assert.Single(charge.DomainEvents.OfType<ChargeCreatedDomainEvent>());
        Assert.Equal(charge.Id, evt.ChargeId);
        Assert.Equal("Assault Causing Bodily Injury", evt.OffenseName);
        Assert.Equal("13B", evt.UcrCode);
        Assert.Equal(nameof(OffenseLevel.ClassAMisdemeanor), evt.OffenseLevel);
        Assert.Equal(UsStates.Texas, evt.State);
    }

    [Theory]
    [InlineData("ca", "CA")]
    [InlineData(" tx ", "TX")]
    public void Constructor_NormalizesTheState(string state, string expected)
    {
        var charge = new Charge(TestJurisdictionId, TestAgencyId, state, "X", "", "", "", "", OffenseLevel.MisdemeanorUnspecified, false);

        Assert.Equal(expected, charge.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("XX")]
    public void Constructor_RejectsAnUnknownState(string state)
    {
        var ex = Assert.Throws<DomainException>(() =>
            new Charge(TestJurisdictionId, TestAgencyId, state, "X", "", "", "", "", OffenseLevel.MisdemeanorUnspecified, false));
        Assert.Equal("charge.state_unknown", ex.Code);
    }

    [Theory]
    [InlineData(OffenseLevel.ClassCMisdemeanor)]
    [InlineData(OffenseLevel.StateJailFelony)]
    [InlineData(OffenseLevel.SecondDegreeFelony)]
    public void Constructor_RejectsATexasLevel_ForAnotherState(OffenseLevel level)
    {
        var ex = Assert.Throws<DomainException>(() =>
            new Charge(TestJurisdictionId, TestAgencyId, "CA", "X", "", "", "", "", level, false));
        Assert.Equal("charge.level.state", ex.Code);
    }

    [Fact]
    public void Update_RejectsATexasLevel_OnAnotherStatesRow()
    {
        var charge = new Charge(TestJurisdictionId, TestAgencyId, "CA", "X", "", "", "", "", OffenseLevel.FelonyUnspecified, false);

        var ex = Assert.Throws<DomainException>(() =>
            charge.Update("X", "", "", "", "", OffenseLevel.ThirdDegreeFelony, false));
        Assert.Equal("charge.level.state", ex.Code);
    }

    [Fact]
    public void IsOfferedIn_OnlyTheRowsState()
    {
        var charge = CreateCharge();

        Assert.True(charge.IsOfferedIn(StateProfile.Texas));
        Assert.False(charge.IsOfferedIn(new StateProfile("CA")));
        Assert.False(charge.IsOfferedIn(StateProfile.Unknown));
    }

    [Fact]
    public void FromDpsList_FollowsTexasLaw()
    {
        Assert.Equal(UsStates.Texas, DpsBurglary().State);
    }

    [Theory]
    [InlineData(OffenseLevel.SecondDegreeFelony, "Felony", null)]
    [InlineData(OffenseLevel.StateJailFelony, "Felony", null)]
    [InlineData(OffenseLevel.ClassBMisdemeanor, "Misdemeanor", "Class B")]
    [InlineData(OffenseLevel.MisdemeanorUnspecified, "Misdemeanor", null)]
    public void Level_DerivesLegacyLevelAndClass(OffenseLevel level, string chargeLevel, string? stateClass)
    {
        var charge = new Charge(TestJurisdictionId, TestAgencyId, UsStates.Texas, "X", "", "", "", "", level, false);

        Assert.Equal(chargeLevel, charge.ChargeLevel);
        Assert.Equal(stateClass, charge.StateClass);
    }

    [Fact]
    public void Update_ChangesFields_AndRaisesUpdatedEvent()
    {
        var charge = CreateCharge();
        charge.ClearDomainEvents();

        charge.Update(
            "Public Intoxication",
            "Part II",
            "Group B",
            "Society",
            "90Z",
            OffenseLevel.ClassCMisdemeanor,
            true,
            "pc",
            "49.02");

        Assert.Equal("Public Intoxication", charge.OffenseName);
        Assert.Equal("90Z", charge.UcrCode);
        Assert.Equal("Class C", charge.StateClass);
        Assert.Equal("PC", charge.StatuteCode);
        Assert.True(charge.IsCitationEligible);

        var evt = Assert.Single(charge.DomainEvents.OfType<ChargeUpdatedDomainEvent>());
        Assert.Equal(charge.Id, evt.ChargeId);
        Assert.Equal("Public Intoxication", evt.OffenseName);
    }

    [Theory]
    [InlineData("1234567")]
    [InlineData("123456789")]
    [InlineData("2299000A")]
    public void Constructor_RejectsMalformedDpsCode(string code)
    {
        Assert.Throws<DomainException>(() =>
            new Charge(TestJurisdictionId, TestAgencyId, UsStates.Texas, "X", "", "", "", "", OffenseLevel.ClassAMisdemeanor, false, dpsOffenseCode: code));
    }

    [Fact]
    public void Deactivate_ThenActivate_TogglesActiveFlag_AndRaisesEvents()
    {
        var charge = CreateCharge();
        charge.ClearDomainEvents();

        charge.Deactivate();

        Assert.False(charge.IsActive);
        Assert.Single(charge.DomainEvents.OfType<ChargeDeactivatedDomainEvent>());

        charge.ClearDomainEvents();
        charge.Activate();

        Assert.True(charge.IsActive);
        Assert.Single(charge.DomainEvents.OfType<ChargeActivatedDomainEvent>());
    }

    [Fact]
    public void FromDpsList_CarriesPublishedValues()
    {
        var charge = DpsBurglary();

        Assert.Equal("BURGLARY OF HABITATION", charge.OffenseName);
        Assert.Equal("22990002", charge.DpsOffenseCode);
        Assert.Equal("PC", charge.StatuteCode);
        Assert.Equal("30.02(c)(2)", charge.StatuteCitation);
        Assert.Equal(OffenseLevel.SecondDegreeFelony, charge.OffenseLevel);
        Assert.Equal("Felony", charge.ChargeLevel);
        Assert.Equal(20, charge.DpsListVersion);
        Assert.Equal(V20, charge.EffectiveFrom);
        Assert.Null(charge.EffectiveTo);
        Assert.False(charge.IsAgencyDefined);
        Assert.False(charge.IsCitationEligible);
        Assert.Single(charge.DomainEvents.OfType<ChargeCreatedDomainEvent>());
    }

    [Fact]
    public void FromDpsList_ClassC_IsCitationEligible()
    {
        var charge = Charge.FromDpsList(TestJurisdictionId, TestAgencyId, "23999999", "THEFT CLASS C", "X", "CLASS C",
            OffenseLevel.ClassCMisdemeanor, 20, V20);

        Assert.True(charge.IsCitationEligible);
    }

    [Fact]
    public void DpsRow_CannotBeEditedOrDeleted()
    {
        var charge = DpsBurglary();

        Assert.Throws<DomainException>(() => charge.Update("X", "", "", "", "", OffenseLevel.ThirdDegreeFelony, false));
        Assert.Throws<DomainException>(() => charge.CorrectUcrClassification("X", "", "", "", ""));
        Assert.Throws<DomainException>(() => charge.Delete(Guid.NewGuid()));

        charge.Deactivate();
        Assert.False(charge.IsActive);
    }

    [Fact]
    public void EndEffectivePeriod_ClosesTheDayBeforeTheNextList_Once()
    {
        var charge = DpsBurglary();
        charge.ClearDomainEvents();

        charge.EndEffectivePeriod(new DateOnly(2027, 9, 1));

        Assert.Equal(new DateOnly(2027, 8, 31), charge.EffectiveTo);
        var evt = Assert.Single(charge.DomainEvents.OfType<ChargeEffectivePeriodEndedDomainEvent>());
        Assert.Equal("22990002", evt.DpsOffenseCode);

        Assert.True(charge.IsEffectiveOn(new DateOnly(2027, 8, 31)));
        Assert.False(charge.IsEffectiveOn(new DateOnly(2027, 9, 1)));
        Assert.False(charge.IsEffectiveOn(new DateOnly(2025, 8, 31)));

        Assert.Throws<DomainException>(() => charge.EndEffectivePeriod(new DateOnly(2029, 9, 1)));
    }

    [Fact]
    public void EndEffectivePeriod_RejectsAListThatIsNotLater()
    {
        var charge = DpsBurglary();

        Assert.Throws<DomainException>(() => charge.EndEffectivePeriod(V20));
    }

    [Fact]
    public void SetEffectivePeriod_GivesAnAgencyDefinedRowTheStatutesDates_Once()
    {
        // PC 38.02(b-1), added by S.B. 1551 effective 2023-09-01 (roadmap 1.2, section 2A).
        var charge = CreateCharge();
        charge.ClearDomainEvents();

        charge.SetEffectivePeriod(new DateOnly(2023, 9, 1), null);

        Assert.Equal((new DateOnly(2023, 9, 1), (DateOnly?)null), (charge.EffectiveFrom, charge.EffectiveTo));
        Assert.False(charge.IsEffectiveOn(new DateOnly(2023, 8, 31)));
        Assert.True(charge.IsEffectiveOn(new DateOnly(2023, 9, 1)));
        var evt = Assert.Single(charge.DomainEvents.OfType<ChargeEffectivePeriodSetDomainEvent>());
        Assert.Equal(new DateOnly(2023, 9, 1), evt.EffectiveFrom);

        charge.ClearDomainEvents();
        charge.SetEffectivePeriod(new DateOnly(2023, 9, 1), null);
        Assert.Empty(charge.DomainEvents);
    }

    [Fact]
    public void SetEffectivePeriod_RefusesAnEndBeforeTheStart_AndDpsRows()
    {
        var ex = Assert.Throws<DomainException>(() => CreateCharge().SetEffectivePeriod(new DateOnly(2023, 9, 1), new DateOnly(2023, 8, 31)));
        Assert.Equal("charge.effective_order", ex.Code);

        // A DPS row's period comes from the lists it was imported from.
        Assert.Throws<DomainException>(() => DpsBurglary().SetEffectivePeriod(null, null));
    }

    [Fact]
    public void EndEffectivePeriod_RejectsAgencyDefinedRows()
    {
        Assert.Throws<DomainException>(() => CreateCharge().EndEffectivePeriod(V20));
    }

    [Theory]
    [InlineData("FX", OffenseLevel.CapitalFelony)]
    [InlineData("F1", OffenseLevel.FirstDegreeFelony)]
    [InlineData("F2", OffenseLevel.SecondDegreeFelony)]
    [InlineData("F3", OffenseLevel.ThirdDegreeFelony)]
    [InlineData("FS", OffenseLevel.StateJailFelony)]
    [InlineData("F*", OffenseLevel.FelonyUnspecified)]
    [InlineData("MA", OffenseLevel.ClassAMisdemeanor)]
    [InlineData("MB", OffenseLevel.ClassBMisdemeanor)]
    [InlineData("mc ", OffenseLevel.ClassCMisdemeanor)]
    [InlineData("M*", OffenseLevel.MisdemeanorUnspecified)]
    public void OffenseLevels_MapEveryDpsCode_BothWays(string code, OffenseLevel expected)
    {
        Assert.True(OffenseLevels.TryFromDpsCode(code, out var level));
        Assert.Equal(expected, level);
        Assert.Equal(code.Trim().ToUpperInvariant(), level.ToDpsCode());
    }

    [Theory]
    [InlineData("Felony", null, OffenseLevel.FelonyUnspecified)]
    [InlineData("Misdemeanor", "Class B", OffenseLevel.ClassBMisdemeanor)]
    [InlineData("misdemeanor", "class c", OffenseLevel.ClassCMisdemeanor)]
    [InlineData("Misdemeanor", null, OffenseLevel.MisdemeanorUnspecified)]
    [InlineData("Infraction", null, null)]
    public void OffenseLevels_ReadLegacyText(string chargeLevel, string? stateClass, OffenseLevel? expected)
    {
        Assert.Equal(expected, OffenseLevels.FromLegacy(chargeLevel, stateClass));
    }

    [Fact]
    public void ApplyNibrsMapping_SingleCode_SetsUcrCodeGroupAndCrimeAgainst()
    {
        var charge = DpsBurglary();
        charge.ClearDomainEvents();

        Assert.True(charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["220"], "220"));

        Assert.Equal(("220", "Group A", "Property", "220"), (charge.UcrCode, charge.NibrsGroup, charge.CrimeAgainst, charge.NibrsCandidateCodes));
        Assert.Equal(["220"], charge.NibrsCandidates);
        var evt = Assert.Single(charge.DomainEvents.OfType<ChargeNibrsMappingAppliedDomainEvent>());
        Assert.Equal(("22990002", "Reportable", "220"), (evt.DpsOffenseCode, evt.NibrsMappingKind, evt.UcrCode));

        // The DPS content is untouched.
        Assert.Equal(("BURGLARY OF HABITATION", OffenseLevel.SecondDegreeFelony), (charge.OffenseName, charge.OffenseLevel!.Value));
    }

    [Fact]
    public void ApplyNibrsMapping_SeveralCodes_KeepsCandidates_AndLeavesUcrCodeEmpty()
    {
        var charge = DpsBurglary();

        charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["220", "23f", "220"], "220, 23F");

        Assert.Equal("220,23F", charge.NibrsCandidateCodes);
        Assert.Equal(("", "Group A", "Property"), (charge.UcrCode, charge.NibrsGroup, charge.CrimeAgainst));

        charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["13A", "90Z"], "13A, 90Z");
        Assert.Equal(("", ""), (charge.NibrsGroup, charge.CrimeAgainst));
    }

    [Fact]
    public void ApplyNibrsMapping_SameMappingTwice_ReturnsFalse_AndRaisesNothing()
    {
        var charge = DpsBurglary();
        charge.ApplyNibrsMapping(NibrsMappingKind.NotReportable, [], "999 - see information tab");
        charge.ClearDomainEvents();

        Assert.False(charge.ApplyNibrsMapping(NibrsMappingKind.NotReportable, [], "999 - see information tab"));
        Assert.Empty(charge.DomainEvents);
        Assert.Equal(string.Empty, charge.UcrCode);
    }

    [Fact]
    public void ApplyNibrsMapping_RejectsUnknownCodes_InconsistentKinds_AndAgencyRows()
    {
        var charge = DpsBurglary();

        Assert.Throws<DomainException>(() => charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["90A"], "90A"));   // retired
        Assert.Throws<DomainException>(() => charge.ApplyNibrsMapping(NibrsMappingKind.Reportable, [], "?"));
        Assert.Throws<DomainException>(() => charge.ApplyNibrsMapping(NibrsMappingKind.LocalAgencyDecision, ["23H"], "LAD"));
        Assert.Throws<DomainException>(() => CreateCharge().ApplyNibrsMapping(NibrsMappingKind.Reportable, ["13B"], "13B"));
        Assert.Null(charge.NibrsMappingKind);
    }

    private static Charge DpsBurglary() =>
        Charge.FromDpsList(TestJurisdictionId, TestAgencyId, "22990002", "BURGLARY OF HABITATION", "PC", "30.02(c)(2)",
            OffenseLevel.SecondDegreeFelony, 20, V20);

    private static Charge CreateCharge() =>
        new(
            TestJurisdictionId,
            TestAgencyId,
            UsStates.Texas,
            "Assault Causing Bodily Injury",
            "Part II",
            "Group A",
            "Person",
            "13B",
            OffenseLevel.ClassAMisdemeanor,
            false,
            "PC",
            "22.01(a)(1)");
}
