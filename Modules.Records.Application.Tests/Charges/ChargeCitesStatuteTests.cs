using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Tests.Charges;

/// <summary>
/// Which catalog rows cite a statute (<see cref="ChargeDto.CitesStatute"/>): the charge pickers list the others last
/// and say "no statute" on them. The query's ordering applies the same rule in SQL (ChargeSearchOrderTests).
/// </summary>
public sealed class ChargeCitesStatuteTests
{
    [Theory]
    // An agency-defined row: whatever statute the agency recorded, even only a code or only a section.
    [InlineData(null, null, null, false)]
    [InlineData("PC", "30.02(c)(2)", null, true)]
    [InlineData("PC", null, null, true)]
    [InlineData(null, "30.02", null, true)]
    [InlineData("X", "1.01", null, true)]
    // A row carrying a DPS code, a DPS list row or an agency-defined row copied from one (the rule reads the code, not
    // where the row came from): the list's generic Class C codes have statute X, citation CLASS C.
    [InlineData("PC", "30.02(c)(2)", "22990003", true)]
    [InlineData("X", "CLASS C", "23999999", false)]
    [InlineData(null, null, "26050014", false)]
    public void CitesAStatute_UnlessItHasNone_OrIsADpsGenericCode(string? code, string? citation, string? dps, bool cites)
    {
        Assert.Equal(cites, Dto(code, citation, dps).CitesStatute);
    }

    private static ChargeDto Dto(string? statuteCode, string? statuteCitation, string? dpsOffenseCode) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Charge", "", "", "", "", "Misdemeanor", "Class C", true, true,
            StatuteCode: statuteCode, StatuteCitation: statuteCitation, DpsOffenseCode: dpsOffenseCode);
}
