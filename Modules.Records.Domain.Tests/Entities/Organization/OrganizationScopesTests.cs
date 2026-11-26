using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>Roadmap 1.3, decision D8: unit and division scope follow the structure only once an agency chooses "Units".</summary>
public sealed class OrganizationScopesTests
{
    [Theory]
    [InlineData(null, OrganizationScopes.AgencyWide, false)]
    [InlineData("", OrganizationScopes.AgencyWide, false)]
    [InlineData("Bogus", OrganizationScopes.AgencyWide, false)]
    [InlineData("units", OrganizationScopes.AgencyWide, false)]
    [InlineData("AgencyWide", OrganizationScopes.AgencyWide, false)]
    [InlineData(" Units ", OrganizationScopes.Units, true)]
    [InlineData("Units", OrganizationScopes.Units, true)]
    public void An_unset_or_unknown_value_is_agency_wide(string? stored, string expected, bool followsUnits)
    {
        Assert.Equal(expected, OrganizationScopes.FromConfigValue(stored));
        Assert.Equal(followsUnits, OrganizationScopes.FollowsUnits(stored));
    }
}
