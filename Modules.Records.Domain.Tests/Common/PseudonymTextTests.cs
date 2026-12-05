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
    public void Text_with_no_term_comes_back_unchanged()
    {
        Assert.Equal("Nothing here.", PseudonymText.Substitute("Nothing here.", [Name("Alma")]));
        Assert.Equal("", PseudonymText.Substitute("", [Name("Alma")]));
        Assert.Equal("Alma", PseudonymText.Substitute("Alma", []));
    }
}
