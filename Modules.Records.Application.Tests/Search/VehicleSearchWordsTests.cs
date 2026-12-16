using Modules.Records.Application.Search.Sources;

namespace Modules.Records.Application.Tests.Search;

/// <summary>
/// Roadmap 1.14, D6: a word resolved to make codes before the query (the agency's picklist, then the NCIC table), and a
/// plate pattern tested against a row's plate as the database's LIKE tests it.
/// </summary>
public sealed class VehicleSearchWordsTests
{
    [Theory]
    [InlineData("FORD")]
    [InlineData("ford")]
    [InlineData("Chev")]
    [InlineData("chevrolet")]
    public void A_code_or_the_start_of_a_makes_name_in_the_NCIC_table_resolves_to_its_code(string word)
    {
        var expected = word.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? "FORD" : "CHEV";
        Assert.Contains(expected, VehicleMakeWords.Resolve(word, []));
    }

    [Fact]
    public void A_word_inside_a_makes_name_or_a_model_resolves_to_no_make()
    {
        // "Ford" begins FORD's name, not "ENGLISH FORD"'s: every make it names has a name that begins FORD.
        var ford = VehicleMakeWords.Resolve("Ford", []);
        Assert.Contains("FORD", ford);
        Assert.All(ford, code => Assert.StartsWith("FORD", VehicleMakeWords.NcicLabel(code), StringComparison.Ordinal));
        // F150 is a model, the name of no make; ROVER is inside LAND ROVER's name.
        Assert.Empty(VehicleMakeWords.Resolve("F150", []));
        Assert.DoesNotContain("LNDR", VehicleMakeWords.Resolve("Rover", []));
    }

    [Theory]
    [InlineData("Land Rover", "LNDR")]
    [InlineData("Land-Rover", "LNDR")]
    [InlineData("Mercedes-Benz", "MERZ")]
    [InlineData("mercedes  benz", "MERZ")]
    [InlineData("Rolls Royce", "ROL")]
    [InlineData("Rolls-Royce", "ROL")]
    public void A_makes_name_of_more_than_one_word_resolves_typed_with_a_space_or_a_hyphen(string text, string expected) =>
        Assert.Contains(expected, VehicleMakeWords.Resolve(text, []));

    [Fact]
    public void A_run_is_one_word_or_more_beside_each_other_and_a_model_year_ends_it()
    {
        Assert.Equal(
            [(0, 0, "Land"), (0, 1, "Land Rover"), (1, 1, "Rover"), (3, 3, "Defender")],
            VehicleMakeWords.Runs(["Land", "Rover", null, "Defender"]).ToList());
    }

    [Fact]
    public void The_agencys_own_make_resolves_by_its_code_or_the_start_of_its_label_in_capitals()
    {
        (string, string)[] agency = [("qfmw", "Quillfeather Motor Works")];

        Assert.Equal(["QFMW"], VehicleMakeWords.Resolve("quillfeather", agency));
        Assert.Equal(["QFMW"], VehicleMakeWords.Resolve("QFMW", agency));
        // A word inside its label begins no make's name.
        Assert.Empty(VehicleMakeWords.Resolve("Works", agency));
    }

    [Theory]
    [InlineData("ABC1234", "ABC1234", true)]
    [InlineData("ABC1234", "ABC_234", true)]
    [InlineData("ABC1234", "AB%", true)]
    [InlineData("ABC1234", "%1234", true)]
    [InlineData("ABC1234", "A%C%4", true)]
    [InlineData("ABC1234", "ABC123", false)]
    [InlineData("ABC1234", "ABC12345", false)]
    [InlineData("ABC1234", "X%", false)]
    [InlineData("ABC1234", "A%Z%", false)]
    [InlineData(null, "%", false)]
    public void A_plate_pattern_fits_a_plate_as_LIKE_decides(string? plate, string pattern, bool fits) =>
        Assert.Equal(fits, SearchPredicates.FitsLike(plate, pattern));
}
