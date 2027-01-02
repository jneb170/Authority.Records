namespace Modules.Records.Domain.Common;

/// <summary>Well-known keys for AgencyConfiguration entries.</summary>
public static class ConfigurationKeys
{
    /// <summary>
    /// The longest value any setting can hold: <c>AgencyConfiguration.Value</c> is <c>HasMaxLength(500)</c>,
    /// so PostgreSQL refuses a longer one on save. Every setting's validator stays within it.
    /// </summary>
    public const int MaxValueLength = 500;

    /// <summary>
    /// Format string used to auto-generate IncidentNum values.
    /// Supported tokens: yyyy (4-digit year), yy (2-digit year), mm (month), dd (day),
    /// and any run of x characters (e.g. xxxxx = 5-digit zero-padded sequence).
    /// Example: "yyyy-mmdd-xxxxxx" → "2026-0307-000001"
    /// </summary>
    public const string IncidentFormat = "IncidentFormat";

    /// <summary>
    /// System default format used when no agency-specific IncidentFormat is configured.
    /// Produces values like "2026-000001".
    /// </summary>
    public const string DefaultIncidentFormat = "yyyy-xxxxxx";

    /// <summary>
    /// Format string used to auto-generate ArrestNum values.
    /// Supported tokens: yyyy, yy, mm, dd, and any run of x characters.
    /// Example: "AR-yyyy-xxxxxx" → "AR-2026-000001"
    /// </summary>
    public const string ArrestFormat = "ArrestFormat";

    /// <summary>
    /// System default format used when no agency-specific ArrestFormat is configured.
    /// Produces values like "AR-2026-000001".
    /// </summary>
    public const string DefaultArrestFormat = "AR-yyyy-xxxxxx";

    /// <summary>
    /// Format string used to auto-generate CitationNum values.
    /// Supported tokens: yyyy, yy, mm, dd, and any run of x characters.
    /// Example: "CT-yyyy-xxxxxx" → "CT-2026-000001"
    /// </summary>
    public const string CitationFormat = "CitationFormat";

    /// <summary>
    /// System default format used when no agency-specific CitationFormat is configured.
    /// Produces values like "CT-2026-000001".
    /// </summary>
    public const string DefaultCitationFormat = "CT-yyyy-xxxxxx";
    /// <summary>
    /// Schedule for automatic read model rebuilds.
    /// Valid values: "Off", "Hourly", "TwiceDaily", "Daily".  Default is "Off".
    /// </summary>
    public const string ReadModelRebuildSchedule = "ReadModelRebuildSchedule";

    /// <summary>
    /// UTC timestamp of the last completed read model rebuild (ISO 8601 string).
    /// Written automatically by the background rebuild service.
    /// </summary>
    public const string ReadModelRebuildLastRunUtc = "ReadModelRebuildLastRunUtc";

    /// <summary>
    /// Latitude and longitude used to center the Google Maps picker for this agency.
    /// Format: "latitude,longitude" (decimal degrees), e.g. "41.8781,-87.6298" for Chicago, IL.
    /// If not set, the map defaults to the geographic center of the United States (39.8283,-98.5795).
    /// </summary>
    public const string MapStartCoordinates = "MapStartCoordinates";

    /// <summary>
    /// Fallback for <see cref="MapStartCoordinates"/>: the geographic center of the contiguous United States.
    /// </summary>
    public const string DefaultMapStartCoordinates = "39.8283,-98.5795";

    /// <summary>
    /// The side of one hot-spot grid cell, in metres (roadmap 2.8). The analytics heat map counts records per square of this
    /// size. A whole number from <see cref="MinHotSpotCellMeters"/> to <see cref="MaxHotSpotCellMeters"/>; unset or unusable
    /// falls back to <see cref="DefaultHotSpotCellMeters"/>.
    /// </summary>
    public const string HotSpotCellMeters = "HotSpotCellMeters";

    public const int MinHotSpotCellMeters = 100;
    public const int MaxHotSpotCellMeters = 2000;
    public const int DefaultHotSpotCellMeters = 250;

    /// <summary>
    /// How many days, ending today, the analytics heat map counts (roadmap 2.8), by each record's own date. A whole number from
    /// <see cref="MinHotSpotWindowDays"/> to <see cref="MaxHotSpotWindowDays"/>.
    /// </summary>
    public const string HotSpotWindowDays = "HotSpotWindowDays";

    public const int MinHotSpotWindowDays = 7;
    public const int MaxHotSpotWindowDays = 180;
    public const int DefaultHotSpotWindowDays = 28;

    /// <summary>
    /// The fewest records a hot-spot cell must hold to be shown (roadmap 2.8): a cell below it is left out, so a cell cannot
    /// point at one house or one person. Never below <see cref="MinHotSpotMinimumCount"/>: an agency may be stricter, never looser.
    /// </summary>
    public const string HotSpotMinimumCount = "HotSpotMinimumCount";

    public const int MinHotSpotMinimumCount = 3;
    public const int MaxHotSpotMinimumCount = 100;
    public const int DefaultHotSpotMinimumCount = 5;

    /// <summary>
    /// How long (in whole seconds) a pessimistic record lock is held before it is
    /// considered expired. Governs both lock acquisition (whether another user may
    /// take over a stale lock) and the background lock-cleanup sweep. Stored as a
    /// string integer, e.g. "20". If unset or unparsable, falls back to
    /// <see cref="DefaultLockTimeoutSeconds"/>.
    /// </summary>
    public const string LockTimeoutSeconds = "LockTimeoutSeconds";

    /// <summary>
    /// System default lock timeout used when no agency-specific
    /// <see cref="LockTimeoutSeconds"/> is configured. 600 seconds = 10 minutes.
    /// </summary>
    public const int DefaultLockTimeoutSeconds = 600;

    /// <summary>
    /// How long (in whole seconds) a Narrative edit lock is held before expiry.
    /// Narratives are long-form, so this is deliberately much longer than the
    /// general <see cref="LockTimeoutSeconds"/> — a composer shouldn't be timed
    /// out mid-write. Stored as a string integer; falls back to
    /// <see cref="DefaultNarrativeLockTimeoutSeconds"/> when unset/unparsable.
    /// </summary>
    public const string NarrativeLockTimeoutSeconds = "NarrativeLockTimeoutSeconds";

    /// <summary>
    /// System default Narrative lock timeout. 14400 seconds = 4 hours.
    /// </summary>
    public const int DefaultNarrativeLockTimeoutSeconds = 14400;

    /// <summary>
    /// Which roles may take over a live record lock held by another user, with a reason, for
    /// example when an officer has gone off shift with a report still in modify mode (issue #127).
    /// A comma-separated list of role names from those that edit records (Admin, Supervisor,
    /// Officer, Investigator, Records), or "None" to turn takeover off. Unset or invalid means the
    /// recommended default, Supervisor and Admin. Every takeover is audited with the previous
    /// holder and the reason.
    /// </summary>
    public const string LockTakeoverRoles = "LockTakeoverRoles";

    /// <summary>
    /// IANA time-zone id (e.g. "America/Chicago") used to show and print dates and times — printed
    /// documents such as a citation are legal documents and must show local wall-clock time, not the
    /// server's. It is stored as IANA only: a Windows id (e.g. "Central Standard Time") is converted
    /// when the setting is saved, and an id with no IANA equivalent is refused (decided in #196). A
    /// Windows value saved before that still resolves. If unset or unrecognized, falls back to
    /// <see cref="DefaultTimeZoneId"/>.
    /// <para>
    /// Each incident, arrest and citation keeps the zone it was entered in (#134, decided in #196): its time is
    /// stored as a UTC instant plus the offset and IANA zone in force at entry, so changing this setting applies
    /// to new records only and never re-times old ones. A citation's court appearance is a future appointment,
    /// kept as wall-clock time plus the zone it was entered in.
    /// </para>
    /// </summary>
    public const string TimeZoneId = "TimeZoneId";

    /// <summary>
    /// System default time zone used when no agency-specific <see cref="TimeZoneId"/> is configured.
    /// Central time, where most Texas agencies (the default <see cref="AgencyState"/>) are. A state can
    /// span zones, so this is not derived from the state.
    /// </summary>
    public const string DefaultTimeZoneId = "America/Chicago";

    /// <summary>
    /// What to do with an entered time that happens twice in the agency's zone, in the hour repeated when
    /// daylight saving time ends (01:30 on the first Sunday in November in US zones). One of
    /// <see cref="AmbiguousLocalTimeModes"/>: "Ask" (default) makes the user choose the first (daylight) or
    /// second (standard) occurrence; "AssumeDaylight" and "AssumeStandard" take one without asking. No law fixes
    /// this; "Ask" is the only choice that cannot record the wrong hour (#134).
    /// </summary>
    public const string AmbiguousLocalTime = "AmbiguousLocalTime";

    /// <summary>
    /// What to do with an entered time that does not exist in the agency's zone, in the hour skipped when
    /// daylight saving time starts (02:30 on the second Sunday in March in US zones). One of
    /// <see cref="NonexistentLocalTimeModes"/>: "Reject" (default) refuses it and suggests the time after the
    /// gap; "ShiftForward" moves it forward by the length of the gap without asking (#134).
    /// </summary>
    public const string NonexistentLocalTime = "NonexistentLocalTime";

    /// <summary>
    /// Whether times are shown on a 24-hour or 12-hour clock: one of <see cref="TimeDisplayFormats"/>, "24h"
    /// (default) or "12h" (#134, decided in #196). It applies to times the app writes out: on screen, in prints
    /// and in the prosecutor filing packet. It does not change the Texas citation, which keeps its printed AM and
    /// PM boxes, or the date-and-time entry boxes, whose clock the browser chooses from the user's language
    /// settings.
    /// </summary>
    public const string TimeDisplayFormat = "TimeDisplayFormat";

    /// <summary>
    /// Two-letter USPS code of the state whose law the agency works under. It switches on the features
    /// built for one state (see <see cref="StateProfile"/>): for Texas, the Uniform Traffic Citation
    /// print, the DPS offense code list and UCR Offense Code Table imports, and the Texas prosecutor
    /// filing statement. It also supplies the defaults of <see cref="AdultCriminalAge"/> and
    /// <see cref="CaseFilingDisclosureLaw"/>. Defaults to <see cref="DefaultAgencyState"/> when unset
    /// or not a known state.
    /// </summary>
    public const string AgencyState = "AgencyState";

    /// <summary>Fallback for <see cref="AgencyState"/>: Texas, the first state the product supports.</summary>
    public const string DefaultAgencyState = UsStates.Texas;

    /// <summary>
    /// The agency's Originating Agency Identifier (ORI), NIBRS data element 1: nine characters,
    /// capital letters and digits, the first two the state's code (FBI error 059). Every NIBRS
    /// segment carries it. No default: until it is set, the NIBRS check reports error 101 on
    /// every incident. Stored in capitals (see <see cref="NibrsSettings.NormalizeOri"/>).
    /// </summary>
    public const string AgencyOri = "AgencyOri";

    /// <summary>
    /// Whether the agency reports NIBRS data element 2A, Cargo Theft: "Yes" (default) or "No".
    /// The element is optional for an agency, but once it reports it, every Administrative Segment
    /// carries it (segment length 88 rather than 87), so the incident screen asks the question for
    /// the offenses it applies to (FBI errors 119 and 122). Switching it off after reports were
    /// accepted with it changes the segment length the state program expects: agree it with the
    /// state program first.
    /// </summary>
    public const string NibrsReportsCargoTheft = "NibrsReportsCargoTheft";

    public const string DefaultNibrsReportsCargoTheft = NibrsSettings.Yes;

    /// <summary>
    /// The month, as YYYY-MM, from which the agency reports NIBRS through Authority.Records (roadmap 1.15, D21): no report
    /// dated before it is sent. Unset by default, and preparing a submission is refused until it is set, as it is for the
    /// ORI. An agency moving from another RMS starts where that RMS stopped.
    /// </summary>
    public const string NibrsSubmissionStartMonth = "NibrsSubmissionStartMonth";

    /// <summary>
    /// Whether a report the NIBRS check finds an error in is held out of the month's submission (roadmap 1.15, D5): "Yes"
    /// (default) keeps the agency's error rate down (User Manual 5.2, criterion 3); "No" sends it and lets the state's
    /// edits decide. A report the writer cannot write is held either way.
    /// </summary>
    public const string NibrsHoldReportsWithErrors = "NibrsHoldReportsWithErrors";

    public const string DefaultNibrsHoldReportsWithErrors = NibrsSettings.Yes;

    /// <summary>
    /// The day of the following month by which the agency aims to have sent a month's NIBRS submission (roadmap 1.15):
    /// 1 to 28, default 10 (Texas DPS training gives the 10th). A target, not a deadline: the NIBRS submissions screen shows a month as due after it.
    /// </summary>
    public const string NibrsSubmissionDueDay = "NibrsSubmissionDueDay";

    public const int DefaultNibrsSubmissionDueDay = 10;
    public const int MinNibrsSubmissionDueDay = 1;
    public const int MaxNibrsSubmissionDueDay = 28;

    /// <summary>
    /// How the agency's arrest types report as NIBRS data element 43, Type of Arrest: pairs of an
    /// arrest type picklist value and O, S, T or X, separated by semicolons (see
    /// <see cref="Common.NibrsArrestTypeMap"/>). X means another agency reports the arrest, so this
    /// agency does not. Default <see cref="Common.NibrsArrestTypeMap.Default"/>.
    /// </summary>
    public const string NibrsArrestTypeMap = "NibrsArrestTypeMap";

    /// <summary>
    /// The order in which the agency ranks the drug types it seized, for NIBRS data element 20 (roadmap 1.10N, D7): the
    /// seventeen codes A to P and U, each once, separated by commas. Past three drug entries the first two in this order
    /// (after the incident's own choice) are reported, then X = Over 3 Drug Types. Default by state:
    /// <see cref="StateProfile.DefaultNibrsDrugPriority"/> (see <see cref="Nibrs.NibrsDrugPriorities"/>).
    /// </summary>
    public const string NibrsDrugPriority = "NibrsDrugPriority";

    /// <summary>
    /// Age from which a person is prosecuted as an adult: anyone younger on the offense date is a
    /// juvenile, and documents carrying their information say so. A whole number from
    /// <see cref="MinAdultCriminalAge"/> to <see cref="MaxAdultCriminalAge"/>, never under the state's legal age
    /// where <see cref="StateProfile.LegalAdultCriminalAge"/> knows it (17 in Texas): the set command refuses a lower
    /// value, and a lower value stored earlier is read as the state's age. Defaults to the state's age
    /// (<see cref="StateProfile.DefaultAdultCriminalAge"/>: 17 in Texas, otherwise 18) when unset or invalid. Set it
    /// when the state's law differs or changes.
    /// </summary>
    public const string AdultCriminalAge = "AdultCriminalAge";

    public const int MinAdultCriminalAge = 16;
    public const int MaxAdultCriminalAge = 21;

    /// <summary>
    /// The person roles on a report (<see cref="PicklistTypes.NameInvolvementRole"/> values, comma-separated) whose
    /// subject, under the juvenile age on the conduct date, makes the report a juvenile record that only qualified
    /// users see (roadmap 1.3, D12). Always includes <see cref="JuvenileRestrictionRoleFloor"/>, whatever is stored;
    /// defaults to <see cref="DefaultJuvenileRestrictionRoles"/>. An agency that wants patrol to see runaway reports
    /// removes <c>Runaway</c> (Texas Family Code 58.008(f) allows missing-child information to be shared).
    /// </summary>
    public const string JuvenileRestrictionRoles = "JuvenileRestrictionRoles";

    /// <summary>The roles every agency restricts on (Texas Family Code 51.02(2), 58.008): suspects and arrestees.</summary>
    public static readonly IReadOnlyList<string> JuvenileRestrictionRoleFloor = ["Suspect", "Arrestee"];

    public const string DefaultJuvenileRestrictionRoles = "Arrestee,Runaway,Suspect";

    /// <summary>The roles <see cref="JuvenileRestrictionRoles"/> stands for: the stored list, or the default, with the floor.</summary>
    public static IReadOnlySet<string> JuvenileRestrictionRolesFrom(string? stored)
    {
        var roles = (string.IsNullOrWhiteSpace(stored) ? DefaultJuvenileRestrictionRoles : stored)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        roles.UnionWith(JuvenileRestrictionRoleFloor);
        return roles;
    }

    /// <summary>
    /// The law the prosecutor-filing statement cites as the agency's disclosure duty, worded to follow
    /// "required to be disclosed to the defendant under", e.g. "Article 39.14, Code of Criminal
    /// Procedure". Defaults to the state's law when one is known (<see cref="StateProfile.DefaultDisclosureLaw"/>);
    /// otherwise the statement cites no law.
    /// </summary>
    public const string CaseFilingDisclosureLaw = "CaseFilingDisclosureLaw";

    /// <summary>
    /// What creating a person does when an existing person in the jurisdiction holds the same
    /// FBI number, SID, or driver licence number and state, the name matches too, and nothing
    /// contradicts the match (issue #128). One of <see cref="NameDuplicateIdentifierModes"/>:
    /// "Block" (default) refuses the create and offers the existing record; "RequireReason" lets
    /// the user create anyway after giving a reason, which is audited.
    /// </summary>
    public const string NameDuplicateIdentifierMatch = "NameDuplicateIdentifierMatch";

    /// <summary>
    /// What creating a name does when an existing name is a strong match that an identifier does
    /// not settle, such as the same last name, first name and date of birth (issue #128). One of
    /// <see cref="NameDuplicateStrongMatchModes"/>: "Confirm" (default) lists the candidates and
    /// creates only once the user confirms the entry is a different person; "RequireReason" also
    /// asks for a reason. The confirmation is audited either way.
    /// </summary>
    public const string NameDuplicateStrongMatch = "NameDuplicateStrongMatch";

    /// <summary>
    /// What a new organization must carry when the request asks for the check (roadmap 1.13, D18): a comma-separated list of
    /// <c>Common.OrganizationRequiredFields</c> codes (Type, Premises, Phone), or "None". Defaults to the type alone when unset
    /// or invalid.
    /// </summary>
    public const string OrganizationRequiredFields = "OrganizationRequiredFields";

    /// <summary>
    /// What a location must carry beyond what its kind needs (roadmap 1.12, D2): a comma-separated list of
    /// <c>Common.LocationRequiredFields</c> codes (Zip, County, Coordinates), or "None", the default. It binds a create that says
    /// the location's kind, and a full save that changes the kind or where the location is.
    /// </summary>
    public const string LocationRequiredFields = "LocationRequiredFields";

    /// <summary>
    /// What creating a location does when one in the index is a strong match (roadmap 1.12, D12: the same address, the same two streets, or
    /// a named place's name in the same city), or saving one so that it becomes a match. One of <see cref="LocationDuplicateOnCreateModes"/>:
    /// "Confirm" (default) saves only once the user has said that it is a different place; "Advise" saves, and the screen shows the matches.
    /// Asked only of a caller that says it can answer (<c>CheckMatches</c>).
    /// </summary>
    public const string LocationDuplicateOnCreate = "LocationDuplicateOnCreate";

    /// <summary>
    /// How many months after a hazard note on a place was written, or last reviewed, its next review is due (roadmap 1.12, D17): 1 to
    /// <see cref="MaxPremiseNoteReviewMonths"/>. The day is set when the note is written or reviewed, so a change of this counts from then on.
    /// </summary>
    public const string PremiseNoteReviewMonths = "PremiseNoteReviewMonths";
    public const int DefaultPremiseNoteReviewMonths = 12;
    public const int MaxPremiseNoteReviewMonths = 36;

    /// <summary>
    /// How many days after its review day a hazard note that nobody reviewed is still shown, marked as due (roadmap 1.12, D17): 0 to
    /// <see cref="MaxPremiseNoteLapseDays"/>. Then it is out of view, and kept.
    /// </summary>
    public const string PremiseNoteLapseDays = "PremiseNoteLapseDays";
    public const int DefaultPremiseNoteLapseDays = 90;
    public const int MaxPremiseNoteLapseDays = 365;

    /// <summary>
    /// "On" or "Off" (default): whether the jurisdiction's other agencies see this agency's hazard notes on the places they share (roadmap 1.12,
    /// D17; the owner's decision of 7 December 2026). They never see who wrote one or the report it was learned from.
    /// </summary>
    public const string PremiseNotesSharedInJurisdiction = "PremiseNotesSharedInJurisdiction";

    /// <summary>
    /// How many months after its last review (or after it was recorded, when never reviewed) an organization's contact is
    /// shown as due for review (roadmap 1.13, D13, owner decision 7): a whole number from 0 to
    /// <see cref="MaxOrganizationContactReviewMonths"/>, 0 for never. A due contact is shown, never hidden. Worked out with the
    /// reading agency's value, since a contact is the jurisdiction's and the setting each agency's (A9).
    /// </summary>
    public const string OrganizationContactReviewMonths = "OrganizationContactReviewMonths";

    public const int DefaultOrganizationContactReviewMonths = 12;
    public const int MaxOrganizationContactReviewMonths = 60;

    /// <summary>
    /// What creating a property item does when an existing item in the jurisdiction is a strong or
    /// very strong match on serial number or owner-applied number (roadmap 1.10, D9). One of
    /// <see cref="PropertyDuplicateMatchModes"/>: "Advise" creates and returns the candidates;
    /// "Confirm" (default) creates only once the user has reviewed the candidates shown;
    /// "RequireReason" also asks for a reason. Creating past a match is audited.
    /// </summary>
    public const string PropertyDuplicateMatch = "PropertyDuplicateMatch";

    /// <summary>
    /// What other agencies in the jurisdiction learn about this agency's thefts of a shared property
    /// item (roadmap 1.10, D10). One of <see cref="PropertyStolenNoticeModes"/>: "None" (default)
    /// tells them nothing; "AgencyName" shows "reported stolen by" the agency's name on the item and
    /// its cross-references while the agency holds a theft of it with no recovery after it.
    /// </summary>
    public const string PropertyStolenNotice = "PropertyStolenNotice";

    // ---- Property and evidence (roadmap 1.11, Documents/specs/1.11-evidence-custody.md, D27) ----

    /// <summary>
    /// How a generated evidence tag is written (roadmap 1.11, D3): a record number format (<c>yyyy</c> or <c>yy</c>, <c>mm</c>,
    /// <c>dd</c>, one run of <c>x</c>) whose other characters are capital letters, digits and dashes, 4 to 30 characters
    /// (<c>EvidenceTags.FormatProblem</c>). Default <see cref="DefaultEvidenceTagFormat"/>. Read when
    /// <see cref="EvidenceTagSource"/> is <c>Generated</c>.
    /// </summary>
    public const string EvidenceTagFormat = "EvidenceTagFormat";

    public const string DefaultEvidenceTagFormat = "EV-yyyy-xxxxxx";

    /// <summary>
    /// Where an evidence tag comes from (roadmap 1.11, D3): <c>Generated</c> (default) from <see cref="EvidenceTagFormat"/>, or
    /// <c>PrePrinted</c>, the number on the agency's pre-numbered bag (<c>EvidenceTagSources</c>).
    /// </summary>
    public const string EvidenceTagSource = "EvidenceTagSource";

    /// <summary>
    /// How an evidence label's barcode is printed (roadmap 1.11, D20): <c>Code128</c> (default), which every scanner reads, or
    /// <c>QrCode</c> (<c>EvidenceBarcodeSymbologies</c>). Either says the tag, or <c>LOC:</c> and a location's code, and nothing else.
    /// </summary>
    public const string EvidenceBarcodeSymbology = "EvidenceBarcodeSymbology";

    /// <summary>
    /// The label stock evidence labels print on (roadmap 1.11, D20): <c>Small</c>, <c>Medium</c> (default), <c>Large</c> or
    /// <c>Sheet</c> (<c>EvidenceLabelSizes</c>).
    /// </summary>
    public const string EvidenceLabelSize = "EvidenceLabelSize";

    /// <summary>
    /// The retention classes whose submission names a second person present, who confirms in their own session before a
    /// custodian accepts the item (roadmap 1.11, D5): a comma-separated list of <c>EvidenceRetentionClasses</c>, or <c>None</c>.
    /// Default <c>Drugs,Currency</c>. Changed with <c>evidence.manage</c> as well as <c>admin.config</c>.
    /// </summary>
    public const string EvidenceIntakeWitness = "EvidenceIntakeWitness";

    /// <summary>
    /// The retention class of each value of the agency's <c>EvidenceCategory</c> picklist (roadmap 1.11, D12):
    /// <c>Value=Class</c> pairs, comma-separated, or <c>None</c>; an unmapped category is <c>General</c>
    /// (<c>EvidenceCategoryClasses</c>). Default: the starter categories' classes. Changed with <c>evidence.manage</c> as well
    /// as <c>admin.config</c>.
    /// </summary>
    public const string EvidenceCategoryClasses = "EvidenceCategoryClasses";

    /// <summary>
    /// How long evidence is kept (roadmap 1.11, D12): a rule for each retention class and for each other reason an item is held, as
    /// <c>Name=Rule</c> pairs separated by commas, where a rule is <c>Intake:n</c>, <c>ReportClosed:n</c> or <c>OnSignOff</c>
    /// (<c>EvidenceRetentionRules</c>). Never under the state's floors (<c>StateProfile.EvidenceRetentionFloors</c>). Changed with
    /// <c>evidence.manage</c> as well.
    /// </summary>
    public const string EvidenceRetentionRules = "EvidenceRetentionRules";

    /// <summary>
    /// Who signs off every item that is or ever was held as evidence before anyone may approve its disposal (roadmap 1.11, D14):
    /// <c>CaseOfficer</c>, <c>Prosecutor</c>, both separated by a comma, or <c>None</c> (<c>EvidenceDispositionSignOffs</c>). Default both.
    /// The rules ask for the prosecutor in some cases whatever this says. Changed with <c>evidence.manage</c> as well.
    /// </summary>
    public const string EvidenceDispositionSignOffs = "EvidenceDispositionSignOffs";

    /// <summary>
    /// Whether a second person watches each destruction of evidence and confirms it in their own session (roadmap 1.11, D15):
    /// <c>Required</c> (the default) or <c>NotRequired</c> (<c>EvidenceDestructionWitness</c>). Changed with <c>evidence.manage</c> as well.
    /// </summary>
    public const string EvidenceDestructionWitness = "EvidenceDestructionWitness";

    /// <summary>
    /// A looser <see cref="EvidenceIntakeWitness"/> that waits its 30 days (roadmap 1.11, D27): when it takes effect, then the value
    /// (<c>WaitingChange</c>). The setting's own row keeps the value in force until then. Written by the settings commands alone.
    /// </summary>
    public const string EvidenceIntakeWitnessPending = "EvidenceIntakeWitnessPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="EvidenceCategoryClasses"/>.</summary>
    public const string EvidenceCategoryClassesPending = "EvidenceCategoryClassesPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="EvidenceRetentionRules"/>.</summary>
    public const string EvidenceRetentionRulesPending = "EvidenceRetentionRulesPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="EvidenceDispositionSignOffs"/>.</summary>
    public const string EvidenceDispositionSignOffsPending = "EvidenceDispositionSignOffsPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="EvidenceDestructionWitness"/>.</summary>
    public const string EvidenceDestructionWitnessPending = "EvidenceDestructionWitnessPending";

    /// <summary>
    /// The states the agency left while it held evidence, each with the time its evidence rules stop applying, 30 days after the change
    /// (roadmap 1.11, D27; owner, 9 December 2026): <c>TX 2027-01-21T15:04:05Z</c>, comma-separated (<c>FormerState</c>). Written by the
    /// settings commands alone.
    /// </summary>
    public const string EvidenceFormerStates = "EvidenceFormerStates";

    /// <summary>
    /// Whether the agency adds fields of its own to its incident reports (roadmap 4.11, D17): <c>On</c> or <c>Off</c>, off everywhere but
    /// on the demo, whose seeder writes it, until a public copy of a report can hold their answers. That release takes it away.
    /// </summary>
    public const string AddedFieldsEnabled = "AddedFieldsEnabled";

    /// <summary>
    /// Where the systems of digital evidence show a recording (roadmap 1.11, D22): an https address with <c>{id}</c> for the
    /// recording's id, for each value of the agency's <c>DigitalEvidenceSystem</c> picklist, as <c>System=Address</c> pairs
    /// separated by <c>|</c>, or <c>None</c> (<c>DigitalEvidenceLinks</c>). Default <c>None</c>: ids are shown without a link.
    /// </summary>
    public const string DigitalEvidenceLinkTemplates = "DigitalEvidenceLinkTemplates";

    // ---- Field contacts (roadmap 1.17, Documents/specs/1.17-field-interviews.md, "Settings") ----

    /// <summary>
    /// The kinds of field contact whose legal basis is asked for before the contact is submitted (D7): <c>FieldContactKind</c>
    /// values, comma-separated. Always includes <c>Detention</c> and <c>MotorVehicleStop</c>, whatever is stored
    /// (<c>FieldContactSettings.BasisRequiredKinds</c>), which are also the default.
    /// </summary>
    public const string FieldContactBasisRequiredKinds = "FieldContactBasisRequiredKinds";

    /// <summary>
    /// The person roles on a field contact (<c>FieldContactPersonRole</c> values, comma-separated) whose person, under the
    /// adult criminal age on the contact's date, makes the contact a juvenile's that only qualified users see (D15). Always
    /// includes <c>Contacted</c> and <c>Driver</c>, whatever is stored (<c>FieldContactSettings.JuvenileRestrictionRoles</c>).
    /// Default: all four.
    /// </summary>
    public const string FieldContactJuvenileRestrictionRoles = "FieldContactJuvenileRestrictionRoles";

    /// <summary>
    /// Which submitted field contacts go to the review queue (D11): one of <c>FieldContactReviewModes</c>. Default
    /// <c>DetentionsAndNotableStops</c> (the owner's ruling of 20 December 2026). A review is never an approval gate.
    /// </summary>
    public const string FieldContactReview = "FieldContactReview";

    /// <summary>
    /// Months from a field contact's date to its expiry (D19). Whole number 12 to 60. Changed with <c>fieldcontact.manage</c>
    /// as well as <c>admin.config</c>, because a shorter period makes contacts ready for a disposal that cannot be undone.
    /// </summary>
    public const string FieldContactRetentionMonths = "FieldContactRetentionMonths";
    public const int DefaultFieldContactRetentionMonths = 36;

    /// <summary>
    /// The same for a juvenile's contact, whole number 6 to 60: the shorter of the two periods applies. Changed as
    /// <see cref="FieldContactRetentionMonths"/> is.
    /// </summary>
    public const string FieldContactJuvenileRetentionMonths = "FieldContactJuvenileRetentionMonths";
    public const int DefaultFieldContactJuvenileRetentionMonths = 12;

    /// <summary>
    /// Whether a disposal of expired field contacts needs a second person to confirm it (D20): <c>AnotherUser</c> (default)
    /// or <c>SameUserMayConfirm</c>. Changed with <c>fieldcontact.manage</c> as well as <c>admin.config</c>.
    /// </summary>
    public const string FieldContactDisposalConfirmation = "FieldContactDisposalConfirmation";

    /// <summary>
    /// Whether a search of the field contacts asks for its purpose, which is kept on the search's audit row (D21):
    /// <c>Off</c> (default) or <c>Required</c>.
    /// </summary>
    public const string FieldContactSearchPurpose = "FieldContactSearchPurpose";

    // ---- Attachments (roadmap 1.8, Documents/specs/1.8-attachments.md, "Settings") ----

    /// <summary>
    /// Which kinds of file may be attached to a record (roadmap 1.8, D9): a comma-separated list of <see cref="RecordFileKinds"/>
    /// codes, at least one. Default <c>Image,Pdf</c>; office documents, text and sound are the agency's to turn on. Narrowing it
    /// refuses new uploads only; a stored file is never touched.
    /// </summary>
    public const string AttachmentFileKinds = "AttachmentFileKinds";

    /// <summary>The largest file accepted, in megabytes (roadmap 1.8): 1 to 100, default 25. Lowering it refuses new uploads only.</summary>
    public const string AttachmentMaxFileMegabytes = "AttachmentMaxFileMegabytes";

    public const int DefaultAttachmentMaxFileMegabytes = 25;
    public const int MinAttachmentMaxFileMegabytes = 1;
    public const int MaxAttachmentMaxFileMegabytes = 100;

    /// <summary>
    /// How many attachments one record may hold, counted per agency and without removed ones (roadmap 1.8, D6 and D11):
    /// 10 to 1000, default 200.
    /// </summary>
    public const string AttachmentMaxPerRecord = "AttachmentMaxPerRecord";

    public const int DefaultAttachmentMaxPerRecord = 200;
    public const int MinAttachmentMaxPerRecord = 10;
    public const int MaxAttachmentMaxPerRecord = 1000;

    /// <summary>
    /// Whether an attachment needs a type from the agency's <c>AttachmentType</c> picklist (roadmap 1.8, D5): <c>On</c>
    /// (default) or <c>Off</c>.
    /// </summary>
    public const string AttachmentTypeRequired = "AttachmentTypeRequired";

    public const string DefaultAttachmentTypeRequired = "On";

    /// <summary>
    /// What every vehicle record must carry (roadmap 1.9, D9): a comma-separated list of
    /// <see cref="VehicleRequiredFields"/> codes, or "None" (default).
    /// </summary>
    public const string VehicleRequiredFields = "VehicleRequiredFields";

    /// <summary>
    /// What creating a vehicle does when an existing vehicle in the jurisdiction is a strong or better
    /// match on VIN, plate or owner-applied number (roadmap 1.9, D10), on create and when a save sets or
    /// changes the VIN. One of
    /// <see cref="VehicleDuplicateMatchModes"/>: "Advise", "Confirm" (default) or "RequireReason", as for
    /// property. Creating past a match is audited.
    /// </summary>
    public const string VehicleDuplicateMatch = "VehicleDuplicateMatch";

    /// <summary>
    /// What creating a vehicle does when its conforming VIN is already another vehicle's (roadmap 1.9,
    /// D10), also when a save sets or changes a VIN. One of <see cref="VehicleDuplicateVinMatchModes"/>: "Block"
    /// (default) refuses when nothing contradicts the match and asks for a reason when the make or year does;
    /// "RequireReason" always allows it with a reason.
    /// </summary>
    public const string VehicleDuplicateVinMatch = "VehicleDuplicateVinMatch";

    /// <summary>
    /// Which vehicle statuses need <c>vehicle.supervise</c> to record (roadmap 1.9, D8): a comma-separated list of
    /// <see cref="VehicleStatusValues"/>, or "None". Default "Released". Removing any status entry needs it whatever
    /// this says.
    /// </summary>
    public const string VehicleStatusSupervised = "VehicleStatusSupervised";

    /// <summary>
    /// Which of the agency's vehicle statuses another agency in the jurisdiction learns of (roadmap 1.9, D7): a
    /// comma-separated list of <see cref="VehicleStatusValues"/>, or "None" (default). They see the status and this
    /// agency's name while its latest entry on the vehicle has a listed status; never the date, report or remarks.
    /// </summary>
    public const string VehicleStatusNotice = "VehicleStatusNotice";

    /// <summary>
    /// Whether the citation vehicle indexer makes and links vehicle records from the agency's issued citations (roadmap 1.9,
    /// D17): <see cref="VehicleIndexFromCitationsModes.On"/> (default) or <see cref="VehicleIndexFromCitationsModes.Off"/>. Off
    /// marks the citations the indexer reaches <c>Off</c> and makes nothing; back to On queues them again. A user can still
    /// link a citation by hand.
    /// </summary>
    public const string VehicleIndexFromCitations = "VehicleIndexFromCitations";

    /// <summary>
    /// How many days before its stated expiry an order in effect is flagged "expiring soon" on lists and name records
    /// (roadmap 1.18, D15). Whole number 0 to 90; 0 switches the flag off. Read through
    /// <c>ProtectionOrderSettings.ExpiringSoonDays</c>.
    /// </summary>
    public const string ProtectionOrderExpiringSoonDays = "ProtectionOrderExpiringSoonDays";
    public const int DefaultProtectionOrderExpiringSoonDays = 14;

    /// <summary>
    /// Days from a warrant's state file entry (or, when none is recorded, the date it was received) to its first
    /// validation (roadmap 1.16, D18, D22). Whole number 30 to 90: no later than the NCIC cycle in the ncic-cjis digest.
    /// </summary>
    public const string WarrantFirstValidationDays = "WarrantFirstValidationDays";
    public const int DefaultWarrantFirstValidationDays = 90;

    /// <summary>Months between a warrant's validations after the first (roadmap 1.16, D18, D22). Whole number 1 to 12.</summary>
    public const string WarrantValidationMonths = "WarrantValidationMonths";
    public const int DefaultWarrantValidationMonths = 12;

    /// <summary>
    /// What a reader of warrants without the sealed-warrant permission learns of a sealed warrant (roadmap 1.16, D21):
    /// <c>RestrictedNotice</c> (the default: that a restricted warrant exists, no details) or <c>Hidden</c> (nothing).
    /// </summary>
    public const string SealedWarrantNotice = "SealedWarrantNotice";

    /// <summary>
    /// How close in time, in minutes, an existing incident at the same location has to have occurred
    /// for a new one to be flagged as a possible duplicate report of the same call (roadmap 2.7). The
    /// warning never stops the report. A whole number from 0 to 1440, where 0 checks only the CFS
    /// number; defaults to <see cref="DefaultIncidentDuplicateWindowMinutes"/> when unset or unparsable.
    /// </summary>
    public const string IncidentDuplicateWindowMinutes = "IncidentDuplicateWindowMinutes";

    /// <summary>
    /// Fallback for <see cref="IncidentDuplicateWindowMinutes"/>: an hour either side, long enough for
    /// two officers' differing estimates of when the same call happened.
    /// </summary>
    public const int DefaultIncidentDuplicateWindowMinutes = 60;

    /// <summary>The largest <see cref="IncidentDuplicateWindowMinutes"/>: a day either side.</summary>
    public const int MaxIncidentDuplicateWindowMinutes = 1440;

    /// <summary>
    /// What happens when an incident report is opened. One of <see cref="CaseIntakeModes"/>:
    /// "Queue" (default) opens an unassigned case for a supervisor to screen and assign;
    /// "ReportingOfficer" opens it already assigned to the officer who wrote the report, which
    /// is how a small agency works; "Manual" opens no case until a supervisor does so from the
    /// incident page.
    /// </summary>
    public const string CaseIntakeMode = "CaseIntakeMode";

    /// <summary>
    /// Days without logged activity or a new supplement after which an assigned, open case shows
    /// in the "No recent activity" queue. A whole number from 1 to 365; defaults to
    /// <see cref="DefaultCaseStalledAfterDays"/> when unset or unparsable.
    /// </summary>
    public const string CaseStalledAfterDays = "CaseStalledAfterDays";

    /// <summary>Fallback for <see cref="CaseStalledAfterDays"/>: a month, the usual progress-report interval.</summary>
    public const int DefaultCaseStalledAfterDays = 30;

    /// <summary>
    /// Days an active case may go without a new supplement before its progress supplement is
    /// overdue. The clock starts when the case becomes active or is assigned to a new
    /// investigator; pending statuses (lab, warrant, prosecution) stop it. A whole number from
    /// 0 to 365, where 0 turns the requirement off; defaults to
    /// <see cref="DefaultCaseSupplementIntervalDays"/> when unset or unparsable.
    /// </summary>
    public const string CaseSupplementIntervalDays = "CaseSupplementIntervalDays";

    /// <summary>Fallback for <see cref="CaseSupplementIntervalDays"/>: a progress supplement every 30 days, a common policy.</summary>
    public const int DefaultCaseSupplementIntervalDays = 30;

    /// <summary>
    /// Optional weights for the solvability score that sorts the screening queue, as
    /// "FactorCode=weight" pairs separated by commas or semicolons (see
    /// <see cref="SolvabilityWeights"/>). Unset means not used: every factor present counts one.
    /// </summary>
    public const string CaseSolvabilityWeights = "CaseSolvabilityWeights";

    /// <summary>
    /// Score under which the screening queue marks a case as below the agency's threshold. A whole
    /// number from 0 to 1000, where 0 (the default) turns it off. The mark is advice for the
    /// screener; it never closes a case.
    /// </summary>
    public const string CaseSolvabilityThreshold = "CaseSolvabilityThreshold";

    /// <summary>Fallback for <see cref="CaseSolvabilityThreshold"/>: 0, which turns the threshold off.</summary>
    public const int DefaultCaseSolvabilityThreshold = 0;

    /// <summary>
    /// Whether unit and division scopes follow the agency's structure (roadmap 1.3). One of
    /// <see cref="OrganizationScopes"/>: "AgencyWide" (default) means unit and division scope behave as agency scope,
    /// so an agency with no structure works as before; "Units" means they cover the records owned by the user's
    /// units, once the agency has built its structure and assigned its people. Modules limited to units apply either way.
    /// </summary>
    public const string OrganizationScope = "OrganizationScope";

    /// <summary>
    /// D27's separation of user administration from restricted access, the <c>user-admin-restricted</c> rule (roadmap 1.3 PR
    /// 7c). One of <see cref="SeparationModes"/>: "Warn" (default) lists the roles and users that hold <c>admin.users</c> or
    /// <c>admin.roles</c> together with a restricted-access permission, and records first, as a warning row, a grant of
    /// restricted access the administrator does not hold; "Enforce" refuses a role or user save that adds to such a conflict,
    /// and refuses the grant the row would record, so no agency administrator gives restricted access they lack (D37 leaves
    /// it to Super, who has no path to an agency user's roles yet); "Off" does neither.
    /// </summary>
    public const string UserAdminRestrictedMode = "UserAdminRestrictedMode";

    /// <summary>
    /// Who approves suspending or closing a case. One of <see cref="CaseClosureApprovalModes"/>:
    /// "Supervisor" (default) means the investigator asks and a supervisor who is not working the
    /// case approves or returns the request; "SelfApproval" lets the investigator suspend or close
    /// their own case in one step, for an agency with nobody else to approve.
    /// </summary>
    public const string CaseClosureApproval = "CaseClosureApproval";

    /// <summary>
    /// What the packet checklist does with an item nobody answered when a case is filed with the
    /// prosecutor. One of <see cref="CaseFilingChecklistModes"/>: "Warn" (default) files anyway and
    /// lists the item as not answered; "Block" refuses until every item is included, pending or not
    /// applicable. The items themselves are the agency's <c>FilingChecklistItem</c> picklist.
    /// </summary>
    public const string CaseFilingChecklistMode = "CaseFilingChecklistMode";

    /// <summary>
    /// The prosecutor's intake deadline for a defendant in custody, in days from the arrest: a case
    /// still not filed after this many days is flagged in the "To file" queue. A whole number from
    /// 0 to 30, where 0 (the default) shows the days in custody without flagging any. This is the
    /// receiving office's own rule, not the statutory release periods, so the agency sets it.
    /// </summary>
    public const string CaseFilingInCustodyDays = "CaseFilingInCustodyDays";

    /// <summary>Fallback for <see cref="CaseFilingInCustodyDays"/>: 0, which shows the days in custody without flagging any.</summary>
    public const int DefaultCaseFilingInCustodyDays = 0;

    /// <summary>
    /// Which citation elements, beyond the ones the law requires, must be filled in before a citation
    /// can be issued: codes from <see cref="CitationIssueRequirements.Optional"/> separated by commas
    /// (for example "ViolationStatute,OfficerIdentifier"), or "None". The legal minimum (defendant
    /// name and address, offense, its date, time and place, officer, court and court address, and the
    /// appearance date and time) is always required and cannot be removed here. Unset means
    /// <see cref="CitationIssueRequirements.RecommendedOptional"/>.
    /// </summary>
    public const string CitationIssueRequiredFields = "CitationIssueRequiredFields";

    /// <summary>
    /// The fewest days between a citation's issue date and the court appearance it sets. A whole
    /// number from 0 to 60, and never under the agency's state floor
    /// (<see cref="StateProfile.MinimumCitationDaysToAppearance"/>: 10 in Texas, none on file
    /// elsewhere): an agency may set a longer minimum, never a shorter one. Defaults to
    /// <see cref="DefaultCitationMinimumDaysToAppearance"/> when unset or unparsable; a stored value
    /// under the floor (saved before the floor existed) is read as the floor.
    /// </summary>
    public const string CitationMinimumDaysToAppearance = "CitationMinimumDaysToAppearance";

    /// <summary>
    /// The agency's wording of the notice a citation carries about alternatives to paying the full fine
    /// and costs for a person unable to pay (Texas: Code of Criminal Procedure art. 14.06(b)(4)), printed
    /// on the Texas citation. Unset means the state's default
    /// (<see cref="StateProfile.DefaultCitationFineAlternativesNotice"/>). The notice is required, so a
    /// set value cannot be blank. At most <see cref="MaxCitationFineAlternativesNoticeLength"/> characters.
    /// </summary>
    public const string CitationFineAlternativesNotice = "CitationFineAlternativesNotice";

    public const int MaxCitationFineAlternativesNoticeLength = MaxValueLength;

    /// <summary>
    /// The telephone number to make a compliment or complaint about a ticket, citation or warning a peace officer
    /// issued (Texas: Code of Criminal Procedure art. 2B.0053(b)(4)), printed on the Texas citation with the
    /// <see cref="CitationComplaintMailingAddress"/> and <see cref="CitationComplaintEmail"/> that are set. Empty by
    /// default: unset, nothing is printed. Offered only where the state has the duty
    /// (<see cref="StateProfile.CitationComplaintContactAuthority"/>).
    /// </summary>
    public const string CitationComplaintPhone = "CitationComplaintPhone";

    public const int MaxCitationComplaintPhoneLength = 30;

    /// <summary>
    /// The mailing address for a compliment or complaint, one line (art. 2B.0053(b)(4)); see
    /// <see cref="CitationComplaintPhone"/>. At most <see cref="MaxCitationComplaintMailingAddressLength"/> characters.
    /// </summary>
    public const string CitationComplaintMailingAddress = "CitationComplaintMailingAddress";

    public const int MaxCitationComplaintMailingAddressLength = 150;

    /// <summary>
    /// The e-mail address for a compliment or complaint (art. 2B.0053(b)(4)); see <see cref="CitationComplaintPhone"/>.
    /// At most <see cref="MaxCitationComplaintEmailLength"/> characters.
    /// </summary>
    public const string CitationComplaintEmail = "CitationComplaintEmail";

    public const int MaxCitationComplaintEmailLength = 100;

    /// <summary>
    /// Whether a correction to an issued citation needs a reason. One of <see cref="CitationCorrectionReasonModes"/>:
    /// "Required" (default) refuses a correction without one; "Optional" asks for it but saves without. Either way the
    /// correction is kept in the citation's history with who and when, and every change is in the audit trail.
    /// </summary>
    public const string CitationCorrectionReason = "CitationCorrectionReason";

    /// <summary>
    /// The Texas floor under <see cref="CitationMinimumDaysToAppearance"/>: 10 days, the minimum Texas
    /// sets for a traffic notice to appear unless the person demands an earlier hearing (Transportation
    /// Code sec. 543.006(a), verified 2026-11-22). A citation record does not reliably say whether it is
    /// a traffic notice to appear (the offense may be free text, with no linked charge or violation
    /// box), so in Texas the floor applies to every citation. That is stricter than the law for
    /// non-traffic citations, which configuration may be. Applied through
    /// <see cref="StateProfile.MinimumCitationDaysToAppearance"/>, so it binds only Texas agencies.
    /// </summary>
    public const int TexasMinimumCitationDaysToAppearance = 10;

    /// <summary>
    /// Fallback for <see cref="CitationMinimumDaysToAppearance"/>: 10 days, the Texas floor and a
    /// recommended default elsewhere.
    /// </summary>
    public const int DefaultCitationMinimumDaysToAppearance = TexasMinimumCitationDaysToAppearance;

    /// <summary>
    /// What an incident report must contain before it can be opened (leave Draft) and again before
    /// it can be closed: a comma-separated list of <see cref="IncidentReportRequirements"/> codes
    /// (OccurredOn, Location, Description, Narrative, Charge, FamilyViolence), or "None". Defaults to
    /// <see cref="IncidentReportRequirements.DefaultFor"/> (occurred time, location and a narrative, and in Texas the family violence section)
    /// when unset or invalid.
    /// </summary>
    public const string IncidentRequiredFields = "IncidentRequiredFields";

    /// <summary>
    /// Which report types need a supervisor's approval before they become part of the record (roadmap 1.1): a
    /// comma-separated list of <see cref="ReportApprovalTypes"/> (Incident, Supplement, Arrest), or "None". Unset
    /// or holding an unknown type means <see cref="ReportApprovalTypes.Default"/>, every incident report and its
    /// supplements. Where incidents need approval a report leaves Draft only when a reviewer approves it.
    /// </summary>
    public const string ReportApprovalRequired = "ReportApprovalRequired";

    /// <summary>
    /// Whether a reviewer may approve a report they wrote or changed. One of <see cref="ReportApprovalModes"/>:
    /// "Supervisor" (default) means someone who did not write or change the report approves it; "SelfApproval"
    /// lets an author who holds the approve permission approve it, recorded as a self-approval. Who may approve
    /// at all is the <c>incident.approve</c> permission, set per role on the Roles page.
    /// </summary>
    public const string ReportApprovalMode = "ReportApprovalMode";

    /// <summary>
    /// What NIBRS errors found by the incident check do to an approval. One of
    /// <see cref="ReportApprovalNibrsModes"/>: "Warn" (default) shows and records them; "Block" refuses the
    /// approval until they are fixed. Findings never stop a submission.
    /// </summary>
    public const string ReportApprovalNibrsErrors = "ReportApprovalNibrsErrors";

    /// <summary>
    /// What a change to an approved report needs (1.1 PR 3). One of <see cref="ReportAmendmentModes"/>: "Audited"
    /// (default) records the amendment and its reason and keeps the report approved; "RequiresReapproval" sends it back
    /// for approval on the first change in the amendment.
    /// </summary>
    public const string ReportAmendmentMode = "ReportAmendmentMode";

    /// <summary>
    /// Records' own check of incident reports after a supervisor approves them (post-MVP item 14,
    /// <c>Documents/specs/records-review.md</c>): "Off" (default), or the day it starts, written yyyy-MM-dd. Reports approved
    /// from that day, in the agency's time zone, are listed for Records; older ones never are. The day is today or later
    /// when it is set.
    /// </summary>
    public const string RecordsReviewFrom = "RecordsReviewFrom";

    /// <summary>The value of <see cref="RecordsReviewFrom"/> that switches the check off.</summary>
    public const string DefaultRecordsReviewFrom = "Off";

    /// <summary>
    /// Who may write a supplement on an opened report (post-MVP item 3, <c>Documents/specs/supplements-from-the-incident.md</c>).
    /// One of <see cref="SupplementWriters"/>, each taking in the one before it: "Case" (only those working the report's
    /// case), "Involved" (default: also anyone who may edit the report, and the officers named on it) or "ReportWriters" (also anyone who writes reports and can see it).
    /// </summary>
    public const string SupplementWriting = "SupplementWriting";

    /// <summary>
    /// How the agency's probable cause affidavits end (post-MVP item 12, PR 2): one of <see cref="AffidavitForms"/>. "Oath" (default):
    /// sworn to and subscribed before somebody who may give an oath. "Declaration": the affiant's own declaration under penalty of
    /// perjury, where the state's law has one (<see cref="AffidavitRules.HasDeclarationForm"/>) and the agency's magistrates take it.
    /// Offered only in such a state.
    /// </summary>
    public const string AffidavitForm = "AffidavitForm";

    /// <summary>
    /// The agency's own words on its probable cause affidavits (post-MVP item 12, PR 2), printed after the statement and above the
    /// affiant's signature, so the affiant swears to them with the rest. Unset prints none. It adds to the wording and takes nothing
    /// out of it: the title, the heading and the closing words are the state profile's (<see cref="AffidavitRules.Wording"/>).
    /// </summary>
    public const string AffidavitAddedLine = "AffidavitAddedLine";

    public const int MaxAffidavitAddedLineLength = 500;

    // ---- Prints and exports (1.7) ----

    /// <summary>
    /// The heading at the top of every printed report, e.g. "City of Example Police Department". Unset means the
    /// agency's name. At most <see cref="MaxPrintHeaderTextLength"/> characters.
    /// </summary>
    public const string PrintHeaderText = "PrintHeaderText";

    /// <summary>
    /// The notice a maintenance banner shows signed-in users until <see cref="MaintenanceNoticeAtUtc"/> (roadmap 2.9), for
    /// example "The system restarts for an update; save your work first." The banner shows the time in the agency's time zone. Unset or empty: no banner. At most
    /// <see cref="MaxMaintenanceNoticeLength"/> characters.
    /// </summary>
    public const string MaintenanceNoticeMessage = "MaintenanceNoticeMessage";

    /// <summary>When the maintenance the notice announces begins, a UTC instant such as <c>2026-12-07T09:07:00Z</c>. The banner shows until then.</summary>
    public const string MaintenanceNoticeAtUtc = "MaintenanceNoticeAtUtc";

    public const int MaxMaintenanceNoticeLength = 300;

    public const int MaxPrintHeaderTextLength = 120;

    /// <summary>
    /// The agency's handling caveat on every printed report, after the fixed <see cref="PrintInternalCopyLine"/>,
    /// which it cannot remove. Unset means <see cref="DefaultPrintMarking"/>. Up to
    /// <see cref="MaxPrintMarkingLength"/> characters; may be set blank to print only the fixed line. Not printed on
    /// a citation form, which is handed to the defendant.
    /// </summary>
    public const string PrintMarking = "PrintMarking";

    public const string DefaultPrintMarking = "Contains criminal justice information. For official use only.";

    public const int MaxPrintMarkingLength = 200;

    /// <summary>
    /// Printed first in the marking of every internal print. A print in 1.7 is an internal copy for the agency,
    /// prosecutors, courts and other criminal justice agencies; a public release is a different operation (1.19).
    /// </summary>
    public const string PrintInternalCopyLine = "Internal copy. Not a public release.";

    /// <summary>
    /// The incident report sections left out of a print made with the agency's default sections: a comma-separated list
    /// of <see cref="PrintSections.Incident"/> codes, or "none". Every other section prints, so a section added later
    /// prints for every agency until it turns it off. Unset or invalid leaves none out. It replaced IncidentPrintSections,
    /// which listed the sections kept, so a section added later never reached an agency that had saved its own list; the
    /// PrintSectionsAsExclusions migration converted the stored lists.
    /// </summary>
    public const string IncidentPrintSectionsOff = "IncidentPrintSectionsOff";

    /// <summary>As <see cref="IncidentPrintSectionsOff"/>, for the arrest report (<see cref="PrintSections.Arrest"/>). It replaced ArrestPrintSections.</summary>
    public const string ArrestPrintSectionsOff = "ArrestPrintSectionsOff";

    /// <summary>As <see cref="IncidentPrintSectionsOff"/>, for the case report (<see cref="PrintSections.CaseReport"/>). It replaced CasePrintSections.</summary>
    public const string CasePrintSectionsOff = "CasePrintSectionsOff";

    /// <summary>
    /// The most rows one CSV export may hold. A filter that matches more is refused, and the refusal logged; the
    /// file is never cut short. A whole number from <see cref="MinExportMaxRows"/> to <see cref="MaxExportMaxRows"/>;
    /// defaults to <see cref="DefaultExportMaxRows"/> when unset or unparsable.
    /// </summary>
    public const string ExportMaxRows = "ExportMaxRows";

    public const int DefaultExportMaxRows = 10_000;
    public const int MinExportMaxRows = 100;
    public const int MaxExportMaxRows = 50_000;

    // ---- Records release (roadmap 1.19, Documents/specs/1.19-records-release.md) ----

    /// <summary>
    /// The agency's own target for answering a public records request, in <see cref="ReleaseResponseDayKind"/> days
    /// after it is received. Never later than the state's statutory date (Texas: the 10th business day, Gov't Code
    /// 552.301(b)); outside a state with a law on file, 0 means no target and the clerk enters each due date.
    /// </summary>
    public const string ReleaseResponseDays = "ReleaseResponseDays";

    /// <summary><c>BusinessDays</c> or <c>CalendarDays</c>: how <see cref="ReleaseResponseDays"/> is counted.</summary>
    public const string ReleaseResponseDayKind = "ReleaseResponseDayKind";

    /// <summary>How many business days before a deadline the request queue marks a request "due soon"; 0 switches it off.</summary>
    public const string ReleaseDueSoonBusinessDays = "ReleaseDueSoonBusinessDays";

    public const int DefaultReleaseDueSoonBusinessDays = 3;

    /// <summary>The optional holidays the officer for public information observes (Texas: Gov't Code 552.0031(c)).</summary>
    public const string ReleaseObservedOptionalHolidays = "ReleaseObservedOptionalHolidays";

    /// <summary>
    /// The days on which the agency observes a statutory holiday that falls on a weekend: each the Friday before or the
    /// Monday after it (Texas: 552.0031(e), whichever the body observes).
    /// </summary>
    public const string ReleaseObservedHolidayDays = "ReleaseObservedHolidayDays";

    /// <summary>The agency's designated nonbusiness days, as dates (Texas: at most 10 a calendar year, 552.0031(f)).</summary>
    public const string ReleaseNonBusinessDays = "ReleaseNonBusinessDays";

    /// <summary>Whether someone who decided a release copy's contents may also issue it.</summary>
    public const string ReleaseIssueSeparation = "ReleaseIssueSeparation";

    /// <summary>The agency's line printed on every page of a release copy, after the fixed public-copy line.</summary>
    public const string ReleaseCopyMarking = "ReleaseCopyMarking";

    /// <summary>The agency's notice printed after the list of what a release copy withholds.</summary>
    public const string ReleaseRedactionNotice = "ReleaseRedactionNotice";

    /// <summary>
    /// The title printed under the name of whoever signs a letter to a requester (roadmap 3.4). Its default is the state's
    /// name for the office where its public records law is on file (Texas: the officer for public information).
    /// </summary>
    public const string ReleaseOfficerTitle = "ReleaseOfficerTitle";

    /// <summary>The agency's address and contact line, printed under its heading on a letter to a requester (roadmap 3.4).</summary>
    public const string ReleaseLetterAddressLine = "ReleaseLetterAddressLine";

    /// <summary>
    /// The agency's rates for copies of public information (roadmap 3.4), in cents, as <c>ReleaseFeeRates</c> writes them.
    /// Unset: the agency has not confirmed its rates, and no estimate is made.
    /// </summary>
    public const string ReleaseFeeRates = "ReleaseFeeRates";

    /// <summary>
    /// Whether the agency has more than 15 full-time employees, which sets the estimate above which a deposit may be asked
    /// for (Texas: Gov't Code 552.263(a)(2)). No default: asked the first time a deposit is.
    /// </summary>
    public const string ReleaseLargeStaff = "ReleaseLargeStaff";

    /// <summary>
    /// The agency's notice printed on an internal print whose victim pseudonyms replaced the victims' names (roadmap 1.19
    /// PR 6, D26). Its default names the state's pseudonym law where one is on file
    /// (<see cref="StateProfile.VictimPseudonymLawName"/>). Up to <see cref="MaxPseudonymPrintNoticeLength"/> characters;
    /// blank prints the fixed line alone (<see cref="PseudonymPrintLine"/>), which cannot be removed.
    /// </summary>
    public const string PseudonymPrintNotice = "PseudonymPrintNotice";

    public const int MaxPseudonymPrintNoticeLength = 300;

    /// <summary>
    /// Whether internal screens show a victim's pseudonym in place of their true name (roadmap 1.27): <c>On</c> or
    /// <c>Off</c>. With it on, the incident's screens (its people and linked arrestees, NIBRS segments, narratives,
    /// property, linked arrests and citations, relationships), the daily activity screen, case activities, review queues
    /// and locks that name a narrative, a name's links and profile sources, and the name print show the pseudonym and
    /// withhold the victim's date of birth, address, phone and name record id, and free text has their details replaced,
    /// except to a user holding <c>records.pseudonym</c> at a scope covering the incident, whose every view of the true
    /// name is audited. The citation's own screens and the prosecutor's filing packet keep the true name. The default
    /// follows the state (<see cref="StateProfile.RequiresPseudonymOnInternalRecords"/>): on in Texas, which may not turn
    /// it off; off elsewhere.
    /// </summary>
    public const string PseudonymOnScreens = "PseudonymOnScreens";

    /// <summary>The fixed line every print that substituted a pseudonym carries, before the agency's notice.</summary>
    public const string PseudonymPrintLine = "Victim pseudonyms replace the victims' names on this copy, and the date of birth, address and telephone number recorded for each of those victims are withheld.";

    /// <summary>
    /// Who may confirm the scope of a court order (roadmap 1.20, decision D32): <c>AnotherUser</c> (default: not the
    /// person who declared the scope complete) or <c>SameUserMayConfirm</c>, for a records unit of one.
    /// </summary>
    public const string CourtOrderConfirmation = "CourtOrderConfirmation";

    /// <summary>
    /// The agency's target, in calendar days after receipt, for carrying out a court order whose law gives no count
    /// (Texas: an expunction, art. 55A.353 says "on receipt"). 1 to 365, default 30. Shown as "agency target", never as
    /// a deadline; a statutory date is never moved by it.
    /// </summary>
    public const string CourtOrderTargetDays = "CourtOrderTargetDays";

    public const int DefaultCourtOrderTargetDays = 30;

    /// <summary>
    /// Who, inside the agency, may see a record a court ordered restricted from the public (roadmap 1.20; 3.3 D15):
    /// <c>AllReaders</c> (default: whoever could read it still can) or <c>PermissionOnly</c> (only holders of
    /// <c>restricted.nondisclosure</c>). See <see cref="NondisclosureAccesses"/>.
    /// </summary>
    public const string NondisclosureAccess = "NondisclosureAccess";

    /// <summary>
    /// How a release copy cites what it withholds under an order of nondisclosure (roadmap 1.20; 3.3 D26): <c>Shared</c>
    /// (default) or <c>Specific</c>. See <see cref="NondisclosureReleaseCitations"/>.
    /// </summary>
    public const string NondisclosureReleaseCitation = "NondisclosureReleaseCitation";

    /// <summary>
    /// Whether an order that ended keeps the court and the cause number when the register forgets the person it was about (3.3 D28): <c>Off</c>
    /// (default) or <c>On</c>, for an agency whose legal adviser wants them.
    /// </summary>
    public const string CourtOrderKeepsCourtReference = "CourtOrderKeepsCourtReference";

    public const string DefaultCourtOrderKeepsCourtReference = "Off";

    /// <summary>
    /// How long the agency keeps its incident reports, each with its case, arrests and citations (roadmap 1.20R, D5): a rule for each band
    /// of offenses, as <c>A=Keep,B=25y|item</c> (<c>RetentionRuleSet</c>). Every default is <c>Keep</c>. Never under the state's records
    /// schedule (<c>StateProfile.RecordsSchedule</c>). Changed with <c>retention.approve</c> as well as <c>admin.config</c>, as is every
    /// setting of the area.
    /// </summary>
    public const string RecordsRetentionRulesIncidents = "RecordsRetentionRulesIncidents";

    /// <summary>As <see cref="RecordsRetentionRulesIncidents"/>, for arrests linked to no incident.</summary>
    public const string RecordsRetentionRulesArrests = "RecordsRetentionRulesArrests";

    /// <summary>As <see cref="RecordsRetentionRulesIncidents"/>, for citations linked to no incident.</summary>
    public const string RecordsRetentionRulesCitations = "RecordsRetentionRulesCitations";

    /// <summary>As <see cref="RecordsRetentionRulesIncidents"/>, for what is no report, by series: <c>IndexEntry=Keep</c>.</summary>
    public const string RecordsRetentionRulesOther = "RecordsRetentionRulesOther";

    /// <summary>
    /// The band of each NIBRS offense code, for the retention of the incidents that carry it (roadmap 1.20R, D4):
    /// <c>A=90D,C=90G</c>, or <c>None</c> (<c>RetentionOffenseBands</c>). A code left out is in the band the state's table has it in
    /// (<c>StateRecordsSchedule.OffenseBands</c>), or in the gravest where there is none.
    /// </summary>
    public const string RetentionOffenseBands = "RetentionOffenseBands";

    /// <summary>
    /// Who may approve a batch of records for destruction (roadmap 1.20R): <c>AnotherUser</c> (the default: not the person who proposed it)
    /// or <c>SameUserMayApprove</c>, for a records unit of one (<c>RetentionApprovals</c>).
    /// </summary>
    public const string RetentionApproval = "RetentionApproval";

    /// <summary>Whole days between a batch being proposed and the first day it may be approved (roadmap 1.20R, D17): 0 to 90, default 14.</summary>
    public const string RetentionReviewDays = "RetentionReviewDays";

    public const int DefaultRetentionReviewDays = 14;

    /// <summary>
    /// The most months ahead a hold's review date may be (roadmap 1.20R, D10): 1 to 60, default 12. A review date that has passed releases
    /// nothing.
    /// </summary>
    public const string RetentionHoldReviewMonths = "RetentionHoldReviewMonths";

    public const int DefaultRetentionHoldReviewMonths = 12;

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RecordsRetentionRulesIncidents"/> (roadmap 1.20R, D6).</summary>
    public const string RecordsRetentionRulesIncidentsPending = "RecordsRetentionRulesIncidentsPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RecordsRetentionRulesArrests"/>.</summary>
    public const string RecordsRetentionRulesArrestsPending = "RecordsRetentionRulesArrestsPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RecordsRetentionRulesCitations"/>.</summary>
    public const string RecordsRetentionRulesCitationsPending = "RecordsRetentionRulesCitationsPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RecordsRetentionRulesOther"/>.</summary>
    public const string RecordsRetentionRulesOtherPending = "RecordsRetentionRulesOtherPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RetentionOffenseBands"/>.</summary>
    public const string RetentionOffenseBandsPending = "RetentionOffenseBandsPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RetentionApproval"/>.</summary>
    public const string RetentionApprovalPending = "RetentionApprovalPending";

    /// <summary>As <see cref="EvidenceIntakeWitnessPending"/>, for <see cref="RetentionReviewDays"/>.</summary>
    public const string RetentionReviewDaysPending = "RetentionReviewDaysPending";

    /// <summary>
    /// The states the agency left while its records schedule let anything go, each with the time that state's schedule, and how grave it has each
    /// offense, stop applying, 30 days after the change (roadmap 1.20R, D6), written as <see cref="EvidenceFormerStates"/> is. Written by the
    /// settings commands alone.
    /// </summary>
    public const string RetentionFormerStates = "RetentionFormerStates";

    /// <summary>
    /// The agency's wording of a letter to the court about an order (3.3 D10). Unset means the state's text
    /// (<see cref="StateProfile.DefaultCourtOrderLetterText"/>), and none where no law asks for the letter. At most
    /// <see cref="MaxCourtOrderLetterLength"/> characters. The certificate has no wording of its own to set.
    /// </summary>
    public const string CourtOrderLetterSealingVerified = "CourtOrderLetterSealingVerified";

    /// <inheritdoc cref="CourtOrderLetterSealingVerified"/>
    public const string CourtOrderLetterNoRecords = "CourtOrderLetterNoRecords";

    /// <inheritdoc cref="CourtOrderLetterSealingVerified"/>
    public const string CourtOrderLetterCannotIdentify = "CourtOrderLetterCannotIdentify";

    /// <inheritdoc cref="CourtOrderLetterSealingVerified"/>
    public const string CourtOrderLetterObliteration = "CourtOrderLetterObliteration";

    /// <inheritdoc cref="CourtOrderLetterSealingVerified"/>
    public const string CourtOrderLetterReturnOfRecords = "CourtOrderLetterReturnOfRecords";

    public const int MaxCourtOrderLetterLength = MaxValueLength;

    // ---- Reports and statistics (roadmap 1.21, Documents/specs/1.21-reports.md, "Configuration and defaults") ----

    /// <summary>The day a report's week starts on (D3): <c>Sunday</c> to <c>Saturday</c>.</summary>
    public const string ReportWeekStartsOn = "ReportWeekStartsOn";

    public const string DefaultReportWeekStartsOn = "Sunday";

    /// <summary>
    /// The month the agency's fiscal year starts in, 1 to 12, for fiscal-year groupings (D3). The default comes from the
    /// state (<see cref="StateProfile.DefaultFiscalYearStartMonth"/>).
    /// </summary>
    public const string ReportFiscalYearStartMonth = "ReportFiscalYearStartMonth";

    /// <summary>The first day of one of the agency's 28-day periods, as yyyy-MM-dd; the others run 28 days apart from it (D3).</summary>
    public const string ReportPeriodAnchorDate = "ReportPeriodAnchorDate";

    /// <summary>4 January 2026, a Sunday (the spec's recommended anchor).</summary>
    public const string DefaultReportPeriodAnchorDate = "2026-01-04";

    /// <summary>
    /// The smallest count public statistics print (D43): a demographic cell or a juvenile total below it prints "fewer
    /// than" it. 5 to 20; 5 is the lowest common threshold, so an agency may only be more cautious.
    /// </summary>
    public const string PublicMinimumCellCount = "PublicMinimumCellCount";

    public const int DefaultPublicMinimumCellCount = 5;
    public const int MinPublicMinimumCellCount = 5;
    public const int MaxPublicMinimumCellCount = 20;

    /// <summary>
    /// How many results each group of the search box shows before "More" (roadmap 1.14, D19). 5 to 50; no law sets it.
    /// </summary>
    public const string SearchResultsPerGroup = "SearchResultsPerGroup";

    public const int DefaultSearchResultsPerGroup = 10;
    public const int MinSearchResultsPerGroup = 5;
    public const int MaxSearchResultsPerGroup = 50;

    /// <summary>
    /// Whether the search box also lists persons whose last or first name sounds like a word typed, after the exact
    /// matches (roadmap 1.14, D5): <c>On</c> or <c>Off</c>.
    /// </summary>
    public const string SearchSoundsLike = "SearchSoundsLike";

    public const string DefaultSearchSoundsLike = "On";

    /// <summary>
    /// How many days a record stays on a user's own list of recently opened records (roadmap 5.1): 1 to
    /// <see cref="MaxRecentRecordsDays"/>. No law sets it; the list is a convenience, and the audit log keeps who opened what.
    /// </summary>
    public const string RecentRecordsDays = "RecentRecordsDays";

    public const int DefaultRecentRecordsDays = 30;
    public const int MinRecentRecordsDays = 1;
    public const int MaxRecentRecordsDays = 90;

    /// <summary>
    /// How many days a notification stays on a user's home page (roadmap 4.4) when they do not clear it: 1 to
    /// <see cref="MaxWorkNoticeDays"/>. No law sets it; the record's own history keeps what happened.
    /// </summary>
    public const string WorkNoticeDays = "WorkNoticeDays";

    public const int DefaultWorkNoticeDays = 30;
    public const int MinWorkNoticeDays = 1;
    public const int MaxWorkNoticeDays = 90;

    /// <summary>
    /// How many days ahead the personnel, person and role screens mark a unit assignment, or a role given for dates, that is about to
    /// end (roadmap 1.3R): 0, for no mark, to <see cref="MaxAssignmentEndingNoticeDays"/>. No law sets it, and nothing ends sooner or
    /// later because of it.
    /// </summary>
    public const string AssignmentEndingNoticeDays = "AssignmentEndingNoticeDays";

    public const int DefaultAssignmentEndingNoticeDays = 14;
    public const int MinAssignmentEndingNoticeDays = 0;
    public const int MaxAssignmentEndingNoticeDays = 60;

    /// <summary>How precisely public outputs give a location (D42): <c>HundredBlock</c>, or <c>Area</c> where blocks hold one house.</summary>
    public const string PublicLocationPrecision = "PublicLocationPrecision";

    /// <summary>
    /// What public outputs give as a place's area (roadmap 1.12, D24): <c>Zip</c>, its ZIP code, or a kind of the agency's own layers
    /// (<see cref="AreaLayerKinds"/>).
    /// </summary>
    public const string PublicAreaLayer = "PublicAreaLayer";

    /// <summary>
    /// NIBRS Group A codes the agency treats as sensitive on public outputs besides the fixed list (D39(b)), which it cannot
    /// remove. Default <c>370</c> (the owner's ruling of 6 December), which it may take out.
    /// </summary>
    public const string PublicSensitiveOffensesExtra = "PublicSensitiveOffensesExtra";

    /// <summary>How precisely the media blotter gives when an offense occurred (D38): <c>Hour</c>, <c>FourHours</c> or <c>DateOnly</c>.</summary>
    public const string BlotterTimePrecision = "BlotterTimePrecision";

    /// <summary>Whether the person who prepared a public output, or confirmed one of its held rows, may also issue it (D40).</summary>
    public const string PublicOutputIssueSeparation = "PublicOutputIssueSeparation";

    /// <summary>The agency's line on the media blotter and on public statistics (D41).</summary>
    public const string BlotterMarking = "BlotterMarking";

    public const string DefaultBlotterMarking = "Preliminary information from reports received. It may change as cases are investigated.";

    public const int MaxBlotterMarkingLength = 200;

    /// <summary>
    /// What the media blotter prints in place of an arrest charge's catalog description when the charge is in an offense
    /// category that can reveal family violence or a child (the owner's ruling of 4 December; spec 1.21, D38): a crime against
    /// a person or a robbery (the categories family violence is decided for, D5), a nonviolent family offense (90F),
    /// pornography (370), or a charge with no NIBRS code. The charge's level still prints. 1 to 60 characters.
    /// </summary>
    public const string BlotterNeutralChargeLabel = "BlotterNeutralChargeLabel";

    public const string DefaultBlotterNeutralChargeLabel = "Charge not described";

    public const int MaxBlotterNeutralChargeLabelLength = 60;

    /// <summary>
    /// How the media blotter names an arrest's most serious charge outside the categories it labels (the owner's ruling of
    /// 6 December, ruling 2; spec 1.21, D38): <c>NibrsOffense</c> (the default) prints the FBI's name for the charge's NIBRS
    /// offense, as the blotter names an incident's offenses; <c>CatalogDescription</c> prints the charge catalog's description,
    /// which can name a family member, a child or a protective order. A labelled charge prints
    /// <see cref="BlotterNeutralChargeLabel"/> either way.
    /// </summary>
    public const string BlotterChargeWording = "BlotterChargeWording";

    /// <summary>
    /// The roles whose members may prepare the media blotter and public statistics (D40; the owner's ruling on the spec's
    /// question 2): role names separated by commas, or <c>None</c>. Default <c>Command</c>. A named role must hold
    /// <c>reports.public</c>, <c>restricted.juvenile</c> and <c>restricted.sensitive</c> in the agency, or the setting refuses
    /// it. Issuing needs <c>reports.public</c> but no named role, so a second person who does not prepare can issue.
    /// </summary>
    public const string PublicOutputPreparerRoles = "PublicOutputPreparerRoles";

    public const string DefaultPublicOutputPreparerRoles = "Command";

    /// <summary>
    /// Whether public statistics count sealed, nondisclosure-restricted and Internal records, as the agency's NIBRS submission
    /// counts them (D37; the owner's ruling on the spec's question 6): <c>Count</c> (the default) or <c>LeaveOut</c>. Leaving
    /// them out is stricter, and the figures then differ from the submission's, which every table says.
    /// </summary>
    public const string PublicStatisticsRestrictedRecords = "PublicStatisticsRestrictedRecords";

    // ---- The audit log's own settings (roadmap 1.4, D6 and D20; Documents/specs/1.4-complete-audit.md) ----
    // Changed only by SetAuditSettingsCommand, under audit.manage (CJIS AU-9(4)): never by the agency settings commands,
    // an import or setup.

    /// <summary>
    /// How long the agency's access rows (views, searches, prints, exports, sign-ins, refusals) are kept, in whole days:
    /// <see cref="MinAuditAccessRetentionDays"/> to <see cref="MaxAuditAccessRetentionDays"/>, default
    /// <see cref="DefaultAuditAccessRetentionDays"/>. Change, account and integrity rows are never purged.
    /// </summary>
    public const string AuditAccessRetentionDays = "AuditAccessRetentionDays";

    /// <summary>Three years: a whole CSA triennial audit cycle.</summary>
    public const int DefaultAuditAccessRetentionDays = 1095;

    /// <summary>One year, the CJIS Security Policy's floor (AU-11). No agency may keep its access rows for less.</summary>
    public const int MinAuditAccessRetentionDays = 365;

    /// <summary>A hundred years.</summary>
    public const int MaxAuditAccessRetentionDays = 36500;

    /// <summary>
    /// <c>true</c> while no access row of the agency may be purged, whatever its age (litigation, an internal
    /// investigation); default <c>false</c>.
    /// </summary>
    public const string AuditPurgeSuspended = "AuditPurgeSuspended";

    /// <summary>
    /// <c>true</c> to record the successful reference reads too (picklists, the charge catalog, settings reads, lock state):
    /// stricter only (CJIS AU-12 b); default <c>false</c>, when they are recorded only when refused or failed.
    /// </summary>
    public const string AuditRecordReferenceReads = "AuditRecordReferenceReads";

    /// <summary>
    /// How many different identifiers each user may look up in the audit log in an hour (roadmap 1.4 PR 6b2, the owner's
    /// ruling of 6 December 2026): <see cref="MinAuditIdentifierLookupsPerHour"/> (none: the lookup is off) to
    /// <see cref="MaxAuditIdentifierLookupsPerHour"/>, default <see cref="DefaultAuditIdentifierLookupsPerHour"/>. Each lookup
    /// makes the application tokenize a value of the reader's choosing and test it against the whole trail, so the limit
    /// bounds how fast someone can try guesses at a number with few possible values (a date of birth, a phone number).
    /// </summary>
    public const string AuditIdentifierLookupsPerHour = "AuditIdentifierLookupsPerHour";

    /// <summary>Ten: an investigator's questions in an hour, not a guesser's.</summary>
    public const int DefaultAuditIdentifierLookupsPerHour = 10;

    /// <summary>None: an agency may switch the lookup off.</summary>
    public const int MinAuditIdentifierLookupsPerHour = 0;

    /// <summary>A hundred.</summary>
    public const int MaxAuditIdentifierLookupsPerHour = 100;

    // ---- Sign-in and sessions (roadmap 1.5) ----

    /// <summary>
    /// Whole hours from a session's full sign-in until it ends, whatever the activity (roadmap 1.5, D6; CJIS Security Policy
    /// IA-5 j (10) and IA-5 o (2)): <see cref="MinSessionAbsoluteLimitHours"/> to <see cref="MaxSessionAbsoluteLimitHours"/>,
    /// default <see cref="DefaultSessionAbsoluteLimitHours"/>. A session takes the strictest value among every agency its
    /// account belongs to (D8).
    /// </summary>
    public const string SessionAbsoluteLimitHours = "SessionAbsoluteLimitHours";

    /// <summary>The policy's maximum, and the default.</summary>
    public const int DefaultSessionAbsoluteLimitHours = 12;

    public const int MinSessionAbsoluteLimitHours = 1;

    /// <summary>CJIS IA-5 j (10): re-authenticate at least every 12 hours. No agency may set more.</summary>
    public const int MaxSessionAbsoluteLimitHours = 12;

    /// <summary>
    /// Whole minutes without activity after which a session locks (roadmap 1.5, D4, D5; CJIS Security Policy IA-5 j (11) and
    /// AC-11): <see cref="MinSessionIdleLockMinutes"/> to <see cref="MaxSessionIdleLockMinutes"/>, default
    /// <see cref="DefaultSessionIdleLockMinutes"/>. A session takes the strictest value among every agency its account belongs
    /// to (D8). Unlocking takes the password, and from <see cref="SessionUnlockSecondFactorMinutes"/> of inactivity the second
    /// factor too (IA-5 o (2)), so at the default every unlock asks for both.
    /// </summary>
    public const string SessionIdleLockMinutes = "SessionIdleLockMinutes";

    /// <summary>The policy's maximum, and the default.</summary>
    public const int DefaultSessionIdleLockMinutes = 30;

    public const int MinSessionIdleLockMinutes = 5;

    /// <summary>CJIS IA-5 j (11) and AC-11: a session locks after at most 30 minutes of inactivity. No agency may set more.</summary>
    public const int MaxSessionIdleLockMinutes = 30;

    /// <summary>
    /// Minutes of inactivity from which an unlock asks for the second factor as well as the password (CJIS IA-5 o (2): a
    /// password may extend a session only within 30 minutes). Fixed by the policy, not an agency's choice.
    /// </summary>
    public const int SessionUnlockSecondFactorMinutes = 30;

    /// <summary>
    /// Whole minutes since a session's sign-in or latest password check within which an administrator's change (a privileged
    /// function), or anybody's replacement of their own authenticator app or recovery codes, goes ahead without asking for the
    /// password again (roadmap 1.5 PR 7b, D19; CJIS Security Policy IA-11, AC-6(1) and IA-5 n): <see cref="MinPrivilegedReauthenticationMinutes"/>, which asks for each change, to
    /// <see cref="MaxPrivilegedReauthenticationMinutes"/>, default <see cref="DefaultPrivilegedReauthenticationMinutes"/>. A
    /// session takes the strictest value among every agency its account belongs to (D8).
    /// </summary>
    public const string PrivilegedReauthenticationMinutes = "PrivilegedReauthenticationMinutes";

    /// <summary>The owner's choice of 6 December 2026, and the longest.</summary>
    public const int DefaultPrivilegedReauthenticationMinutes = 15;

    /// <summary>Asks for the password before each change.</summary>
    public const int MinPrivilegedReauthenticationMinutes = 0;

    /// <summary>The policy sets no number for IA-11's privileged functions; the owner set this one. No agency may set more.</summary>
    public const int MaxPrivilegedReauthenticationMinutes = 15;

    /// <summary>
    /// The fewest characters (Unicode code points) a password may have (roadmap 1.5 PR 6a, D13; CJIS Security Policy
    /// IA-5(1)(a)(5)): <see cref="MinPasswordMinimumLength"/> to <see cref="MaxPasswordMinimumLength"/>, default
    /// <see cref="DefaultPasswordMinimumLength"/>. A rule about the account, so the account's primary agency's value
    /// applies, not a member agency's (D8); an account in no agency (Super) gets the default.
    /// </summary>
    public const string PasswordMinimumLength = "PasswordMinimumLength";

    /// <summary>The owner's choice of 6 December 2026 (spec 1.5, "Owner decisions", 7).</summary>
    public const int DefaultPasswordMinimumLength = 12;

    /// <summary>CJIS IA-5(1)(a)(5): at least 8 characters. No agency may set less.</summary>
    public const int MinPasswordMinimumLength = 8;

    /// <summary>A quarter of <see cref="MaxPasswordLength"/>, so every allowed password length stays open to a passphrase.</summary>
    public const int MaxPasswordMinimumLength = 64;

    /// <summary>
    /// The most characters a password may have (D13; IA-5(1)(a)(7): long passphrases allowed, never truncated). Fixed, not an
    /// agency's choice.
    /// </summary>
    public const int MaxPasswordLength = 256;

    /// <summary>
    /// The most days a password may be used before a sign-in asks for a new one (roadmap 1.5 PR 6b, D14; CJIS Security Policy
    /// IA-5 f): <see cref="MinPasswordMaxAgeDays"/> to <see cref="MaxPasswordMaxAgeDays"/>, default
    /// <see cref="DefaultPasswordMaxAgeDays"/>. As <see cref="PasswordMinimumLength"/>, the account's primary agency's value
    /// applies; an account in no agency (Super) gets the default.
    /// </summary>
    public const string PasswordMaxAgeDays = "PasswordMaxAgeDays";

    /// <summary>The owner's choice of 6 December 2026 (spec 1.5, "Owner decisions", 4), and the longest.</summary>
    public const int DefaultPasswordMaxAgeDays = 365;

    public const int MinPasswordMaxAgeDays = 30;

    /// <summary>
    /// IA-5 f, read as a yearly change of passwords too, until the policy's own text or the state's CJIS office says otherwise.
    /// No agency may set more.
    /// </summary>
    public const int MaxPasswordMaxAgeDays = 365;

    /// <summary>
    /// The version of the banned password list bundled with the application (its download date), shown on the settings
    /// page beside <see cref="PasswordMinimumLength"/>. Repeats the <c>Version</c> line of
    /// <c>Shared.Infrastructure/Identity/BannedPasswords/version.txt</c>; <c>BannedPasswordListTests</c> fails when they
    /// differ, so the quarterly refresh updates both.
    /// </summary>
    public const string BannedPasswordListVersion = "2026-12-12";

    // ---- Interfaces (roadmap 1G.0, the specification's "Settings"; D34) ----
    // What the law or the CJIS Security Policy fixes is not a setting: a key's 365-day ceiling (IA-5 f), the 90-day rule
    // for an unused key (AC-2(3)), the release table's first limit, TLS on every hop and AES-256 for stored content.

    /// <summary>Days a message's content is kept before it is deleted (D32): 30 to 365, default 90.</summary>
    public const string InterfaceContentDays = "InterfaceContentDays";
    public const int DefaultInterfaceContentDays = 90;
    public const int MinInterfaceContentDays = 30;
    public const int MaxInterfaceContentDays = 365;

    /// <summary>
    /// Days a call for service is kept here before it is deleted (D11, D34): 365 to 3,650, never under the period on file for the
    /// agency's state (<see cref="StateProfile.MinimumCallRetentionDays"/>). Not set by default, and then no call is deleted: a
    /// state's schedule can ask for a person's decision first (Texas: an appraisal for historical value).
    /// </summary>
    public const string InterfaceCallDays = "InterfaceCallDays";
    public const int MinInterfaceCallDays = 365;
    public const int MaxInterfaceCallDays = 3650;

    /// <summary>
    /// Days after an arrest in which its report is due at the state's criminal history file, for an arrest that carries a charge
    /// the arresting agency reports (post-MVP item 5): the arrests list and the arrest's page say which still lack a state tracking
    /// number, and by when it is due. Not set, neither says anything. The default is the state's own
    /// (<see cref="StateProfile.ArrestReportDays"/>: 7 in Texas, none on file elsewhere), and where the state has one the agency may
    /// only shorten it.
    /// </summary>
    public const string ArrestReportDays = "ArrestReportDays";
    public const int MinArrestReportDays = 1;
    public const int MaxArrestReportDays = 60;

    /// <summary>
    /// Hours after an arrest by which a magistrate sees the person (post-MVP item 5): the arrest's page and two filters of the arrests list
    /// say who is due and who is past it. The default is the state's own (<see cref="StateProfile.ArrestMagistrateHours"/>: 48 in Texas,
    /// none on file elsewhere), and where the state has one the agency may only shorten it. Not set, only the hours gone are shown.
    /// </summary>
    public const string ArrestMagistrateHours = "ArrestMagistrateHours";

    /// <summary>
    /// Hours after an arrest without a warrant by which a person held for a misdemeanor is released when no magistrate has found probable
    /// cause (<see cref="StateProfile.ArrestMisdemeanorReleaseHours"/>: 24 in Texas, none on file elsewhere). As
    /// <see cref="ArrestMagistrateHours"/>, shortened and never lengthened.
    /// </summary>
    public const string ArrestMisdemeanorReleaseHours = "ArrestMisdemeanorReleaseHours";

    /// <summary>As <see cref="ArrestMisdemeanorReleaseHours"/>, for a felony (<see cref="StateProfile.ArrestFelonyReleaseHours"/>: 48 in Texas).</summary>
    public const string ArrestFelonyReleaseHours = "ArrestFelonyReleaseHours";

    public const int MinArrestLimitHours = 1;
    public const int MaxArrestLimitHours = 96;

    /// <summary>How many hours before the magistrate limit an arrest is shown as due: 0 to 96, default 24.</summary>
    public const string ArrestMagistrateWarningHours = "ArrestMagistrateWarningHours";
    public const int DefaultArrestMagistrateWarningHours = 24;

    /// <summary>How many hours before a release limit an arrest is shown as due: 0 to 96, default 6.</summary>
    public const string ArrestReleaseWarningHours = "ArrestReleaseWarningHours";
    public const int DefaultArrestReleaseWarningHours = 6;

    public const int MinArrestWarningHours = 0;
    public const int MaxArrestWarningHours = 96;

    /// <summary>
    /// The arrest types made on a warrant, by their picklist values (<see cref="ArrestWarrantTypes"/>): the release limits are for an
    /// arrest without one. A type that is not listed counts as made without a warrant, so its clock runs rather than being missed.
    /// </summary>
    public const string ArrestWarrantTypes = "ArrestWarrantTypes";

    /// <summary>
    /// Most hours a juvenile is in a juvenile processing office (post-MVP item 6): the arrest's page and the arrests list say who is near it
    /// or past it. The default is the state's own (<see cref="StateProfile.JuvenileProcessingHours"/>: 6 in Texas, none on file elsewhere),
    /// and where the state has one the agency may only shorten it. Not set, only the hours gone are shown.
    /// </summary>
    public const string JuvenileProcessingHours = "JuvenileProcessingHours";

    /// <summary>How many hours before that limit a juvenile is shown as due out: 0 to 96, default 2.</summary>
    public const string JuvenileProcessingWarningHours = "JuvenileProcessingWarningHours";
    public const int DefaultJuvenileProcessingWarningHours = 2;

    /// <summary>
    /// Hours after a juvenile is taken into custody from which a parent or guardian not told yet is pointed out: 1 to 24, default 2. The
    /// laws on file ask for it "promptly" and give no hours, so the number is the agency's own in every state.
    /// </summary>
    public const string JuvenileParentNoticeHours = "JuvenileParentNoticeHours";
    public const int DefaultJuvenileParentNoticeHours = 2;
    public const int MinJuvenileParentNoticeHours = 1;
    public const int MaxJuvenileParentNoticeHours = 24;

    /// <summary>
    /// Days after a juvenile is taken into custody by which their case is referred to juvenile court or handled in another way the law
    /// allows. The default is the state's own (<see cref="StateProfile.JuvenileReferralDays"/>: 10 in Texas, none on file elsewhere), and
    /// where the state has one the agency may only shorten it. Not set, nothing is said of it.
    /// </summary>
    public const string JuvenileReferralDays = "JuvenileReferralDays";
    public const int MinJuvenileReferralDays = 1;
    public const int MaxJuvenileReferralDays = 60;

    /// <summary>How many days before that day a case not referred yet is shown as due: 0 to 30, default 3.</summary>
    public const string JuvenileReferralWarningDays = "JuvenileReferralWarningDays";
    public const int DefaultJuvenileReferralWarningDays = 3;
    public const int MinJuvenileReferralWarningDays = 0;
    public const int MaxJuvenileReferralWarningDays = 30;

    /// <summary>Hours an old key still works after a rotation (D28): 0 to 72, default 24.</summary>
    public const string InterfaceKeyGraceHours = "InterfaceKeyGraceHours";
    public const int DefaultInterfaceKeyGraceHours = 24;
    public const int MinInterfaceKeyGraceHours = 0;
    public const int MaxInterfaceKeyGraceHours = 72;

    /// <summary>
    /// Days before a key must be replaced (D29): 30 to 365, default 365. The ceiling is the CJIS Security Policy's
    /// (IA-5 f: authenticators changed annually); an agency may choose fewer, never more.
    /// </summary>
    public const string InterfaceKeyLifetimeDays = "InterfaceKeyLifetimeDays";
    public const int DefaultInterfaceKeyLifetimeDays = 365;
    public const int MinInterfaceKeyLifetimeDays = 30;
    public const int MaxInterfaceKeyLifetimeDays = 365;

    /// <summary>Tries before a message is marked failed (D9, D27): 3 to 20, default 10.</summary>
    public const string InterfaceSendTries = "InterfaceSendTries";
    public const int DefaultInterfaceSendTries = 10;
    public const int MinInterfaceSendTries = 3;
    public const int MaxInterfaceSendTries = 20;

    /// <summary>Minutes a connection goes without an answer before the in-app alert (D27): 1 to 60, default 5.</summary>
    public const string InterfaceNoAnswerAlertMinutes = "InterfaceNoAnswerAlertMinutes";
    public const int DefaultInterfaceNoAnswerAlertMinutes = 5;
    public const int MinInterfaceNoAnswerAlertMinutes = 1;
    public const int MaxInterfaceNoAnswerAlertMinutes = 60;

    /// <summary>
    /// Days a held or failed message stays in the in-app alert (1G.0 PR 9): 1 to 30, default 7. It stays in the monitor longer, as
    /// long as what it carried is kept.
    /// </summary>
    public const string InterfaceAlertDays = "InterfaceAlertDays";
    public const int DefaultInterfaceAlertDays = 7;
    public const int MinInterfaceAlertDays = 1;
    public const int MaxInterfaceAlertDays = 30;

    /// <summary>Minutes before the review queue's oldest item is flagged: 5 to 1,440, default 30.</summary>
    public const string InterfaceQueueFlagMinutes = "InterfaceQueueFlagMinutes";
    public const int DefaultInterfaceQueueFlagMinutes = 30;
    public const int MinInterfaceQueueFlagMinutes = 5;
    public const int MaxInterfaceQueueFlagMinutes = 1440;

    /// <summary>
    /// RETIRED with roadmap 1G.0 PR 22 (automatic acceptance, A25): it is no setting any more, and nothing reads it. Whether a connection's
    /// calls start draft reports is that connection's rule for the kind "draft reports from calls", on its page. The key stays for the
    /// migration that moved each agency's choice onto its connections and set the stored rows to <c>Off</c> (the release before reads
    /// them), for the configuration import, which leaves it out of a file that still names it, and for PR 26b, which deletes the rows.
    /// </summary>
    public const string InterfaceCallDrafts = "InterfaceCallDrafts";

    /// <summary>The settings that were retired, by key: a configuration file that names one imports without it (<c>ConfigurationImportPlan</c>).</summary>
    public static readonly IReadOnlyDictionary<string, string> RetiredSettings = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [InterfaceCallDrafts] = "This setting is retired. Whether a connection's calls start draft reports is set on that connection's page, under Incoming data.",
    };

    /// <summary>
    /// How old a call may be, in days since dispatch received it, for its draft to be made (D17): 1 to 30, default 7. An older one waits
    /// in the review queue, so a file of last year's calls starts no reports.
    /// </summary>
    public const string InterfaceCallDraftDays = "InterfaceCallDraftDays";
    public const int DefaultInterfaceCallDraftDays = 7;
    public const int MinInterfaceCallDraftDays = 1;
    public const int MaxInterfaceCallDraftDays = 30;

    /// <summary>
    /// How many minutes the engine goes on looking, once a minute, for a report that somebody is editing before it leaves dispatch's
    /// correction of it to a person (roadmap 1G.0 PR 22, automatic acceptance): 0 to 120, default 15. 0: it is left at the first look.
    /// A longer wait makes the engine patient, not bolder: it never takes or breaks a lock.
    /// </summary>
    public const string InterfaceAcceptLockWaitMinutes = "InterfaceAcceptLockWaitMinutes";
    public const int DefaultInterfaceAcceptLockWaitMinutes = 15;
    public const int MinInterfaceAcceptLockWaitMinutes = 0;
    public const int MaxInterfaceAcceptLockWaitMinutes = 120;

    /// <summary>
    /// Whether a second person must put a change live (D35): <c>On</c> or <c>Off</c> (default). On: the person who last
    /// changed a connection (and, from later PRs, a mapping or a rule) cannot put it live.
    /// </summary>
    public const string InterfaceSecondPersonActivates = "InterfaceSecondPersonActivates";
    public const string DefaultInterfaceSecondPersonActivates = "Off";

    // ---- State and national lookups (roadmap 1G.1, Documents/specs/1G.1-state-and-national-lookups.md, "Settings") ----

    /// <summary>Whether every lookup needs a reason (D9): <c>On</c> (default) or <c>Off</c>. Criminal history will always need one.</summary>
    public const string LookupReasonRequired = "LookupReasonRequired";
    public const string DefaultLookupReasonRequired = "On";

    /// <summary>How many seconds the sources of a lookup are waited for before one that is silent reads "no answer in time" (D25): 15 to 300, default 60.</summary>
    public const string LookupWaitSeconds = "LookupWaitSeconds";
    public const int DefaultLookupWaitSeconds = 60;
    public const int MinLookupWaitSeconds = 15;
    public const int MaxLookupWaitSeconds = 300;

    /// <summary>
    /// How many minutes the answers to a lookup are held for the person who asked, from the later of the last answer and the end of the wait (D12): 1 to 30,
    /// default 15. Never past an hour from the ask, whatever this says.
    /// </summary>
    public const string LookupAnswerMinutes = "LookupAnswerMinutes";
    public const int DefaultLookupAnswerMinutes = 15;
    public const int MinLookupAnswerMinutes = 1;
    public const int MaxLookupAnswerMinutes = 30;

    /// <summary>How many lookups one person may run in an hour (D10): 10 to 600, default 120.</summary>
    public const string LookupsPerHour = "LookupsPerHour";
    public const int DefaultLookupsPerHour = 120;
    public const int MinLookupsPerHour = 10;
    public const int MaxLookupsPerHour = 600;

    /// <summary>How many days ahead an operator and who keeps the operators are warned that a date runs out (D7): 0 to 90, default 30.</summary>
    public const string LookupExpiryWarningDays = "LookupExpiryWarningDays";
    public const int DefaultLookupExpiryWarningDays = 30;
    public const int MinLookupExpiryWarningDays = 0;
    public const int MaxLookupExpiryWarningDays = 90;

    // ---- The region's values (roadmap 3.11, D12): once columns of JurisdictionConfiguration, now rows of JurisdictionSetting. ----

    /// <summary>The keyboard shortcut that starts a new record: a key combination, <c>Alt+N</c> by default.</summary>
    public const string HotkeyNew = "HotkeyNew";

    /// <summary>The keyboard shortcut that opens a record for editing, <c>F2</c> by default.</summary>
    public const string HotkeyModify = "HotkeyModify";

    /// <summary>The keyboard shortcut that saves, <c>Alt+S</c> by default.</summary>
    public const string HotkeySave = "HotkeySave";

    /// <summary>The keyboard shortcut that releases a record's lock, <c>Escape</c> by default.</summary>
    public const string HotkeyRelease = "HotkeyRelease";

    /// <summary>
    /// Whether a new person whose FBI number exactly matches one existing person is linked to that person instead of being
    /// created again: <c>On</c> or <c>Off</c> (default). The region's alone: its agencies share one name index.
    /// </summary>
    public const string AutoLinkNamesOnDefinitiveIdentifier = "AutoLinkNamesOnDefinitiveIdentifier";
    public const string DefaultAutoLinkNamesOnDefinitiveIdentifier = "Off";

    /// <summary>
    /// Whether the family violence section asks for a lethality assessment of each victim (post-MVP item 7): <c>On</c> or <c>Off</c>
    /// (default). An agency's own practice: no law on file asks for one.
    /// </summary>
    public const string FamilyViolenceLethality = "FamilyViolenceLethality";
    public const string DefaultFamilyViolenceLethality = "Off";

    /// <summary>
    /// Whether an arrest closes only when it is marked final, and an incident only when its arrests are closed: <c>On</c> or
    /// <c>Off</c> (default).
    /// </summary>
    public const string MustCloseAllArrests = "MustCloseAllArrests";
    public const string DefaultMustCloseAllArrests = "Off";

    /// <summary>
    /// Whether people may keep narrative templates of their own beside the region's, the agency's and their role's (roadmap 3.11,
    /// D32): <c>On</c> (default) or <c>Off</c>. Off, those they have are kept and not offered.
    /// </summary>
    public const string OwnNarrativeTemplates = "OwnNarrativeTemplates";
    public const string DefaultOwnNarrativeTemplates = "On";

    /// <summary>The citation close rule, <c>On</c> or <c>Off</c> (default); see the setting's description for what it does.</summary>
    public const string MustCloseAllCitations = "MustCloseAllCitations";
    public const string DefaultMustCloseAllCitations = "Off";

    // ---- A person's own (roadmap 3.11, D26): defaults for a device where they have chosen nothing, kept in UserSetting. ----

    /// <summary>How the screens are colored for a person: one of <see cref="DisplayThemes"/>. A choice made on a device comes first there.</summary>
    public const string Theme = "Theme";

    /// <summary>How large the controls and rows are for a person: one of <see cref="DisplayDensities"/>. A choice made on a device comes first there.</summary>
    public const string Density = "Density";

    // ---- A person's own lists (roadmap 3.11 PR 9b): the columns each record list leaves out for them, by column id, and the filter it starts
    // with. ListSettings (Application) holds which columns and filters each list has. ----

    /// <summary>The columns the incident list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string IncidentListColumns = "IncidentListColumns";

    /// <summary>The columns the call list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string CallListColumns = "CallListColumns";

    /// <summary>The columns the arrest list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string ArrestListColumns = "ArrestListColumns";

    /// <summary>The columns the citation list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string CitationListColumns = "CitationListColumns";

    /// <summary>The columns the field contact list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string FieldContactListColumns = "FieldContactListColumns";

    /// <summary>The columns the name list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string NameListColumns = "NameListColumns";

    /// <summary>The columns the location list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string LocationListColumns = "LocationListColumns";

    /// <summary>The columns the property list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string PropertyListColumns = "PropertyListColumns";

    /// <summary>The columns the evidence list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string EvidenceListColumns = "EvidenceListColumns";

    /// <summary>The columns the vehicle list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string VehicleListColumns = "VehicleListColumns";

    /// <summary>The columns the warrant list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string WarrantListColumns = "WarrantListColumns";

    /// <summary>The columns the protection order list leaves out for a person: a comma-separated list, or <c>None</c>.</summary>
    public const string ProtectionOrderListColumns = "ProtectionOrderListColumns";

    /// <summary>The filter the incident list starts with for a person, when it is opened with none.</summary>
    public const string IncidentListFilter = "IncidentListFilter";

    /// <summary>The filter the call list starts with for a person, when it is opened with none.</summary>
    public const string CallListFilter = "CallListFilter";

    /// <summary>The filter the arrest list starts with for a person, when it is opened with none.</summary>
    public const string ArrestListFilter = "ArrestListFilter";

    /// <summary>The filter the citation list starts with for a person, when it is opened with none.</summary>
    public const string CitationListFilter = "CitationListFilter";

    /// <summary>The filter the field contact list starts with for a person, when it is opened with none.</summary>
    public const string FieldContactListFilter = "FieldContactListFilter";

    /// <summary>The filter the warrant list starts with for a person, when it is opened with none.</summary>
    public const string WarrantListFilter = "WarrantListFilter";

    /// <summary>The filter the protection order list starts with for a person, when it is opened with none.</summary>
    public const string ProtectionOrderListFilter = "ProtectionOrderListFilter";

    // ---- By role (roadmap 3.11, D20 to D22): an agency's, one of its roles' (AgencyRoleSetting) or a person's own. ----

    /// <summary>Where a person starts after signing in: one of <see cref="StartingScreens"/>. One they can't open is passed over for them.</summary>
    public const string StartingScreen = "StartingScreen";

    /// <summary>
    /// The agency's roles from the highest-ranked down, by key: whose settings a person who holds several gets (D21). It says
    /// nothing about access, and no permission check reads it.
    /// </summary>
    public const string RoleOrder = "RoleOrder";

    // ---- The home page (Documents/specs/web-home.md, "The page by the person's job"): what a person's home page shows of the
    // work they may do. None gives or takes away access: each card is still read with its own permission. ----

    /// <summary>Whether home shows the queues of reports, arrests and field contacts waiting for review: one of <see cref="HomeWork"/>.</summary>
    public const string HomeReviewWork = "HomeReviewWork";

    /// <summary>Whether home shows the case queues a supervisor of investigations works: one of <see cref="HomeWork"/>.</summary>
    public const string HomeCaseQueues = "HomeCaseQueues";

    /// <summary>Whether home shows the records unit's queues: one of <see cref="HomeWork"/>.</summary>
    public const string HomeRecordsWork = "HomeRecordsWork";

    /// <summary>Where home has the buttons that start a new record: one of <see cref="HomeNewButtonPlaces"/>.</summary>
    public const string HomeNewButtons = "HomeNewButtons";

    /// <summary>How much of the agency's numbers home shows: one of <see cref="HomeNumberSizes"/>.</summary>
    public const string HomeNumbers = "HomeNumbers";
}

/// <summary>
/// Values for the settings that say whether the home page shows a kind of work (<see cref="ConfigurationKeys.HomeReviewWork"/>,
/// <see cref="ConfigurationKeys.HomeCaseQueues"/>, <see cref="ConfigurationKeys.HomeRecordsWork"/>). The web app reads them
/// (<c>web/src/features/home/layout.ts</c>).
/// </summary>
public static class HomeWork
{
    /// <summary>By the person's roles: a standard role's page as the product ships it, any other role's by what it may act on.</summary>
    public const string Automatic = "Automatic";
    public const string Shown = "Shown";
    public const string Hidden = "Hidden";
    public const string Default = Automatic;

    public static readonly IReadOnlyList<string> All = [Automatic, Shown, Hidden];
}

/// <summary>Values for <see cref="ConfigurationKeys.HomeNewButtons"/>.</summary>
public static class HomeNewButtonPlaces
{
    public const string Automatic = "Automatic";

    /// <summary>Before everything else on the page, for somebody who writes reports in the field.</summary>
    public const string First = "First";

    /// <summary>Under what is waiting.</summary>
    public const string Lower = "Lower";
    public const string Hidden = "Hidden";
    public const string Default = Automatic;

    public static readonly IReadOnlyList<string> All = [Automatic, First, Lower, Hidden];
}

/// <summary>Values for <see cref="ConfigurationKeys.HomeNumbers"/>.</summary>
public static class HomeNumberSizes
{
    public const string Automatic = "Automatic";

    /// <summary>The counts, the trend by month and the most reported offenses.</summary>
    public const string Full = "Full";

    /// <summary>Three counts on one row.</summary>
    public const string Brief = "Brief";
    public const string Hidden = "Hidden";
    public const string Default = Automatic;

    public static readonly IReadOnlyList<string> All = [Automatic, Full, Brief, Hidden];
}

/// <summary>Values for <see cref="ConfigurationKeys.StartingScreen"/>.</summary>
public static class StartingScreens
{
    public const string Home = "Home";

    /// <summary>The first record list of the menu that the person can read.</summary>
    public const string FirstList = "FirstList";
    public const string Search = "Search";
    public const string Default = Home;

    public static readonly IReadOnlyList<string> All = [Home, FirstList, Search];
}

/// <summary>Values for <see cref="ConfigurationKeys.Theme"/>, as the browser keeps a device's own choice (<c>preferences.ts</c>, <c>theme.js</c>).</summary>
public static class DisplayThemes
{
    /// <summary>Light or dark as the device itself is set.</summary>
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";
    public const string Default = System;

    public static readonly IReadOnlyList<string> All = [System, Light, Dark];
}

/// <summary>Values for <see cref="ConfigurationKeys.Density"/>, as the browser keeps a device's own choice (<c>preferences.ts</c>).</summary>
public static class DisplayDensities
{
    /// <summary>Sized for the device: larger where there is a touch screen (roadmap 1.23, D8).</summary>
    public const string Automatic = "auto";
    public const string Standard = "standard";

    /// <summary>Large controls whatever the device; the screens call it Touch.</summary>
    public const string Comfortable = "comfortable";
    public const string Compact = "compact";
    public const string Default = Automatic;

    public static readonly IReadOnlyList<string> All = [Automatic, Standard, Comfortable, Compact];
}

/// <summary>Values for <see cref="ConfigurationKeys.CaseIntakeMode"/>.</summary>
public static class CaseIntakeModes
{
    public const string Queue = "Queue";
    public const string ReportingOfficer = "ReportingOfficer";
    public const string Manual = "Manual";
    public const string Default = Queue;

    public static readonly IReadOnlyList<string> All = [Queue, ReportingOfficer, Manual];
}
