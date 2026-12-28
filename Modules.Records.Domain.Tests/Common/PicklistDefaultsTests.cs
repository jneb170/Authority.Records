using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

public sealed class PicklistDefaultsTests
{
    public static TheoryData<string> AllTypes()
    {
        var data = new TheoryData<string>();
        foreach (var type in PicklistTypes.All)
            data.Add(type);
        return data;
    }

    [Fact]
    public void All_ListsEveryTypeConstantOnce()
    {
        var constants = typeof(PicklistTypes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.Equal(constants.Count, PicklistTypes.All.Distinct().Count());
        Assert.Equal(constants.OrderBy(x => x), PicklistTypes.All.OrderBy(x => x));
    }

    [Theory]
    [InlineData(PicklistTypes.WarrantType, "TX:ARREST", "TX")]
    [InlineData(PicklistTypes.WarrantType, "ARREST", "OK")]
    [InlineData(PicklistTypes.WarrantType, "arrest", "OK")]
    [InlineData(PicklistTypes.WarrantType, "FUGITIVE", "TX")]
    [InlineData(PicklistTypes.WarrantType, "BENCH", "TX OK")]
    [InlineData(PicklistTypes.WarrantType, "OUR-OWN", "TX OK")]
    [InlineData(PicklistTypes.ProtectionOrderType, "FINAL", "OK")]
    [InlineData(PicklistTypes.ProtectionOrderCondition, "TX:GPS", "TX")]
    [InlineData(PicklistTypes.Court, "ARREST", "TX OK")]
    [InlineData(PicklistTypes.Court, "OK:MUNI", "OK")]
    public void A_code_is_for_every_state_but_one_marked_for_another_or_that_only_others_start_with(string type, string value, string states)
    {
        foreach (var state in new[] { "TX", "OK" })
            Assert.Equal(states.Contains(state, StringComparison.Ordinal), PicklistDefaults.IsForState(type, value, StateProfile.FromConfigValue(state)));
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Every_default_an_agency_starts_with_is_for_its_state(string type)
    {
        foreach (var state in new[] { StateProfile.Texas, StateProfile.FromConfigValue("OK"), StateProfile.Unknown })
            Assert.All(PicklistDefaults.For(type, state), d => Assert.True(PicklistDefaults.IsForState(type, d.Value, state)));
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void Defaults_FitThePicklistColumns_AndHaveUniqueValues(string type)
    {
        var defaults = PicklistDefaults.For(type);

        Assert.All(defaults, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Value));
            Assert.False(string.IsNullOrWhiteSpace(d.Label));
            Assert.True(d.Value.Length <= 100, $"{type} value '{d.Value}' is longer than 100.");
            Assert.True(d.Label.Length <= 200, $"{type} label for '{d.Value}' is longer than 200.");
        });
        Assert.Equal(defaults.Count, defaults.Select(d => d.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>
    /// How an arrest came about (post-MVP item 5, P9): "Custodial" and "Probable Cause" say how the person was held and why, so a new
    /// agency does not start with them. An agency that has them keeps them, since defaults are given to a new agency or on request only.
    /// </summary>
    [Fact]
    public void Arrest_types_say_how_the_arrest_came_about()
    {
        var types = PicklistDefaults.For(PicklistTypes.ArrestType);
        Assert.Equal(["OnView", "Warrant", "WarrantOtherAgency", "TurnedSelfIn", "Summons", "OtherAgency"], types.Select(t => t.Value));
        // The setting that says which are made on a warrant names types of the list.
        Assert.Subset(types.Select(t => t.Value).ToHashSet(), ArrestWarrantTypes.DefaultTypes.ToHashSet());
        // Each agency names its own places.
        foreach (var places in new[] { PicklistTypes.BookingFacility, PicklistTypes.JuvenileProcessingOffice, PicklistTypes.JuvenileFacility })
            Assert.Empty(PicklistDefaults.For(places));
        Assert.NotEmpty(PicklistDefaults.For(PicklistTypes.CustodyReleaseMethod));
    }

    // Lists defined by NCIC or NIBRS use the standard's code as the value.
    [Theory]
    [InlineData(PicklistTypes.Ethnicity, 3, "H", "Hispanic or Latino")]
    [InlineData(PicklistTypes.SkinTone, 13, "OLV", "Olive")]
    [InlineData(PicklistTypes.VehicleColor, 32, "MUL", "Multicolored")]
    [InlineData(PicklistTypes.PremiseType, 45, "20", "Residence/Home")]
    [InlineData(PicklistTypes.PropertyDescription, 67, "13", "Firearms")]
    [InlineData(PicklistTypes.PropertyLossType, 8, "7", "Stolen/Etc.")]
    [InlineData(PicklistTypes.DrugType, 18, "E", "Marijuana")]
    [InlineData(PicklistTypes.DrugMeasurement, 11, "GM", "Gram")]
    [InlineData(PicklistTypes.NameIdentifierType, 20, "PP", "Passport number")]
    [InlineData(PicklistTypes.Sex, 3, "U", "Unknown")]
    [InlineData(PicklistTypes.Race, 6, "P", "Native Hawaiian or Other Pacific Islander")]
    [InlineData(PicklistTypes.HairColor, 13, "BLN", "Blond or strawberry")]
    [InlineData(PicklistTypes.HairColor, 13, "BRO", "Brown")]
    [InlineData(PicklistTypes.EyeColor, 10, "BRO", "Brown")]
    [InlineData(PicklistTypes.EyeColor, 10, "XXX", "Unknown")]
    public void CodedLists_UseTheStandardCodeAsTheValue(string type, int count, string value, string label)
    {
        var defaults = PicklistDefaults.For(type);

        Assert.Equal(count, defaults.Count);
        Assert.Contains((value, label), defaults);
    }

    [Theory]
    [InlineData(PicklistTypes.NameInvolvementRole, "Victim")]
    [InlineData(PicklistTypes.NameInvolvementRole, "ReportingParty")]
    [InlineData(PicklistTypes.LocationInvolvementRole, "OccurredAt")]
    [InlineData(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle")]
    [InlineData(PicklistTypes.AliasType, "Moniker")]
    [InlineData(PicklistTypes.NameAddressType, "Transient")]
    [InlineData(PicklistTypes.CoordinateSource, "Gps")]
    [InlineData(PicklistTypes.PremiseHazard, "OfficerSafety")]
    [InlineData(PicklistTypes.PremiseHazard, "AccessCode")]
    [InlineData(PicklistTypes.VehicleType, "Boat")]
    [InlineData(PicklistTypes.VehicleStatus, "Impounded")]
    [InlineData(PicklistTypes.VehiclePersonRole, "Lienholder")]
    [InlineData(PicklistTypes.AttachmentType, "ScenePhotograph")]
    [InlineData(PicklistTypes.AttachmentType, "SignedStatement")]
    // Roadmap 1.13 PR 3a (D6 to D8): an organization's legal and trade names, its premises and its four identifier types.
    [InlineData(PicklistTypes.AliasType, AliasTypes.LegalName)]
    [InlineData(PicklistTypes.AliasType, AliasTypes.TradeName)]
    [InlineData(PicklistTypes.AliasType, AliasTypes.PriorName)]
    [InlineData(PicklistTypes.NameAddressType, NameAddressTypes.Premises)]
    [InlineData(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein)]
    [InlineData(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.StateTaxpayerId)]
    [InlineData(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.SalesTaxPermit)]
    [InlineData(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.BusinessLicence)]
    public void LocalLists_HaveTheirDefaults(string type, string value) =>
        Assert.Contains(PicklistDefaults.For(type), d => d.Value == value);

    /// <summary>Post-MVP item 12: what a narrative is. The probable cause affidavit is a document of its own, not a kind of narrative.</summary>
    [Fact]
    public void NarrativeKind_HasFiveKindsAndNoAffidavit()
    {
        var kinds = PicklistDefaults.For(PicklistTypes.NarrativeKind);

        Assert.Equal(
            [(NarrativeKinds.Report, "Report"), (NarrativeKinds.ArrestNarrative, "Arrest narrative"), (NarrativeKinds.Statement, "Statement"),
                (NarrativeKinds.FollowUp, "Follow-up"), (NarrativeKinds.Other, "Other")],
            kinds.Select(k => (k.Value, k.Label)));
        Assert.DoesNotContain(kinds, k => k.Label.Contains("affidavit", StringComparison.OrdinalIgnoreCase));
    }

    // NCIC tables the skills only sample: an agency loads them from the Code Manual.
    [Theory]
    [InlineData(PicklistTypes.VehicleMake)]
    [InlineData(PicklistTypes.VehicleStyle)]
    [InlineData(PicklistTypes.PlateType)]
    [InlineData(PicklistTypes.ScarMarkTattooType)]
    [InlineData(PicklistTypes.ScarMarkTattooLocation)]
    [InlineData(PicklistTypes.GunType)]
    [InlineData(PicklistTypes.GunMake)]
    [InlineData(PicklistTypes.ArticleType)]
    [InlineData(PicklistTypes.Court)]
    public void PartialOrAgencyDefinedTables_HaveNoDefaults(string type) =>
        Assert.Empty(PicklistDefaults.For(type));

    // Roadmap 1.13, D4: the retired organization lists have no defaults, so no agency is seeded with a "Gang" type again, and
    // they are out of the list every admin screen reads.
    [Theory]
    [InlineData(PicklistTypes.Retired.OrganizationType)]
    [InlineData(PicklistTypes.Retired.OrganizationInvolvementRole)]
    public void RetiredOrganizationLists_HaveNoDefaults_AndAreNotListed(string type)
    {
        Assert.Empty(PicklistDefaults.For(type));
        Assert.DoesNotContain(type, PicklistTypes.All);
        Assert.Contains(type, PicklistTypes.Retired.SwitchedOff);
    }

    // Neither NCIC nor NIBRS has a Hispanic race; Hispanic origin is ethnicity.
    [Fact]
    public void Race_HasNoHispanicValue()
    {
        Assert.DoesNotContain(PicklistDefaults.For(PicklistTypes.Race), d => d.Value == "H" || d.Label.Contains("Hispanic"));
        Assert.Contains(PicklistDefaults.For(PicklistTypes.Ethnicity), d => d.Value == "H");
    }

    [Fact]
    public void AttachmentType_HasTheTwelveTypesOfTheSpecification() =>
        Assert.Equal(
            ["Photograph", "ScenePhotograph", "InjuryPhotograph", "ScannedDocument", "SignedStatement", "ConsentForm", "Receipt",
             "DiagramOrSketch", "CourtDocument", "Correspondence", "AudioRecording", "Other"],
            PicklistDefaults.For(PicklistTypes.AttachmentType).Select(d => d.Value));
}
