using Modules.Records.Application.Import.Staging;
using Modules.Records.Domain.Entities.Import;

namespace Modules.Records.Application.Tests.Import;

/// <summary>
/// The column profile of a staged file (roadmap 3.2, "Profile"): counts for everyone preparing a conversion, and
/// values kept only for a column that looks like a code column, so a profile never becomes a list of people.
/// </summary>
public sealed class ColumnProfilerTests
{
    private static ImportColumnProfile Profile(IEnumerable<string> values)
    {
        var project = ImportProject.Create(Guid.NewGuid(), Guid.NewGuid(), "Conversion", "Sentinel RMS", null);
        var extract = ImportExtract.Create(project, "Rehearsal", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        var file = ImportSourceFile.Begin(extract, "Names", "names.csv", ',', "utf-8");
        var profiler = new ColumnProfiler(["Column"]);
        foreach (var value in values)
            profiler.Add([value]);
        return profiler.Build(file).Single();
    }

    [Fact]
    public void A_code_column_lists_its_values_most_frequent_first_without_case_or_padding()
    {
        var profile = Profile(["M", "F", " m ", "F", "f", "", "   ", "U"]);

        Assert.Equal(6, profile.NonBlankCount);
        Assert.Equal(3, profile.DistinctCount);
        Assert.False(profile.DistinctCountCapped);
        Assert.Equal((1, 1), (profile.MinLength, profile.MaxLength));
        Assert.Equal([new ImportValueCount("F", 3), new ImportValueCount("M", 2), new ImportValueCount("U", 1)], profile.ValueCounts);
    }

    [Fact]
    public void A_column_that_does_not_repeat_its_values_lists_none_however_small_the_table()
    {
        // Three surnames in three rows: few distinct values, but nothing repeats, so this is not a code column.
        var profile = Profile(["QUILLFEATHER", "OAKHOLLOW", "THISTLEWICK"]);

        Assert.Equal(3, profile.DistinctCount);
        Assert.Null(profile.ValueCountsJson);
        Assert.Empty(profile.ValueCounts);
    }

    [Fact]
    public void A_column_with_more_distinct_values_than_the_limit_lists_none_and_keeps_counting()
    {
        var values = Enumerable.Range(0, ImportColumnProfile.ListedValuesLimit + 5).SelectMany(i => new[] { $"C{i}", $"C{i}", $"C{i}" });

        var profile = Profile(values);

        Assert.Equal(ImportColumnProfile.ListedValuesLimit + 5, profile.DistinctCount);
        Assert.False(profile.DistinctCountCapped);
        Assert.Null(profile.ValueCountsJson);
    }

    [Fact]
    public void Distinct_values_are_counted_exactly_up_to_the_cap_and_then_only_said_to_exceed_it()
    {
        var profile = Profile(Enumerable.Range(0, ImportColumnProfile.DistinctCountLimit + 500).Select(i => $"V{i}"));

        Assert.Equal(ImportColumnProfile.DistinctCountLimit, profile.DistinctCount);
        Assert.True(profile.DistinctCountCapped);
        Assert.Equal(ImportColumnProfile.DistinctCountLimit + 500, profile.NonBlankCount);
    }

    [Theory]
    [InlineData("900-55-0101", 1)]
    [InlineData("900550101", 1)]
    [InlineData("Suspect gave SSN 900-55-0101 at booking.", 1)]
    [InlineData("512-555-0101", 0)]      // a phone number
    [InlineData("1900-55-01012", 0)]     // digits run on either side
    [InlineData("90055010", 0)]          // eight digits
    public void Flags_what_is_shaped_like_a_social_security_number_and_never_lists_such_a_column(string value, int expected)
    {
        var profile = Profile([value, value, value]);

        Assert.Equal(expected * 3, profile.SsnLikeCount);
        if (expected == 1)
            Assert.Null(profile.ValueCountsJson); // repeated or not, an SSN is never a listed value
    }

    [Theory]
    [InlineData("2009-04-12", true)]
    [InlineData("4/12/2009", true)]
    [InlineData("04/12/09", true)]
    [InlineData("20090412", true)]
    [InlineData("2009-04-12 13:05", true)]
    [InlineData("2009-04-12T13:05:00", true)]
    [InlineData("12345678", false)]
    [InlineData("A-2015-0101", false)]
    [InlineData("April 12", false)]
    public void Counts_values_shaped_like_a_date(string value, bool isDate)
        => Assert.Equal(isDate ? 1 : 0, Profile([value]).DateLikeCount);

    [Fact]
    public void An_empty_column_has_no_lengths_and_no_values()
    {
        var profile = Profile(["", " ", ""]);

        Assert.Equal(0, profile.NonBlankCount);
        Assert.Equal((0, 0, 0), (profile.MinLength, profile.MaxLength, profile.DistinctCount));
        Assert.Empty(profile.ValueCounts);
    }
}
