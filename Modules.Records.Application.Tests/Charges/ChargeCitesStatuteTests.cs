using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Tests.Charges;

/// <summary>
/// Which catalog rows cite a statute (<see cref="ChargeDto.CitesStatute"/>): the charge pickers list the others last
/// and say "no statute" on them, and a citation gives no statute from them. The query's ordering and the citation's
/// statute apply the same rule in SQL (ChargeSearchOrderTests).
/// </summary>
public sealed class ChargeCitesStatuteTests
{
    [Theory]
    // A section is what cites: a code alone ("PC") names no section, so a citation could not print one either.
    [InlineData(null, null, null, false)]
    [InlineData("PC", "30.02(c)(2)", null, true)]
    [InlineData(null, "30.02", null, true)]
    [InlineData("PC", null, null, false)]
    [InlineData("PC", "  ", null, false)]
    // The DPS list's generic Class C codes have statute X, section CLASS C, with or without their DPS code.
    [InlineData("PC", "30.02(c)(2)", "22990003", true)]
    [InlineData("X", "CLASS C", "23999999", false)]
    [InlineData("X", "CLASS C", null, false)]
    [InlineData(null, null, "26050014", false)]
    public void CitesAStatute_WhenItHasASection_AndIsNotADpsGenericCode(string? code, string? citation, string? dps, bool cites)
    {
        Assert.Equal(cites, Dto(code, citation, dps).CitesStatute);
    }

    [Theory]
    [InlineData("X", "CLASS C", "no statute")]
    [InlineData("PC", "30.02(c)(2)", "PC 30.02(c)(2)")]
    [InlineData(null, null, null)]
    public void StatuteLabel_SaysNoStatute_ForAGenericCode_OnEveryRecordChargeShape(string? code, string? citation, string? label)
    {
        Assert.Equal(label, Dto(code, citation, null).StatuteLabel);
        var onRecord = RecordChargeDto.FromCharge(Dto(code, citation, null), DateTime.UtcNow);
        Assert.Equal(label, onRecord.StatuteLabel);
        Assert.Equal(code != "X" && !string.IsNullOrWhiteSpace(citation), onRecord.CitesStatute);
    }

    private static ChargeDto Dto(string? statuteCode, string? statuteCitation, string? dpsOffenseCode) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Charge", "", "", "", "", "Misdemeanor", "Class C", true, true,
            StatuteCode: statuteCode, StatuteCitation: statuteCitation, DpsOffenseCode: dpsOffenseCode);
}
