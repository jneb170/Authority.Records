namespace Modules.Records.Domain.Common;

/// <summary>
/// Where the arrested person went (post-MVP item 5, D11 of <c>Documents/specs/arrest-to-court.md</c>). One answer per arrest, from a
/// fixed list and not a picklist, because the message that tells a jail of an arrest reads it (roadmap 1G.0, D26). An emergency
/// detention is not an arrest and is not on it. A juvenile goes to other places than an adult and never to jail, so their arrest has
/// answers of its own (post-MVP item 6, <c>Documents/specs/juvenile-custody.md</c>, D3).
/// </summary>
public static class ArrestCustodyAnswers
{
    public const string Jail = "Jail";
    public const string CitedAndReleased = "CitedAndReleased";
    public const string ReleasedWithoutCharges = "ReleasedWithoutCharges";
    public const string Hospital = "Hospital";
    public const string OtherAgency = "OtherAgency";

    public const string ProcessingOffice = "ProcessingOffice";
    public const string ReleasedToAdult = "ReleasedToAdult";
    public const string JuvenileFacility = "JuvenileFacility";
    public const string School = "School";

    public const int MaxLength = 30;

    /// <summary>The answers for an adult's arrest.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> All =
    [
        (Jail,                   "Taken to jail"),
        (CitedAndReleased,       "Cited and released"),
        (ReleasedWithoutCharges, "Released without charges"),
        (Hospital,               "Held at a hospital"),
        (OtherAgency,            "Turned over to another agency"),
    ];

    /// <summary>
    /// The answers for a juvenile's: the places a person who takes a child into custody may bring them to (in Texas, Family Code
    /// 52.02(a)), and a citation in place of custody. Jail is not among them; nor is a release without charges, because a juvenile is
    /// released to someone, whatever becomes of the case (<see cref="JuvenileCaseHandlings"/>).
    /// </summary>
    public static readonly IReadOnlyList<(string Code, string Label)> ForJuvenile =
    [
        (ProcessingOffice, "At the juvenile processing office"),
        (ReleasedToAdult,  "Released to a parent or other adult"),
        (JuvenileFacility, "Taken to juvenile detention or intake"),
        (School,           "Taken to school"),
        .. All.Where(a => a.Code is Hospital or CitedAndReleased or OtherAgency),
    ];

    /// <summary>The answers under which the agency still holds the person, until they are released: those its clocks run for.</summary>
    public static readonly IReadOnlyList<string> Holding = [Jail, Hospital, ProcessingOffice];

    public static IReadOnlyList<(string Code, string Label)> For(bool juvenile) => juvenile ? ForJuvenile : All;

    public static bool IsKnown(string? code) => All.Concat(ForJuvenile).Any(a => a.Code == code);

    public static string Label(string code) => All.Concat(ForJuvenile).FirstOrDefault(a => a.Code == code).Label ?? code;

    /// <summary>
    /// What is asked under each answer, beside what is asked of every arrest (<see cref="ArrestCustodyFields.Always"/>). A person
    /// cited and released has no jail; one taken to a hospital first and to jail after has both the medical release and the jail.
    /// </summary>
    /// <param name="juvenile">A juvenile at a hospital is asked for no magistrate and no way of release: those are an adult's. And a juvenile's
    /// answer that stands on what proved to be an adult's arrest asks for no part that is a juvenile's only.</param>
    public static IReadOnlyList<string> FieldsOf(string code, bool juvenile = false) =>
        juvenile ? Fields(code, true) : [.. Fields(code, false).Except(ArrestCustodyFields.OfJuvenile)];

    private static IReadOnlyList<string> Fields(string code, bool juvenile) => code switch
    {
        Jail =>
        [
            ArrestCustodyFields.Facility, ArrestCustodyFields.BookedAt, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.MagistrateAt,
            ArrestCustodyFields.MagistrateName, ArrestCustodyFields.ProbableCauseAt, ArrestCustodyFields.ReleasedAt, ArrestCustodyFields.ReleaseMethod,
        ],
        Hospital when juvenile => [ArrestCustodyFields.Place, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.ReleasedAt],
        Hospital =>
        [
            ArrestCustodyFields.Place, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.MagistrateAt, ArrestCustodyFields.MagistrateName,
            ArrestCustodyFields.ProbableCauseAt, ArrestCustodyFields.ReleasedAt, ArrestCustodyFields.ReleaseMethod,
        ],
        OtherAgency or School => [ArrestCustodyFields.Place, ArrestCustodyFields.ReleasedAt],
        ReleasedToAdult =>
        [
            ArrestCustodyFields.ReleasedToName, ArrestCustodyFields.ReleasedToRelation, ArrestCustodyFields.ReturnPromised, ArrestCustodyFields.ReleasedAt,
        ],
        // A detention facility can ask for a hospital's release first.
        JuvenileFacility => [ArrestCustodyFields.JuvenileFacility, ArrestCustodyFields.MedicalReleaseAt, ArrestCustodyFields.ReleasedAt],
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

    // Of a juvenile only (post-MVP item 6).
    public const string ReleasedToName = "released-to-name";
    public const string ReleasedToRelation = "released-to-relation";
    public const string ReturnPromised = "return-promised";
    public const string JuvenileFacility = "juvenile-facility";
    public const string ProcessingOffice = "processing-office";
    public const string ProcessingInAt = "processing-in-at";
    public const string ProcessingOutAt = "processing-out-at";
    public const string ParentName = "parent-name";
    public const string ParentRelation = "parent-relation";
    public const string ParentToldAt = "parent-told-at";
    public const string ParentNote = "parent-note";
    public const string CourtOfficeToldAt = "court-office-told-at";
    public const string StatementWarnedAt = "statement-warned-at";
    public const string StatementWarnedBy = "statement-warned-by";
    public const string CaseHandling = "case-handling";
    public const string CaseHandledAt = "case-handled-at";

    /// <summary>Asked under every answer.</summary>
    public static readonly IReadOnlyList<string> Always = [Affidavit, ForeignNational, Country, ConsularRightsAt, ConsulateToldAt];

    /// <summary>Asked under every answer of a juvenile, beside <see cref="Always"/>.</summary>
    public static readonly IReadOnlyList<string> AlwaysOfJuvenile =
    [
        ProcessingOffice, ProcessingInAt, ProcessingOutAt, ParentName, ParentRelation, ParentToldAt, ParentNote, CourtOfficeToldAt,
        StatementWarnedAt, StatementWarnedBy, CaseHandling, CaseHandledAt,
    ];

    /// <summary>Every part a juvenile's record alone has: under one answer or under all.</summary>
    public static readonly IReadOnlyList<string> OfJuvenile =
        [ReleasedToName, ReleasedToRelation, ReturnPromised, JuvenileFacility, .. AlwaysOfJuvenile];

    public static IReadOnlyList<string> AlwaysFor(bool juvenile) => juvenile ? [.. Always, .. AlwaysOfJuvenile] : Always;

    /// <summary>
    /// What the audit log and the event call the field. The parts asked of a foreign national share one name: only a foreign national has
    /// a country or a consulate to tell, so naming those would say what the person is.
    /// </summary>
    public static string ChangeLabel(string field) =>
        field is ForeignNational or Country or ConsularRightsAt or ConsulateToldAt ? "Nationality and consulate" : Label(field);

    /// <summary>What a person reads for the field under <paramref name="answer"/>, where the answer says more than the field's own name.</summary>
    public static string Label(string field, string? answer) => (field, answer) switch
    {
        (Place, ArrestCustodyAnswers.School) => "School",
        (ReleasedAt, ArrestCustodyAnswers.JuvenileFacility) => "Handed over at",
        _ => Label(field),
    };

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
        ReleasedToName => "Released to",
        ReleasedToRelation => "Who that is",
        ReturnPromised => "Promised to bring the juvenile to court",
        JuvenileFacility => "Juvenile facility",
        ProcessingOffice => "Juvenile processing office",
        ProcessingInAt => "Brought to the processing office",
        ProcessingOutAt => "Left the processing office",
        ParentName => "Parent or guardian",
        ParentRelation => "Relation to the juvenile",
        ParentToldAt => "Parent or guardian told",
        ParentNote => "How they were told, or what was tried",
        CourtOfficeToldAt => "Juvenile court's office told",
        StatementWarnedAt => "Warned by a magistrate before a statement",
        StatementWarnedBy => "Magistrate who gave the warnings",
        CaseHandling => "What became of the case",
        CaseHandledAt => "Case handled at",
        _ => field,
    };
}

/// <summary>
/// The adult a juvenile's custody record names (post-MVP item 6, D5): fixed, because the rule reads it. A parent, a guardian and the
/// adult the child lives with are those who must be told of the custody (in Texas, Family Code 52.02(b)); a child may be released to
/// another responsible adult as well (52.02(a)(1)), which tells no parent.
/// </summary>
public static class JuvenileAdults
{
    public const string Parent = "Parent";
    public const string Guardian = "Guardian";
    public const string Custodian = "Custodian";
    public const string OtherAdult = "OtherAdult";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<(string Code, string Label)> All =
    [
        (Parent,     "Parent"),
        (Guardian,   "Guardian"),
        (Custodian,  "Adult they live with"),
        (OtherAdult, "Other responsible adult"),
    ];

    /// <summary>Those who must be told, and whom a release to them tells.</summary>
    public static readonly IReadOnlyList<string> MustBeTold = [Parent, Guardian, Custodian];

    public static string Label(string code) => All.FirstOrDefault(a => a.Code == code).Label ?? code;
}

/// <summary>
/// What became of a juvenile's case (post-MVP item 6, D7): fixed, because the referral clock stops at it. In Texas an agency that takes a
/// child into custody refers them to juvenile court by the tenth day after, or destroys what it holds about them, unless it handled the
/// case itself or gave it to a first offender program (Family Code 58.001(c)).
/// </summary>
public static class JuvenileCaseHandlings
{
    public const string Referred = "Referred";
    public const string LocalCourt = "LocalCourt";
    public const string Informal = "Informal";
    public const string FirstOffender = "FirstOffender";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<(string Code, string Label)> All =
    [
        (Referred,      "Referred to juvenile court"),
        (LocalCourt,    "Filed with a city or other local court"),
        (Informal,      "Handled by the agency, not referred"),
        (FirstOffender, "First offender program"),
    ];

    public static string Label(string code) => All.FirstOrDefault(a => a.Code == code).Label ?? code;
}
