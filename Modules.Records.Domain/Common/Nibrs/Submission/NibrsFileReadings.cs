using System.Globalization;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// The readings of the file that the FBI's and DPS's documents do not settle (roadmap 1.15, specification "Risks", 2), built
/// as the owner decided on 6 December 2026 ("Owner decisions", 4 and 5) and asked of DPS before 1G.3. Each is one constant
/// here, and a test in <c>NibrsFileReadingsTests</c> names it, so DPS's answer changes one line and one test.
/// </summary>
public static class NibrsFileReadings
{
    /// <summary>
    /// D2: the header's Month and Year of Submission are the reporting month the clerk prepares, on every segment, not the
    /// month the file is written in. Error 170 reads them as the month the data represents; the FBI's data element and
    /// DPS's submission notes call it "the month the submission is created". False writes the month the file is written.
    /// </summary>
    public const bool SubmissionMonthIsReportingMonth = true;

    /// <summary>
    /// D4: an accepted report that changed is sent as its delete and then the whole report again, in the same file, the
    /// delete first. False refuses a replacement, so the preparation would send the delete alone and the report in a
    /// later file.
    /// </summary>
    public const bool ReplacementInOneFile = true;

    /// <summary>
    /// D12: Texas Segments 8 and 9 take the incident's action, and a Level 1 delete removes them with the incident, so a
    /// replacement writes them again after its I. DPS publishes no delete for them. False refuses every Group A delete and
    /// replacement in the Texas format, since what the state holds (<see cref="NibrsAcceptedReport"/>) does not say whether
    /// it had Segment 8 or 9 lines. A change to a standalone Segment 9 (no Level 1 to delete) is refused either way.
    /// </summary>
    public const bool Level1DeleteRemovesTexasSegments = true;

    // D8: one form per agency, the longer where the agency's data can need it. Errors 178, 284 and 584: once an agency
    // sends the longer form it must keep sending it. DPS's T-849 and T-917 accept the long Texas forms.

    /// <summary>D8: Level 1 without DE 2A, for an agency that does not report cargo theft.</summary>
    public const int AdministrativeLength = 87;

    /// <summary>D8: Level 1 with DE 2A, for an agency that reports cargo theft (setting <c>NibrsReportsCargoTheft</c>).</summary>
    public const int AdministrativeCargoTheftLength = 88;

    /// <summary>D8: Level 2 with Bias Motivations #2 to #5 always (the short form is 0063).</summary>
    public const int OffenseLength = 71;

    /// <summary>D8: Level 3: one form.</summary>
    public const int PropertyLength = 307;

    /// <summary>D8: Level 4 with the LEOKA fields always (the short form is 0129).</summary>
    public const int VictimLength = 141;

    /// <summary>D8: Level 5 with DE 39A always (the short form is 0045).</summary>
    public const int OffenderLength = 46;

    /// <summary>Level 6: one form.</summary>
    public const int ArresteeLength = 110;

    /// <summary>Level 7: one form for a local agency (the federal line is longer).</summary>
    public const int GroupBArrestLength = 66;

    /// <summary>Level 0: one form.</summary>
    public const int ZeroReportLength = 43;

    /// <summary>D8: Texas Segment 8 in the new reporting length (T-849 also accepts 212).</summary>
    public const int TexasSegment8Length = 318;

    /// <summary>D8: Texas Segment 9 in its full length (T-917 also accepts 092).</summary>
    public const int TexasSegment9Length = 127;

    /// <summary>D9: every line, the last included, ends with a carriage return and a line feed.</summary>
    public const string LineEnding = "\r\n";

    /// <summary>
    /// D9: the file's name, <c>&lt;ORI&gt;-&lt;YYYYMM&gt;-&lt;n&gt;.txt</c>, with the reporting month and the submission's number
    /// within that month (several submissions may cover one month, D1).
    /// </summary>
    public static string FileName(string ori, int year, int month, int number)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ori);
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        return string.Create(CultureInfo.InvariantCulture, $"{ori}-{year:0000}{month:00}-{number}.txt");
    }
}
