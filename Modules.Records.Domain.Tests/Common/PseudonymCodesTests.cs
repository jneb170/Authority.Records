using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// A victim's details in an id or file name another system gave a recording (roadmap 1.27; 1.11, D22): run together with dates and
/// numbers, without accents or punctuation, in initials; and what is not one of them.
/// </summary>
public sealed class PseudonymCodesTests
{
    /// <summary>The terms the prints and screens look for: the full name both ways round, then each part of it.</summary>
    private static ProtectedTerm[] Named(string first, string last) =>
        [Exact($"{first} {last}"), Exact($"{last}, {first}"), Exact(last), Exact(first)];

    private static ProtectedTerm Exact(string text) => new(text, IsPhone: false, "A.B.", IsExact: true);

    [Theory]
    [InlineData("Jane", "Doe", "DOE_JANE-0012.mp4")]
    [InlineData("Jane", "Doe", "JaneDoe-0012.mp4")]
    [InlineData("Jane", "Doe", "JANEDOE_20261201.mp4")]
    [InlineData("Jane", "Doe", "JDoe-0012")]
    [InlineData("Jane", "Doe", "DoeJ_0012")]
    [InlineData("Jane", "Doe", "doe20261201")]
    [InlineData("Jane", "Doe", "D-O-E 12")]
    [InlineData("Jane", "Doe", "DO\u200BE-0012")]
    [InlineData("Jane", "Doe", "ＤＯＥ-0012")]
    [InlineData("Alma", "O'Brien", "OBRIEN_0012.mp4")]
    [InlineData("Alma", "O'Brien", "O_BRIEN-0012")]
    [InlineData("Ana", "Garcia-Lopez", "GARCIALOPEZ-0012")]
    [InlineData("Eva", "De La Cruz", "DELACRUZ-0012")]
    [InlineData("Inés", "Muñoz", "MUNOZ_0012.mp4")]
    [InlineData("Ines", "Munoz", "Mun\u0303oz_12")]
    [InlineData("Hoa", "Đinh", "dinh7")]
    [InlineData("An", "Van Le", "VAN_LE-0012.mp4")]
    [InlineData("An", "Li", "LI0012")]
    [InlineData("An", "Li", "ALi-7")]
    [InlineData("An", "Li", "interviewLi")]
    public void An_id_that_runs_the_name_into_other_characters_holds_it(string first, string last, string code)
        => Assert.True(PseudonymCodes.Holds(code, Named(first, last)));

    [Theory]
    [InlineData("AX-2026-0001")]
    [InlineData("3f2b8c1e-77aa-4d0b-9a51-5a0c6de2f001")]
    [InlineData("CLIP_LIST-7")] // a two-letter surname is found as a word only
    [InlineData("20261201")]
    [InlineData("")]
    public void An_id_that_names_nobody_holds_nothing(string code)
        => Assert.False(PseudonymCodes.Holds(code, [.. Named("Jane", "Li"), new("512-555-0147", IsPhone: true, null), new("1980-06-01", false, null, IsDate: true)]));

    [Theory]
    [InlineData("5125550147.wav")]
    [InlineData("call_555-0147")]
    [InlineData("+1(512)555.0147")]
    [InlineData("DOB19800601")]
    [InlineData("06011980-a")]
    [InlineData("060180")]
    [InlineData("1980-6-1")]
    [InlineData("01JUN1980")]
    [InlineData("4418LarkspurLn.mp4")]
    [InlineData("4418_larkspur")]
    public void A_phone_a_date_of_birth_and_a_street_line_are_found_in_an_id(string code)
        => Assert.True(PseudonymCodes.Holds(code,
            [new("512-555-0147", IsPhone: true, null), new("1980-06-01", false, null, IsDate: true), new("4418 Larkspur Ln", IsPhone: false, null)]));

    [Fact]
    public void In_a_text_only_the_codes_that_hold_a_name_are_withheld()
    {
        var terms = Named("An", "Van Ho");
        Assert.Equal("Should be [Withheld] instead, not AX-2026-0001; an evening clip.",
            PseudonymCodes.Substitute("Should be VAN_HO-0012 instead, not AX-2026-0001; an evening clip.", terms));
        Assert.Equal("See [Withheld]\n[Withheld]", PseudonymCodes.Substitute("See clipVanHo\nvanho7", terms));
        // Plain words are the whole-word rule's, so an ordinary word that holds a name inside it stays.
        Assert.Equal("The cannon was not hers.", PseudonymCodes.Substitute("The cannon was not hers.", Named("Ann", "Doe")));
        Assert.Equal("VAN_HO-0012", PseudonymCodes.Substitute("VAN_HO-0012", []));
    }
}
