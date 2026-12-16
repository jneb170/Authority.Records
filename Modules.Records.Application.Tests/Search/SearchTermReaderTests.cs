using Modules.Records.Application.Search;

namespace Modules.Records.Application.Tests.Search;

/// <summary>Roadmap 1.14, D3 and A5: each reading of a term, and the terms the validator refuses.</summary>
public sealed class SearchTermReaderTests
{
    // A fixed day, so a date's "in the past" and a model year's "next year" never move under the test.
    private static readonly DateOnly Today = new(2026, 12, 15);

    private static SearchTerm Read(string term) => SearchTermReader.Read(term, Today);

    [Theory]
    [InlineData("7", 7L)]
    [InlineData("42", 42L)]
    [InlineData("4583", 4583L)]
    [InlineData("123456789012345", 123456789012345L)]
    [InlineData(" 4583 ", 4583L)]
    public void Digits_alone_up_to_fifteen_are_a_record_number(string term, long number) =>
        Assert.Equal(number, Read(term).RecordNumber);

    [Theory]
    [InlineData("1234567890123456")] // sixteen digits
    [InlineData("26-004583")]
    [InlineData("4583 Elm")]
    [InlineData("Smith")]
    public void Anything_else_is_not_a_record_number(string term) => Assert.Null(Read(term).RecordNumber);

    [Theory]
    [InlineData("7")]
    [InlineData("42")]
    public void One_or_two_digits_are_a_record_number_and_nothing_else(string term)
    {
        var read = Read(term);
        Assert.True(read.IsRecordNumberOnly);
        Assert.Null(read.PlatePattern);
        Assert.Null(read.Vin);
        Assert.Null(read.SerialFragment);
        Assert.Null(read.ModelYear);
    }

    [Fact]
    public void Three_digits_or_more_are_not_a_record_number_only() => Assert.False(Read("458").IsRecordNumberOnly);

    [Theory]
    [InlineData("ABC1234", "ABC1234")]
    [InlineData("abc 1234", "ABC1234")]
    [InlineData("ABC-1234", "ABC1234")]
    [InlineData("AB?1234", "AB_1234")]
    [InlineData("ABC1*", "ABC1%")]
    public void A_term_of_one_or_two_words_is_a_plate_pattern(string term, string pattern) =>
        Assert.Equal(pattern, Read(term).PlatePattern);

    [Theory]
    [InlineData("AB1")]               // three letters and digits: too few
    [InlineData("ABCDEFGH12345")]     // more than a plate holds
    [InlineData("909 E 14th St")]     // more than two words
    public void Too_few_or_too_many_characters_or_words_are_no_plate(string term) => Assert.Null(Read(term).PlatePattern);

    [Fact]
    public void A_whole_vin_is_read_and_not_as_a_suffix()
    {
        var read = Read("1HGCM82633A004352");
        Assert.Equal("1HGCM82633A004352", read.Vin);
        Assert.False(read.VinIsSuffix);
    }

    [Theory]
    [InlineData("A04352", "A04352")]     // six characters
    [InlineData("3A004352", "3A004352")] // eight characters
    public void Six_to_eight_characters_are_also_a_vin_suffix(string term, string vin)
    {
        var read = Read(term);
        Assert.Equal(vin, read.Vin);
        Assert.True(read.VinIsSuffix);
    }

    [Theory]
    [InlineData("Garcia")]   // no digit
    [InlineData("AB1*")]     // a wildcard
    public void A_vin_or_serial_holds_a_digit_and_no_wildcard(string term)
    {
        Assert.Null(Read(term).Vin);
        Assert.Null(Read(term).SerialFragment);
    }

    [Theory]
    [InlineData("SN-4471", "SN4471")]
    [InlineData("a12b", "A12B")]
    public void A_serial_fragment_is_the_normal_form_of_four_or_more(string term, string fragment) =>
        Assert.Equal(fragment, Read(term).SerialFragment);

    [Fact]
    public void Three_letters_and_digits_are_no_serial() => Assert.Null(Read("A12").SerialFragment);

    [Theory]
    [InlineData("Garcia 3/14/1988", 1988, 3, 14)]
    [InlineData("1988-03-14", 1988, 3, 14)]
    [InlineData("12/15/2026", 2026, 12, 15)] // today
    public void A_whole_date_on_or_before_today_is_a_date_of_birth(string term, int year, int month, int day) =>
        Assert.Equal(new DateOnly(year, month, day), Read(term).DateOfBirth);

    [Theory]
    [InlineData("12/16/2026")] // tomorrow
    [InlineData("3/14/88")]    // a two-digit year
    [InlineData("1988-3-14")]
    [InlineData("13/14/1988")]
    public void A_future_or_partial_date_is_no_date_of_birth(string term) => Assert.Null(Read(term).DateOfBirth);

    [Theory]
    [InlineData("2015 Ford F150", 2015)]
    [InlineData("Ford 1900", 1900)]
    [InlineData("2027 Camry", 2027)] // next year's models are sold this year
    public void Four_digits_from_1900_to_next_year_are_a_model_year(string term, int year) =>
        Assert.Equal(year, Read(term).ModelYear);

    [Theory]
    [InlineData("1899 Ford")]
    [InlineData("2028 Camry")]
    [InlineData("F150")]
    public void Other_numbers_are_no_model_year(string term) => Assert.Null(Read(term).ModelYear);

    [Theory]
    [InlineData("26-004583", true)]
    [InlineData("4583", true)]
    [InlineData("CFS 4583", false)]
    [InlineData("Smith", false)]
    public void A_term_looks_like_a_number_when_every_word_holds_a_digit(string term, bool looks) =>
        Assert.Equal(looks, Read(term).LooksLikeNumber);

    [Fact]
    public void The_token_is_the_term_trimmed_with_one_space_between_words()
    {
        var read = Read("  909   E 14th\tSt ");
        Assert.Equal("909 E 14th St", read.Token);
        Assert.Equal(["909", "E", "14th", "St"], read.Words);
    }

    [Fact]
    public void A_word_without_a_letter_or_digit_is_not_a_word() =>
        Assert.Equal(["Smith", "J"], Read("Smith - J").Words);

    [Theory]
    [InlineData("7")]
    [InlineData("42")]
    [InlineData("123456789012345")]
    [InlineData("1234567890123456")]
    [InlineData("Smith")]
    [InlineData("Vu T")]          // a two-letter surname and an initial (A5)
    [InlineData("26-004583")]
    [InlineData("909 E 14th St")]
    [InlineData("a b cd")]
    public void These_terms_may_be_searched(string term) => Assert.Null(SearchTermReader.Refusal(term));

    [Theory]
    [InlineData("", "Enter something")]
    [InlineData("   ", "Enter something")]
    [InlineData("Le", "at least 3 letters or digits")]  // D3
    [InlineData("A-1", "at least 3 letters or digits")]
    [InlineData("a b c", "a word of at least two")]     // A5
    [InlineData("one two three four five six seven", "at most 6 words")]
    public void These_terms_are_refused_with_a_reason(string term, string reason) =>
        Assert.Contains(reason, SearchTermReader.Refusal(term));

    [Fact]
    public void A_short_term_is_told_how_to_find_a_two_letter_surname() =>
        Assert.Contains("add a first name or initial, or a date of birth", SearchTermReader.Refusal("Le"));

    [Fact]
    public void A_term_over_a_hundred_characters_is_refused() =>
        Assert.Contains("at most 100 characters", SearchTermReader.Refusal(new string('a', 101)));
}
