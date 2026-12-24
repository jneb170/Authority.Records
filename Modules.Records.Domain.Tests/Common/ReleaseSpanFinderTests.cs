using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>The automatic withholding in a release copy's free text (roadmap 1.19, D15).</summary>
public sealed class ReleaseSpanFinderTests
{
    private static readonly StateProfile Texas = StateProfile.Texas;
    private static string Cite(string code) => ReleaseReasons.Find(Texas, code)!.PrintedCitation;

    private static string Redact(string text, IEnumerable<ProtectedTerm>? terms = null, IEnumerable<(string, ReleaseSpanKind)>? identifiers = null) =>
        ReleaseSpanFinder.Apply(text, ReleaseSpanFinder.Find(text, Texas, terms ?? [], identifiers ?? []), Cite);

    [Fact]
    public void A_protected_persons_names_are_withheld_as_whole_words_in_any_case()
    {
        var text = "Officers spoke to JORDAN Quillfeather and to Jordana Smith. Quillfeather's bike was taken.";
        var redacted = Redact(text, [new("Jordan", false, null), new("Quillfeather", false, null), new("Jordan Quillfeather", false, null)]);

        Assert.DoesNotContain("Quillfeather", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JORDAN ", redacted);
        Assert.Contains("Jordana Smith", redacted); // a longer word is another word
        Assert.Contains("[Withheld: Gov't Code 552.101]", redacted);
    }

    /// <summary>A figure typed onto a name, before or behind it, is no part of it.</summary>
    [Theory]
    [InlineData("Garcia2 ran.", "[A.B.]2 ran.")]
    [InlineData("GARCIA2 RAN.", "[A.B.]2 RAN.")]
    [InlineData("12/01/26Luis ran.", "12/01/26[A.B.] ran.")]
    [InlineData("At 0200luis ran.", "At 0200[A.B.] ran.")]
    [InlineData("Luis Garcia2's car.", "[A.B.]2's car.")]
    [InlineData("Luis2 Garcia ran.", "[A.B.] ran.")]
    [InlineData("Luis 2Garcia ran.", "[A.B.] ran.")]
    [InlineData("Luis2Garcia ran.", "[A.B.]2[A.B.] ran.")]
    [InlineData("1Garcia2 ran.", "1[A.B.]2 ran.")]
    [InlineData("Garcia\u00B2 ran.", "[A.B.]\u00B2 ran.")]
    [InlineData("Ng2 and 26Ng ran.", "[A.B.]2 and 26[A.B.] ran.")]
    [InlineData("Garcias2 and 2Garcias ran.", "Garcias2 and 2Garcias ran.")]
    // An accent written as a character of its own.
    [InlineData("Jose\u0301 2 and Jose\u03012 ran, then 2Jose\u0301 Garcia2.", "[A.B.] 2 and [A.B.]2 ran, then 2[A.B.]2.")]
    [InlineData("Jose\u03012 Garcia ran.", "[A.B.] ran.")]
    public void A_name_with_a_figure_typed_onto_it_is_found(string text, string printed) =>
        Assert.Equal(printed, Redact(text, [new("Garcia", false, "A.B."), new("Luis", false, "A.B."), new("Luis Garcia", false, "A.B."), new("Ng", false, "A.B."),
            new("Jose\u0301", false, "A.B."), new("Jose\u0301 Garcia", false, "A.B.")]));

    /// <summary>
    /// What is written with a figure and only reads like a name: the month of a date, and what a figure counts. A pseudonym there would also say what
    /// the name is ("12[A.B.]2026").
    /// </summary>
    [Theory]
    [InlineData("May", "On 12MAY2026, 5May26, 12MAY and May2026 it was quiet.", 0)]
    [InlineData("June", "On 01June2026 it was quiet.", 0)]
    [InlineData("May", "12/01/26May ran.", 1)]
    [InlineData("May", "At 0200May ran.", 1)]
    [InlineData("May", "At 14:00May ran.", 1)]
    [InlineData("May", "Date:12May. It was quiet.", 0)]
    [InlineData("May", "V1May, W2May and #3May ran.", 3)]
    [InlineData("June", "June15, 2026 and JUNE3 2026.", 0)]
    [InlineData("June", "June15, 20 Main St.", 1)]
    [InlineData("June", "June2015hrs, then June2 2015hrs and JUNE2015H.", 3)]
    [InlineData("June", "June2026AT, June1, 2026at and June2026Hrabe.", 0)]
    [InlineData("June", "Court date June5th or JUNE21ST.", 0)]
    [InlineData("June", "June1stabbed him.", 1)]
    [InlineData("May", "May2 ran.", 1)]
    [InlineData("Min", "For 15min or 15MIN it was quiet.", 0)]
    [InlineData("Min", "12/01/26Min ran.", 1)]
    [InlineData("Min", "12/01/26MIN RAN, 12-01-2026min ran.", 2)]
    [InlineData("Min", "It took 10-15min or 1.5MIN.", 0)]
    [InlineData("Min", "Min2 ran.", 1)]
    [InlineData("Lane", "A 4lane road.", 0)]
    [InlineData("Ng", "Delta-9-THC 5.2ng/mL.", 0)]
    [InlineData("Ng", "26Ng ran from Ng2.", 2)]
    [InlineData("Ball", "He had an 8ball of cocaine.", 0)]
    [InlineData("Gage", "0200GAGE RAN.", 1)]
    [InlineData("Block", "In the 4400block of Main and the 100BLOCK of Elm.", 0)]
    [InlineData("Block", "Block2 ran, then 2Block.", 2)]
    [InlineData("Wheeler", "An 18wheeler passed.", 0)]
    [InlineData("Wheeler", "Wheeler2 ran, then 2Wheeler.", 2)]
    [InlineData("St-Pierre", "On the 1st and the 21ST it was quiet.", 0)]
    [InlineData("St-Pierre", "St-Pierre2 ran.", 1)]
    public void A_date_or_a_measure_is_no_name_with_a_figure_typed_onto_it(string name, string text, int found) =>
        Assert.Equal(found, ReleaseSpanFinder.Find(text, Texas, [new(name, false, null)], []).Count);

    /// <summary>The same beside another name of theirs: "[A.B.]2026" would say that it is a month.</summary>
    [Theory]
    [InlineData("I met Garcia, June2026.", "I met [A.B.], June2026.")]
    [InlineData("In June2026Garcia ran.", "In June2026[A.B.] ran.")]
    [InlineData("On 01June2026, Garcia ran.", "On 01June2026, [A.B.] ran.")]
    [InlineData("On 01June, Garcia ran.", "On 01June, [A.B.] ran.")]
    [InlineData("12/01/26June Garcia ran.", "12/01/26[A.B.] ran.")]
    [InlineData("June2 Garcia ran.", "[A.B.] ran.")]
    public void A_date_beside_a_name_is_no_part_of_it(string text, string printed) =>
        Assert.Equal(printed, Redact(text, [new("Garcia", false, "A.B."), new("June", false, "A.B."), new("June Garcia", false, "A.B."), new("Garcia June", false, "A.B.")]));

    /// <summary>A line that itself begins or ends with a figure has no other beside it.</summary>
    [Theory]
    [InlineData("FM 544", "On FM 5441.", false)]
    [InlineData("FM 544", "On FM 544A.", false)]
    [InlineData("FM 544", "On FM 544.", true)]
    [InlineData("4418 Larkspur Ln", "At 14418 Larkspur Ln.", false)]
    public void A_figure_at_the_end_of_a_line_is_part_of_it(string line, string text, bool isFound) =>
        Assert.Equal(isFound, ReleaseSpanFinder.Find(text, Texas, [new(line, false, null)], []).Count > 0);

    [Fact]
    public void A_date_of_birth_that_a_name_was_typed_onto_goes_with_it()
    {
        ProtectedTerm[] terms = [new("Luis", false, "A.B."), new("1980-06-01", false, null, IsDate: true)];

        Assert.Equal("[Withheld: Gov't Code 552.101] ran.", Redact("06/01/1980Luis ran.", terms));
    }

    [Fact]
    public void A_pseudonym_victims_name_is_replaced_by_the_pseudonym()
    {
        var redacted = Redact("The victim, Marisol Ventana, said Ventana knew him.",
            [new("Marisol Ventana", false, "A.B."), new("Ventana", false, "A.B."), new("Marisol", false, "A.B.")]);

        Assert.Equal("The victim, [A.B.], said [A.B.] knew him.", redacted);
    }

    /// <summary>3.3 D26: what a person's order of nondisclosure withholds carries the order's own reason, where the state has one.</summary>
    [Fact]
    public void A_name_under_an_order_of_nondisclosure_carries_the_orders_reason()
    {
        var text = "Dale Petitionerson and Marisol Ventana left.";
        ProtectedTerm[] terms =
        [
            new("Dale Petitionerson", false, null, WithheldUnder: ReleaseReasons.TexasNondisclosure),
            new("Marisol Ventana", false, null),
        ];

        Assert.Equal([ReleaseReasons.TexasNondisclosure, ReleaseReasons.TexasProtected],
            ReleaseSpanFinder.Find(text, Texas, terms, []).OrderBy(s => s.Start).Select(s => s.ReasonCode));

        // A reason the state does not have, or that is a clerk's to choose, never decides it: the protected person's does.
        Assert.All(ReleaseSpanFinder.Find(text, Texas, [new("Dale Petitionerson", false, null, WithheldUnder: ReleaseReasons.Other)], []),
            s => Assert.Equal(ReleaseReasons.TexasProtected, s.ReasonCode));
    }

    [Fact]
    public void Phones_addresses_and_recorded_numbers_are_found_whatever_their_separators()
    {
        var text = "Call her at (512) 555-0147 or 512.555.0147; she lives at 4418  Larkspur Ln. Licence TX 4417 9902, plate ABC-1234.";
        var redacted = Redact(text,
            [new("512-555-0147", true, null), new("4418 Larkspur Ln", false, null)],
            [("44179902", ReleaseSpanKind.LicenceOrId), ("ABC1234", ReleaseSpanKind.VehicleNumber)]);

        Assert.DoesNotContain("555", redacted);
        Assert.DoesNotContain("Larkspur", redacted);
        Assert.DoesNotContain("9902", redacted);
        Assert.DoesNotContain("ABC", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.130]", redacted);
    }

    /// <summary>Roadmap 1.12: a home known by its point is found by its numbers, whatever the decimals and whatever stands between them.</summary>
    [Theory]
    [InlineData("30.267153,-97.743061", "30.267153, -97.743061")]
    [InlineData("30.267153,-97.743061", "30.2671531, -97.7430608")] // more decimals than are kept
    [InlineData("30.267153,-97.743061", "30.26715312345,-97.74306087654")]
    [InlineData("30.267153,-97.743061", "30.2671526, -97.7430614")]
    [InlineData("30.267153,-97.743061", "30.26715, -97.74306")] // fewer, rounded or cut
    [InlineData("30.267153,-97.743061", "30.2672 -97.7431")]
    [InlineData("30.267153,-97.743061", "30.2671, -97.7430")]
    [InlineData("30.2671531, -97.7430608", "30.267153,-97.743061")] // the recorded one has more
    [InlineData("30.2672,-97.7431", "30.26720, -97.74310")]
    [InlineData("30.2672,-97.7431", "30.267200, -97.743100")]
    [InlineData("30.2672,-97.7431", "30.2672\u00b0 N, 97.7431")] // without its sign
    [InlineData("30.2672,-97.7431", "30.2672\r\nLongitude: -97.7431")]
    [InlineData("30.2672,-97.7431", "-97.7431,30.2672")] // longitude first
    [InlineData("30.27,-97.7431", "30.2700, -97.7431")]
    [InlineData("30,-97", "30.0, -97.0000")]
    [InlineData("30.2672,-97.7431", "030.2672, -097.7431")] // with zeros before them
    [InlineData("30.2672,-97.7431", "30.2672, -097.7431")]
    [InlineData("30.2672,-97.7431", "30.26720 W097.74310")]
    [InlineData("030.2672, -097.7431", "030.2672, -097.7431")] // recorded so, and not read into numbers yet
    [InlineData("30.2672,-97.7431", "30.2672,\r\n                                                  -97.7431")] // a deep indent
    [InlineData("30.2672,-97.7431", "30.2672 degrees North latitude and 97.7431")]
    [InlineData("30.2672,-97.7431", "30.2672%2C-97.7431")] // a map link's
    [InlineData("30.2672,-97.7431", "30.2672%2C%20-97.7431")]
    [InlineData("30.2672,-97.7431", "30.2672!4d-97.7431")]
    [InlineData("30.2672,-97.7431", "30.2672, \u221297.7431")] // a minus sign that is no hyphen
    [InlineData("30.27,-97.74", "30.2700, -97.7400")] // round ones: the pair itself
    [InlineData("30.27,-97.74", "30.27 N, -97.74")]
    [InlineData("30.27,-97.74", "30.2700\u00b0 North, -97.7400")]
    [InlineData("30.27,-97.74", "30.27. -97.74")]
    [InlineData("30.27,-97.74", "30.27, , -97.74")]
    [InlineData("30.27,-97.74", "30.27\r\nLong: -97.74")]
    [InlineData("30.27,-97.74", "30.27 N, 97.74 W")]
    [InlineData("30.27,-97.74", "30.2700\u00b0 N, 97.7400\u00b0 West")]
    [InlineData("30.27,-97.74", "97.74W 30.27N")]
    [InlineData("-14.3,-170.7", "14.3 S, 170.7 W")]
    [InlineData("30,-97", "30 N, 97 W")]
    [InlineData("30.27,-97.74", "30.27\u00b0 N; 97.74\u00b0 W")]
    [InlineData("30.27,-97.74", "30.27 N / 97.74 W")]
    [InlineData("30.27,-97.74", "30.27 N and 97.74 W")]
    [InlineData("30.27,-97.74", "30.27; -97.74")]
    [InlineData("30.27,-97.74", "N 30.27, W 97.74")]
    [InlineData("30.27,-97.74", "West 97.7400\u00b0 | North 30.2700\u00b0")]
    [InlineData("30.27,-97.74", "N30.27 W97.74")]
    [InlineData("30.27,-97.74", "N30.27W97.74")]
    [InlineData("30.27,-97.74", "30.27N97.74W")]
    [InlineData("30.27,-97.74", "30.27 N - 97.74 W")]
    [InlineData("30.27,-97.74", "N 30.27, 97.74 W")]
    [InlineData("30.27,-97.74", "30.27 N, W 97.74")]
    [InlineData("30.27,-97.74", "30.27 degrees N, 97.74 degrees W")]
    [InlineData("30.27,-97.74", "30.27 deg. North, 97.74 deg. West")]
    [InlineData("30.27,-97.74", "30.27\u00ba N, 97.74\u00ba W")]
    [InlineData("30.27,-97.74", "30.27 degrees, -97.74")]
    public void A_home_known_by_its_point_is_found_however_its_numbers_are_written(string recorded, string written)
    {
        Assert.Equal("Tent at [Withheld: Gov't Code 552.101], by the creek.", Redact($"Tent at {written}, by the creek.", [new(recorded, false, null)]));
        // As with a street line, a full stop right after it can go with it.
        Assert.Equal("Tent at [Withheld: Gov't Code 552.101]", Redact($"Tent at {written}.", [new(recorded, false, null)]).TrimEnd('.'));
    }

    [Theory]
    [InlineData("30.267153,-97.743061", "30.267155, -97.743061")] // another point
    [InlineData("30.267153,-97.743061", "30.2675, -97.7431")]
    [InlineData("30.267153,-97.743061", "30.267, -97.743")] // the block, not the home
    [InlineData("30.267153,-97.743061", "230.2671, -97.7431")]
    [InlineData("30.267153,-97.743061", "30.267153, -97.74306612")]
    [InlineData("30.27,-97.74", "30.27 miles, -97.74")]
    [InlineData("30.27,-97.74", "30.275, -97.74")]
    [InlineData("30.27,-97.74", "30.27, 97.74")] // so round, it is any two numbers
    [InlineData("30.27,-97.74", "30.27 S, 97.74 W")]
    [InlineData("30,-97", "30 N, 97 Waco")]
    [InlineData("30.27,-97.74", "S 30.27, W 97.74")]
    [InlineData("30,-97", "Main 30, W 97")]
    [InlineData("30,-97", "N 30, W 97th")]
    [InlineData("30,-97", "30 days, 97 dollars")]
    [InlineData("30,-97", "30 degrees, 97 degrees")]
    [InlineData("30,-97", "30.5, -97.25")]
    public void Another_point_is_not_the_home(string recorded, string written) =>
        Assert.Equal($"At {written} there", Redact($"At {written} there", [new(recorded, false, null)]));

    /// <summary>The full stops of the sentences around a point are not its numbers', and nor is what a link writes before it.</summary>
    [Theory]
    [InlineData("She went home.", "30.2672, -97.7431", " is the tent.")]
    [InlineData("GPS..", "30.2672, -97.7431", "")]
    [InlineData("Home: ", "30.2672, -97.7431", ".2 adults present")]
    [InlineData("N", "30.2672, -97.7431", ",17z")]
    [InlineData("https://maps.example/?q=loc%20", "30.2672%2C-97.7431", "&z=17")]
    [InlineData("!3d", "30.2672!4d-97.7431", "!16s")]
    public void A_point_is_found_against_the_words_around_it(string before, string written, string after) =>
        Assert.Equal($"{before}[Withheld: Gov't Code 552.101]{after}", Redact(before + written + after, [new("30.2672,-97.7431", false, null)]));

    /// <summary>A narrative is anybody's text: what looks like the beginning of the point over and over does not make the search slow.</summary>
    [Theory]
    [InlineData("30.2672%AB%AB%AB%AB%AB%AB%AB%AB")]
    [InlineData("30.2672 , , , , , , , , ")]
    [InlineData("30.2672                                 ")]
    [InlineData("30.27N          ")]
    [InlineData("30.27 N, 97.74 , . , ")]
    [InlineData("30.27          \u00b0          ")]
    [InlineData("30.27 degrees N          -          ")]
    [InlineData("N30.27N30.27")]
    [InlineData("N 30.27          \u00b0 ; / and W ")]
    [InlineData("00000000000000000000")]
    [InlineData("          ")]
    public void A_text_made_to_look_like_the_point_is_searched_in_one_pass(string repeated)
    {
        var text = string.Concat(Enumerable.Repeat(repeated, 20_000));
        foreach (var recorded in new[] { "30.2672,-97.7431", "30.27,-97.74" })
            Assert.All(ReleaseSpanFinder.TermPatterns(new(recorded, false, null)), pattern => Assert.Empty(pattern.Matches(text))); // or it times out
    }

    [Fact]
    public void Social_security_numbers_e_mail_addresses_and_card_numbers_are_withheld_by_pattern()
    {
        var text = "SSN 123-45-6789 and 987654321, e-mail k.lee+tips@example.org, card 4111 1111 1111 1111, case 26-000123, phone 5125550147.";
        var redacted = Redact(text);

        Assert.DoesNotContain("6789", redacted);
        Assert.DoesNotContain("987654321", redacted);
        Assert.DoesNotContain("example.org", redacted);
        Assert.DoesNotContain("4111", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.147]", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.137]", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.136]", redacted);
        Assert.Contains("26-000123", redacted); // not a social security number
        Assert.Contains("5125550147", redacted); // ten digits: not a social security number, not a valid card
    }

    [Theory]
    [InlineData("Card 4111 1111 1111 1111 123 used at the store.")] // with its security code
    [InlineData("Card 4111-1111-1111-1111 0127 used at the store.")] // with its expiry
    [InlineData("Card 99 4111111111111111 used at the store.")] // after another number
    public void A_card_number_next_to_other_digits_is_still_withheld(string text)
    {
        var redacted = Redact(text);

        Assert.DoesNotContain("4111", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.136]", redacted);
    }

    private const string MotorVehicle = "[Withheld: Gov't Code 552.130]";

    [Theory]
    // A number with a digit in it, however it is written.
    [InlineData("ABC1234", "TX abc 1234, then ABC-1234; ABC12345 is another.", $"TX {MotorVehicle}, then {MotorVehicle}; ABC12345 is another.")]
    [InlineData("136370K123456", "VIN 136370 K 123456.", $"VIN {MotorVehicle}.")]
    // A word processor's dash and hyphen, and the state or "VIN" run into the number.
    [InlineData("ABC1234", "ABC\u20131234 or ABC\u20111234, TXABC1234, not XABC1234", $"{MotorVehicle} or {MotorVehicle}, TX{MotorVehicle}, not XABC1234")]
    [InlineData("136370K123456", "VIN136370K123456", $"VIN{MotorVehicle}")]
    [InlineData("ABC1234", "ABC*1234 ABC\u20221234 ABC_1234 ABC\u22121234 ABC\u200B1234", $"{MotorVehicle} {MotorVehicle} {MotorVehicle} {MotorVehicle} {MotorVehicle}")]
    [InlineData("ABC1234", "LPABC1234, ABC1234TX, not ABC1234X", $"LP{MotorVehicle}, {MotorVehicle}TX, not ABC1234X")]
    // A plate that is also a word: in capitals, or where the text says that it is a plate.
    [InlineData("HOPE", "He had no hope. HOPE was on the car.", $"He had no hope. {MotorVehicle} was on the car.")]
    [InlineData("HOPE", "A red Ford, license plate number hope, left.", $"A red Ford, license plate number {MotorVehicle}, left.")]
    [InlineData("HOPE", "Tag: TX/Hope", $"Tag: TX/{MotorVehicle}")]
    [InlineData("HOPE", "L/P Hope, then L.P. hope", $"L/P {MotorVehicle}, then L.P. {MotorVehicle}")]
    [InlineData("BIGDOG", "A big dog ran from BIG DOG, BIG-DOG", $"A big dog ran from {MotorVehicle}, {MotorVehicle}")]
    // A short plate: only where the text says that it is one.
    [InlineData("4U2", "Unit 4U2 saw TX LP 4u2.", $"Unit 4U2 saw TX LP {MotorVehicle}.")]
    [InlineData("4U2", "A Ford, TXLP 4U2", $"A Ford, TXLP {MotorVehicle}")]
    [InlineData("4U2", "Plates read 4U-2", $"Plates read {MotorVehicle}")]
    [InlineData("A1", "Plate A1", "Plate A1")]
    public void A_vehicles_recorded_number_is_withheld_as_it_is_written_and_a_word_stays(string number, string text, string expected) =>
        Assert.Equal(expected, Redact(text, identifiers: [(number, ReleaseSpanKind.VehicleNumber)]));

    [Theory]
    [InlineData("The car's VIN 1HGCM82633A004352 was run.", $"The car's VIN {MotorVehicle} was run.")]
    [InlineData("vin-1hgcm826-33a\u2013004352", $"vin-{MotorVehicle}")]
    [InlineData("VIN1HGCM82633A004352", $"VIN{MotorVehicle}")]
    [InlineData("Scanned as I1HGCM82633A004352", $"Scanned as {MotorVehicle}")]
    public void A_vin_nobody_recorded_is_withheld_by_its_check_digit(string text, string expected) =>
        Assert.Equal(expected, Redact(text));

    [Theory]
    [InlineData("1HGCM82633A004353")] // fails the check digit
    [InlineData("1HGCM82633A0043521")] // 18 characters
    [InlineData("11111111111111111")] // digits alone, though they pass
    public void Another_run_of_characters_is_not_taken_for_a_vin(string number) =>
        Assert.Equal($"Serial {number} noted.", Redact($"Serial {number} noted."));

    [Theory]
    [InlineData("2003 Honda ABC 1234, Austin, TX", true)]
    [InlineData("2003 Honda 1HGCM82633A004352, Austin, TX", true)]
    [InlineData("4521 Oak St, Austin, TX 78701-1234", false)] // nine digits, which a social security number has too
    [InlineData("1234 ABC St, Austin, TX", false)]
    public void A_text_holds_a_number_when_a_recorded_one_or_a_vin_is_in_it(string text, bool holds) =>
        Assert.Equal(holds, ReleaseSpanFinder.HoldsNumber(text, [("ABC1234", ReleaseSpanKind.VehicleNumber), (" ", ReleaseSpanKind.LicenceOrId)]));

    [Fact]
    public void Outside_texas_a_vehicles_number_carries_the_neutral_reason() =>
        Assert.All(ReleaseSpanFinder.Find("Plate ABC1234, VIN 1HGCM82633A004352.", new StateProfile("OK"), [], [("ABC1234", ReleaseSpanKind.VehicleNumber)]),
            s => Assert.Equal(ReleaseReasons.Identifier, s.ReasonCode));

    [Fact]
    public void A_recorded_social_security_number_cites_552_147_not_the_motor_vehicle_section()
    {
        var redacted = Redact("Her number is 123 45 6789.", identifiers: [("123-45-6789", ReleaseSpanKind.SocialSecurity)]);
        Assert.Equal("Her number is [Withheld: Gov't Code 552.147].", redacted);
    }

    [Theory]
    [InlineData("Receipt 4111 1111 1111 1112.")]
    [InlineData("Receipt 4111\u20131111\u20131111\u20131112.")]
    [InlineData("Shifts 0800 \u2013 1600 and 1600 \u2013 2400 were read.")]
    [InlineData("Call 512\u2013555\u20130147 or 512\u2013555\u20130148.")]
    public void A_number_that_fails_the_luhn_check_is_not_taken_for_a_card(string text)
    {
        Assert.Equal(text, Redact(text));
    }

    /// <summary>A word processor makes a hyphen between numbers an en dash, and a copied number can hold spaces and marks that nobody sees.</summary>
    [Theory]
    [InlineData("4111\u20131111\u20131111\u20131111")]
    [InlineData("4111 \u2013 1111 \u2013 1111 \u2013 1111")]
    [InlineData("4111 - 1111 - 1111 - 1111")]
    [InlineData("4111 1111 1111 \u2013 1111")]
    [InlineData("4111-1111-1111 - 1111")]
    [InlineData("4111 - 1111 1111 1111")]
    [InlineData("41111111 \u2013 11111111")]
    [InlineData("411111111111 \u2013 1111")]
    [InlineData("2223 0000 4841 \u2013 0010")]
    [InlineData("3782 822463 \u2013 10005")]
    [InlineData("6200 0000 0000 \u2013 0000 000")]
    [InlineData("4111\u20141111\u20141111\u20141111")]
    [InlineData("4111\u20111111\u20111111\u20111111")]
    [InlineData("4111\u22121111\u22121111\u22121111")]
    [InlineData("4111\u00A01111\u00A01111\u00A01111")]
    [InlineData("4111\u00AD1111\u200B1111 1111")]
    [InlineData("3782\u2013822463\u201310005")]
    public void A_card_number_with_any_dash_or_space_is_withheld_whole(string written)
    {
        Assert.Equal("Card [Withheld: Gov't Code 552.136] was used.", Redact($"Card {written} was used."));
    }

    /// <summary>
    /// Two numbers with a spaced dash between them are no card, though digits of both together pass the check a card's do, as one in ten does: no bank's
    /// card begins with a zero, a one or a year, or has a group of two or three digits in front of another.
    /// </summary>
    [Theory]
    [InlineData("Case 2026-00001234 \u2013 2230 hrs.")]
    [InlineData("Case 2026-0000001238 \u2013 2230 hrs.")]
    [InlineData("Case 26-00000007 \u2013 1936 hrs.")]
    [InlineData("At 1203 \u2013 2026-00000009 was opened.")]
    [InlineData("Call 512-555-0147 \u2013 512-555-0148.")]
    [InlineData("Badge 1644 - 512-555-0003.")]
    public void Two_numbers_with_a_spaced_dash_between_are_no_card(string text) => Assert.Equal(text, Redact(text));

    /// <summary>
    /// Each number of a long run is looked at once. Copying the run for each of its digits took over ten minutes for this one, and nothing where the run is
    /// the whole text, which is not copied.
    /// </summary>
    [Fact]
    public async Task A_very_long_run_of_digits_is_read_in_no_time()
    {
        var text = "Cards " + string.Concat(Enumerable.Repeat("1234 ", 160_000)) + "4111 1111 1111 1111";

        var spans = await Task.Run(() => ReleaseSpanFinder.Find(text, Texas, [], [])).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(text.Length, spans[^1].End);
    }

    private static readonly ProtectedTerm[] MariaGarcia =
    [
        new("Garcia", false, null, IsShared: true), new("Maria", false, "A.B."), new("Maria Garcia", false, "A.B."), new("Garcia Maria", false, "A.B."),
    ];

    /// <summary>
    /// The suspect John Garcia has the surname of the victim Maria Garcia: in his whole name it is his, beside her first name hers, and by itself
    /// nobody can say.
    /// </summary>
    [Theory]
    [InlineData("John Garcia struck Maria Garcia.", "Garcia", "", "Maria Garcia.")]
    [InlineData("Ms. Garcia left. JOHN  GARCIA. ran", "GARCIA.", "Garcia", "")]
    [InlineData("She fled from John Garcia.", "Garcia.", "", "")]
    [InlineData("John E. Garcia ran, and John E Garcia fell.", "Garcia|Garcia", "", "")]
    [InlineData("John Garcia, Maria's husband, ran.", "Garcia", "", "Maria")]
    [InlineData("JOHN GARCIA'S CAR. JOHN GARCIA STRUCK MARIA. JOHN GARCIA RAN.", "GARCIA|GARCIA|GARCIA", "", "MARIA.")]
    [InlineData("Officers told Suspect John Garcia to stop.", "Garcia", "", "")]
    [InlineData("Maria's Uncle John Garcia ran.", "Garcia", "", "Maria")]
    [InlineData("Maria and John Garcia ran.", "Garcia", "", "Maria")]
    [InlineData("Victim: Maria Garcia\nSuspect: John Garcia\nWitness: Maria Garcia", "Garcia", "", "Maria Garcia|Maria Garcia")]
    [InlineData("John Garcia's car.", "Garcia", "", "")]
    [InlineData("JOHN GARCIA A 35 YEAR OLD MALE RAN.", "GARCIA", "", "")]
    [InlineData("John Garcia (S) struck Maria Garcia (V).", "Garcia", "", "Maria Garcia")]
    [InlineData("Maria Garcia (John Garcia's wife) ran.", "Garcia", "", "Maria Garcia")]
    [InlineData("Listed:\n- Maria Garcia\n- John Garcia\n- Maria Garcia", "Garcia", "", "Maria Garcia|Maria Garcia")]
    [InlineData("John Garcia, also known as JJ, ran to Maria.", "Garcia", "", "Maria.")]
    [InlineData("John Garcia, 40, aka JJ, ran.", "Garcia", "", "")]
    [InlineData("S1 (John Garcia) ran. John Garcia S1 fell.", "Garcia|Garcia", "", "")]
    [InlineData("John Garcia (S1) struck Maria Garcia (V1).", "Garcia", "", "Maria Garcia")]
    [InlineData("JOHN GARCIA - S1 RAN.", "GARCIA", "", "")]
    [InlineData("John Garcia W/M ran. John Garcia (H/M) fell. W/M John Garcia left.", "Garcia|Garcia|Garcia", "", "")]
    [InlineData("I arrested John Garcia I then left.", "Garcia", "", "")]
    [InlineData("He struck Ms. Garcia, John ran.", "", "Garcia", "")]
    [InlineData("Garcia, John ran.", "", "Garcia", "")]
    [InlineData("I spoke to John. Garcia left.", "", "Garcia", "")]
    [InlineData("I spoke to John\nGarcia left.", "", "Garcia", "")]
    [InlineData("John and Garcia left.", "", "Garcia", "")]
    [InlineData("Big-John Garcia left.", "", "Garcia", "")]
    [InlineData("John Garcia-Lopez left.", "", "Garcia", "")]
    [InlineData("Johnny Garcia left.", "", "Garcia", "")]
    // A figure typed onto a name.
    [InlineData("John Garcia2 struck Maria2 Garcia.", "Garcia", "", "Maria2 Garcia.")]
    [InlineData("12/01/26John Garcia ran.", "", "Garcia", "")]
    [InlineData("John2 Garcia ran. Garcia2 fell.", "", "Garcia|Garcia", "")]
    [InlineData("John Garcia2, Maria's husband, ran.", "Garcia", "", "Maria")]
    [InlineData("Garcia. 2John Garcia ran.", "", "Garcia.|Garcia", "")]
    [InlineData("Suspect1 John Garcia ran.", "Garcia", "", "")]
    [InlineData("John Garcia 35yo ran.", "Garcia", "", "")]
    public void A_name_that_somebody_else_has_too_is_theirs_only_in_their_whole_name(string text, string inOthers, string shared, string theirs)
    {
        var finds = ReleaseSpanFinder.FindNames(text, Texas, MariaGarcia, ["John Garcia", "John E Garcia"], IsMarias).Settled();

        string Words(IEnumerable<ReleaseSpan> spans) => string.Join('|', spans.OrderBy(s => s.Start).Select(s => text.Substring(s.Start, s.Length)));
        Assert.Equal((inOthers, shared, theirs), (Words(finds.InOthersNames.Select(f => f.Span).Distinct()), Words(finds.Shared), Words(ReleaseSpanFinder.Merge(finds.Theirs))));
        Assert.All(finds.InOthersNames, f => Assert.Null(f.Span.Replacement));
        Assert.All(finds.Shared, s => Assert.Null(s.Replacement));
        Assert.All(finds.Theirs, s => Assert.Equal("A.B.", s.Replacement));
    }

    private static bool IsMarias(string word) => word.Split('-').Any(part => part.ToUpperInvariant() is "MARIA" or "GARCIA" or "LUIS" or "LOPEZ");

    /// <summary>
    /// A child can have the father's name as a middle name that is not on file, and a victim a second surname: what reads as somebody else's whole
    /// name is then a part of theirs.
    /// </summary>
    [Theory]
    [InlineData("Luis John Garcia ran.")]
    [InlineData("LUIS JOHN GARCIA RAN.")]
    [InlineData("luis john garcia ran.")]
    [InlineData("Luis\nJohn Garcia ran.")]
    [InlineData("L. John Garcia ran.")]
    [InlineData("L.John Garcia ran.")]
    [InlineData("Luis E John Garcia ran.")]
    [InlineData("Luis Pablo John Garcia ran.")]
    [InlineData("Luis Pablo Jose John Garcia ran.")]
    [InlineData("luis pablo john garcia ran.")]
    [InlineData("Luis del John Garcia ran.")]
    [InlineData("Luis \"JJ\" John Garcia ran.")]
    [InlineData("Luis 'JJ' John Garcia ran.")]
    [InlineData("Luis (JJ) John Garcia ran.")]
    [InlineData("Luis aka John Garcia ran.")]
    [InlineData("Garcia-Lopez John Garcia ran.")]
    [InlineData("John Garcia Lopez ran.")]
    [InlineData("John Garcia Lopez2 ran.")]
    [InlineData("12/01/26Luis John Garcia ran.")]
    [InlineData("Luis2 John Garcia ran.")]
    [InlineData("LUIS2 JOHN GARCIA RAN.")]
    [InlineData("Luis2 Pablo John Garcia ran.")]
    [InlineData("Luis2-John Garcia ran.")]
    [InlineData("Luis 2John Garcia ran.")]
    [InlineData("John Garcia 2Lopez ran.")]
    [InlineData("John Garcia2 Lopez ran.")]
    [InlineData("John Garcia2Lopez ran.")]
    [InlineData("John Garcia2, also known as Luis, ran.")]
    [InlineData("Luis (2John Garcia2) ran.")]
    [InlineData("John Garcia Lopez's car.")]
    [InlineData("John Garcia de Lopez ran.")]
    [InlineData("John Garcia Perez Lopez ran.")]
    [InlineData("John Garcia\nLopez ran.")]
    [InlineData("John Garcia L. ran.")]
    [InlineData("John Garcia Maria ran.")]
    [InlineData("Luis y John Garcia ran.")]
    [InlineData("John Garcia y Lopez ran.")]
    [InlineData("John Garcia e Lopez ran.")]
    [InlineData("John Garcia\u2011Lopez ran.")]
    [InlineData("John Garcia\u2013Lopez ran.")]
    [InlineData("John Garcia - Lopez ran.")]
    [InlineData("John Garcia/Lopez ran.")]
    [InlineData("John Garcia (Lopez) ran.")]
    [InlineData("John Garcia (n\u00E9e Lopez) ran.")]
    [InlineData("John Garcia St. Lopez ran.")]
    [InlineData("John Garcia, also known as Luis, ran.")]
    [InlineData("JOHN GARCIA A. RAN.")]
    [InlineData("JOHN GARCIA A LOPEZ RAN.")]
    [InlineData("John Garcia L ran.")]
    [InlineData("Luis\u2011John Garcia ran.")]
    [InlineData("Luis\u2013John Garcia ran.")]
    [InlineData("Luis\u00ADJohn Garcia ran.")]
    [InlineData("Luis\u200B John Garcia ran.")]
    [InlineData("Luis\u00B2 John Garcia ran.")]
    [InlineData("Luis-\nJohn Garcia ran.")]
    [InlineData("Luis/John Garcia ran.")]
    [InlineData("Luis a/k/a John Garcia ran.")]
    [InlineData("Luis A.K.A. John Garcia ran.")]
    [InlineData("Luis, aka John Garcia, ran.")]
    [InlineData("Luis Pablo, also known as \"John Garcia\", ran.")]
    [InlineData("Luis goes by the name of John Garcia.")]
    [InlineData("Luis St. John Garcia ran.")]
    [InlineData("Luis (John Garcia) ran.")]
    [InlineData("Luis [JJ] John Garcia ran.")]
    public void A_name_beside_a_word_of_a_protected_persons_is_nobody_elses(string text)
    {
        var finds = ReleaseSpanFinder.FindNames(text, Texas, MariaGarcia, ["John Garcia"], IsMarias).Settled();

        Assert.Empty(finds.InOthersNames);
        Assert.Contains(finds.Shared.Concat(finds.Theirs), s => text.Substring(s.Start, s.Length).StartsWith("garcia", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A first name that is also an ordinary word: "chase Garcia" says what was done to her. Capitals tell which, and in a text that has only capitals, or
    /// none, nothing does; a city or a month begins with one all the same.
    /// </summary>
    [Theory]
    [InlineData("He began to chase Garcia down the street.", false)]
    [InlineData("HE BEGAN TO CHASE GARCIA DOWN THE STREET.", false)]
    [InlineData("he began to chase garcia down the street.", false)]
    [InlineData("Chase garcia ran.", false)]
    [InlineData("WILL GARCIA CALL?", false)]
    [InlineData("It was in the van Garcia owns.", false)]
    [InlineData("IT WAS IN THE VAN GARCIA OWNS.", false)]
    [InlineData("Then Van Garcia ran.", true)]
    [InlineData("In May Garcia moved out.", false)]
    [InlineData("While in Austin Garcia was struck.", false)]
    [InlineData("WHILE IN AUSTIN GARCIA WAS STRUCK.", false)]
    [InlineData("Chase Garcia ran.", true)]
    [InlineData("Officers saw Will Garcia run.", true)]
    [InlineData("Then Austin Garcia ran.", true)]
    [InlineData("AUSTIN GARCIA RAN.", true)]
    [InlineData("austin garcia ran.", true)]
    // With a figure typed onto it: a call sign, a day's month, a measure or a list's number.
    [InlineData("I advised Unit 4Will Garcia was hurt.", false)]
    [InlineData("In 2026Austin Garcia was struck.", false)]
    [InlineData("12/01/26Austin Garcia ran.", false)]
    [InlineData("On 12May Garcia was struck.", false)]
    [InlineData("On 10-12May Garcia was struck.", false)]
    [InlineData("On 5/12May Garcia was struck.", false)]
    [InlineData("12/01/26May Garcia ran.", false)]
    [InlineData("He waited 15min Garcia left.", false)]
    [InlineData("HE WAITED 15MIN GARCIA LEFT.", false)]
    [InlineData("He waited 15Min Garcia left.", false)]
    public void A_first_name_that_is_an_ordinary_word_is_told_from_one(string text, bool isName)
    {
        var finds = ReleaseSpanFinder.FindNames(text, Texas, MariaGarcia, ["Chase Garcia", "Will Garcia", "May Garcia", "Austin Garcia", "Van Garcia", "Min Garcia"], IsMarias).Settled();

        Assert.Equal(isName ? (1, 0) : (0, 1), (finds.InOthersNames.Count, finds.Shared.Count));
    }

    /// <summary>A figure behind a name that ends in a month can be a day or a year.</summary>
    [Fact]
    public void A_whole_name_that_ends_in_a_month_has_no_figure_typed_onto_it()
    {
        var finds = ReleaseSpanFinder.FindNames("I met Ann June2, then Ann June.", Texas, [new("June", false, null, IsShared: true)], ["Ann June"], word => word == "June").Settled();

        Assert.Equal((1, 1), (finds.InOthersNames.Count, finds.Shared.Count));
        Assert.Equal("I met Ann ".Length, finds.Shared[0].Start);
    }

    /// <summary>"Michael Garcia" in "John Michael Garcia" is the father, not his son.</summary>
    [Fact]
    public void A_whole_name_inside_a_longer_one_that_is_known_is_not_found()
    {
        var finds = ReleaseSpanFinder.FindNames("John Michael Garcia ran from Michael Garcia.", Texas, MariaGarcia, ["Michael Garcia", "John Michael Garcia"], IsMarias).Settled();

        Assert.Equal(["John Michael Garcia", "Michael Garcia"], finds.InOthersNames.Select(f => Assert.Single(f.Names).Name));
    }

    /// <summary>
    /// A victim's names on both sides of a comma or a full stop, each in somebody else's name: neither is hers. What is left of such a find by itself is hers,
    /// but for a word that somebody else has too.
    /// </summary>
    [Theory]
    [InlineData("I met John Garcia. Maria Reyes called.", "Garcia|Garcia|Maria|Maria", "", "")]
    [InlineData("I met John Garcia. Maria called.", "Garcia|Garcia", "", "Maria")]
    [InlineData("I met Garcia. Maria Reyes called.", "Maria|Maria", "Garcia", "")]
    [InlineData("I met John Garcia2. Maria called.", "Garcia", "", "Maria")]
    [InlineData("I met John Garcia2, Maria called.", "Garcia", "", "Maria")]
    [InlineData("I met John Garcia, 2Maria called.", "Garcia", "", "Maria")]
    [InlineData("I met Garcia, 2Maria called.", "", "Garcia", "Maria")]
    public void A_find_that_is_partly_in_somebody_elses_name_is_cut(string text, string inOthers, string shared, string theirs)
    {
        var finds = ReleaseSpanFinder.FindNames(text, Texas, MariaGarcia, ["John Garcia", "Maria Reyes"], IsMarias).Settled();

        string Words(IEnumerable<ReleaseSpan> spans) => string.Join('|', spans.OrderBy(s => s.Start).Select(s => text.Substring(s.Start, s.Length).TrimEnd('.')));
        Assert.Equal((inOthers, shared, theirs), (Words(finds.InOthersNames.Select(f => f.Span)), Words(ReleaseSpanFinder.Merge(finds.Shared)), Words(ReleaseSpanFinder.Merge(finds.Theirs))));
    }

    /// <summary>Each find is compared with the names beside it, not with every name of the text: that took minutes for this one.</summary>
    [Fact]
    public async Task A_long_text_with_a_name_on_every_line_is_read_in_no_time()
    {
        var text = string.Concat(Enumerable.Repeat("John Garcia struck Maria Garcia. ", 60_000));

        var finds = await Task.Run(() => ReleaseSpanFinder.FindNames(text, Texas, MariaGarcia, ["John Garcia"], IsMarias).Settled()).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(60_000, finds.InOthersNames.Count);
    }

    /// <summary>A victim's name inside a longer one is the longer one's; what is nobody else's is found as ever, and the names say whose it was.</summary>
    [Fact]
    public void A_whole_name_inside_a_longer_one_is_the_other_persons()
    {
        var finds = ReleaseSpanFinder.FindNames("Jose Maria Garcia ran from Maria Garcia.", Texas, MariaGarcia, ["Jose Maria Garcia", "Somebody Else"], IsMarias).Settled();

        Assert.All(finds.InOthersNames, f => Assert.Equal([new ReleaseWholeName(0, 17, "Jose Maria Garcia")], f.Names));
        Assert.Equal([(5, 17), (11, 17), (5, 10)], finds.InOthersNames.Select(f => (f.Span.Start, f.Span.End)).OrderByDescending(f => f.End).ThenBy(f => f.Start));
        Assert.All(finds.Theirs, s => Assert.True(s.Start >= 27));
        Assert.Equal("Jose [Withheld: Gov't Code 552.101] ran from [A.B.]", ReleaseSpanFinder.Apply("Jose Maria Garcia ran from Maria Garcia.",
            ReleaseSpanFinder.Merge([.. finds.Theirs, .. finds.Shared, .. finds.InOthersNames.Select(f => f.Span)]), Cite));
    }

    [Fact]
    public void Overlapping_spans_merge_and_keep_the_mandatory_reason()
    {
        var merged = ReleaseSpanFinder.Merge([
            new ReleaseSpan(10, 5, ReleaseReasons.TexasLawEnforcementInterference, null, Mandatory: false),
            new ReleaseSpan(12, 8, ReleaseReasons.TexasProtected, null, Mandatory: true),
            new ReleaseSpan(30, 3, ReleaseReasons.Privacy, null, Mandatory: false),
        ]);

        Assert.Equal(2, merged.Count);
        Assert.Equal((10, 10, ReleaseReasons.TexasProtected, true), (merged[0].Start, merged[0].Length, merged[0].ReasonCode, merged[0].Mandatory));
    }

    [Fact]
    public void Outside_texas_the_neutral_codes_and_no_statute_are_used()
    {
        var state = new StateProfile("OK");
        var text = "SSN 123-45-6789.";
        var redacted = ReleaseSpanFinder.Apply(text, ReleaseSpanFinder.Find(text, state, [], []),
            code => ReleaseReasons.Find(state, code)!.PrintedCitation);

        Assert.Equal("SSN [Withheld: Confidential identifier].", redacted);
        Assert.All(ReleaseReasons.For(state), r => Assert.DoesNotContain("552", r.PrintedCitation + r.Label));
    }

    [Fact]
    public void A_recorded_phone_is_found_written_locally_with_a_slash_or_without_its_country_code()
    {
        var terms = new ProtectedTerm[] { new("(512) 555-0147", true, null), new("1-713-555-0199", true, null) };

        foreach (var written in new[] { "555-0147", "512/555-0147", "713-555-0199", "(713) 555 0199" })
            Assert.DoesNotContain(written.Replace(" ", "").Replace("-", "")[^4..], Redact($"Reached at {written} later.", terms));
    }

    [Fact]
    public void A_street_line_name_with_an_apostrophe_and_a_hyphenated_name_are_found_in_their_other_written_forms()
    {
        var terms = new ProtectedTerm[] { new("4418 Larkspur Ln.", false, null), new("O'Brien", false, null), new("Garcia-Lopez", false, null) };
        var redacted = Redact("She lives at 4418 Larkspur Ln, near O\u2019Brien's shop. Ms. Garcia arrived with Ms. Lopez.", terms);

        Assert.DoesNotContain("Larkspur", redacted);
        Assert.DoesNotContain("Brien", redacted);
        Assert.DoesNotContain("Garcia", redacted);
        Assert.DoesNotContain("Lopez", redacted);
    }

    [Fact]
    public void A_social_security_or_card_number_written_with_dots_or_double_spaces_is_found()
    {
        var redacted = Redact("SSN 123.45.6789, card 4111.1111.1111.1111 and 4111  1111  1111  1111.", identifiers: [("123-45-6789", ReleaseSpanKind.SocialSecurity)]);

        Assert.DoesNotContain("6789", redacted);
        Assert.DoesNotContain("1111", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.147]", redacted);
        Assert.Contains("[Withheld: Gov't Code 552.136]", redacted);
    }

    [Fact]
    public void Only_the_texas_codes_the_statute_lets_an_agency_use_without_a_ruling_skip_one()
    {
        // 552.130(c), 552.136(c), 552.138(c), 552.147(b), 552.1175(f): "without the necessity of requesting a decision".
        // 552.137 has none.
        string[] noRuling = [ReleaseReasons.TexasMotorVehicle, ReleaseReasons.TexasCard, ReleaseReasons.TexasShelter, ReleaseReasons.TexasSocialSecurity,
            ReleaseReasons.TexasPeaceOfficer];
        foreach (var reason in ReleaseReasons.For(Texas).Where(r => !r.IsSystem))
            Assert.Equal(!noRuling.Contains(reason.Code), reason.NeedsRuling);
        Assert.True(ReleaseReasons.Find(Texas, ReleaseReasons.TexasEmail)!.NeedsRuling);
    }

    [Theory]
    [InlineData("Ref 10000000. 4111 1111 1111 1111")]
    [InlineData("Ref 10000000 4111 1111 1111 1111")]
    [InlineData("Case 260001  4111-1111-1111-1111")]
    public void A_card_number_after_another_number_is_withheld_whole(string text)
    {
        var redacted = Redact(text);

        Assert.DoesNotContain("4111", redacted);
        Assert.DoesNotContain("1111", redacted);
    }

    [Fact]
    public void A_social_security_number_written_with_double_spaces_is_found_by_its_pattern()
    {
        Assert.DoesNotContain("6789", Redact("SSN 123  45  6789 on file."));
    }

    /// <summary>A word processor turns a typed hyphen into a dash, and a form or a PDF pastes spaces and hyphens of its own.</summary>
    [Theory]
    [InlineData("123\u201345\u20136789")] // en dash
    [InlineData("123 \u2013 45 \u2013 6789")] // as Word writes "123 - 45 - 6789"
    [InlineData("123 - 45 - 6789")]
    [InlineData("123\u201445\u20146789")] // em dash, from "123--45--6789"
    [InlineData("123\u201145\u20116789")] // a hyphen that does not break
    [InlineData("123\u201245\u20126789")] // figure dash
    [InlineData("123\u221245\u22126789")] // minus sign
    [InlineData("123\u00AD45\u00AD6789")] // a hyphen nobody sees
    [InlineData("123\u00A045\u00A06789")] // a space that does not break
    [InlineData("123-45\u20136789")]
    public void A_social_security_number_nobody_recorded_is_found_with_any_dash_in_it(string written) =>
        Assert.Equal("SSN [Withheld: Gov't Code 552.147] on file.", Redact($"SSN {written} on file."));

    [Theory]
    [InlineData("26\u2013000123")] // a case number
    [InlineData("512\u2013555\u20130147")] // a telephone number
    [InlineData("1123\u201345\u20136789")]
    [InlineData("123\u201345\u201367890")]
    [InlineData("123 -- 45 -- 6789")]
    [InlineData("26-00345 - 1430 hours")] // a case number and a time
    [InlineData("10234 \u2013 2230")]
    [InlineData("75201 - 2014")]
    [InlineData("214 - 100345")]
    [InlineData("2024\u20132026")]
    public void Another_number_with_a_dash_in_it_is_not_taken_for_a_social_security_number(string written) =>
        Assert.Equal($"See {written} there.", Redact($"See {written} there."));
}

/// <summary>
/// The client's <c>mergeSpans</c> (<c>web/src/features/release/copyText.ts</c>) mirrors <see cref="ReleaseSpanFinder.Merge"/>. Both
/// test projects read the same cases, <c>web/src/features/release/spanMergeCases.json</c>, so the client's expectations are
/// the server's output and not a second hand-written copy.
/// </summary>
public sealed class ReleaseSpanMergeSharedCasesTests
{
    private sealed record Case(string Name, List<Row> Input, List<Row> Expected);
    private sealed record Row(int Start, int Length, string ReasonCode, string? Replacement, bool Mandatory);

    private static string FixturePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "web", "src", "features", "release", "spanMergeCases.json");
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException("web/src/features/release/spanMergeCases.json");
    }

    [Fact]
    public void The_servers_merge_gives_what_the_shared_cases_say_and_the_client_expects()
    {
        var cases = System.Text.Json.JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(FixturePath()),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.NotEmpty(cases);
        foreach (var c in cases)
        {
            var merged = ReleaseSpanFinder.Merge(c.Input.Select(r => new ReleaseSpan(r.Start, r.Length, r.ReasonCode, r.Replacement, r.Mandatory)))
                .Select(m => new Row(m.Start, m.Length, m.ReasonCode, m.Replacement, m.Mandatory));
            Assert.True(c.Expected.SequenceEqual(merged), c.Name);
        }
    }
}
