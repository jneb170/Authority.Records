using Modules.Records.Domain.Common.Nibrs.Submission;
using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// Every segment's length and every field's positions against the <c>nibrs-ucr-reporting</c> skill's layouts
/// (<c>references/record-layouts.md</c>, figures 6-1 to 6-10, and <c>references/texas-reporting.md</c>, the Segment Level 8
/// and 9 layouts), transcribed here by hand from the skill, not from the code (roadmap 1.15, D6).
/// </summary>
public sealed class NibrsSegmentLayoutsTests
{
    private static readonly (string Field, int Start, int End)[] HeaderThroughOri =
    [
        ("Segment Length", 1, 4), ("Segment Level", 5, 5), ("Segment Action Type", 6, 6), ("Month of Submission", 7, 8),
        ("Year of Submission", 9, 12), ("City Indicator", 13, 16), ("ORI (DE 1)", 17, 25),
    ];

    private static readonly (string Field, int Start, int End)[] CommonHeader = [.. HeaderThroughOri, ("Incident Number (DE 2)", 26, 37)];

    /// <summary>
    /// A repeated field from the skill's first occurrence, stride and count, checked against its printed last occurrence;
    /// numbered from <paramref name="first"/> (Segment 8's drugs are #4 to #17, after Level 3's three).
    /// </summary>
    private static (string Field, int Start, int End)[] Group(string name, int firstStart, int length, int count, int stride, int lastStart, int first = 1)
    {
        var group = Enumerable.Range(0, count).Select(i => ($"{name} #{first + i}", firstStart + (i * stride), firstStart + (i * stride) + length - 1)).ToArray();
        Assert.Equal(lastStart, group[^1].Item2);
        return group;
    }

    private static readonly (string Field, int Start, int End)[] Level1 =
    [
        .. CommonHeader,
        ("Incident Date (DE 3)", 38, 45), ("Report Date Indicator (DE 3)", 46, 46), ("Incident Hour (DE 3)", 47, 48),
        ("Cleared Exceptionally (DE 4)", 49, 49), ("Exceptional Clearance Date (DE 5)", 50, 57),
        .. Group("Exceptional Clearance Offense Code", 58, 3, 10, 3, lastStart: 85),
    ];

    public static TheoryData<string> LayoutNames => new(Expected().Keys);

    private static Dictionary<string, (NibrsSegmentLayout Layout, char Level, int Length, (string Field, int Start, int End)[] Fields)> Expected() => new()
    {
        ["Level 0"] = (ZeroReport.Layout, '0', 43, [.. CommonHeader, ("Zero Report Month", 38, 39), ("Zero Report Year", 40, 43)]),
        ["Level 1 (0087)"] = (Administrative.Layout, '1', 87, Level1),
        ["Level 1 (0088)"] = (Administrative.CargoTheftLayout, '1', 88, [.. Level1, ("Cargo Theft (DE 2A)", 88, 88)]),
        ["Level 2"] = (Offense.Layout, '2', 71,
        [
            .. CommonHeader,
            ("UCR Offense Code (DE 6)", 38, 40), ("Offense Attempted/Completed (DE 7)", 41, 41),
            .. Group("Offender Suspected of Using (DE 8)", 42, 1, 3, 1, lastStart: 44),
            ("Location Type (DE 9)", 45, 46), ("Number of Premises Entered (DE 10)", 47, 48), ("Method of Entry (DE 11)", 49, 49),
            .. Group("Type Criminal Activity/Gang Information (DE 12)", 50, 1, 3, 1, lastStart: 52),
            .. Group("Type Weapon/Force Involved (DE 13)", 53, 2, 3, 3, lastStart: 59),
            .. Group("Automatic Weapon Indicator (DE 13)", 55, 1, 3, 3, lastStart: 61),
            .. Group("Bias Motivation (DE 8A)", 62, 2, 5, 2, lastStart: 70),
        ]),
        ["Level 3"] = (Property.Layout, '3', 307,
        [
            .. CommonHeader,
            ("Type Property Loss/Etc. (DE 14)", 38, 38),
            .. Group("Property Description (DE 15)", 39, 2, 10, 19, lastStart: 210),
            .. Group("Value of Property (DE 16)", 41, 9, 10, 19, lastStart: 212),
            .. Group("Date Recovered (DE 17)", 50, 8, 10, 19, lastStart: 221),
            ("Number of Stolen Motor Vehicles (DE 18)", 229, 230), ("Number of Recovered Motor Vehicles (DE 19)", 231, 232),
            .. Group("Suspected Drug Type (DE 20)", 233, 1, 3, 15, lastStart: 263),
            .. Group("Estimated Drug Quantity (DE 21)", 234, 12, 3, 15, lastStart: 264),
            .. Group("Type Drug Measurement (DE 22)", 246, 2, 3, 15, lastStart: 276),
        ]),
        ["Level 4"] = (Victim.Layout, '4', 141,
        [
            .. CommonHeader,
            ("Victim Sequence Number (DE 23)", 38, 40),
            .. Group("Victim Connected to UCR Offense Code (DE 24)", 41, 3, 10, 3, lastStart: 68),
            ("Type of Victim (DE 25)", 71, 71), ("Age of Victim (DE 26)", 72, 75), ("Sex of Victim (DE 27)", 76, 76),
            ("Race of Victim (DE 28)", 77, 77), ("Ethnicity of Victim (DE 29)", 78, 78), ("Resident Status of Victim (DE 30)", 79, 79),
            ("Aggravated Assault/Homicide Circumstances (DE 31) #1", 80, 81), ("Aggravated Assault/Homicide Circumstances (DE 31) #2", 82, 83),
            ("Additional Justifiable Homicide Circumstances (DE 32)", 84, 84),
            .. Group("Type Injury (DE 33)", 85, 1, 5, 1, lastStart: 89),
            .. Group("Offender Number to be Related (DE 34)", 90, 2, 10, 4, lastStart: 126),
            .. Group("Relationship of Victim to Offender (DE 35)", 92, 2, 10, 4, lastStart: 128),
            ("Type of Officer Activity/Circumstance (DE 25A)", 130, 131), ("Officer Assignment Type (DE 25B)", 132, 132),
            ("Officer ORI Other Jurisdiction (DE 25C)", 133, 141),
        ]),
        ["Level 5"] = (Offender.Layout, '5', 46,
        [
            .. CommonHeader,
            ("Offender Sequence Number (DE 36)", 38, 39), ("Age of Offender (DE 37)", 40, 43), ("Sex of Offender (DE 38)", 44, 44),
            ("Race of Offender (DE 39)", 45, 45), ("Ethnicity of Offender (DE 39A)", 46, 46),
        ]),
        ["Level 6"] = (Arrestee.Layout, '6', 110,
        [
            .. CommonHeader,
            ("Arrestee Sequence Number (DE 40)", 38, 39), ("Arrest Transaction Number (DE 41)", 40, 51), ("Arrest Date (DE 42)", 52, 59),
            ("Type of Arrest (DE 43)", 60, 60), ("Multiple Arrestee Segments Indicator (DE 44)", 61, 61),
            ("UCR Arrest Offense Code (DE 45)", 62, 64),
            ("Arrestee Was Armed With (DE 46) #1", 65, 66), ("Automatic Weapon Indicator (DE 46) #1", 67, 67),
            ("Arrestee Was Armed With (DE 46) #2", 68, 69), ("Automatic Weapon Indicator (DE 46) #2", 70, 70),
            ("Age of Arrestee (DE 47)", 71, 74), ("Sex of Arrestee (DE 48)", 75, 75), ("Race of Arrestee (DE 49)", 76, 76),
            ("Ethnicity of Arrestee (DE 50)", 77, 77), ("Resident Status of Arrestee (DE 51)", 78, 78),
            ("Disposition of Arrestee Under 18 (DE 52)", 79, 79), ("Clearance Indicator", 80, 80),
            .. Group("Clearance Offense Code", 81, 3, 10, 3, lastStart: 108),
        ]),
        ["Level 7"] = (GroupBArrest.Layout, '7', 66,
        [
            .. HeaderThroughOri,
            ("Arrest Transaction Number (DE 41)", 26, 37), ("Arrestee Sequence Number (DE 40)", 38, 39), ("Arrest Date (DE 42)", 40, 47),
            ("Type of Arrest (DE 43)", 48, 48), ("UCR Arrest Offense Code (DE 45)", 49, 51),
            ("Arrestee Was Armed With (DE 46) #1", 52, 53), ("Automatic Weapon Indicator (DE 46) #1", 54, 54),
            ("Arrestee Was Armed With (DE 46) #2", 55, 56), ("Automatic Weapon Indicator (DE 46) #2", 57, 57),
            ("Age of Arrestee (DE 47)", 58, 61), ("Sex of Arrestee (DE 48)", 62, 62), ("Race of Arrestee (DE 49)", 63, 63),
            ("Ethnicity of Arrestee (DE 50)", 64, 64), ("Resident Status of Arrestee (DE 51)", 65, 65),
            ("Disposition of Arrestee Under 18 (DE 52)", 66, 66),
        ]),
        ["Texas Level 8"] = (TexasSegment8.Layout, '8', 318,
        [
            .. CommonHeader,
            ("Incident Date", 38, 45), ("Family Violence Indicator (T2)", 46, 46),
            .. Group("Suspected Drug Type", 47, 1, 14, 15, lastStart: 242, first: 4),
            .. Group("Estimated Drug Quantity", 48, 9, 14, 15, lastStart: 243, first: 4),
            .. Group("Estimated Drug Quantity Fraction", 57, 3, 14, 15, lastStart: 252, first: 4),
            .. Group("Type Measurement", 60, 2, 14, 15, lastStart: 255, first: 4),
            ("Type of Marijuana Field/Gardens (T4)", 257, 257), ("Number of Marijuana Fields/Gardens (T5)", 258, 258),
            ("Number of Meth Labs", 259, 259), ("Number of Amphetamine Labs", 260, 260), ("Number of P2P Labs", 261, 261),
            ("Number of PCP Labs", 262, 262), ("Number of Crack Labs", 263, 263), ("Number of Other Controlled Substance Labs", 264, 264),
            .. Group("Quantity of Precursor Chemicals (T8)", 265, 7, 6, 9, lastStart: 310),
            .. Group("Type Measurement for Precursor Chemicals (T9)", 272, 2, 6, 9, lastStart: 317),
        ]),
        ["Texas Level 9"] = (TexasSegment9.Layout, '9', 127,
        [
            .. CommonHeader,
            ("Incident Date", 38, 45), ("NIBRS Victim Sequence Number", 46, 48), ("NIBRS Offender Sequence Number", 49, 50),
            .. Group("Texas Sex Offense", 51, 2, 10, 2, lastStart: 69),
            ("Arrest Transaction Number", 71, 82), ("Arrestee Sequence Number", 83, 84),
            ("Victim Age", 85, 86), ("Victim Sex", 87, 87), ("Victim Race", 88, 88), ("Victim Ethnicity", 89, 89),
            ("Offender Age", 90, 91), ("Offender Sex", 92, 92), ("Offender Race", 93, 93), ("Offender Ethnicity", 94, 94),
            ("Victim to Offender Relationship", 95, 96),
            .. Group("Offense Weapon", 97, 3, 3, 3, lastStart: 103),
            .. Group("Injury", 106, 1, 5, 1, lastStart: 110),
            ("Incident Hour", 111, 112), ("Location Type", 113, 114),
            .. Group("Influence", 115, 1, 3, 1, lastStart: 117),
            .. Group("Bias Motivation", 118, 2, 5, 2, lastStart: 126),
        ]),
    };

    [Theory]
    [MemberData(nameof(LayoutNames))]
    public void Each_layout_has_the_skill_s_level_length_and_field_positions(string name)
    {
        var (layout, level, length, fields) = Expected()[name];

        Assert.Equal(level, layout.Level);
        Assert.Equal(length, layout.Length);
        Assert.Equal(
            fields.OrderBy(f => f.Start).Select(f => $"{f.Field} {f.Start}-{f.End}"),
            layout.Fields.Select(f => $"{f.Name} {f.Start}-{f.End}"));
    }

    [Fact]
    public void Only_the_documented_blank_ranges_are_left_without_a_field()
    {
        // Level 3's 278 to 307, which its layout leaves blank. Every other position belongs to a field.
        static IEnumerable<int> Uncovered(NibrsSegmentLayout layout) =>
            Enumerable.Range(1, layout.Length).Where(p => !layout.Fields.Any(f => p >= f.Start && p <= f.End));

        foreach (var layout in new[]
                 {
                     ZeroReport.Layout, Administrative.Layout, Administrative.CargoTheftLayout, Offense.Layout, Victim.Layout,
                     Offender.Layout, Arrestee.Layout, GroupBArrest.Layout, TexasSegment8.Layout, TexasSegment9.Layout,
                 })
        {
            Assert.Empty(Uncovered(layout));
        }

        Assert.Equal(Enumerable.Range(278, 307 - 277), Uncovered(Property.Layout));
    }

    [Fact]
    public void A_layout_refuses_overlapping_or_out_of_range_fields()
    {
        var length = new NibrsField("Segment Length", 1, 4, NibrsFieldFill.Zero);
        Assert.Throws<ArgumentException>(() => new NibrsSegmentLayout("x", '1', 10, [length, new NibrsField("A", 4, 2)]));
        Assert.Throws<ArgumentException>(() => new NibrsSegmentLayout("x", '1', 10, [length, new NibrsField("A", 9, 3)]));
        Assert.Throws<ArgumentException>(() => new NibrsSegmentLayout("x", '1', 10, [length, new NibrsField("Segment Length", 5, 1)]));
    }

    [Fact]
    public void The_reader_refuses_a_line_its_layout_could_not_have_written()
    {
        var layout = Offender.Layout;
        var good = "0046" + "5" + "I" + "062026" + "    " + "TX0000000" + "26-000100   " + "01" + "25  " + "MWN";
        Assert.Equal(46, good.Length);
        Assert.Equal("25", layout.Read(good)[Offender.Age]);

        Assert.Throws<FormatException>(() => layout.Read(good[..45]));                           // short
        Assert.Throws<FormatException>(() => layout.Read(" 46" + good[3..]));                    // length not zero-filled
        Assert.Throws<FormatException>(() => layout.Read("0045" + good[4..]));                   // length disagrees
        Assert.Throws<FormatException>(() => layout.Read(good[..4] + "4" + good[5..]));          // level disagrees
        Assert.Throws<FormatException>(() => layout.Read(good[..39] + " 25 " + good[43..]));     // age not left-justified (408)
        Assert.Throws<FormatException>(() => layout.Read(good[..25] + "26 000100   " + good[37..])); // blank inside DE 2 (115)
        Assert.Throws<FormatException>(() => layout.Read(good[..37] + " 1" + good[39..]));       // sequence not zero-filled
    }
}
