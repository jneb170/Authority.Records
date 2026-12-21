using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;

namespace Modules.Records.Application.Tests.Names;

/// <summary>Roadmap 1.14, D4, D5 and A8: how a name term is read, for the search box and the Names search and list.</summary>
public sealed class NameSearchTermTests
{
    // A fixed day, so a date's "not after today" and a year's "this year" never move under the test.
    private static readonly DateOnly Today = new(2026, 12, 15);

    private static NameSearchTerm Read(string term) => NameSearchTerm.Read(term, Today);

    [Theory]
    [InlineData("4583", 4583L)]
    [InlineData(" 1985 ", 1985L)] // a year alone is no name: digits alone are the record number
    [InlineData("123456789012345", 123456789012345L)]
    public void Digits_alone_are_the_record_number_and_nothing_else(string term, long number)
    {
        var read = Read(term);
        Assert.Equal(number, read.RecordNumber);
        Assert.Empty(read.Words);
        Assert.Null(read.BirthYear);
        Assert.Null(read.DateOfBirth);
    }

    [Fact]
    public void Sixteen_digits_are_no_record_number_and_the_term_is_empty() =>
        Assert.True(Read("1234567890123456").IsEmpty);

    [Fact]
    public void Words_before_a_comma_are_surname_words_and_a_later_comma_only_separates()
    {
        var read = Read("Garcia Lopez, Ana, Maria");
        Assert.Equal(["GARCIA", "LOPEZ", "ANA", "MARIA"], read.Words.Select(w => w.Key));
        Assert.Equal([true, true, false, false], read.Words.Select(w => w.SurnameOnly));
    }

    [Fact]
    public void A_word_is_held_as_the_keys_are_and_as_typed_lower_cased()
    {
        var word = Assert.Single(Read("O'Brién").Words);
        Assert.Equal(("OBRIEN", "o'brién"), (word.Key, word.Lower));
    }

    [Theory]
    [InlineData("Walgreen Co.", new[] { "WALGREEN" })]
    [InlineData("The Walgreens Company", new[] { "WALGREEN|WALGREENS" })]
    [InlineData("AT&T", new[] { "ATANDT|ATT" })]
    [InlineData("Ross Dress", new[] { "ROS|ROSS", "DRES|DRESS" })]
    [InlineData("Bus Depot", new[] { "BUS", "DEPOT" })] // BU would be the start of too much
    [InlineData("The Company", new[] { "THE", "COMPANY" })] // nothing else: kept
    [InlineData("3M Co", new[] { "M" })] // the word with a digit is text only, so the legal form goes
    [InlineData("The A", new[] { "THE", "A" })] // "A" alone is too short to search by (A5): kept as typed
    [InlineData("CO2 Supply", new[] { "CO", "SUPPLY" })] // a word with a digit is no legal-form word, whatever its letters
    public void An_organization_is_matched_by_its_words_organization_forms_without_its_legal_form_words(string term, string[] forms)
    {
        var read = Read(term).For(Domain.Common.NameTypes.Business);
        Assert.Equal(forms, read.Words.Select(w => string.Join("|", w.KeysFor(Domain.Common.NameTypes.Business))));
        // A person, or a search of every name, reads the term as typed.
        Assert.Equal(Read(term).Words.Select(w => w.Key), Read(term).For(null).Words.Select(w => string.Join("|", w.KeysFor(null))));
    }

    [Theory]
    [InlineData("Garza 1985", 1985)]
    [InlineData("1900 Garza", 1900)]
    [InlineData("Garza 2026", 2026)]
    public void A_year_from_1900_to_this_year_beside_a_name_word_is_a_year_of_birth(string term, int year)
    {
        var read = Read(term);
        Assert.Equal(year, read.BirthYear);
        Assert.Equal(["GARZA"], read.Words.Select(w => w.Key));
    }

    [Theory]
    [InlineData("Garza 1899")]
    [InlineData("Garza 2027")]
    [InlineData("Garza 123")]
    public void A_number_that_is_no_year_of_birth_is_no_name_word_either(string term)
    {
        var read = Read(term);
        Assert.Null(read.BirthYear);
        Assert.Equal(["GARZA"], read.Words.Select(w => w.Key));
    }

    [Theory]
    [InlineData("Garza 4/2/1980")]
    [InlineData("Garza 1980-04-02")]
    public void A_date_not_after_today_is_a_date_of_birth(string term)
    {
        var read = Read(term);
        Assert.Equal(new DateOnly(1980, 4, 2), read.DateOfBirth);
        Assert.Equal(["GARZA"], read.Words.Select(w => w.Key));
    }

    [Fact]
    public void A_date_alone_is_a_date_of_birth_with_no_name_word() =>
        Assert.Equal((new DateOnly(1980, 4, 2), 0), (Read("4/2/1980").DateOfBirth!.Value, Read("4/2/1980").Words.Count));

    [Fact]
    public void A_date_after_today_is_no_date_of_birth() => Assert.Null(Read("Garza 1/1/2027").DateOfBirth);

    [Fact]
    public void A_word_with_a_digit_keeps_its_text_and_has_no_soundex()
    {
        var word = Assert.Single(Read("3M").Words);
        Assert.True(word.TextOnly);
        Assert.Null(word.Soundex);
        Assert.Equal("3m", word.Lower);
    }

    [Theory]
    [InlineData("Lee", "L000")]
    [InlineData("Smyth", "S530")]
    [InlineData("Al", null)] // under three letters: only ever a start (A5)
    public void A_word_of_three_letters_or_more_has_a_soundex(string term, string? soundex) =>
        Assert.Equal(soundex, Assert.Single(Read(term).Words).Soundex);

    [Fact]
    public void Punctuation_alone_is_no_word() => Assert.True(Read("- , .").IsEmpty);

    [Fact]
    public void A_term_of_more_than_six_words_is_no_name_rather_than_its_first_six()
    {
        Assert.Equal(7, NameSearchTerm.WordCount("Ana, Maria de la Garza y Lopez"));
        Assert.True(Read("Ana, Maria de la Garza y Lopez").IsEmpty);
        // Six words between spaces for the box's validator, seven between its commas too.
        Assert.True(Read("de la Garza,Maria de los Angeles").IsEmpty);
        Assert.Equal(6, Read("Ana, Maria de la Garza Lopez").Words.Count);
    }

    [Theory]
    [InlineData("Garza\u00a0Ana")] // a pasted non-breaking space
    [InlineData("Garza\nAna")]
    [InlineData("Garza\tAna")]
    [InlineData("  Garza   Ana ")]
    public void Any_white_space_separates_words(string term) =>
        Assert.Equal(["GARZA", "ANA"], Read(term).Words.Select(w => w.Key));

    [Fact]
    public void A_word_in_a_script_the_keys_do_not_keep_is_matched_by_its_text_only()
    {
        var word = Assert.Single(Read("Иванов").Words);
        Assert.Equal(("", "иванов", true), (word.Key, word.Lower, word.TextOnly));
        Assert.Null(word.Soundex);
    }

    [Fact]
    public void A_date_typed_in_a_name_search_is_audited_as_a_date_of_birth_token_and_kept_out_of_an_export_description()
    {
        Assert.Equal(new DateTime(1980, 4, 2), new SearchNamesQuery(NameContains: "Garza 4/2/1980").NameContainsDateOfBirthToken);
        Assert.Null(new NameSearchCriteria(NameContains: "Garza Ana").NameContainsDateOfBirthToken);
        Assert.Contains("token-DateOfBirth", AuditCriteria.Serialize(
            new GetNamesPageQuery(new NameSearchCriteria(NameContains: "Garza 1980-04-02")), new KindTokenizer()));
        Assert.Contains("token-DateOfBirth", AuditCriteria.Serialize(
            new SearchNamesQuery(NameContains: "Garza 4/2/1980"), new KindTokenizer()));

        Assert.Equal("Garza, Ana [date of birth]", NameSearchTerm.WithoutDatesOfBirth("Garza, Ana 4/2/1980"));
        Assert.Equal("Garza 1980", NameSearchTerm.WithoutDatesOfBirth("Garza 1980"));
    }

    [Fact]
    public void An_organization_identifier_searched_is_audited_as_its_token_never_its_digits()
    {
        var page = AuditCriteria.Serialize(new GetNamesPageQuery(new NameSearchCriteria(IdentifierValue: "12-3456789")), new KindTokenizer());
        var search = AuditCriteria.Serialize(new SearchNamesQuery(IdentifierValue: "12-3456789"), new KindTokenizer());

        foreach (var criteria in new[] { page, search })
        {
            Assert.Contains("token-OrganizationIdentifier", criteria);
            Assert.DoesNotContain("3456789", criteria);
        }
    }

    [Theory]
    [InlineData("12-3456789", true)]
    [InlineData("123456789", true)]   // nine bare digits cannot be told from an employer number (A5)
    [InlineData("123-45-6789", false)] // written as a Social Security Number
    [InlineData("123 45 6789", false)]
    [InlineData(null, true)]
    [InlineData("A-1-2-3", true)]       // four letters or digits, matched whole
    [InlineData("1-2-3", false)]        // fewer: it would only load most of the jurisdiction's rows
    [InlineData("---", false)]
    public void The_Names_search_and_list_refuse_an_identifier_written_as_a_social_security_number_or_too_short(string? value, bool valid)
    {
        Assert.Equal(valid, new SearchNamesQueryValidator().Validate(new SearchNamesQuery(IdentifierValue: value)).IsValid);
        Assert.Equal(valid, new GetNamesPageQueryValidator().Validate(
            new GetNamesPageQuery(new NameSearchCriteria(IdentifierValue: value))).IsValid);
        Assert.False(new SearchNamesQueryValidator().Validate(new SearchNamesQuery(IdentifierValue: new string('1', 51))).IsValid);
    }

    private sealed class KindTokenizer : IAuditIdentifierTokenizer
    {
        public string? Tokenize(AuditIdentifier identifier, string value) => $"token-{identifier}";
    }

    [Theory]
    [InlineData("Ana Maria de la Garza Lopez", true)]
    [InlineData("Ana, Maria de la Garza y Lopez", false)]
    [InlineData(null, true)]
    public void The_Names_search_and_list_refuse_more_than_six_words(string? term, bool valid)
    {
        Assert.Equal(valid, new SearchNamesQueryValidator().Validate(new SearchNamesQuery(NameContains: term)).IsValid);
        Assert.Equal(valid, new GetNamesPageQueryValidator().Validate(
            new GetNamesPageQuery(new NameSearchCriteria(NameContains: term))).IsValid);
    }
}
