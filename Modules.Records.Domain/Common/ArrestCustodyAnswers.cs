namespace Modules.Records.Domain.Common;

/// <summary>
/// Where the arrested person went (post-MVP item 5, D11 of <c>Documents/specs/arrest-to-court.md</c>). One answer per arrest, from a
/// fixed list and not a picklist, because the message that tells a jail of an arrest reads it (roadmap 1G.0, D26). An emergency
/// detention is not an arrest and is not on it.
/// </summary>
public static class ArrestCustodyAnswers
{
    public const string Jail = "Jail";
    public const string CitedAndReleased = "CitedAndReleased";
    public const string ReleasedWithoutCharges = "ReleasedWithoutCharges";
    public const string Hospital = "Hospital";
    public const string OtherAgency = "OtherAgency";

    public const int MaxLength = 30;

    public static readonly IReadOnlyList<(string Code, string Label)> All =
    [
        (Jail,                   "Taken to jail"),
        (CitedAndReleased,       "Cited and released"),
        (ReleasedWithoutCharges, "Released without charges"),
        (Hospital,               "Held at a hospital"),
        (OtherAgency,            "Turned over to another agency"),
    ];

    /// <summary>The answers under which the agency still holds the person, until they are released: those its clocks run for.</summary>
    public static readonly IReadOnlyList<string> Holding = [Jail, Hospital];

    public static bool IsKnown(string? code) => All.Any(a => a.Code == code);

    public static string Label(string code) => All.FirstOrDefault(a => a.Code == code).Label ?? code;

    /// <summary>
    /// What is asked under each answer, beside what is asked of every arrest (<see cref="ArrestCustodyFields.Always"/>). A person
    /// cited and released has no jail; one taken to a hospital first and to jail after has both the medical release and the jail.
    /// </summary>
    public static IReadOnlyList<string> FieldsOf(string code) => code switch
    {
        Jail =>
        [
            ArrestCustodyFields.Facility, ArrestCustodyFields.BookedAt, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.MagistrateAt,
            ArrestCustodyFields.MagistrateName, ArrestCustodyFields.ProbableCauseAt, ArrestCustodyFields.ReleasedAt, ArrestCustodyFields.ReleaseMethod,
        ],
        Hospital =>
        [
            ArrestCustodyFields.Place, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.MagistrateAt, ArrestCustodyFields.MagistrateName,
            ArrestCustodyFields.ProbableCauseAt, ArrestCustodyFields.ReleasedAt, ArrestCustodyFields.ReleaseMethod,
        ],
        OtherAgency => [ArrestCustodyFields.Place, ArrestCustodyFields.ReleasedAt],
        CitedAndReleased or ReleasedWithoutCharges => [ArrestCustodyFields.ReleasedAt],
        _ => [],
    };
}

/// <summary>The parts of a custody record, by the names a refusal and the screens' field list share.</summary>
public static class ArrestCustodyFields
{
    public const string Answer = "answer";
    public const string Facility = "facility";
    public const string Place = "place";
    public const string BookedAt = "booked-at";
    public const string MedicalReleaseAt = "medical-release-at";
    public const string MagistrateAt = "magistrate-at";
    public const string MagistrateName = "magistrate-name";
    public const string ProbableCauseAt = "probable-cause-at";
    public const string ReleasedAt = "released-at";
    public const string ReleaseMethod = "release-method";
    public const string Affidavit = "affidavit";
    public const string ForeignNational = "foreign-national";
    public const string Country = "country";
    public const string ConsularRightsAt = "consular-rights-at";
    public const string ConsulateToldAt = "consulate-told-at";

    /// <summary>Asked under every answer.</summary>
    public static readonly IReadOnlyList<string> Always = [Affidavit, ForeignNational, Country, ConsularRightsAt, ConsulateToldAt];

    /// <summary>
    /// What the audit log and the event call the field. The parts asked of a foreign national share one name: only a foreign national has
    /// a country or a consulate to tell, so naming those would say what the person is.
    /// </summary>
    public static string ChangeLabel(string field) =>
        field is ForeignNational or Country or ConsularRightsAt or ConsulateToldAt ? "Nationality and consulate" : Label(field);

    /// <summary>What a person reads for the field, in a refusal and on the arrest report.</summary>
    public static string Label(string field) => field switch
    {
        Answer => "Where the person went",
        Facility => "Jail",
        Place => "Hospital or agency",
        BookedAt => "Booked at",
        MedicalReleaseAt => "Medical release",
        MagistrateAt => "Seen by a magistrate",
        MagistrateName => "Magistrate",
        ProbableCauseAt => "Probable cause found",
        ReleasedAt => "Released at",
        ReleaseMethod => "How released",
        Affidavit => "Probable cause affidavit",
        ForeignNational => "Foreign national",
        Country => "Country",
        ConsularRightsAt => "Told of the consulate",
        ConsulateToldAt => "Consulate told",
        _ => field,
    };
}
