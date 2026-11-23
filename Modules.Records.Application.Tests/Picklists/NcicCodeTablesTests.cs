using System.Reflection;
using System.Text.RegularExpressions;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Picklists;

/// <summary>The embedded NCIC code tables load, and every code fits a picklist item.</summary>
public sealed partial class NcicCodeTablesTests
{
    public static TheoryData<string> Types()
    {
        var data = new TheoryData<string>();
        foreach (var table in NcicCodeTables.All)
            data.Add(table.PicklistType);
        return data;
    }

    [Fact]
    public void Every_table_is_a_known_picklist_type_and_has_an_embedded_file()
    {
        Assert.Equal(NcicCodeTables.All.Count, NcicCodeTables.All.Select(t => t.PicklistType).Distinct().Count());
        Assert.All(NcicCodeTables.All, t => Assert.Contains(t.PicklistType, PicklistTypes.All));

        var resources = typeof(NcicCodeTables).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Modules.Records.Application.NcicCodeTables.", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(NcicCodeTables.All.Count, resources.Count);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Codes_are_unique_upper_case_codes_with_labels_that_fit(string picklistType)
    {
        var codes = NcicCodeTables.For(picklistType)!.Codes;

        Assert.NotEmpty(codes);
        Assert.Equal(codes.Count, codes.Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(codes, c =>
        {
            Assert.Matches(CodePattern(), c.Value);
            Assert.False(string.IsNullOrWhiteSpace(c.Label));
            Assert.True(c.Label.Length <= 200, $"{c.Value} label is {c.Label.Length} characters; the picklist limit is 200.");
            Assert.DoesNotContain('%', c.Label);
        });
    }

    [Fact]
    public void Large_tables_are_complete_enough_to_use()
    {
        Assert.True(NcicCodeTables.For(PicklistTypes.VehicleMake)!.Codes.Count > 10_000);
        Assert.True(NcicCodeTables.For(PicklistTypes.GunMake)!.Codes.Count > 4_000);
        Assert.True(NcicCodeTables.For(PicklistTypes.ArticleType)!.Codes.Count > 800);
        Assert.Contains(NcicCodeTables.For(PicklistTypes.VehicleMake)!.Codes, c => c.Value == "FORD");
        Assert.Contains(NcicCodeTables.For(PicklistTypes.VehicleStyle)!.Codes, c => c.Value == "4D");
    }

    [Fact]
    public void Gun_type_has_the_automatic_pistol_NIEM_publishes_under_a_malformed_value()
    {
        var codes = NcicCodeTables.For(PicklistTypes.GunType)!.Codes;
        Assert.Contains(("PA", "PISTOL, AUTOMATIC"), codes);
        Assert.Contains(codes, c => c.Value == "PI"); // semiautomatic pistol
    }

    [Fact]
    public void Tables_with_system_defaults_are_already_covered_by_them()
    {
        // Loading a table should not put BROWN beside Brown: where the system has its own
        // wording for a list, every NCIC code in the table is already a default.
        foreach (var table in NcicCodeTables.All)
        {
            var defaults = PicklistDefaults.For(table.PicklistType);
            if (defaults.Count == 0)
                continue;

            var values = defaults.Select(d => d.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.All(table.Codes, c => Assert.True(values.Contains(c.Value),
                $"{table.PicklistType} has no default for NCIC code {c.Value} ({c.Label})."));
        }
    }

    [Fact]
    public void State_country_and_scar_mark_tattoo_lists_are_not_loaded()
    {
        Assert.Null(NcicCodeTables.For(PicklistTypes.State));
        Assert.Null(NcicCodeTables.For(PicklistTypes.Country));
        Assert.Null(NcicCodeTables.For(PicklistTypes.ScarMarkTattooType));
        Assert.Null(NcicCodeTables.For(PicklistTypes.ScarMarkTattooLocation));
    }

    [GeneratedRegex("^[A-Z0-9]{1,7}$")]
    private static partial Regex CodePattern();
}
