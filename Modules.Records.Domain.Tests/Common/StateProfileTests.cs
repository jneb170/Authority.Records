using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Common;

public class StateProfileTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Texas")]
    [InlineData("ZZ")]
    public void FromConfigValue_FallsBackToTexas_WhenUnsetOrUnknown(string? value)
    {
        var state = StateProfile.FromConfigValue(value);

        Assert.Equal(UsStates.Texas, state.Code);
        Assert.Equal(ConfigurationKeys.DefaultAgencyState, state.Code);
    }

    [Fact]
    public void FromConfigValue_NormalizesTheCode()
    {
        var state = StateProfile.FromConfigValue(" ok ");

        Assert.Equal(("OK", "Oklahoma"), (state.Code, state.Name));
    }

    [Fact]
    public void Texas_HasItsFormsCodeListsAndLaw()
    {
        var texas = StateProfile.Texas;

        Assert.True(texas.HasTexasCitationForm);
        Assert.True(texas.HasDpsOffenseCodeList);
        Assert.Equal(17, texas.DefaultAdultCriminalAge);
        Assert.Equal(10, texas.MinimumCitationDaysToAppearance);
        Assert.Equal("Article 39.14, Code of Criminal Procedure", texas.DefaultDisclosureLaw);
        Assert.Equal(StateProfile.TexasFilingStatementAuthority, texas.FilingStatementAuthority(texas.DefaultDisclosureLaw));
    }

    [Fact]
    public void Texas_CitationNotices_AreTheStatutoryAdmonishment_AndAnOverridableFineNotice()
    {
        var texas = StateProfile.Texas;

        Assert.StartsWith("If you are convicted of a misdemeanor offense involving violence", texas.CitationFirearmAdmonishment);
        Assert.Contains("18 U.S.C. Section 922(g)(9) or Section 46.04(b), Texas Penal Code", texas.CitationFirearmAdmonishment);
        Assert.Contains("45A.252", texas.DefaultCitationFineAlternativesNotice);
        Assert.Equal(texas.DefaultCitationFineAlternativesNotice, texas.CitationFineAlternativesNotice(null));
        Assert.Equal(texas.DefaultCitationFineAlternativesNotice, texas.CitationFineAlternativesNotice("  "));
        Assert.Equal("Ask the clerk.", texas.CitationFineAlternativesNotice(" Ask the clerk. "));
        Assert.Equal("Transportation Code sec. 543.006(a)", texas.MinimumCitationDaysToAppearanceAuthority);
    }

    [Fact]
    public void AnotherState_PrintsNoTexasCitationNotice_EvenWithTheSettingSet()
    {
        var other = StateProfile.FromConfigValue("CA");

        Assert.Null(other.CitationFirearmAdmonishment);
        Assert.Null(other.DefaultCitationFineAlternativesNotice);
        Assert.Null(other.CitationFineAlternativesNotice("Ask the clerk."));
        Assert.Null(other.MinimumCitationDaysToAppearanceAuthority);
    }

    [Fact]
    public void AnotherState_GetsNoTexasFormCodeListOrStatute()
    {
        var other = StateProfile.FromConfigValue("CA");

        Assert.False(other.HasTexasCitationForm);
        Assert.False(other.HasDpsOffenseCodeList);
        Assert.Equal(StateProfile.CommonAdultCriminalAge, other.DefaultAdultCriminalAge);
        Assert.Equal(0, other.MinimumCitationDaysToAppearance);
        Assert.Null(other.DefaultDisclosureLaw);
        Assert.Null(other.FilingStatementAuthority(null));
        Assert.Equal("Disclosure under Penal Code section 1054.1.", other.FilingStatementAuthority("Penal Code section 1054.1"));
    }

    [Fact]
    public void Texas_AuthorityLine_FollowsAChangedDisclosureLaw()
    {
        Assert.Equal(StateProfile.TexasFilingStatementAuthority, StateProfile.Texas.FilingStatementAuthority(null));
        Assert.Equal(
            "Texas Code of Criminal Procedure art. 2A.209 (formerly art. 2.1397); disclosure under Article 39.14 as amended by SB 123.",
            StateProfile.Texas.FilingStatementAuthority("Article 39.14 as amended by SB 123"));
        Assert.Equal("art. 2A.209", StateProfile.Texas.FilingStatementStatute);
        Assert.Null(StateProfile.FromConfigValue("CA").FilingStatementStatute);
    }

    [Fact]
    public void Unknown_HasNoStateFeatures()
    {
        var unknown = StateProfile.Unknown;

        Assert.False(unknown.IsTexas);
        Assert.False(unknown.HasTexasCitationForm);
        Assert.False(unknown.HasDpsOffenseCodeList);
        Assert.Null(unknown.FilingStatementStatute);
        Assert.Null(unknown.FilingStatementAuthority(null));
    }

    [Theory]
    [InlineData("TX", null, 17)]
    [InlineData("TX", "18", 18)]
    [InlineData("TX", "16", 17)] // never under the Texas age, even if stored before the floor (roadmap 1.26)
    [InlineData("CA", "16", 16)] // no age on file outside Texas
    [InlineData("CA", null, 18)]
    [InlineData("CA", "17", 17)]
    [InlineData("CA", "15", 18)]
    [InlineData("CA", "abc", 18)]
    public void AdultCriminalAge_UsesAValidSetting_ElseTheStateDefault(string state, string? setting, int expected)
        => Assert.Equal(expected, StateProfile.FromConfigValue(state).AdultCriminalAge(setting));

    [Fact]
    public void DisclosureLaw_UsesTheSetting_ElseTheStateDefault()
    {
        Assert.Equal("Article 39.14, Code of Criminal Procedure", StateProfile.Texas.DisclosureLaw(" "));
        Assert.Equal("Rule 16", StateProfile.FromConfigValue("NM").DisclosureLaw(" Rule 16 "));
        Assert.Null(StateProfile.FromConfigValue("NM").DisclosureLaw(null));
    }

    [Fact]
    public void Texas_records_why_a_firearm_was_seized_and_the_pawnshop_flag_and_another_or_an_unknown_state_neither()
    {
        // Roadmap 1.11 PR 3a, D2: the intake fields PR 3b enforces and PR 5b-1 hangs the Texas disposal rules on.
        Assert.Equal(
            [EvidenceSeizureBasis.WeaponOffense, EvidenceSeizureBasis.EmergencyDetention, EvidenceSeizureBasis.Other],
            StateProfile.Texas.EvidenceSeizureBases);
        Assert.True(StateProfile.Texas.RecordsEvidencePawnshopFlag);

        foreach (var other in new[] { StateProfile.FromConfigValue("OK"), StateProfile.Unknown })
        {
            Assert.Empty(other.EvidenceSeizureBases);
            Assert.False(other.RecordsEvidencePawnshopFlag);
        }
    }

    /// <summary>Roadmap 1.11 PR 5b-1, D18: each number as the statute has it, with its article (the law table of the specification).</summary>
    [Fact]
    public void Texas_has_its_law_on_the_disposal_of_evidence_and_another_or_an_unknown_state_none()
    {
        var law = StateProfile.Texas.EvidenceDispositionLaw!;
        Assert.Equal(("Code of Criminal Procedure art. 18.18", "Health and Safety Code sec. 481.159", "Code of Criminal Procedure art. 18.19"),
            (law.ContrabandAuthority, law.DrugAuthority, law.OffenseWeaponAuthority));
        Assert.Equal(("Code of Criminal Procedure art. 18.191(h)", 121), (law.DetentionFirearmAuthority, law.DetentionFirearmSaleDays));
        Assert.Equal(new EvidenceUnclaimedPropertyLaw("Code of Criminal Procedure art. 18.17", 30, 90, 31, 14, 500m, new DateOnly(2025, 9, 1)), law.Unclaimed);
        Assert.Equal(new EvidenceBiologicalLaw("Code of Criminal Procedure art. 38.43", 40, 91, "Code of Criminal Procedure art. 38.50", 2), law.Biological);

        foreach (var other in new[] { StateProfile.FromConfigValue("OK"), StateProfile.Unknown })
        {
            Assert.Null(other.EvidenceDispositionLaw);
            Assert.False(other.HasEvidenceRules);
        }
        // A floor no passing of time ends has the law's grounds to end it, or nothing of its class could ever go.
        foreach (var state in new[] { StateProfile.Texas, StateProfile.FromConfigValue("OK"), StateProfile.Unknown })
            Assert.True(state.EvidenceDispositionLaw is not null || state.EvidenceRetentionFloors.All(f => f.YearsFromIntake is not null));
    }
}
