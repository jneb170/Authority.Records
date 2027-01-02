namespace Modules.Records.Domain.Retention;

/// <summary>
/// The least Texas has a local agency's police reports kept (roadmap 1.20R, D7): Local Schedule PS, Records of Public Safety Agencies, Revised
/// Fourth Edition, effective 25 March 2019 (13 TAC sec. 7.130), of the Texas State Library and Archives Commission. Read in the commission's own
/// file on 1 January 2027; the file, the text of each series and how it maps to the bands are in
/// <c>Documents/retention/texas/1.20R-pr3-source.md</c>.
/// <para>
/// A rule counts whole years from the last thing that ended, where the schedule counts from the arrest or the citation, and 1 year stands for
/// its 6 months, so each period here is at least the schedule's. What is not here is not on file, and is kept: a report of no offense
/// (PS4150-07 has 3 years for one, but PS4150-08 counts a missing person's from the day they are found, which the system does not record),
/// an arrest or a citation with no charge, and a name, vehicle or item no record refers to, which neither local schedule lists
/// (<c>Documents/rulings/1.20R.md</c>).
/// </para>
/// </summary>
public static class TexasRetentionSchedule
{
    public const string Edition = "Local Schedule PS, Revised Fourth Edition, 25 March 2019";

    /// <summary>"Arrest reports": Class C 6 months, every other offense 75 years.</summary>
    public const string ArrestReports = "PS4125-02";

    /// <summary>"Offense investigation records", cases not cleared: until the statute of limitations has expired.</summary>
    public const string UnclearedOffenses = "PS4125-05a";

    /// <summary>"Offense investigation records", cleared by an arrest or a citation whose end in court the agency knows.</summary>
    public const string ClearedOffenses = "PS4125-05b";

    public static StateRecordsSchedule Schedule() => new(isIssued: true, Floors, OffenseBands)
    {
        KeepsUncleared = $"{UnclearedOffenses}, {Edition}",
        AsksForConclusion = $"{ClearedOffenses}, {Edition}",
        LeastPlacedBands = new Dictionary<string, RetentionBand>(StringComparer.Ordinal)
        {
            // A second degree felony and a state jail felony, each beside felonies of no degree the table gives.
            ["720"] = RetentionBand.B,
            ["90G"] = RetentionBand.C,
            // Statutory rape has no row because Texas does not report it: 11A to 11D take its place (T-203), and each is in A.
            ["36B"] = RetentionBand.A,
        },
    };

    private static readonly Dictionary<RetentionBand, RetentionFloor> Offenses = new()
    {
        [RetentionBand.A] = Floor(50, ClearedOffenses, "(4)"), // first degree and capital
        [RetentionBand.B] = Floor(10, ClearedOffenses, "(3)"), // second degree
        [RetentionBand.C] = Floor(10, ClearedOffenses, "(3)"), // third degree; the state jail felony of the band is (2), 2 years
        [RetentionBand.D] = Floor(2, ClearedOffenses, "(2)"),  // Class A and B
        [RetentionBand.E] = Floor(1, ClearedOffenses, "(1)"),  // Class C
    };

    private static readonly Dictionary<RetentionBand, RetentionFloor> Arrests = new()
    {
        [RetentionBand.A] = Floor(75, ArrestReports, "(2)"),
        [RetentionBand.B] = Floor(75, ArrestReports, "(2)"),
        [RetentionBand.C] = Floor(75, ArrestReports, "(2)"),
        [RetentionBand.D] = Floor(75, ArrestReports, "(2)"),
        [RetentionBand.E] = Floor(1, ArrestReports, "(1)"),
    };

    private static readonly Dictionary<string, IReadOnlyDictionary<string, RetentionFloor>> Floors = new()
    {
        [RetentionSeries.IncidentFamily] = ByRule(Offenses),
        [RetentionSeries.ArrestAlone] = ByRule(Arrests),
        [RetentionSeries.CitationAlone] = ByRule(Offenses),
    };

    /// <summary>
    /// The band of each NIBRS code: that of the gravest offense the DPS table puts under it (<c>Documents/dps/txucroffensecodetable.xlsx</c>,
    /// for offense code list version 20), since the schedule goes by the class of the offense, which a NIBRS code does not say. A misdemeanor
    /// whose class the table leaves open is in D, as none is graver than Class A. A code with a felony whose degree it leaves open and nothing
    /// in A (720, 90G), or with no offense in the table at all, is left out: it is in A until the agency says otherwise. The agency places 720 no
    /// lower than B, 90G no lower than C and 36B nowhere else (<see cref="StateRecordsSchedule.LeastPlacedBands"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, RetentionBand> OffenseBands { get; } = new[]
    {
        (Band: RetentionBand.A, Codes: "09A 09B 100 11A 11B 11C 11D 120 13A 13B 13C 200 210 220 23A 23B 23C 23D 23E 23F 23G 23H 240 250 " +
                                       "26A 26B 26C 26D 26E 26F 26G 270 280 290 35A 370 40A 40B 40C 510 520 64A 64B 90C 90Z"),
        (Band: RetentionBand.B, Codes: "35B 36A 90F 90J"),
        (Band: RetentionBand.C, Codes: "39D 90D"),
        (Band: RetentionBand.D, Codes: "39A 39B 39C 90B"),
    }.SelectMany(b => b.Codes.Split(' ').Select(code => (code, b.Band))).ToDictionary(b => b.code, b => b.Band, StringComparer.Ordinal);

    private static RetentionFloor Floor(int years, string item, string part) => RetentionFloor.AtLeast(years, $"{item}{part}, {Edition}", item);

    private static Dictionary<string, RetentionFloor> ByRule(Dictionary<RetentionBand, RetentionFloor> floors) =>
        floors.ToDictionary(f => f.Key.ToString(), f => f.Value, StringComparer.Ordinal);
}
