using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Charges;

/// <summary>Cells as they appear in the Texas UCR Offense Code Table (12.2025 sheet, updated 5/4/2026).</summary>
public sealed class DpsNibrsMappingTextTests
{
    [Theory]
    [InlineData("90Z", NibrsMappingKind.Reportable, "90Z")]
    [InlineData("220", NibrsMappingKind.Reportable, "220")]
    [InlineData("35A ", NibrsMappingKind.Reportable, "35A")]
    [InlineData("90z, 90F", NibrsMappingKind.Reportable, "90Z,90F")]
    [InlineData("13A, 13B", NibrsMappingKind.Reportable, "13A,13B")]
    [InlineData("64A,64B/40A,40B,40C", NibrsMappingKind.Reportable, "64A,64B,40A,40B,40C")]
    [InlineData("26A, 26C 90Z", NibrsMappingKind.Reportable, "26A,26C,90Z")]
    [InlineData("250,26A, 26C,", NibrsMappingKind.Reportable, "250,26A,26C")]
    [InlineData("270, 210, 220, 26A, 26B, 26D, 26E, 26F, 26G, 23D, 23F, 23H     ", NibrsMappingKind.Reportable, "270,210,220,26A,26B,26D,26E,26F,26G,23D,23F,23H")]
    [InlineData("90J, LOTR (see information tab)", NibrsMappingKind.Reportable, "90J")]
    [InlineData("999 - see information tab", NibrsMappingKind.NotReportable, "")]
    [InlineData("999", NibrsMappingKind.NotReportable, "")]
    [InlineData("LAD - see information tab", NibrsMappingKind.LocalAgencyDecision, "")]
    [InlineData("510, LAD- SEE INFORMATION TAB", NibrsMappingKind.Conditional, "510")]
    [InlineData("26A, 999", NibrsMappingKind.Conditional, "26A")]
    [InlineData("Victim Age > 17 = 999 /  Victim Age < 17  = 11A, 11B, 11C or 11D", NibrsMappingKind.Conditional, "11A,11B,11C,11D")]
    public void Parses_PublishedCells(string cell, NibrsMappingKind kind, string codes)
    {
        Assert.True(DpsNibrsMappingText.TryParse(cell, out var mapping, out var problem), problem);

        Assert.Equal(kind, mapping.Kind);
        Assert.Equal(codes, string.Join(',', mapping.Codes));
        Assert.Equal(cell.Trim(), mapping.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("90A")]          // retired 2021-01-01
    [InlineData("13X")]
    [InlineData("LOTR")]         // a marker, not a code
    [InlineData("999, LAD")]
    public void Rejects_CellsThatNameNoCurrentCode(string cell)
    {
        Assert.False(DpsNibrsMappingText.TryParse(cell, out _, out var problem));
        Assert.NotEmpty(problem);
    }

    [Theory]
    [InlineData("13B", null, null, "13B")]
    [InlineData("", null, null, null)]
    [InlineData("220", NibrsMappingKind.Reportable, "220", "220")]
    [InlineData("", NibrsMappingKind.Reportable, "13A,13B", "13A or 13B")]
    [InlineData("", NibrsMappingKind.Reportable, "23H,270,280", "23H, 270 or 280")]
    [InlineData("", NibrsMappingKind.NotReportable, null, "not reportable (999)")]
    [InlineData("", NibrsMappingKind.LocalAgencyDecision, null, "agency decision (LAD)")]
    [InlineData("", NibrsMappingKind.Conditional, "26A", "26A (conditional)")]
    public void Label_DescribesTheMapping(string ucrCode, NibrsMappingKind? kind, string? candidates, string? expected)
    {
        Assert.Equal(expected, ChargeLabels.Nibrs(ucrCode, kind, candidates));
    }
}
