using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>Free text on an internal print with a pseudonym victim (roadmap 1.19 PR 6, D26).</summary>
public sealed class PseudonymTextTests
{
    private static ProtectedTerm Name(string text, string pseudonym = "A.B.") => new(text, IsPhone: false, pseudonym);

    [Fact]
    public void Each_name_becomes_the_pseudonym_in_brackets_whatever_its_case_and_apostrophes()
    {
        var terms = new[] { Name("Alma"), Name("O'Brien"), Name("Alma O'Brien") };

        var text = PseudonymText.Substitute("ALMA O’BRIEN called. O’brien said Almanac Street. alma left.", terms);

        Assert.Equal("[A.B.] called. [A.B.] said Almanac Street. [A.B.] left.", text);
    }

    [Fact]
    public void A_phone_and_a_street_line_are_withheld_and_nothing_else_is_touched()
    {
        var terms = new ProtectedTerm[]
        {
            new("512-555-0147", IsPhone: true, null),
            new("4418 Larkspur Ln", IsPhone: false, null),
        };

        var text = PseudonymText.Substitute("Lives at 4418 Larkspur Ln., phone 512.555.0147, SSN 123-45-6789.", terms);

        // A closing full stop stays in the text.
        Assert.Equal($"Lives at {PseudonymText.Withheld}., phone {PseudonymText.Withheld}, SSN 123-45-6789.", text);
    }

    [Fact]
    public void Where_two_victims_names_overlap_neither_pseudonym_is_guessed()
    {
        var terms = new[] { Name("Smith", "J.S."), Name("Jane", "J.S."), Name("Smith", "K.S."), Name("Kate", "K.S.") };

        var text = PseudonymText.Substitute("Jane and Kate Smith", terms);

        Assert.Equal($"[J.S.] and [K.S.] {PseudonymText.Withheld}", text);
    }

    [Fact]
    public void An_exact_term_is_never_split_so_a_date_or_a_hyphenated_name_touches_nothing_else()
    {
        var terms = new ProtectedTerm[]
        {
            new("1980-06-01", IsPhone: false, null, IsExact: true),
            new("Smithson-Jones", IsPhone: false, "M.S.", IsExact: true),
            new("Garcia, Maria", IsPhone: false, "M.G.", IsExact: true),
        };

        var text = PseudonymText.Substitute(
            "At 06:30 on 12/01/2026, built 1980, DOB 1980-06-01. Smithson struck Smithson-Jones. GARCIA,MARIA and Garcia. Maria.", terms);

        Assert.Equal($"At 06:30 on 12/01/2026, built 1980, DOB {PseudonymText.Withheld}. Smithson struck [M.S.]. [M.G.] and Garcia. Maria.", text);
    }

    [Fact]
    public void A_lone_initial_is_never_an_exact_term()
    {
        var text = PseudonymText.Substitute("Officer J. Doe took it.", [new ProtectedTerm("J.", IsPhone: false, "A.B.", IsExact: true)]);

        Assert.Equal("Officer J. Doe took it.", text);
    }

    [Fact]
    public void A_shared_surname_is_withheld_alone_and_kept_inside_the_other_persons_full_name()
    {
        // Roadmap 1.27, the owner's ruling on #508: the suspect John Smith shares the victim's surname.
        var terms = new ProtectedTerm[]
        {
            new("Mary Smith", IsPhone: false, "A.B.", IsExact: true),
            new("Smith, Mary", IsPhone: false, "A.B.", IsExact: true),
            new("Mary", IsPhone: false, "A.B.", IsExact: true),
            new("Smith", IsPhone: false, null, IsExact: true, IsShared: true),
        };
        string[] kept = ["John Smith", "John Q Smith", "Smith, John"];

        var text = PseudonymText.Substitute(
            "John Q Smith struck Mary Smith. Ms. Smith called 911; SMITH, JOHN fled. Smith, Mary was treated. Mary left.", terms, kept);

        Assert.Equal(
            $"John Q Smith struck [A.B.]. Ms. {PseudonymText.Withheld} called 911; SMITH, JOHN fled. [A.B.] was treated. [A.B.] left.", text);
    }

    /// <summary>A figure typed onto a name hides neither the victim's nor the other person's.</summary>
    [Theory]
    [InlineData("Mary2 ran.", "[A.B.]2 ran.")]
    [InlineData("12/01/26Mary Smith2 ran.", "12/01/26[A.B.]2 ran.")]
    [InlineData("Mary2 Smith ran; Smith2, 2Mary fell.", "[A.B.] ran; [Withheld]2, 2[A.B.] fell.")]
    [InlineData("John Smith2 struck Smith2.", "John Smith2 struck [Withheld]2.")]
    [InlineData("12/01/26John Smith ran.", "12/01/26John [Withheld] ran.")]
    [InlineData("Marys2 ran.", "Marys2 ran.")]
    // Inside his name it can part two people's, or be a date's.
    [InlineData("I spoke to John1 Smith then fell.", "I spoke to John1 [Withheld] then fell.")]
    [InlineData("Ms. Smith, 2John ran.", "Ms. [Withheld], 2John ran.")]
    [InlineData("Ms. Smith, John2 ran.", "Ms. [Withheld], John2 ran.")]
    [InlineData("I met John Smith2, Mary called.", "I met John Smith2, [A.B.] called.")]
    [InlineData("I told Unit 4John Smith fell.", "I told Unit 4John [Withheld] fell.")]
    [InlineData("I met Smith, May2026.", "I met [Withheld], May2026.")]
    [InlineData("I met Smith, May2.", "I met [Withheld], May2.")]
    [InlineData("On 12May Smith ran.", "On 12May [Withheld] ran.")]
    [InlineData("On 10-12May Smith ran.", "On 10-12May [Withheld] ran.")]
    [InlineData("May Smith2 ran.", "May Smith2 ran.")]
    public void A_figure_typed_onto_a_name_is_no_part_of_it(string text, string printed)
    {
        var terms = new ProtectedTerm[]
        {
            new("Mary Smith", IsPhone: false, "A.B.", IsExact: true),
            new("Smith, Mary", IsPhone: false, "A.B.", IsExact: true),
            new("Mary", IsPhone: false, "A.B.", IsExact: true),
            new("Smith", IsPhone: false, null, IsExact: true, IsShared: true),
        };

        Assert.Equal(printed, PseudonymText.Substitute(text, terms, ["John Smith", "Smith, John", "May Smith", "Smith, May"]));
    }

    [Fact]
    public void A_kept_name_that_ends_in_a_month_has_no_figure_typed_onto_it() =>
        Assert.Equal("Ann [Withheld]2 left, then Ann June.",
            PseudonymText.Substitute("Ann June2 left, then Ann June.", [new("June", IsPhone: false, null, IsExact: true, IsShared: true)], ["Ann June"]));

    [Fact]
    public void A_shared_word_with_no_kept_names_is_withheld_everywhere_and_never_given_the_pseudonym()
    {
        var terms = new ProtectedTerm[]
        {
            new("Smith", IsPhone: false, null, IsExact: true, IsShared: true),
            new("Smith", IsPhone: false, "K.S.", IsExact: true),
        };

        Assert.Equal($"Mr. {PseudonymText.Withheld} left.", PseudonymText.Substitute("Mr. Smith left.", terms));
    }

    [Theory]
    [InlineData("born June 1, 1980.")]
    [InlineData("born june 1 1980.")]
    [InlineData("born Jun. 1st, 1980.")]
    [InlineData("born JUN 01 1980.")]
    [InlineData("born 1 June 1980.")]
    [InlineData("born 1st of June, 1980.")]
    [InlineData("born 06/01/1980.")]
    [InlineData("born 6-1-80.")]
    [InlineData("born 06.01.1980.")]
    [InlineData("born 1980-06-01.")]
    [InlineData("born 1980/6/1.")]
    [InlineData("born June 1st of 1980.")]
    [InlineData("born 1-Jun-1980.")]
    [InlineData("born 01JUN1980.")]
    public void A_date_of_birth_is_withheld_in_figures_and_in_words(string written)
    {
        var text = PseudonymText.Substitute(written, [new ProtectedTerm("1980-06-01", IsPhone: false, null, IsDate: true)]);

        Assert.Equal($"born {PseudonymText.Withheld}.", text);
    }

    [Fact]
    public void A_date_of_birth_in_a_range_or_with_a_time_is_withheld()
    {
        var terms = new[] { new ProtectedTerm("1980-06-01", IsPhone: false, null, IsDate: true) };

        Assert.Equal($"Between {PseudonymText.Withheld}-6/2/1980.", PseudonymText.Substitute("Between 6/1/1980-6/2/1980.", terms));
        Assert.Equal($"DOB {PseudonymText.Withheld}T00:00:00.", PseudonymText.Substitute("DOB 1980-06-01T00:00:00.", terms));
    }

    /// <summary>With a name or a label typed onto it.</summary>
    [Theory]
    [InlineData("06/01/1980Mary", "[Withheld]Mary")]
    [InlineData("6-1-80Mary", "[Withheld]Mary")]
    [InlineData("1980-06-01Mary", "[Withheld]Mary")]
    [InlineData("June 1, 1980Mary", "[Withheld]Mary")]
    [InlineData("01JUN1980Mary", "[Withheld]Mary")]
    [InlineData("DOB06/01/1980", "DOB[Withheld]")]
    [InlineData("DOBJune 1, 1980", "DOB[Withheld]")]
    [InlineData("DOB1June1980", "DOB[Withheld]")]
    [InlineData("DOB106/01/1980", "DOB106/01/1980")]
    public void A_date_of_birth_with_letters_typed_onto_it_is_withheld(string text, string printed)
    {
        var terms = new[] { new ProtectedTerm("1980-06-01", IsPhone: false, null, IsDate: true) };

        Assert.Equal(printed, PseudonymText.Substitute(text, terms));
    }

    [Theory]
    [InlineData("June 1, 1981")]
    [InlineData("June 11, 1980")]
    [InlineData("July 1, 1980")]
    [InlineData("06/01/1981")]
    [InlineData("06/01/80/2")]
    [InlineData("16/01/1980")]
    [InlineData("06/01-1980")]
    [InlineData("in 1980, on June 1")]
    public void Another_date_or_a_part_of_the_date_of_birth_is_not_touched(string written)
    {
        var terms = new[] { new ProtectedTerm("1980-06-01", IsPhone: false, null, IsDate: true) };

        Assert.Equal(written, PseudonymText.Substitute(written, terms));
    }

    [Theory]
    [InlineData("4418 Larkspur Lane")]
    [InlineData("4418 larkspur ln.")]
    [InlineData("4418 North Larkspur Ln")]
    [InlineData("4418 Larkspur")]
    [InlineData("4418 Larkspur Ln, Apartment 2")]
    [InlineData("4418 N. Larkspur Lane West")]
    public void A_street_line_is_withheld_in_its_other_written_forms(string written)
    {
        var terms = new[] { new ProtectedTerm("4418 N Larkspur Ln Apt 2", IsPhone: false, null) };

        Assert.DoesNotContain("Larkspur", PseudonymText.Substitute($"Went to {written} at noon.", terms), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_direction_the_stored_street_line_lacks_is_found_too()
    {
        var terms = new[] { new ProtectedTerm("4418 Larkspur Ln", IsPhone: false, null) };

        Assert.Equal($"Went to {PseudonymText.Withheld}.", PseudonymText.Substitute("Went to 4418 W Larkspur Ln.", terms));
    }

    [Theory]
    [InlineData("lived at 4418 Larkspur Ln. S. Smith arrived", "lived at [Withheld]. S. Smith arrived")]
    [InlineData("Call 4418 Larkspur Ln, W. Brown", "Call [Withheld], W. Brown")]
    [InlineData("4418 Larkspur Ln, E 5th St", "[Withheld], E 5th St")]
    public void A_direction_is_taken_with_a_street_only_after_a_space(string written, string expected)
    {
        var terms = new[] { new ProtectedTerm("4418 Larkspur Ln", IsPhone: false, null) };

        Assert.Equal(expected, PseudonymText.Substitute(written, terms));
    }

    [Fact]
    public void A_street_line_needs_its_house_number_and_its_street_name()
    {
        var terms = new[] { new ProtectedTerm("12 1st St", IsPhone: false, null) };

        Assert.Equal($"At {PseudonymText.Withheld} and 12 Elm St; 12 St; First Street.",
            PseudonymText.Substitute("At 12 First Street and 12 Elm St; 12 St; First Street.", terms));
    }

    [Fact]
    public void A_phone_with_its_area_code_in_brackets_leaves_no_bracket_behind()
    {
        var text = PseudonymText.Substitute("Call (512) 555-0147 now.", [new ProtectedTerm("512-555-0147", IsPhone: true, null)]);

        Assert.Equal($"Call {PseudonymText.Withheld} now.", text);
    }

    /// <summary>A filing packet gives no pseudonym, so the two are told apart by nothing but that one is a name of before; the one of now never stays (roadmap 1.29, D17).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_victims_former_name_does_not_keep_the_same_name_that_another_victim_has_now(bool isFormerFirst)
    {
        var former = new ProtectedTerm("Kim Tran", IsPhone: false, Replacement: null, IsExact: true, IsFormer: true);
        var ofNow = new ProtectedTerm("Kim Tran", IsPhone: false, Replacement: null, IsExact: true);

        Assert.Equal($"{PseudonymText.Withheld} ran.", PseudonymText.Substitute("Kim Tran ran.", isFormerFirst ? [former, ofNow] : [ofNow, former], ["Kim Tran"]));
    }

    [Fact]
    public void Text_with_no_term_comes_back_unchanged()
    {
        Assert.Equal("Nothing here.", PseudonymText.Substitute("Nothing here.", [Name("Alma")]));
        Assert.Equal("", PseudonymText.Substitute("", [Name("Alma")]));
        Assert.Equal("Alma", PseudonymText.Substitute("Alma", []));
    }

    [Fact]
    public void Mask_hides_what_Substitute_replaces_character_for_character_and_keeps_every_offset()
    {
        var terms = new ProtectedTerm[] { Name("Alma"), Name("Alma Pseudovictim"), new("512-555-0147", IsPhone: true, null) };
        const string text = "Alma Pseudovictim called\nfrom 512-555-0147. Almanac Street.";

        var masked = PseudonymText.Mask(text, terms);

        Assert.Equal(text.Length, masked.Length);
        var m = PseudonymText.MaskCharacter;
        Assert.Equal($"{new string(m, 17)} called\nfrom {new string(m, 12)}. Almanac Street.", masked);
    }

    [Fact]
    public void Mask_keeps_line_breaks_inside_a_masked_stretch_and_leaves_text_without_a_find_unchanged()
    {
        var terms = new[] { Name("Alma Pseudovictim") };

        Assert.Equal($"{new string(PseudonymText.MaskCharacter, 4)}\n{new string(PseudonymText.MaskCharacter, 12)} left.",
            PseudonymText.Mask("Alma\nPseudovictim left.", terms));
        const string untouched = "Nobody named here.";
        Assert.Same(untouched, PseudonymText.Mask(untouched, terms));
    }

    private static ProtectedTerm VehicleNumber(string number) => new(number, IsPhone: false, Replacement: null, IsVehicleNumber: true);

    [Theory]
    [InlineData("Plate ABC1234 seen.", "Plate [Withheld] seen.")]
    [InlineData("TX abc-1234, then ABC 1234.", "TX [Withheld], then [Withheld].")]
    [InlineData("VIN 1HG-CM82633A004352", "VIN [Withheld]")]
    [InlineData("ABC12345 and XABC1234 are others.", "ABC12345 and XABC1234 are others.")]
    public void A_vehicles_number_is_found_by_its_letters_and_digits_whatever_stands_between_them(string text, string shown) =>
        Assert.Equal(shown, PseudonymText.Substitute(text, [VehicleNumber("ABC1234"), VehicleNumber("1HGCM82633A004352")]));

    [Fact]
    public void A_plate_of_letters_alone_is_found_only_as_a_plate_is_written_and_a_short_one_not_at_all()
    {
        Assert.Equal("I hope she drove [Withheld]; h-o-p-e.", PseudonymText.Substitute("I hope she drove HOPE; h-o-p-e.", [VehicleNumber("HOPE")]));
        Assert.Equal("Unit A12 left.", PseudonymText.Substitute("Unit A12 left.", [VehicleNumber("A12")]));
    }
}
