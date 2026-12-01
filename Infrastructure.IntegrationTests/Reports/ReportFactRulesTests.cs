using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>The rules a fact row's derived values follow: D8's most serious charge, D16's officer key, D6's area keys.</summary>
public sealed class ReportFactRulesTests
{
    private static readonly StateProfile Texas = StateProfile.FromConfigValue("TX");
    private static readonly StateProfile Ohio = StateProfile.FromConfigValue("OH");

    private static ReportFactBuilder.FactCharge Charge(string name, OffenseLevel? level, string? nibrs) =>
        new(Guid.NewGuid(), level?.ToDpsCode(), level is { } l ? (int)l : null, nibrs, "Person", null, name);

    [Fact]
    public void The_charge_mapped_to_the_nibrs_arrest_offense_comes_first_whatever_its_level()
    {
        var theft = Charge("THEFT", OffenseLevel.ClassBMisdemeanor, "23H");
        var robbery = Charge("ROBBERY", OffenseLevel.SecondDegreeFelony, "120");
        Assert.Same(theft, MostSerious.Of([robbery, theft], "23H", Texas));
    }

    [Fact]
    public void Among_the_charges_mapped_to_it_the_highest_level_wins_then_the_name()
    {
        var lower = Charge("ASSAULT", OffenseLevel.ClassAMisdemeanor, "13B");
        var higher = Charge("ASSAULT ON A PUBLIC SERVANT", OffenseLevel.ThirdDegreeFelony, "13B");
        var tieA = Charge("A ASSAULT", OffenseLevel.ThirdDegreeFelony, "13B");
        Assert.Same(higher, MostSerious.Of([lower, higher], "13B", Texas));
        Assert.Same(tieA, MostSerious.Of([lower, higher, tieA], "13B", Texas));
    }

    [Fact]
    public void Without_a_mapped_charge_texas_takes_the_highest_level_and_elsewhere_none_is_decided()
    {
        var felony = Charge("ROBBERY", OffenseLevel.SecondDegreeFelony, "120");
        var misdemeanor = Charge("THEFT", OffenseLevel.ClassBMisdemeanor, "23H");
        Assert.Same(felony, MostSerious.Of([misdemeanor, felony], null, Texas));
        Assert.Null(MostSerious.Of([misdemeanor, felony], null, Ohio));
        Assert.Null(MostSerious.Of([Charge("UNLEVELLED", null, "90Z"), Charge("ALSO", null, "90Z")], "90Z", Texas));
        var only = Charge("ONLY", null, "90Z");
        Assert.Same(only, MostSerious.Of([only], "90Z", Ohio));
    }

    [Fact]
    public void The_officer_key_is_the_name_record_else_the_badge_never_the_typed_name()
    {
        var nameId = Guid.NewGuid();
        Assert.Equal("name:" + nameId.ToString("D"), ReportFactBuilder.OfficerKey(nameId, "1234"));
        Assert.Equal(ReportFactBuilder.OfficerKey(null, " ab-1234 "), ReportFactBuilder.OfficerKey(null, "AB-1234"));
        Assert.Equal("badge:AB-1234", ReportFactBuilder.OfficerKey(null, "ab-1234"));
        Assert.Null(ReportFactBuilder.OfficerKey(null, "  "));
    }

    [Theory]
    [InlineData("78701", "78701")]
    [InlineData(" 78701 ", "78701")]
    [InlineData("78701-1234", "78701")]
    [InlineData("787011234", "78701")]
    [InlineData("7870112345", "7870112345")]
    [InlineData("k1a 0b1", "K1A 0B1")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void A_zip_code_is_keyed_by_its_five_digits(string? zip, string? key)
    {
        Assert.Equal(key, AreaKeys.Zip(zip));
    }

    [Theory]
    [InlineData("Austin", "AUSTIN")]
    [InlineData(" AUSTIN ", "AUSTIN")]
    [InlineData("San  Antonio", "SAN ANTONIO")]
    [InlineData("", null)]
    public void A_city_is_keyed_with_its_spaces_collapsed_and_upper_cased(string? city, string? key)
    {
        Assert.Equal(key, AreaKeys.City(city));
    }
}
