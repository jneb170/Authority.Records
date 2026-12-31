using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Domain.Common;

/// <summary>US states, DC and the inhabited territories, by USPS code.</summary>
public static class UsStates
{
    public const string Texas = "TX";

    /// <summary>Value = USPS abbreviation, Label = full name.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> All =
    [
        ("AL", "Alabama"), ("AK", "Alaska"), ("AZ", "Arizona"), ("AR", "Arkansas"),
        ("CA", "California"), ("CO", "Colorado"), ("CT", "Connecticut"), ("DE", "Delaware"),
        ("FL", "Florida"), ("GA", "Georgia"), ("HI", "Hawaii"), ("ID", "Idaho"),
        ("IL", "Illinois"), ("IN", "Indiana"), ("IA", "Iowa"), ("KS", "Kansas"),
        ("KY", "Kentucky"), ("LA", "Louisiana"), ("ME", "Maine"), ("MD", "Maryland"),
        ("MA", "Massachusetts"), ("MI", "Michigan"), ("MN", "Minnesota"), ("MS", "Mississippi"),
        ("MO", "Missouri"), ("MT", "Montana"), ("NE", "Nebraska"), ("NV", "Nevada"),
        ("NH", "New Hampshire"), ("NJ", "New Jersey"), ("NM", "New Mexico"), ("NY", "New York"),
        ("NC", "North Carolina"), ("ND", "North Dakota"), ("OH", "Ohio"), ("OK", "Oklahoma"),
        ("OR", "Oregon"), ("PA", "Pennsylvania"), ("RI", "Rhode Island"), ("SC", "South Carolina"),
        ("SD", "South Dakota"), ("TN", "Tennessee"), (Texas, "Texas"), ("UT", "Utah"),
        ("VT", "Vermont"), ("VA", "Virginia"), ("WA", "Washington"), ("WV", "West Virginia"),
        ("WI", "Wisconsin"), ("WY", "Wyoming"),
        // DC and territories
        ("DC", "District of Columbia"), ("PR", "Puerto Rico"), ("GU", "Guam"),
        ("VI", "U.S. Virgin Islands"), ("AS", "American Samoa"), ("MP", "Northern Mariana Islands"),
    ];

    /// <summary>The upper-cased USPS code when <paramref name="value"/> names a known state, otherwise null.</summary>
    public static string? Normalize(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();
        return code is not null && All.Any(s => s.Code == code) ? code : null;
    }

    public static string NameOf(string code) => All.FirstOrDefault(s => s.Code == code).Name ?? code;
}

/// <summary>
/// What the system knows about the law of the state an agency works under
/// (<see cref="ConfigurationKeys.AgencyState"/>). Features built for one state's forms, code lists or
/// statutes are switched on here rather than everywhere they are used, so an agency in another state
/// never sees a Texas form or a Texas statute cited on its behalf. Values that differ between states and
/// that an agency may need to correct when its law changes are only defaults; the agency's own setting
/// wins (see <see cref="ConfigurationKeys.AdultCriminalAge"/> and
/// <see cref="ConfigurationKeys.CaseFilingDisclosureLaw"/>).
/// </summary>
public sealed record StateProfile(string Code)
{
    /// <summary>Used when no age is known for the state: the most common age of adult criminal responsibility.</summary>
    public const int CommonAdultCriminalAge = 18;

    public static StateProfile Texas { get; } = new(UsStates.Texas);

    /// <summary>
    /// Used when the agency's state could not be read (a failed lookup, or a super user with no agency):
    /// no state's forms, code lists or statutes, so a failure never shows one state's to another.
    /// </summary>
    public static StateProfile Unknown { get; } = new(string.Empty);

    public string Name => Code.Length == 0 ? "Unknown" : UsStates.NameOf(Code);

    public bool IsTexas => Code == UsStates.Texas;

    /// <summary>
    /// The Texas Uniform Traffic Citation print (TX17-4R) and the fields only that form has
    /// (<see cref="Entities.CitationTexasDetails"/>: docket and page number).
    /// </summary>
    public bool HasTexasCitationForm => IsTexas;

    /// <summary>
    /// The Texas DPS offense code list (Appendix K), its eight-digit offense codes and the Texas UCR
    /// Offense Code Table that maps them to NIBRS.
    /// </summary>
    public bool HasDpsOffenseCodeList => IsTexas;

    /// <summary>
    /// What the state supplies for finding a charge (post-MVP item 11): the shorthand its officers type, the charges that
    /// come first for a new agency, readable names and the ladders by value. Only Texas has a list
    /// (<see cref="TexasChargeSearch"/>); elsewhere none, so no Texas word or DPS code is offered there.
    /// </summary>
    public ChargeSearchProfile ChargeSearch => HasDpsOffenseCodeList ? TexasChargeSearch.Profile : ChargeSearchProfile.None;

    /// <summary>
    /// The affidavit written after an arrest (post-MVP item 12, PR 2): its title, closing words, who may give the oath and the
    /// offenses for which the magistrate is handed more. Texas has its own; every other state the neutral document, with no Texas
    /// title, citation or declaration form.
    /// </summary>
    public AffidavitRules Affidavit => IsTexas ? AffidavitRules.Texas : AffidavitRules.Neutral;

    /// <summary>
    /// The Texas DPS NIBRS addendum (roadmap 1.2): the Texas rules on NIBRS segments 1 to 7, the
    /// family violence indicator (Segment 8) and the sexual assault lines (Segment 9). Commands refuse
    /// them for other states, and the check and the report leave them out.
    /// </summary>
    public bool HasTexasNibrsAddendum => IsTexas;

    /// <summary>
    /// The NIBRS submission file the agency's state program takes (roadmap 1.15, D7): the FBI's Levels 0 to 7 with DPS's
    /// Segments 8 and 9 where the state has the Texas addendum, the FBI's flat file alone elsewhere.
    /// </summary>
    public NibrsSubmissionFormat NibrsSubmissionFormat =>
        HasTexasNibrsAddendum ? NibrsSubmissionFormat.TexasDpsFlatFile : NibrsSubmissionFormat.FbiFlatFile;

    /// <summary>
    /// The default of <see cref="ConfigurationKeys.NibrsDrugPriority"/> (roadmap 1.10N, D7): which drug types are reported
    /// first past three. Where the state has the Texas addendum P ranks third, because DPS lists synthetic narcotics such
    /// as fentanyl under P; elsewhere the national order.
    /// </summary>
    public IReadOnlyList<string> DefaultNibrsDrugPriority =>
        HasTexasNibrsAddendum ? Nibrs.NibrsDrugPriorities.Texas : Nibrs.NibrsDrugPriorities.National;

    /// <summary>
    /// Offense levels in the Texas vocabulary: the DPS level and degree codes (FX, F1, F2, F3, FS, MA,
    /// MB, MC), Class A, B and C misdemeanors and the state jail felony (Penal Code chapter 12). Other
    /// states' charges record only felony or misdemeanor until the level model is state-neutral.
    /// </summary>
    public bool HasTexasOffenseLevels => IsTexas;

    /// <summary>The offense levels a charge under this state's law may carry, in catalog order.</summary>
    public IReadOnlyList<OffenseLevel> OffenseLevels =>
        HasTexasOffenseLevels ? Common.OffenseLevels.All : [OffenseLevel.FelonyUnspecified, OffenseLevel.MisdemeanorUnspecified];

    /// <summary>True when a charge under this state's law may carry <paramref name="level"/> (see <see cref="OffenseLevels"/>).</summary>
    public bool AllowsOffenseLevel(OffenseLevel level) => OffenseLevels.Contains(level);

    /// <summary>
    /// A charge catalog seed ships for this state (<c>Documents/charges.{state}.json</c>), offered on the
    /// demo seeder. Only Texas has one.
    /// </summary>
    public bool HasChargeSeed => IsTexas;

    /// <summary>
    /// The fewest days the law allows between issuing a citation and the court appearance it sets:
    /// Texas, 10 (Transportation Code sec. 543.006(a); see
    /// <see cref="ConfigurationKeys.TexasMinimumCitationDaysToAppearance"/>). Zero where no floor is on
    /// file. <see cref="ConfigurationKeys.CitationMinimumDaysToAppearance"/> may be higher, never lower.
    /// </summary>
    public int MinimumCitationDaysToAppearance => IsTexas ? ConfigurationKeys.TexasMinimumCitationDaysToAppearance : 0;

    /// <summary>
    /// Whether the defendant's demand for an earlier hearing lifts the minimum days to the court appearance: Texas,
    /// yes (Transportation Code sec. 543.006(a), "unless the person demands an earlier hearing"). False where no such
    /// exception is on file, so the agency's own minimum still holds there and the citation page does not offer the
    /// demand.
    /// </summary>
    public bool CitationMinimumWaivedOnEarlierHearingDemand => IsTexas;

    /// <summary>
    /// Why a firearm or weapon in evidence was seized, where the state's disposal rules turn on it (roadmap 1.11, D2 and D18): in
    /// Texas an offense involving a weapon (CCP art. 18.19), an emergency detention (art. 18.191), or another basis (art. 18.17),
    /// read on the statute text on 2026-12-06. None where no state's rules are on file: such an agency records no seizure basis.
    /// Intake and a reclassification take the basis only from this list; <see cref="EvidenceDispositionLaw"/> hangs its rules on it.
    /// </summary>
    public IReadOnlyList<EvidenceSeizureBasis> EvidenceSeizureBases => IsTexas ? TexasEvidenceSeizureBases : [];

    private static readonly IReadOnlyList<EvidenceSeizureBasis> TexasEvidenceSeizureBases =
        [EvidenceSeizureBasis.WeaponOffense, EvidenceSeizureBasis.EmergencyDetention, EvidenceSeizureBasis.Other];

    /// <summary>
    /// Whether an item the agency recorded as stolen or recovered records if it came from a pawnshop (roadmap 1.11, D2): in Texas a
    /// return of such an item needs a court order (CCP art. 47.01(a), Finance Code ch. 371). False where no such rule is on file.
    /// </summary>
    public bool RecordsEvidencePawnshopFlag => IsTexas;

    /// <summary>
    /// The least the state's law has a class of evidence kept, each with its citation (roadmap 1.11, D18): no setting goes under one, and
    /// each is applied whatever is stored and whatever the item is held for. Texas, Code of Criminal Procedure art. 38.43, read on the
    /// statute text on 2026-12-06 and checked again on 2026-12-22: a sexual assault examination kit's contents not less than 40 years or
    /// until the limitation period has run, whichever is longer ((c-1)), the second half being the prosecutor's to attest (<see cref="EvidenceDispositionLaw"/>); other
    /// biological evidence until the limitation period or the sentence has run ((c)), which no count of days says. Art. 38.50, read on
    /// 2026-12-22, has the blood or urine of an intoxication case (Penal Code ch. 49) kept by how the case ends: two years or the
    /// limitation period, whichever is longer, with no charge, the sentence after a conviction, and until an acquittal or a dismissal with
    /// prejudice otherwise ((c)); it controls over art. 38.43 ((f)). None where no such law is on file.
    /// </summary>
    public IReadOnlyList<EvidenceRetentionFloor> EvidenceRetentionFloors => IsTexas ? TexasEvidenceRetentionFloors : [];

    private static readonly IReadOnlyList<EvidenceRetentionFloor> TexasEvidenceRetentionFloors =
    [
        new(EvidenceRetentionClasses.Biological, YearsFromIntake: null, "Code of Criminal Procedure art. 38.43(c), and art. 38.50(c) for the blood or urine of an intoxication case"),
        new(EvidenceRetentionClasses.SexualAssaultKit, YearsFromIntake: 40, "Code of Criminal Procedure art. 38.43(c-1)"),
    ];

    /// <summary>
    /// What the state's law asks before evidence leaves the agency, beside its floors (roadmap 1.11, D18): the ground and notices for biological
    /// evidence, the court's order for contraband, drugs and weapons, the owner's notice for unclaimed property. Null where no such law is on
    /// file: an agency there is asked for none of it, and sees none of it.
    /// </summary>
    public EvidenceDispositionLaw? EvidenceDispositionLaw => IsTexas ? Evidence.EvidenceDispositionLaw.Texas : null;

    /// <summary>
    /// Whether any rule of the state's own keeps evidence (its floors, its law on disposal, the seizure bases and the pawnshop flag it goes by):
    /// what an agency that leaves the state goes on keeping for 30 days (owner, 9 December 2026).
    /// </summary>
    public bool HasEvidenceRules => EvidenceRetentionFloors.Count > 0 || EvidenceDispositionLaw is not null
        || EvidenceSeizureBases.Count > 0 || RecordsEvidencePawnshopFlag;

    /// <summary>
    /// The schedule the state issues for local governments' records, as far as it is on file (roadmap 1.20R, D7 and D8). An agency in a state
    /// that issues one keeps every record whose period has not been read into the system; elsewhere its own adopted schedule is the authority.
    /// </summary>
    public StateRecordsSchedule RecordsSchedule => IsTexas ? StateRecordsSchedule.Texas : StateRecordsSchedule.None;

    /// <summary>
    /// How grave an offense of <paramref name="level"/> is for the retention of the reports it is on (roadmap 1.20R, D4). In the Texas
    /// vocabulary (<see cref="HasTexasOffenseLevels"/>) by degree and class; elsewhere a felony or a misdemeanor. A charge with no level, and a
    /// level that isn't this state's, is the gravest, so a gap in the data keeps the record.
    /// </summary>
    public RetentionBand RetentionBand(OffenseLevel? level) => level switch
    {
        OffenseLevel.MisdemeanorUnspecified => Retention.RetentionBand.D,
        _ when !HasTexasOffenseLevels => Retention.RetentionBand.A,
        OffenseLevel.SecondDegreeFelony => Retention.RetentionBand.B,
        OffenseLevel.ThirdDegreeFelony or OffenseLevel.StateJailFelony => Retention.RetentionBand.C,
        OffenseLevel.ClassAMisdemeanor or OffenseLevel.ClassBMisdemeanor => Retention.RetentionBand.D,
        OffenseLevel.ClassCMisdemeanor => Retention.RetentionBand.E,
        _ => Retention.RetentionBand.A,
    };

    /// <summary>The law that sets <see cref="MinimumCitationDaysToAppearance"/>, as cited on screen; null where none is on file.</summary>
    public string? MinimumCitationDaysToAppearanceAuthority => IsTexas ? "Transportation Code sec. 543.006(a)" : null;

    /// <summary>
    /// What a count of citations by officer says of the state's law on quotas (roadmap 1.21, D16), cited only for what the
    /// statute says; null where no statute is cited. Texas: Transportation Code 720.002 forbids traffic citation quotas.
    /// </summary>
    public string? TrafficCitationQuotaCaption => IsTexas ? "Texas law forbids traffic citation quotas (Transp. Code 720.002)." : null;

    /// <summary>
    /// The law that sets one combined list of race-or-ethnicity categories for the record of a traffic citation
    /// (<see cref="RaceOrEthnicityCategory"/>), whose category the printed citation's RACE box carries, worked out from
    /// the defendant's race and ethnicity (<see cref="CitationRaceOrEthnicity"/>). Texas: Transportation Code sec.
    /// 543.202(a), read on 2026-12-21 (the five categories of Code of Criminal Procedure art. 2B.0051). Null where no such
    /// list is on file: the form then prints the race as before.
    /// </summary>
    public string? CitationRaceOrEthnicityAuthority => IsTexas ? "Transportation Code sec. 543.202(a)" : null;

    /// <summary>Whether <see cref="CitationRaceOrEthnicityAuthority"/> is on file for the state.</summary>
    public bool HasCitationRaceOrEthnicityList => CitationRaceOrEthnicityAuthority is not null;

    /// <summary>
    /// The admonishment a citation must carry, word for word, in boldfaced or underlined type or in capital
    /// letters: Texas, Code of Criminal Procedure art. 14.06(b)(5), copied from the statute text on
    /// 2026-11-25 (tcss.legis.texas.gov, CR.14). Fixed by law, so it is not a setting; when the legislature
    /// changes it, change it here. Null where no such text is on file.
    /// </summary>
    public string? CitationFirearmAdmonishment => IsTexas ? TexasCitationFirearmAdmonishment : null;

    public const string TexasCitationFirearmAdmonishment =
        "If you are convicted of a misdemeanor offense involving violence where you are or were a spouse, intimate partner, " +
        "parent, or guardian of the victim or are or were involved in another, similar relationship with the victim, it may be " +
        "unlawful for you to possess or purchase a firearm, including a handgun or long gun, or ammunition, pursuant to federal " +
        "law under 18 U.S.C. Section 922(g)(9) or Section 46.04(b), Texas Penal Code. If you have any questions whether these " +
        "laws make it illegal for you to possess or purchase a firearm, you should consult an attorney.";

    /// <summary>
    /// Default for the notice a citation must carry about alternatives to paying the full fine and costs
    /// for a person unable to pay (Texas: Code of Criminal Procedure art. 14.06(b)(4), which prescribes the
    /// subject but no wording). The Texas default names the alternatives art. 45A.252(b) gives a justice or
    /// municipal court (read 2026-11-25): paying later or in installments (art. 45A.253), community service
    /// (art. 45A.254) and waiver (art. 45A.257), or a combination. The agency may word its own
    /// (<see cref="ConfigurationKeys.CitationFineAlternativesNotice"/>) but not leave it out. Null where none is on file.
    /// </summary>
    public string? DefaultCitationFineAlternativesNotice => IsTexas ? TexasCitationFineAlternativesNotice : null;

    public const string TexasCitationFineAlternativesNotice =
        "If you are convicted and are unable to pay the full fine and costs, the judge may allow you to pay later or in " +
        "installments, to discharge them by community service, or may waive all or part of them, or a combination of these " +
        "(Code of Criminal Procedure art. 45A.252). Ask the court about these options.";

    /// <summary>The notice about alternatives to full payment: the agency's wording when set, otherwise the state default.</summary>
    public string? CitationFineAlternativesNotice(string? configured) =>
        DefaultCitationFineAlternativesNotice is null ? null
        : string.IsNullOrWhiteSpace(configured) ? DefaultCitationFineAlternativesNotice
        : configured.Trim();

    /// <summary>
    /// The kinds of court order about its records an agency in this state can log (roadmap 1.20 and 3.3): the state's
    /// own where its statutes are on file, then the generic kinds every state has, which cite no statute.
    /// </summary>
    public IReadOnlyList<CourtOrderKind> CourtOrderKinds => Common.CourtOrderKinds.For(this);

    /// <summary>The court order kind with <paramref name="code"/> among those this state offers, or null.</summary>
    public CourtOrderKind? FindCourtOrderKind(string? code) => Common.CourtOrderKinds.Find(this, code);

    /// <summary>
    /// What a letter to a court about an order says until the agency words its own (roadmap 1.20, D10), by <see cref="CourtOrders.LetterKinds"/>. Null where no
    /// law on file asks for the letter: such an agency words it before the first one is printed.
    /// </summary>
    public string? DefaultCourtOrderLetterText(string kind) => CourtOrderLetterTexts.Default(this, kind);

    /// <summary>The law that asks for the letter, where it is on file.</summary>
    public string? CourtOrderLetterAuthority(string kind) => CourtOrderLetterTexts.Authority(this, kind);

    /// <summary>
    /// Default age at which a person is prosecuted as an adult. Texas: 17 (Family Code 51.02(2) and
    /// Penal Code 8.07). Other states default to 18; an agency whose state uses another age sets
    /// <see cref="ConfigurationKeys.AdultCriminalAge"/>.
    /// </summary>
    public int DefaultAdultCriminalAge => LegalAdultCriminalAge ?? CommonAdultCriminalAge;

    /// <summary>
    /// The age of adult criminal responsibility the state's law sets, where it is on file: 17 in Texas,
    /// where a child is a person under 17 (Family Code 51.02(2)). Null elsewhere. The setting may not go
    /// under it, which would treat a juvenile as an adult; it may go over it, which is stricter (roadmap 1.26).
    /// </summary>
    public int? LegalAdultCriminalAge => IsTexas ? 17 : null;

    /// <summary>The law that sets <see cref="LegalAdultCriminalAge"/>, where it is on file.</summary>
    public string? LegalAdultCriminalAgeAuthority => IsTexas ? "Family Code 51.02(2)" : null;

    /// <summary>
    /// The least days the state's records schedule has a dispatch record kept, where it is on file: two years in Texas, counted
    /// as 731 days so that a leap year never makes them fewer. Null elsewhere: the agency confirms its own state's schedule.
    /// </summary>
    public int? MinimumCallRetentionDays => IsTexas ? 731 : null;

    /// <summary>The schedule that sets <see cref="MinimumCallRetentionDays"/>, where it is on file.</summary>
    public string? CallRetentionAuthority => IsTexas
        ? "Texas State Library, Local Schedule PS (Revised Fourth Edition), PS4100-05, dispatch reports: 2 years"
        : null;

    /// <summary>What the state calls its own file of wanted persons and stolen property (roadmap 1G.1, D3); a plain description where it is not on file.</summary>
    public string StateFileName => IsTexas ? "TCIC" : "the state file";

    /// <summary>
    /// The state's own files that are not protected (roadmap 1G.1, D13), each named one by one: its counterparts of the unrestricted national files, and its driver and
    /// vehicle records. Every other file of the state's is protected, those the state itself makes confidential among them. None for a state whose files are not on file here.
    /// </summary>
    public IReadOnlyList<LookupFile> LookupFiles => IsTexas ? TexasLookupFiles : [];

    private static readonly IReadOnlyList<LookupFile> TexasLookupFiles =
    [
        Common.LookupFiles.Hit("tcic.wanted-person", "TCIC wanted persons"),
        Common.LookupFiles.Hit("tcic.missing-person", "TCIC missing persons"),
        Common.LookupFiles.Hit("tcic.protection-order", "TCIC protection orders"),
        Common.LookupFiles.Hit("tcic.stolen-vehicle", "TCIC stolen vehicles"),
        Common.LookupFiles.Hit("tcic.stolen-license-plate", "TCIC stolen license plates"),
        Common.LookupFiles.Hit("tcic.stolen-gun", "TCIC stolen guns"),
        Common.LookupFiles.Hit("tcic.stolen-article", "TCIC stolen articles"),
        Common.LookupFiles.Hit("tcic.stolen-boat", "TCIC stolen boats"),
        Common.LookupFiles.Vehicle("tx.driver-license", "Texas driver license records"),
        Common.LookupFiles.Vehicle("tx.vehicle-registration", "Texas vehicle registration records"),
    ];

    /// <summary>The law that requires the notice of alternatives to paying the fine on a citation, where it is on file.</summary>
    public string? CitationFineAlternativesNoticeAuthority => IsTexas ? "Code of Criminal Procedure art. 14.06(b)(4)" : null;

    /// <summary>
    /// The law that has the agency give the telephone number, mailing address and e-mail address to make a compliment
    /// or complaint about each ticket, citation or warning a peace officer issues (the racial profiling policy's public
    /// education, Texas: Code of Criminal Procedure art. 2B.0053(b)(4), recodified by HB 4504, effective 1 January 2025).
    /// The agency sets them (<see cref="ConfigurationKeys.CitationComplaintPhone"/> and the two beside it) and the Texas
    /// citation prints those set. Null where no such duty is on file, so the settings are not offered there.
    /// </summary>
    public string? CitationComplaintContactAuthority => IsTexas ? "Code of Criminal Procedure art. 2B.0053(b)(4)" : null;

    /// <summary>
    /// Default for the law the prosecutor-filing statement cites as the disclosure duty, as it reads in
    /// the sentence "required to be disclosed to the defendant under ...". Null where none is known: the
    /// statement then cites no law until the agency sets <see cref="ConfigurationKeys.CaseFilingDisclosureLaw"/>.
    /// </summary>
    public string? DefaultDisclosureLaw => IsTexas ? "Article 39.14, Code of Criminal Procedure" : null;

    /// <summary>Texas requires the filing statement itself (CCP art. 2A.209); the disclosure duty is art. 39.14.</summary>
    public const string TexasFilingStatementAuthority =
        "Texas Code of Criminal Procedure art. 2A.209 (formerly art. 2.1397); disclosure under art. 39.14.";

    private const string TexasFilingStatementStatute = "Texas Code of Criminal Procedure art. 2A.209 (formerly art. 2.1397)";

    /// <summary>
    /// The statute that requires the filing statement itself, in short form for the certification
    /// checkbox ("art. 2A.209" in Texas). Null where the state has none on file.
    /// </summary>
    public string? FilingStatementStatute => IsTexas ? "art. 2A.209" : null;

    /// <summary>
    /// The authority printed under the filing statement: the statute requiring the statement, where the
    /// state has one, and the disclosure law the statement cites (<paramref name="disclosureLaw"/>, the
    /// agency's setting or the state default). Null when there is neither.
    /// </summary>
    public string? FilingStatementAuthority(string? disclosureLaw)
    {
        var law = string.IsNullOrWhiteSpace(disclosureLaw) ? null : disclosureLaw.Trim();
        if (IsTexas)
            return law is null || law == DefaultDisclosureLaw
                ? TexasFilingStatementAuthority
                : $"{TexasFilingStatementStatute}; disclosure under {law}.";
        return law is null ? null : $"Disclosure under {law}.";
    }

    /// <summary>
    /// What this state's law says about one of its own protection order types (roadmap 1.18, D7): the duration at
    /// issue, the rule when no period is stated, whether the expiry can move by law, and whether service is needed
    /// before the order is enforceable as an offense. Null for any other value, and for every state whose rules are
    /// not on file, so an agency outside Texas is never shown a Texas statute.
    /// </summary>
    public ProtectionOrderTypeRule? ProtectionOrderTypeRule(string? typeValue) =>
        IsTexas ? TexasProtectionOrderTypes.RuleFor(typeValue) : null;

    /// <summary>
    /// The state's system an officer confirms a protection order in before acting (TCIC in Texas), beside NCIC. Null where
    /// it is not on file, so an agency outside Texas is told to confirm in NCIC, never in a Texas system (roadmap 1.18).
    /// </summary>
    public string? ProtectionOrderStateSystem => IsTexas ? "TCIC" : null;

    /// <summary>
    /// The state's wanted-person file a warrant is entered in beside NCIC (TCIC in Texas). Null where it is not on file,
    /// so an agency outside Texas is told of "the state file and NCIC", never of a Texas system (roadmap 1.16).
    /// </summary>
    public string? WarrantStateSystem => IsTexas ? "TCIC" : null;

    /// <summary>
    /// What this state calls and how it forms the numbers that follow an arrest to court (post-MVP item 5): the TRN and TRS
    /// of Texas DPS, or plain tracking numbers where no state's format is on file.
    /// </summary>
    public ArrestTrackingRules ArrestTracking => IsTexas ? ArrestTrackingRules.Texas : ArrestTrackingRules.General;

    /// <summary>
    /// What the state's law lets each kind of outside system receive (roadmap 1G.0, D19). Null where no table is written: such an
    /// agency's connections are sent nothing restricted, sealed or protected (D20), and no other state's law is applied to it.
    /// </summary>
    public InterfaceReleaseTable? InterfaceReleaseTable => IsTexas ? Entities.Interfaces.InterfaceReleaseTable.Texas : null;

    /// <summary>
    /// The days after an arrest in which the arresting agency reports it to the state's criminal history file, where the state's law
    /// is on file: "not later than the seventh day after the date of the arrest" in Texas. Null elsewhere. An agency may set fewer,
    /// never more (<see cref="ConfigurationKeys.ArrestReportDays"/>).
    /// </summary>
    public int? ArrestReportDays => IsTexas ? 7 : null;

    /// <summary>The law that sets <see cref="ArrestReportDays"/>, where it is on file.</summary>
    public string? ArrestReportAuthority => IsTexas ? "Code of Criminal Procedure art. 66.252(b) and (e)" : null;

    /// <summary>
    /// Hours after an arrest by which the person is taken before a magistrate, where the state's law is on file (post-MVP item 5): "not
    /// later than 48 hours after the person is arrested" in Texas. Null elsewhere. An agency may set fewer, never more
    /// (<see cref="ConfigurationKeys.ArrestMagistrateHours"/>).
    /// </summary>
    public int? ArrestMagistrateHours => IsTexas ? 48 : null;

    /// <summary>The law that sets <see cref="ArrestMagistrateHours"/>, where it is on file.</summary>
    public string? ArrestMagistrateAuthority => IsTexas ? "Code of Criminal Procedure arts. 14.06(a) and 15.17(a)" : null;

    /// <summary>
    /// Hours after an arrest without a warrant by which a person held for a misdemeanor is released on bond when no magistrate has
    /// determined that there is probable cause: "not later than the 24th hour after the person's arrest" in Texas. Null elsewhere.
    /// </summary>
    public int? ArrestMisdemeanorReleaseHours => IsTexas ? 24 : null;

    /// <summary>As <see cref="ArrestMisdemeanorReleaseHours"/>, for a felony: "not later than the 48th hour" in Texas.</summary>
    public int? ArrestFelonyReleaseHours => IsTexas ? 48 : null;

    /// <summary>The law that sets <see cref="ArrestMisdemeanorReleaseHours"/>, where it is on file.</summary>
    public string? ArrestMisdemeanorReleaseAuthority => IsTexas ? "Code of Criminal Procedure art. 17.033(a)" : null;

    /// <summary>The law that sets <see cref="ArrestFelonyReleaseHours"/>, where it is on file.</summary>
    public string? ArrestFelonyReleaseAuthority => IsTexas ? "Code of Criminal Procedure art. 17.033(b)" : null;

    /// <summary>
    /// Whether a release limit counts from the time a hospital releases the person, where they were taken to one before a magistrate saw
    /// them: Texas, Code of Criminal Procedure art. 17.033(d). False where no such rule is on file, so the limit an agency there sets
    /// counts from the arrest.
    /// </summary>
    public bool ReleaseCountsFromMedicalRelease => IsTexas;

    /// <summary>
    /// Most hours a child taken into custody is detained in a juvenile processing office, where the state's law is on file (post-MVP item
    /// 6): "for longer than six hours" is not allowed in Texas. Null elsewhere. An agency may set fewer, never more
    /// (<see cref="ConfigurationKeys.JuvenileProcessingHours"/>).
    /// </summary>
    public int? JuvenileProcessingHours => IsTexas ? 6 : null;

    /// <summary>The law that sets <see cref="JuvenileProcessingHours"/>, where it is on file.</summary>
    public string? JuvenileProcessingAuthority => IsTexas ? "Family Code 52.025(d)" : null;

    /// <summary>
    /// The law under which whoever takes a child into custody tells their parent, guardian or custodian, and the juvenile court's office,
    /// "promptly", where it is on file. No state on file gives a number of hours.
    /// </summary>
    public string? JuvenileNoticeAuthority => IsTexas ? "Family Code 52.02(b)" : null;

    /// <summary>
    /// Days after the day a child is taken into custody by which the agency refers them to juvenile court, or destroys what it holds about
    /// the custody unless it handled the case itself or gave it to a first offender program: "on or before the 10th day" in Texas. Null
    /// elsewhere. An agency may set fewer, never more (<see cref="ConfigurationKeys.JuvenileReferralDays"/>).
    /// </summary>
    public int? JuvenileReferralDays => IsTexas ? 10 : null;

    /// <summary>The law that sets <see cref="JuvenileReferralDays"/>, where it is on file.</summary>
    public string? JuvenileReferralAuthority => IsTexas ? "Family Code 58.001(c)" : null;

    /// <summary>
    /// The law that keeps a child's electronic records "accessible only under controls that are separate and distinct" from those of
    /// adults' records, where it is on file: why opening juvenile records in a role is confirmed (roadmap 1.3R, R7 and R10).
    /// </summary>
    public string? JuvenileRecordsAccessAuthority => IsTexas ? "Family Code 58.008(b)(2)" : null;

    /// <summary>
    /// What the state's law asks of an officer on a family violence call (post-MVP item 7), as it is numbered on <paramref name="day"/>.
    /// Null where none is on file: an agency there sees no citation, and is not asked what only that law asks.
    /// </summary>
    public FamilyViolenceLaw? FamilyViolenceLawOn(DateOnly day) => IsTexas ? FamilyViolenceLaw.TexasOn(day) : null;

    /// <summary>
    /// The article that has every report of an assault say whether the suspect is in the military, family violence or not; null where no such
    /// law is on file. Read on 27 December 2026: only the article it cites changes on 1 April 2027, not its own number.
    /// </summary>
    public string? AssaultReportMilitaryLaw => IsTexas ? "Code of Criminal Procedure art. 2A.202" : null;

    /// <summary>
    /// The article that has a report of identifying information or a payment card's information misused (Penal Code 32.51, 31.17) say the
    /// type of information and the results of the investigation; null where no such law is on file. Read on 31 December 2026.
    /// </summary>
    public string? IdentityTheftReportLaw => IsTexas ? "Code of Criminal Procedure art. 2A.201" : null;

    /// <summary>
    /// The law on a missing person's name being entered in the state and national files, and how soon after the report is received; null
    /// where none is on file, so an agency there is shown none. The articles were read on 31 December 2026.
    /// </summary>
    public MissingPersonEntryLaw? MissingPersonEntryLaw => IsTexas ? MissingPersonEntryLaw.Texas : null;

    /// <summary>
    /// Whether an agency's reports need the family violence section before they are opened and closed, unless it chooses otherwise
    /// (<see cref="ConfigurationKeys.IncidentRequiredFields"/>): where the state's law has the officer write that report and give the notice.
    /// </summary>
    public bool RequiresFamilyViolenceSection => IsTexas;

    /// <summary>
    /// The state's offense codes a default "What happened?" type on <paramref name="pattern"/> names as its charges (roadmap 4.13,
    /// entry by type, E4), looked up in the agency's own catalog each time the list is read. None where no list is on file for the
    /// state, so no Texas charge or statute reaches another state's agency through a type.
    /// </summary>
    public IReadOnlyList<string> EntryTypeChargeCodes(string pattern) =>
        HasDpsOffenseCodeList && EntryPatterns.TexasChargeCodes.TryGetValue(pattern, out var codes) ? codes : [];

    /// <summary>
    /// Resolves the stored <see cref="ConfigurationKeys.AgencyState"/> value, falling back to
    /// <see cref="ConfigurationKeys.DefaultAgencyState"/> when it is missing or not a known state.
    /// </summary>
    public static StateProfile FromConfigValue(string? value) =>
        UsStates.Normalize(value) is { } code ? new StateProfile(code) : new StateProfile(ConfigurationKeys.DefaultAgencyState);

    /// <summary>
    /// The agency's adult age: its setting when valid, else the state default. Never under the state's legal age
    /// (<see cref="LegalAdultCriminalAge"/>), even for a value stored before that floor was enforced: the law is the floor.
    /// </summary>
    public int AdultCriminalAge(string? configured) =>
        int.TryParse(configured?.Trim(), out var age) && age is >= ConfigurationKeys.MinAdultCriminalAge and <= ConfigurationKeys.MaxAdultCriminalAge
            ? Math.Max(age, LegalAdultCriminalAge ?? age)
            : DefaultAdultCriminalAge;

    /// <summary>The disclosure law the filing statement cites: the agency's setting when set, else the state default.</summary>
    public string? DisclosureLaw(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultDisclosureLaw : configured.Trim();

    // ---- Public records requests (roadmap 1.19; Texas text read on tcss.legis.texas.gov, 2026-11-27) ----

    /// <summary>
    /// The state's public records law is on file: its deadlines, business days and reason codes. Texas: the Public
    /// Information Act, Government Code chapter 552. Elsewhere none is known, so no statutory date is computed and no
    /// statute is cited; the agency sets its own target (<see cref="ConfigurationKeys.ReleaseResponseDays"/>).
    /// </summary>
    public bool HasPublicInformationAct => IsTexas;

    /// <summary>The law's name as screens and copies print it, where it is on file.</summary>
    public string? PublicRecordsLawName => IsTexas ? "Texas Public Information Act (Gov't Code ch. 552)" : null;

    /// <summary>
    /// The law under which a victim chooses a pseudonym, as prints cite it, where it is on file (roadmap 1.19, D13 and D26).
    /// Texas: Code of Criminal Procedure chapter 58, whose subchapters C, D and F have the agency substitute the pseudonym
    /// for the victim's name on all its reports, files and records (arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1); read
    /// 2026-11-27). Elsewhere none is on file: the agency cites its state's law on each pseudonym, and no Texas article is
    /// printed.
    /// </summary>
    public string? VictimPseudonymLawName => IsTexas ? "Code of Criminal Procedure chapter 58" : null;

    /// <summary>
    /// The state's law has the agency substitute a victim's pseudonym for the name on all its own reports, files and records,
    /// not only on what it releases (roadmap 1.27). Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1) and
    /// 58.253(c)(1), for subchapters C, D and F (read 2026-11-27); art. 58.208 does not require it for subchapter E on a
    /// record not for the public, and the agency substitutes for it too (D26, stricter). Where true, internal screens show
    /// the pseudonym and an agency cannot turn that off (<see cref="ConfigurationKeys.PseudonymOnScreens"/>); elsewhere
    /// they show the true name unless the agency turns it on.
    /// </summary>
    public bool RequiresPseudonymOnInternalRecords => IsTexas;

    /// <summary>The articles <see cref="RequiresPseudonymOnInternalRecords"/> rests on, where it is true.</summary>
    public string? PseudonymOnInternalRecordsCitation => IsTexas ? "Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1)" : null;

    /// <summary>
    /// What the state asks an officer to record about each motor vehicle stop, and the answers it takes (roadmap 1.17, amendments
    /// A2 and A3); null where no state's set is on file, and stop data is then not offered at all (ruled 20 December 2026).
    /// </summary>
    public FieldContacts.StopDataCodes? StopDataCodes => FieldContacts.StopDataCodes.For(this);

    /// <summary>The state's law has every motor vehicle stop's data recorded: true exactly where <see cref="StopDataCodes"/> is set.</summary>
    public bool RequiresMotorVehicleStopData => StopDataCodes is not null;

    /// <summary>
    /// The law <see cref="RequiresMotorVehicleStopData"/> rests on, as cited on screen; null where none is. Texas: the officer's
    /// report of each stop is art. 2B.0054(a), and "knew the race or ethnicity before" comes from the policy article, 2B.0053(b)(6)
    /// (read 20 December 2026).
    /// </summary>
    public string? MotorVehicleStopDataAuthority => IsTexas ? "Code of Criminal Procedure arts. 2B.0053 and 2B.0054" : null;

    /// <summary>
    /// What the state's law fixes about the cost of a copy of public information (roadmap 3.4): every amount, count of
    /// days and citation the fee calculator uses. Null where no law is on file: lines, the agency's own rates and
    /// payments work, and no threshold, deposit rule, withdrawal or citation is applied.
    /// </summary>
    public ReleaseFeeRules? ReleaseFeeRules => IsTexas ? global::Modules.Records.Domain.Common.ReleaseFeeRules.Texas : null;

    /// <summary>
    /// Business days after receiving a written request by which a body that wishes to withhold must ask the Attorney
    /// General for a decision and tell the requester (Gov't Code 552.301(b), (d)); also the 552.221(d) and (f) limit.
    /// Null where no law is on file.
    /// </summary>
    public int? PublicRecordsDecisionBusinessDays => IsTexas ? 10 : null;

    public string? PublicRecordsDecisionCitation => IsTexas ? "Gov't Code 552.301(b)" : null;

    /// <summary>
    /// Business days after the information is requested within which it is produced, or the requester is told in
    /// writing when it will be, that there is none, or which previous determination it is withheld under (Texas:
    /// 552.221(d), (f), (g)). Counted from the earliest possible receipt, not the mail rule's deemed date.
    /// </summary>
    public int? PublicRecordsProductionBusinessDays => IsTexas ? 10 : null;

    public string? PublicRecordsProductionCitation => IsTexas ? "Gov't Code 552.221(d)" : null;

    /// <summary>Business days after receipt by which the comments and the information go to the Attorney General (552.301(e), (e-1)).</summary>
    public int? PublicRecordsRulingSubmissionBusinessDays => IsTexas ? 15 : null;

    public string? PublicRecordsRulingSubmissionCitation => IsTexas ? "Gov't Code 552.301(e)" : null;

    /// <summary>
    /// A mailed request whose actual receipt date cannot be established is received on this business day after the
    /// postmark (552.301(a-1)). Null where no such rule is on file: the clerk enters the date it arrived.
    /// </summary>
    public int? MailReceiptBusinessDaysAfterPostmark => IsTexas ? 3 : null;

    /// <summary>
    /// A request is considered withdrawn if no written answer to a written clarification request arrives by this day
    /// after it was sent (552.222(d): "by the 61st day"). Null where no such rule is on file.
    /// </summary>
    public int? ClarificationWithdrawalDays => IsTexas ? 61 : null;

    /// <summary>The holidays that are never business days for public records deadlines (Texas: 552.0031(a), 662.003(a), (b)).</summary>
    public IReadOnlyList<StatutoryHoliday> StatutoryPublicRecordsHolidays => IsTexas ? TexasHolidays : [];

    /// <summary>The state lets the officer for public information observe optional holidays (Texas: 552.0031(c), 662.003(c)).</summary>
    public bool HasOptionalPublicRecordsHolidays => IsTexas;

    public string? OptionalHolidayCitation => IsTexas ? "Gov't Code 552.0031(c)" : null;

    public string? WeekendHolidayObservanceCitation => IsTexas ? "Gov't Code 552.0031(e)" : null;

    /// <summary>
    /// The most nonbusiness days an agency may designate in a calendar year (Texas: 10, 552.0031(f)). Null where no
    /// limit is on file: outside Texas the designated days are the agency's own holiday calendar.
    /// </summary>
    public int? MaxDesignatedNonBusinessDaysPerYear => IsTexas ? 10 : null;

    public string? DesignatedNonBusinessDaysCitation => IsTexas ? "Gov't Code 552.0031(f)" : null;

    /// <summary>
    /// The age under which a victim's identifying information may not be released (Texas: younger than 17 under CCP arts.
    /// 58.105, 58.155 and 58.205, younger than 18 under 58.255 for trafficking; read 2026-11-27). One age covers every
    /// role a release copy protects, so it is the higher, 18; elsewhere 18 too, the common age of majority. A release
    /// copy protects anyone under this age or under the agency's adult age, whichever is higher.
    /// </summary>
    public int ChildVictimAge => 18;

    /// <summary>
    /// The month a report's fiscal year starts in by default, 1 to 12 (roadmap 1.21, D3 and D44): October in Texas, where
    /// many cities and counties start their budget year then; January elsewhere. A default only: each agency sets the
    /// month its city or county uses (<see cref="ConfigurationKeys.ReportFiscalYearStartMonth"/>).
    /// </summary>
    public int DefaultFiscalYearStartMonth => IsTexas ? 10 : 1;

    private static readonly IReadOnlyList<StatutoryHoliday> TexasHolidays =
    [
        new("NewYearsDay", "New Year's Day", "Gov't Code 662.003(a)(1)", y => new DateOnly(y, 1, 1)),
        new("MartinLutherKingJrDay", "Martin Luther King, Jr., Day", "Gov't Code 662.003(a)(2)", y => HolidayRules.Nth(y, 1, DayOfWeek.Monday, 3)),
        new("PresidentsDay", "Presidents' Day", "Gov't Code 662.003(a)(3)", y => HolidayRules.Nth(y, 2, DayOfWeek.Monday, 3)),
        new("MemorialDay", "Memorial Day", "Gov't Code 662.003(a)(4)", y => HolidayRules.Last(y, 5, DayOfWeek.Monday)),
        new("IndependenceDay", "Independence Day", "Gov't Code 662.003(a)(5)", y => new DateOnly(y, 7, 4)),
        new("LaborDay", "Labor Day", "Gov't Code 662.003(a)(6)", y => HolidayRules.Nth(y, 9, DayOfWeek.Monday, 1)),
        new("VeteransDay", "Veterans Day", "Gov't Code 662.003(a)(7)", y => new DateOnly(y, 11, 11)),
        new("ThanksgivingDay", "Thanksgiving Day", "Gov't Code 662.003(a)(8)", y => HolidayRules.Nth(y, 11, DayOfWeek.Thursday, 4)),
        new("ChristmasDay", "Christmas Day", "Gov't Code 662.003(a)(9)", y => new DateOnly(y, 12, 25)),
        new("ConfederateHeroesDay", "Confederate Heroes Day", "Gov't Code 662.003(b)(1)", y => new DateOnly(y, 1, 19)),
        new("TexasIndependenceDay", "Texas Independence Day", "Gov't Code 662.003(b)(2)", y => new DateOnly(y, 3, 2)),
        new("SanJacintoDay", "San Jacinto Day", "Gov't Code 662.003(b)(3)", y => new DateOnly(y, 4, 21)),
        new("EmancipationDay", "Emancipation Day in Texas", "Gov't Code 662.003(b)(4)", y => new DateOnly(y, 6, 19)),
        new("LyndonBainesJohnsonDay", "Lyndon Baines Johnson Day", "Gov't Code 662.003(b)(5)", y => new DateOnly(y, 8, 27)),
        new("FridayAfterThanksgiving", "The Friday after Thanksgiving Day", "Gov't Code 662.003(b)(6)", y => HolidayRules.Nth(y, 11, DayOfWeek.Thursday, 4).AddDays(1)),
        new("ChristmasEve", "24 December", "Gov't Code 662.003(b)(7)", y => new DateOnly(y, 12, 24)),
        new("DayAfterChristmas", "26 December", "Gov't Code 662.003(b)(8)", y => new DateOnly(y, 12, 26)),
    ];
}
