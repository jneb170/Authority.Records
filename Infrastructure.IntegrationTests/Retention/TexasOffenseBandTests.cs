using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;
using Shared.Infrastructure.Charges;

namespace Infrastructure.IntegrationTests.Retention;

/// <summary>
/// The Texas band of each NIBRS code (roadmap 1.20R, PR 3) against the table it was taken from, DPS's own, read by the importer's reader: a
/// newer edition of the file in <c>Documents/dps</c> that puts a graver offense under a code fails here.
/// </summary>
public sealed class TexasOffenseBandTests
{
    /// <summary>The level and degree column of the table. Of a felony whose degree it leaves open, nothing is known but that.</summary>
    private static RetentionBand? BandOf(string levelDegree) => levelDegree switch
    {
        "FX" or "F1" => RetentionBand.A,
        "F2" => RetentionBand.B,
        "F3" or "FS" => RetentionBand.C,
        "MA" or "MB" or "M*" => RetentionBand.D,
        "MC" => RetentionBand.E,
        "F*" => null,
        _ => throw new ArgumentOutOfRangeException(nameof(levelDegree), levelDegree, null),
    };

    [Fact]
    public void Each_code_is_in_the_band_of_the_gravest_offense_DPS_puts_under_it()
    {
        var bands = new Dictionary<string, List<RetentionBand?>>(StringComparer.Ordinal);
        foreach (var row in Table().Rows)
        {
            Assert.True(DpsNibrsMappingText.TryParse(row.NibrsText, out var mapping, out var problem), problem);
            foreach (var code in mapping.Codes)
                (bands.TryGetValue(code, out var of) ? of : bands[code] = []).Add(BandOf(row.LevelDegree.Trim()));
        }
        Assert.True(bands.Count > 50, $"{bands.Count} codes read");

        // A code with a felony of no degree is settled only by one in the gravest band already.
        var expected = bands.Where(b => b.Value.Contains(RetentionBand.A) || !b.Value.Contains(null)).ToDictionary(b => b.Key, b => b.Value.Min()!.Value);
        Assert.Equal(RetentionOffenseBands.Write(expected), RetentionOffenseBands.Write(StateProfile.Texas.RecordsSchedule.OffenseBands));
        Assert.Equal(["720", "90G"], bands.Keys.Except(expected.Keys).Order(StringComparer.Ordinal));
        // What is left out still has offenses of a known degree, and an agency places the code no lower than the gravest of them. 36B has no row, as the
        // state reports 11A to 11D in its place.
        Assert.DoesNotContain("36B", bands.Keys);
        Assert.Equal(
            RetentionOffenseBands.Write(bands.Where(b => !expected.ContainsKey(b.Key)).ToDictionary(b => b.Key, b => b.Value.Min()!.Value)),
            RetentionOffenseBands.Write(StateProfile.Texas.RecordsSchedule.LeastPlacedBands.Where(b => b.Key != "36B").ToDictionary(b => b.Key, b => b.Value)));
    }

    /// <summary>The levels above are those the charges of an agency are banded by, so an offense and its charge never differ.</summary>
    [Fact]
    public void A_level_of_the_table_has_the_band_of_a_charge_of_that_level()
    {
        foreach (var level in new[] { "FX", "F1", "F2", "F3", "FS", "MA", "MB", "MC", "M*" })
        {
            Assert.True(OffenseLevels.TryFromDpsCode(level, out var of), level);
            Assert.Equal(StateProfile.Texas.RetentionBand(of), BandOf(level));
        }
    }

    private static DpsNibrsMappingFile Table()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "Documents", "dps", "txucroffensecodetable.xlsx");
            if (!File.Exists(file))
                continue;
            using var stream = File.OpenRead(file);
            return new DpsNibrsMappingWorkbookReader().Read(stream);
        }
        throw new FileNotFoundException("The DPS code table is not above the test output directory.");
    }
}
