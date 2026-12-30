namespace Modules.Records.Domain.Common;

/// <summary>
/// How an order kind's date is worked out from the day the order was received (decision D9).
/// </summary>
/// <param name="Days">The count the law gives; null where the law on file gives none, and the agency's target applies.</param>
/// <param name="BusinessDays">True when <paramref name="Days"/> are business days, counted Monday to Friday (D9).</param>
/// <param name="Basis">The provision the count comes from, as shown beside the date; null with no count.</param>
/// <param name="NoticeDays">
/// Calendar days to tell the court that the order does not identify the records, or that the agency holds none, where the
/// law sets them (Texas juvenile sealing: 30, Family Code 58.259(d), (e)); otherwise null.
/// </param>
public sealed record CourtOrderDateRule(int? Days, bool BusinessDays, string? Basis, int? NoticeDays = null)
{
    /// <summary>No count on file: the date is the agency's target and is labelled so.</summary>
    public static CourtOrderDateRule AgencyTarget { get; } = new(null, false, null);

    public bool IsStatutory => Days is not null;
}

/// <summary>
/// A kind of court order an agency in a state can log (decision D3): what it is called, what it does, the law printed
/// beside it, and how its date is counted. A generic kind cites no statute, so the clerk types the authority the order
/// itself cites.
/// </summary>
/// <param name="Code">Stable code stored on the order (<c>TX-EXPUNCTION</c>, <c>REMOVE</c>).</param>
/// <param name="Effect">One of <see cref="CourtOrders.Effects"/>.</param>
/// <param name="Authority">The law the kind rests on, as shown and printed; null for a generic kind.</param>
/// <param name="ReturnOnlyHelp">For a Remove kind: which orders do not allow obliteration, as help text; null where nothing is on file.</param>
/// <param name="JuvenileNote">
/// Where the state's law says this kind does not reach a juvenile's records (Texas: Family Code 58.265 for an expunction
/// under ch. 55A), the warning a line on a record whose subject was under the adult criminal age at the time carries, and
/// why that line needs the adviser's instruction (D12), whatever its disposition: a retained or obliterated line's own note
/// does not stand for it. Null for every other kind: it warns and records, never refuses, because the system cannot know
/// which law applies to the record.
/// </param>
/// <param name="ReachesPersonNote">
/// Where the kind's law reaches every record of the person rather than the matters the order lists (Texas juvenile sealing:
/// Family Code 58.259(a)(3)), what is said beside its candidates (D8); null otherwise.
/// </param>
/// <param name="ExemptHelp">For a Seal kind: which records the state's law leaves out of sealing, as help text beside <c>Exempt</c> (D16); null where nothing is on file.</param>
/// <param name="Inspectors">For an Inspect kind: whom such an order can let see sealed records (B12); null for every other kind.</param>
/// <param name="OwesLetters">
/// Which of <see cref="CourtOrders.LetterKinds"/> the kind's law asks for (D10), each where it fits how the order ended; null where no law is on file.
/// </param>
public sealed record CourtOrderKind(
    string Code, string Label, string Effect, string? Authority, CourtOrderDateRule DateRule, string? ReturnOnlyHelp = null,
    string? JuvenileNote = null, string? ReachesPersonNote = null, string? ExemptHelp = null, IReadOnlyList<CourtOrderInspectorKind>? Inspectors = null,
    IReadOnlyList<string>? OwesLetters = null)
{
    /// <summary>True when the clerk must type the authority the order cites.</summary>
    public bool NeedsAuthority => Authority is null;

    /// <summary>The kind of inspector with <paramref name="code"/> among those this kind of order can name, or null.</summary>
    public CourtOrderInspectorKind? FindInspector(string? code) => code is null ? null : Inspectors?.FirstOrDefault(i => i.Code == code);
}

/// <summary>
/// Whom an inspection order lets see sealed records (D19, amendment B12): the order records which kind of inspector it names, because what is printed for
/// them follows from it. A print for somebody who is not a criminal justice agency leaves out what the law keeps from such a person.
/// </summary>
/// <param name="Code">Stable code stored on the order.</param>
/// <param name="Label">As the entry form offers it, with the provision where the state's law names the kind.</param>
/// <param name="IsCriminalJustice">A prosecutor, a court or a state department acting for criminal justice: the record is printed for them whole.</param>
public sealed record CourtOrderInspectorKind(string Code, string Label, bool IsCriminalJustice);

/// <summary>
/// The order kinds by state (decision D3, D33). Every state has the generic kinds, the one that lets a named person inspect sealed records among them
/// (D19). Texas adds the kinds its statutes
/// define, read from the statute text on 2026-11-29 (tcss.legis.texas.gov: CR.55A, GV.411, FA.58); an agency in
/// another state never sees them, or a Texas statute cited for it.
/// </summary>
public static class CourtOrderKinds
{
    public const string GenericRemove = "REMOVE";
    public const string GenericRemoveIdentity = "REMOVE-IDENTITY";
    public const string GenericRestrict = "RESTRICT";
    public const string GenericSeal = "SEAL";
    public const string GenericInspect = "INSPECT";

    public const string TexasExpunction = "TX-EXPUNCTION";
    public const string TexasExpunctionIdentity = "TX-EXPUNCTION-IDENTITY";
    public const string TexasNondisclosure = "TX-NONDISCLOSURE";
    public const string TexasJuvenileSealing = "TX-JUVENILE-SEALING";
    public const string TexasJuvenileDestruction = "TX-JUVENILE-DESTRUCTION";
    public const string TexasJuvenileInspection = "TX-JUVENILE-INSPECTION";

    // ---- Whom an inspection order names (B12) ----

    /// <summary>Any state: somebody who is not a criminal justice agency.</summary>
    public const string PrivateInspector = "PrivatePerson";
    /// <summary>Any state: a court, a prosecutor or another criminal justice agency.</summary>
    public const string CriminalJusticeInspector = "CriminalJusticeAgency";
    /// <summary>Texas: a person named in the order, on the petition of the person the records are about (Family Code 58.260(a)(1)).</summary>
    public const string TexasNamedPerson = "NamedPerson";
    /// <summary>Texas: a prosecutor, for a capital prosecution or an enhancement under Penal Code 12.42 (58.260(a)(2)).</summary>
    public const string TexasProsecutor = "Prosecutor";
    /// <summary>Texas: a court, the Department of Criminal Justice or the Juvenile Justice Department, for art. 62.007(e) (58.260(a)(3)).</summary>
    public const string TexasCourtOrDepartment = "CourtOrDepartment";

    /// <summary>Texas: an agency seals not later than 30 business days after receiving the order from DPS (Gov't Code 411.075(d)).</summary>
    public const int TexasNondisclosureBusinessDays = 30;
    /// <summary>Texas: a law enforcement entity seals and verifies not later than the 61st day after receiving the order (Family Code 58.259(a)).</summary>
    public const int TexasJuvenileSealingDays = 61;
    /// <summary>Texas: cannot identify, or no records, by the 30th day after receipt (Family Code 58.259(d), (e)).</summary>
    public const int TexasJuvenileSealingNoticeDays = 30;

    /// <summary>
    /// D12, read from the statute text on 2026-11-29: Family Code 58.265 puts a juvenile's records out of reach of an
    /// expunction order, and art. 45A.463 (a child's fine-only offense) is a separate expunction route.
    /// </summary>
    public const string TexasExpunctionJuvenileNote =
        "Juvenile records are not subject to expunction under ch. 55A (Family Code 58.265). An order under another statute, "
        + "such as art. 45A.463 for a child's fine-only offense, is logged as an order to destroy records, citing it; a juvenile "
        + "court's order is a sealing or destruction order. The person this record concerns was under the adult criminal age at "
        + "the time: type the adviser's instruction.";

    /// <summary>
    /// B5, read from the statute text on 2026-12-24: Family Code 58.259(a)(3) has a law enforcement entity seal "all records relating to the person", and
    /// 58.251 calls a record "any documentation related to a juvenile matter". No legal adviser has read this text.
    /// </summary>
    public const string TexasJuvenileSealingReachNote =
        "This order reaches the records relating to the person's juvenile matters, not only the conduct it lists (Family Code sec. "
        + "58.259(a)(3); 'record' and 'juvenile matter' are defined in sec. 58.251). Whether a record on which the person is only a "
        + "victim or a witness, a record from after the person became an adult, or a citation heard in a municipal or justice court is "
        + "one of them is for the agency's legal adviser.";

    /// <summary>B15, read from the statute text on 2026-12-24: the three kinds of record that Family Code 58.252 leaves out of sealing.</summary>
    public const string TexasJuvenileSealingExemptHelp =
        "Family Code sec. 58.252 exempts three kinds of record: gang records kept under Code of Criminal Procedure ch. 67, sex offender "
        + "registration records kept under ch. 62, and records the Texas Juvenile Justice Department holds for statistics and research. "
        + "An arrest or an offense report is none of them. Say which of the three this record is.";

    private static readonly IReadOnlyList<CourtOrderKind> Generic =
    [
        new(GenericRemove, "Order to destroy records", CourtOrders.Remove, null, CourtOrderDateRule.AgencyTarget),
        new(GenericRemoveIdentity, "Order to remove a wrongly named person", CourtOrders.ReIdentify, null, CourtOrderDateRule.AgencyTarget),
        new(GenericRestrict, "Order restricting disclosure to the public", CourtOrders.Restrict, null, CourtOrderDateRule.AgencyTarget),
        new(GenericSeal, "Order to seal records", CourtOrders.Seal, null, CourtOrderDateRule.AgencyTarget),
        new(GenericInspect, "Order allowing inspection of sealed records", CourtOrders.Inspect, null, CourtOrderDateRule.AgencyTarget,
            Inspectors:
            [
                new(PrivateInspector, "A person who is not a criminal justice agency", IsCriminalJustice: false),
                new(CriminalJusticeInspector, "A court, a prosecutor or another criminal justice agency", IsCriminalJustice: true),
            ]),
    ];

    private static readonly IReadOnlyList<CourtOrderKind> Texas =
    [
        // Art. 55A.353 says "on receipt" and gives no number of days, so the date is the agency's target.
        new(TexasExpunction, "Expunction order", CourtOrders.Remove, "Code of Criminal Procedure ch. 55A",
            CourtOrderDateRule.AgencyTarget,
            "Orders entered under art. 55A.202 (pardon for actual innocence) or art. 55A.203 (veterans and mental health court programs): art. 55A.353(1)(B) does not allow obliteration for them.",
            JuvenileNote: TexasExpunctionJuvenileNote,
            // Art. 55A.353(1): return the records, or where that is impracticable obliterate and notify the court.
            OwesLetters: [CourtOrders.ObliterationLetter, CourtOrders.ReturnOfRecordsLetter]),
        new(TexasExpunctionIdentity, "Expunction of identifying information (mistaken identity)", CourtOrders.ReIdentify,
            "Code of Criminal Procedure arts. 55A.006 and 55A.354", CourtOrderDateRule.AgencyTarget),
        new(TexasNondisclosure, "Order of nondisclosure", CourtOrders.Restrict, "Government Code ch. 411, subch. E-1",
            new CourtOrderDateRule(TexasNondisclosureBusinessDays, true, "Government Code sec. 411.075(d)")),
        new(TexasJuvenileSealing, "Juvenile sealing order", CourtOrders.Seal, "Family Code ch. 58, subch. C-1",
            new CourtOrderDateRule(TexasJuvenileSealingDays, false, "Family Code sec. 58.259(a)", TexasJuvenileSealingNoticeDays),
            ReachesPersonNote: TexasJuvenileSealingReachNote, ExemptHelp: TexasJuvenileSealingExemptHelp,
            // Family Code 58.259(a)(3)(B), (d) and (e).
            OwesLetters: [CourtOrders.SealingVerifiedLetter, CourtOrders.NoRecordsLetter, CourtOrders.CannotIdentifyLetter]),
        new(TexasJuvenileDestruction, "Juvenile records destruction order (no probable cause)", CourtOrders.Remove,
            "Family Code sec. 58.263", CourtOrderDateRule.AgencyTarget),
        // Family Code 58.260, as the specification's table of law has it (read from the statute text on 2026-12-24; no legal adviser has read it): the
        // three kinds of inspector of subsection (a), and the release to the petitioner of subsection (b). The section gives no number of days.
        new(TexasJuvenileInspection, "Order allowing inspection of sealed juvenile records", CourtOrders.Inspect, "Family Code sec. 58.260",
            CourtOrderDateRule.AgencyTarget,
            Inspectors:
            [
                new(TexasNamedPerson, "A person named in the order, on the petition of the person the records are about (sec. 58.260(a)(1))",
                    IsCriminalJustice: false),
                new(TexasProsecutor,
                    "A prosecutor, for a capital prosecution or an enhancement of punishment under Penal Code sec. 12.42 (sec. 58.260(a)(2))",
                    IsCriminalJustice: true),
                new(TexasCourtOrDepartment,
                    "A court, the Texas Department of Criminal Justice or the Texas Juvenile Justice Department, for Code of Criminal Procedure art. 62.007(e) (sec. 58.260(a)(3))",
                    IsCriminalJustice: true),
            ]),
    ];

    /// <summary>The kinds an agency in <paramref name="state"/> can log: its state's own first, then the generic ones.</summary>
    public static IReadOnlyList<CourtOrderKind> For(StateProfile state) =>
        state.IsTexas ? [.. Texas, .. Generic] : Generic;

    /// <summary>The kind with <paramref name="code"/> among those <paramref name="state"/> offers, or null.</summary>
    public static CourtOrderKind? Find(StateProfile state, string? code) =>
        code is null ? null : For(state).FirstOrDefault(k => k.Code == code);

    /// <summary>The codes of the kinds, of any state, whose law asks for a letter of <paramref name="letterKind"/> (<see cref="CourtOrderKind.OwesLetters"/>).</summary>
    public static IReadOnlyList<string> CodesOwing(string letterKind) =>
        [.. Texas.Concat(Generic).Where(k => k.OwesLetters?.Contains(letterKind) == true).Select(k => k.Code)];

    /// <summary>
    /// The kind an order was logged under, whatever the agency's state is now: an order keeps its kind when the agency's
    /// state setting is corrected later. Null for an unknown code.
    /// </summary>
    public static CourtOrderKind? FindAny(string? code) =>
        code is null ? null : Texas.Concat(Generic).FirstOrDefault(k => k.Code == code);
}

/// <summary>The dates of an order, worked out from the day it was received (decision D9).</summary>
public static class CourtOrderDates
{
    /// <summary>
    /// The <paramref name="days"/>th business day after <paramref name="from"/>, counting Monday to Friday and no
    /// holidays: never later than any other reading of "business day", which is the safe side for a statutory date whose
    /// statute does not define the term (Gov't Code 411.075; sec. 552.0031's definition is "for purposes of" ch. 552).
    /// </summary>
    public static DateOnly AddWeekdays(DateOnly from, int days)
    {
        var date = from;
        for (var counted = 0; counted < days;)
        {
            date = date.AddDays(1);
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                counted++;
        }
        return date;
    }

    /// <summary>The law's date for <paramref name="rule"/>, or null where the law on file gives no count.</summary>
    public static DateOnly? StatutoryDueOn(CourtOrderDateRule rule, DateOnly receivedOn) =>
        rule.Days is not { } days ? null
        : rule.BusinessDays ? AddWeekdays(receivedOn, days)
        : receivedOn.AddDays(days);

    /// <summary>The agency's target for a kind with no count on file: <paramref name="targetDays"/> calendar days after receipt.</summary>
    public static DateOnly TargetDueOn(DateOnly receivedOn, int targetDays) => receivedOn.AddDays(targetDays);

    /// <summary>The last day to tell the court the order cannot be matched or nothing is held, where the law sets one.</summary>
    public static DateOnly? NoticeDueOn(CourtOrderDateRule rule, DateOnly receivedOn) =>
        rule.NoticeDays is { } days ? receivedOn.AddDays(days) : null;
}
