using Modules.Records.Application.Names.Organizations;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Names.Organizations;

/// <summary>
/// The type an organization's name suggests (roadmap 1.13, D20, A9): whole words of a short table, the more specific type
/// first, and nothing for a word that only begins like one in the table.
/// </summary>
public sealed class OrganizationTypeSuggesterTests
{
    [Theory]
    [InlineData("Plano Police Department", OrganizationTypes.LawEnforcementAgency)]
    [InlineData("Collin County Sheriff's Office", OrganizationTypes.LawEnforcementAgency)]
    [InlineData("COLLIN COUNTY SHERIFFS OFFICE", OrganizationTypes.LawEnforcementAgency)]
    [InlineData("Precinct 3 Constable", OrganizationTypes.LawEnforcementAgency)]
    [InlineData("Plano ISD", OrganizationTypes.School)]
    [InlineData("Plano Senior High School", OrganizationTypes.School)]
    [InlineData("Collin College", OrganizationTypes.School)]
    [InlineData("University of North Texas", OrganizationTypes.School)]
    [InlineData("Medical City Plano Hospital", OrganizationTypes.HealthCare)]
    [InlineData("Legacy Pet Clinic", OrganizationTypes.HealthCare)]
    [InlineData("Prairie Creek Community Bank", OrganizationTypes.FinancialInstitution)]
    [InlineData("Lone Star Credit Union", OrganizationTypes.FinancialInstitution)]
    [InlineData("Grace Fellowship Church", OrganizationTypes.Religious)]
    [InlineData("Islamic Center Mosque", OrganizationTypes.Religious)]
    [InlineData("Congregation Beth Synagogue", OrganizationTypes.Religious)]
    [InlineData("City of Plano Library Services", OrganizationTypes.Government)]
    [InlineData("COUNTY OF COLLIN", OrganizationTypes.Government)]
    [InlineData("State of Texas", OrganizationTypes.Government)]
    [InlineData("Town of Fairview", OrganizationTypes.Government)]
    [InlineData("Village of Oak Park", OrganizationTypes.Government)]
    [InlineData("Township of Lower Merion", OrganizationTypes.Government)]
    [InlineData("Borough of Princeton", OrganizationTypes.Government)]
    // Ignoring case and punctuation.
    [InlineData("first-national bank, n.a.", OrganizationTypes.FinancialInstitution)]
    [InlineData("  plano  police  ", OrganizationTypes.LawEnforcementAgency)]
    public void A_name_with_a_word_in_the_table_suggests_its_type(string name, string expected)
        => Assert.Equal(expected, OrganizationTypeSuggester.Suggest(name));

    [Theory]
    // The more specific type wins where words of two types appear.
    [InlineData("City of Plano Police", OrganizationTypes.LawEnforcementAgency)]
    [InlineData("City of Dallas School District", OrganizationTypes.School)]
    [InlineData("University Hospital", OrganizationTypes.School)]
    [InlineData("Church Street Bank", OrganizationTypes.FinancialInstitution)]
    [InlineData("County of Collin Clinic", OrganizationTypes.HealthCare)]
    public void The_more_specific_type_wins(string name, string expected)
        => Assert.Equal(expected, OrganizationTypeSuggester.Suggest(name));

    [Theory]
    // A word that only begins like one in the table.
    [InlineData("CHURCHILL MOTORS")]
    [InlineData("Banks Auto Body")]
    [InlineData("Policeman's Ball Supply")]
    // Words that name a place or a shop as often as an institution are not in the table.
    [InlineData("ACADEMY SPORTS")]
    [InlineData("TEMPLE PLUMBING")]
    [InlineData("MACY'S DEPARTMENT STORE")]
    // A phrase must be whole and in order.
    [InlineData("Credit Repair Union Street")]
    [InlineData("Of City Liquor")]
    [InlineData("Plano City Liquor")]
    [InlineData("Walgreens")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Nothing_is_suggested_without_a_whole_word_or_phrase(string? name)
        => Assert.Null(OrganizationTypeSuggester.Suggest(name));

    [Fact]
    public void Every_suggestion_is_a_known_type()
    {
        foreach (var name in new[] { "Police", "School", "Clinic", "Bank", "Church", "City of X" })
            Assert.Contains(OrganizationTypeSuggester.Suggest(name)!, OrganizationTypes.All);
    }
}
