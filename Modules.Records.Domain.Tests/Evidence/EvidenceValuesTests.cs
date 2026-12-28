using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 2: the evidence settings' values (D3, D5, D12, D27) and the picklists' defaults. A tag holds only capital
/// letters, digits and dashes, so it travels in a link and never reads as a location label; every starter category maps to the
/// class the spec's picklists table gives it.
/// </summary>
public sealed class EvidenceValuesTests
{
    [Theory]
    [InlineData("EV-yyyy-xxxxxx", true)]
    [InlineData("yy-mmdd-xxxx", true)]
    [InlineData("PE2-yyyy-xxxxxxxxx", true)]
    [InlineData("EV-xxxxxx", false)]          // no year: tags would repeat every January
    [InlineData("EV-yyyy-0001", false)]       // no sequence
    [InlineData("TX-yyyy-xxxx", false)]       // the x in TX would become a digit
    [InlineData("EV:yyyy-xxxx", false)]       // a colon would read as a location label
    [InlineData("EV/yyyy/xxxx", false)]       // a slash would break the link
    [InlineData("ev-yyyy-xxxx", false)]       // a scanned tag is upper-cased
    [InlineData("EV yyyy xxxx", false)]
    [InlineData("yyx", false)]                // shorter than a pre-printed tag may be
    [InlineData("EVIDENCE-TAG-NUMBER-yyyy-xxxxxx", false)] // 31
    [InlineData("", false)]
    public void A_tag_format_is_a_record_number_format_of_capitals_digits_and_dashes(string format, bool accepted)
        => Assert.Equal(accepted, EvidenceTags.FormatProblem(format) is null);

    [Fact]
    public void The_generator_uses_a_valid_stored_format_and_the_default_otherwise()
    {
        Assert.Equal(ConfigurationKeys.DefaultEvidenceTagFormat, EvidenceTags.FormatFromSetting(null));
        Assert.Equal("PE-yy-xxxx", EvidenceTags.FormatFromSetting(" PE-yy-xxxx "));
        Assert.Equal(ConfigurationKeys.DefaultEvidenceTagFormat, EvidenceTags.FormatFromSetting("EV:yyyy-xxxx"));
        Assert.Null(EvidenceTags.FormatProblem(ConfigurationKeys.DefaultEvidenceTagFormat));
    }

    [Theory]
    [InlineData(" ab-1234 ", "AB-1234")]
    [InlineData("0001", "0001")]
    [InlineData("abc", null)]
    [InlineData("LOC:1234", null)]
    [InlineData("AB 1234", null)]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ12345", null)] // 31
    public void A_pre_printed_tag_is_four_to_thirty_letters_digits_and_dashes_upper_cased(string typed, string? stored)
        => Assert.Equal(stored, EvidenceTags.NormalizePrePrinted(typed));

    [Fact]
    public void Intake_witness_classes_parse_in_class_order_and_default_to_drugs_and_currency()
    {
        Assert.True(EvidenceRetentionClasses.TryParseList(" currency, FIREARM ,currency", out var codes, out _));
        Assert.Equal([EvidenceRetentionClasses.Firearm, EvidenceRetentionClasses.Currency], codes);
        Assert.True(EvidenceRetentionClasses.TryParseList("None", out var none, out _));
        Assert.Empty(none);
        Assert.False(EvidenceRetentionClasses.TryParseList("Guns", out _, out var error));
        Assert.Contains("Guns", error);
        Assert.False(EvidenceRetentionClasses.TryParseList(" ", out _, out _));

        Assert.Equal("Drugs,Currency", EvidenceIntakeWitness.DefaultValue);
        Assert.Equal(EvidenceIntakeWitness.Default, EvidenceIntakeWitness.FromSetting("Guns"));
        Assert.Empty(EvidenceIntakeWitness.FromSetting("None"));
    }

    [Fact]
    public void Category_classes_map_each_category_once_to_a_fixed_class_and_an_unmapped_category_is_general()
    {
        Assert.True(EvidenceCategoryClasses.TryParse("Firearm=firearm, Bike parts = General", out var mapping, out _));
        Assert.Equal([("Firearm", EvidenceRetentionClasses.Firearm), ("Bike parts", EvidenceRetentionClasses.General)], mapping);
        Assert.Equal("Firearm=Firearm,Bike parts=General", EvidenceCategoryClasses.Write(mapping));
        Assert.Equal(EvidenceRetentionClasses.Firearm, EvidenceCategoryClasses.ClassOf(mapping, "FIREARM"));
        Assert.Equal(EvidenceRetentionClasses.General, EvidenceCategoryClasses.ClassOf(mapping, "Clothing"));

        Assert.False(EvidenceCategoryClasses.TryParse("Firearm=Gun", out _, out _));
        Assert.False(EvidenceCategoryClasses.TryParse("Firearm", out _, out _));
        Assert.False(EvidenceCategoryClasses.TryParse("Firearm=Firearm,firearm=General", out _, out var twice));
        Assert.Contains("twice", twice);
        Assert.False(EvidenceCategoryClasses.TryParse("=Firearm", out _, out _));
        Assert.True(EvidenceCategoryClasses.TryParse("None", out var none, out _));
        Assert.Empty(none);
        Assert.Equal(EvidenceCategoryClasses.None, EvidenceCategoryClasses.Write(none));
        Assert.Equal(EvidenceCategoryClasses.Default, EvidenceCategoryClasses.FromSetting("Firearm=Gun"));
    }

    [Fact]
    public void The_starter_categories_are_the_picklist_defaults_and_map_to_the_specs_classes()
    {
        var categories = PicklistDefaults.For(PicklistTypes.EvidenceCategory);
        Assert.Equal(17, categories.Count);
        var mapping = EvidenceCategoryClasses.Default;
        Assert.All(mapping, pair => Assert.Contains(categories, c => c.Value == pair.Category));
        string ClassOf(string category) => EvidenceCategoryClasses.ClassOf(mapping, category);

        foreach (var general in new[] { EvidenceCategories.GeneralEvidence, EvidenceCategories.Ammunition, EvidenceCategories.Clothing,
                     EvidenceCategories.Documents, EvidenceCategories.Electronics, EvidenceCategories.Jewelry, EvidenceCategories.Vehicle })
            Assert.Equal(EvidenceRetentionClasses.General, ClassOf(general));
        Assert.Equal(EvidenceRetentionClasses.Firearm, ClassOf(EvidenceCategories.Firearm));
        Assert.Equal(EvidenceRetentionClasses.Weapon, ClassOf(EvidenceCategories.KnifeOrOtherWeapon));
        Assert.Equal(EvidenceRetentionClasses.Contraband, ClassOf(EvidenceCategories.ProhibitedItem));
        Assert.Equal(EvidenceRetentionClasses.Drugs, ClassOf(EvidenceCategories.Drugs));
        Assert.Equal(EvidenceRetentionClasses.Drugs, ClassOf(EvidenceCategories.DrugParaphernalia));
        Assert.Equal(EvidenceRetentionClasses.Currency, ClassOf(EvidenceCategories.Currency));
        Assert.Equal(EvidenceRetentionClasses.Biological, ClassOf(EvidenceCategories.BiologicalSample));
        Assert.Equal(EvidenceRetentionClasses.Biological, ClassOf(EvidenceCategories.BloodOrUrineKit));
        Assert.Equal(EvidenceRetentionClasses.SexualAssaultKit, ClassOf(EvidenceCategories.SexualAssaultKit));
        Assert.Equal(EvidenceRetentionClasses.DigitalMedia, ClassOf(EvidenceCategories.DigitalMedia));

        Assert.Equal(9, PicklistDefaults.For(PicklistTypes.EvidencePackaging).Count);
        Assert.Equal(6, PicklistDefaults.For(PicklistTypes.EvidenceExternalParty).Count);
        Assert.Equal(5, PicklistDefaults.For(PicklistTypes.EvidenceCheckoutPurpose).Count);
        Assert.Equal(["Incineration", "Shredding", "Smelting", "ChemicalDestruction", "Other"],
            PicklistDefaults.For(PicklistTypes.EvidenceDestructionMethod).Select(m => m.Value));
        // The same in every state.
        Assert.Equal(categories, PicklistDefaults.For(PicklistTypes.EvidenceCategory, StateProfile.FromConfigValue("CO")));
    }
}
