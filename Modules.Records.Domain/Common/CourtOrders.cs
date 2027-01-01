namespace Modules.Records.Domain.Common;

/// <summary>
/// The vocabulary of the court order register (roadmap 1.20 and 3.3, <c>Documents/specs/3.3-sealing-and-expunction.md</c>):
/// what an order does (its effect), what happens to each record in its scope (the disposition), where the order stands,
/// and which disposition each effect allows on each record type. The statutes differ in words and deadlines; what must
/// happen to data comes down to these.
/// </summary>
public static class CourtOrders
{
    /// <summary>The key of the per-agency, per-year number sequence (<c>CO-2026-000012</c>).</summary>
    public const string SequenceKey = "CourtOrder";

    public static string FormatNumber(int year, long number) => $"CO-{year}-{number:D6}";

    // ---- Effects (decision D11): one per order kind ----

    /// <summary>Destroy the records: delete them, or take the person out of a record that stays.</summary>
    public const string Remove = "Remove";
    /// <summary>Mistaken identity: keep the record and swap the person.</summary>
    public const string ReIdentify = "ReIdentify";
    /// <summary>Nondisclosure: keep the record in use and close every public output.</summary>
    public const string Restrict = "Restrict";
    /// <summary>Close the record to everyone but the custodian of records.</summary>
    public const string Seal = "Seal";
    /// <summary>
    /// Let a person the order names see sealed records (D19): it changes no record, and doubles as the disposition of each of its lines. Such an order names
    /// somebody who has sealed records, so only a custodian of records logs, sees or works one.
    /// </summary>
    public const string Inspect = "Inspect";
    public static readonly IReadOnlyList<string> Effects = [Remove, ReIdentify, Restrict, Seal, Inspect];

    /// <summary>
    /// True when the effect cannot be undone once it is carried out, so the order must be final first (D5): destroying the
    /// records, or swapping the person on them.
    /// </summary>
    public static bool NeedsFinalDate(string effect) => effect is Remove or ReIdentify;

    // ---- Dispositions (D11 to D19): one per scope line. Remove, ReIdentify, Restrict, Seal and Inspect double as dispositions. ----

    /// <summary>Take one person out of an incident or a case that stays (D14).</summary>
    public const string Obliterate = "Obliterate";
    /// <summary>The order lets the agency keep the record (D16).</summary>
    public const string Retain = "Retain";
    /// <summary>The law exempts the record from the order (D16).</summary>
    public const string Exempt = "Exempt";

    public static readonly IReadOnlyList<string> Dispositions = [Remove, Obliterate, ReIdentify, Restrict, Seal, Retain, Exempt, Inspect];

    // ---- Mistaken identity (D17): what a line with ReIdentify says besides whom it concerns ----

    /// <summary>
    /// Whoever was arrested or cited gave the person's identity as their own, so the photographs and what was learned then can be of
    /// the one arrested (Texas: Code Crim. Proc. art. 55A.006(2)).
    /// </summary>
    public const string GivenFalsely = "GivenFalsely";
    /// <summary>The person was arrested or cited through a clerical error, so the photographs and the description are their own (Texas: art. 55A.006(1)).</summary>
    public const string ClericalError = "ClericalError";

    public static readonly IReadOnlyList<string> IdentityBases = [GivenFalsely, ClericalError];

    /// <summary>True when a line with <paramref name="disposition"/> must say how the person came to be named on the record.</summary>
    public static bool NeedsIdentityBasis(string disposition) => disposition == ReIdentify;

    /// <summary>
    /// A detail learned from the record that stands on somebody else's name record (an alias, a date of birth, a vehicle) is theirs: it
    /// stays where it is.
    /// </summary>
    public const string KeepRow = "Keep";
    /// <summary>It is about whoever was arrested, whom the line names: it goes to their name record.</summary>
    public const string MoveRow = "Move";
    /// <summary>It is about the wrongly named person: it is deleted.</summary>
    public const string DeleteRow = "Delete";

    public static readonly IReadOnlyList<string> RowDecisions = [KeepRow, MoveRow, DeleteRow];

    /// <summary>The refusal of a line that does not say, or says what cannot be, how the person came to be named on the record.</summary>
    public const string IdentityCode = "court-order.identity";

    /// <summary>The refusal of whoever a line names as the one who was really arrested or cited.</summary>
    public const string SubstituteCode = "court-order.substitute";

    /// <summary>Why the wrongly named person cannot take their own place on the record.</summary>
    public const string SamePersonNote =
        "Whoever takes the person's place on the record has to be somebody else. Pick their name record, or none when nobody knows who it was.";

    /// <summary>The refusal of a decision about a detail learned from the record, or of a scope that leaves one undecided.</summary>
    public const string RowsCode = "court-order.rows";

    // ---- Record types a scope line can name ----

    public const string ArrestRecord = "Arrest";
    public const string CitationRecord = "Citation";
    public const string IncidentRecord = "Incident";
    public const string CaseRecord = "Case";
    public const string NameRecord = "Name";

    /// <summary>
    /// The record types an order can name on a line. A field contact is one under an order to seal alone (<see cref="AllowedDispositions"/>): under any
    /// other effect it is one of the person's other records (<see cref="IsOtherRecord"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> RecordTypes = [ArrestRecord, CitationRecord, IncidentRecord, CaseRecord, NameRecord, FieldContactRecord];

    /// <summary>Of those, the ones with a number of their own, by which the register is searched for the orders on a record. A case has none: its report has.</summary>
    public static readonly IReadOnlyList<string> NumberedRecordTypes = [.. RecordTypes.Where(t => t != CaseRecord)];

    /// <summary>The record types the candidate search proposes for a scope line (D8).</summary>
    public static readonly IReadOnlyList<string> CandidateRecordTypes = [ArrestRecord, CitationRecord, IncidentRecord, CaseRecord];

    // ---- The person's other records: they name the person, but no scope line can carry them (Out of Scope), a field contact under an order to seal
    // apart (the specification's amendment B4) ----

    /// <summary>A warrant (roadmap 1.16) whose subject is the person.</summary>
    public const string WarrantRecord = "Warrant";
    /// <summary>A protection order (roadmap 1.18) that names the person as a party.</summary>
    public const string ProtectionOrderRecord = "ProtectionOrder";
    /// <summary>A field contact (roadmap 1.17) that names the person in any role.</summary>
    public const string FieldContactRecord = RestrictableRecordTypes.FieldContact;

    /// <summary>
    /// The record types the search finds the person's other records among: each is set aside or handled by hand,
    /// never put on a scope line; those the order reaches (handled by hand) the certificate lists as not covered (3.3 PR 3b
    /// and PR 10). Whether one is such a record on an order is <see cref="IsOtherRecord"/>.
    /// </summary>
    public static readonly IReadOnlyList<string> OtherRecordTypes = [WarrantRecord, ProtectionOrderRecord, FieldContactRecord];

    /// <summary>The record types a set-aside can name: a candidate, or one of the person's other records.</summary>
    public static readonly IReadOnlyList<string> SetAsideRecordTypes = [.. CandidateRecordTypes, .. OtherRecordTypes];

    /// <summary>
    /// Whether a record of this type is one that no line of an order with <paramref name="effect"/> can carry, so that it is set aside or handled by hand.
    /// A field contact is one under every effect but <see cref="Seal"/>: it carries the mark that a sealed report does, so a line seals it.
    /// </summary>
    public static bool IsOtherRecord(string effect, string recordType) =>
        OtherRecordTypes.Contains(recordType) && AllowedDispositions(effect, recordType, returnOnly: false).Count == 0;

    // ---- Statuses (D6) ----

    /// <summary>A petition or hearing notice has arrived; there is no order yet.</summary>
    public const string Noticed = "Noticed";
    public const string Received = "Received";
    /// <summary>The clerk declared the scope complete.</summary>
    public const string Scoped = "Scoped";
    public const string Confirmed = "Confirmed";
    public const string CarriedOut = "CarriedOut";
    public const string Verified = "Verified";
    /// <summary>Searched; the agency holds nothing the order covers.</summary>
    public const string NoRecords = "NoRecords";
    /// <summary>The court was told the order does not let the records be found.</summary>
    public const string CannotIdentify = "CannotIdentify";
    public const string Withdrawn = "Withdrawn";

    public static readonly IReadOnlyList<string> Statuses =
        [Noticed, Received, Scoped, Confirmed, CarriedOut, Verified, NoRecords, CannotIdentify, Withdrawn];

    /// <summary>The statuses an order can be closed into without an effect.</summary>
    public static readonly IReadOnlyList<string> ClosingOutcomes = [NoRecords, CannotIdentify, Withdrawn];

    /// <summary>
    /// The outcomes an order never comes back from, so one that holds such a status was never carried out. One that could not be
    /// matched to a record is not among them: a corrected order opens it again (D6).
    /// </summary>
    public static readonly IReadOnlyList<string> FinalOutcomes = [NoRecords, Withdrawn];

    /// <summary>The statuses with work still to do: what the queue shows by default.</summary>
    public static readonly IReadOnlyList<string> OpenStatuses = [Noticed, Received, Scoped, Confirmed, CarriedOut];

    public static bool IsOpen(string status) => OpenStatuses.Contains(status);

    public static string StatusLabel(string status) => status switch
    {
        Noticed => "Petition noticed",
        Received => "Received",
        Scoped => "Scope complete",
        Confirmed => "Confirmed",
        CarriedOut => "Carried out",
        Verified => "Verified",
        NoRecords => "No records",
        CannotIdentify => "Cannot identify",
        Withdrawn => "Withdrawn",
        _ => status,
    };

    // ---- How an order arrived (D5) ----

    public const string FromCourt = "Court";
    /// <summary>The state's criminal history repository (DPS in Texas).</summary>
    public const string FromStateRepository = "StateRepository";
    public const string FromProsecutor = "Prosecutor";
    public const string FromOther = "Other";

    public static readonly IReadOnlyList<string> Senders = [FromCourt, FromStateRepository, FromProsecutor, FromOther];

    public const string SecureEmail = "SecureEmail";
    public const string ElectronicTransmission = "ElectronicTransmission";
    public const string Fax = "Fax";
    public const string CertifiedMail = "CertifiedMail";
    public const string HandDelivery = "HandDelivery";
    public const string OtherMethod = "Other";

    public static readonly IReadOnlyList<string> Methods = [SecureEmail, ElectronicTransmission, Fax, CertifiedMail, HandDelivery, OtherMethod];

    // ---- Letters (D10) ----

    /// <summary>To the court that ordered records sealed: they are (Texas: Family Code 58.259(a)(3)(B)).</summary>
    public const string SealingVerifiedLetter = "SealingVerified";
    /// <summary>To the court: the agency holds no record the order covers (Texas: Family Code 58.259(e)).</summary>
    public const string NoRecordsLetter = "NoRecords";
    /// <summary>To the court: the order does not say enough to find the records (Texas: Family Code 58.259(d)).</summary>
    public const string CannotIdentifyLetter = "CannotIdentify";
    /// <summary>To the court: a record could not be returned, and the person was taken out of it (Texas: art. 55A.353(1)(B)).</summary>
    public const string ObliterationLetter = "Obliteration";
    /// <summary>The records were handed back: the return package with the letter that goes with it (D14).</summary>
    public const string ReturnOfRecordsLetter = "ReturnOfRecords";
    /// <summary>The certificate of what was done (D27). No law on file asks for it.</summary>
    public const string CertificateLetter = "Certificate";

    public static readonly IReadOnlyList<string> LetterKinds =
        [SealingVerifiedLetter, NoRecordsLetter, CannotIdentifyLetter, ObliterationLetter, ReturnOfRecordsLetter, CertificateLetter];

    public static string LetterLabel(string kind) => kind switch
    {
        SealingVerifiedLetter => "Verification of sealing",
        NoRecordsLetter => "No records found",
        CannotIdentifyLetter => "Records cannot be identified",
        ObliterationLetter => "Notice of obliteration",
        ReturnOfRecordsLetter => "Return of records",
        CertificateLetter => "Certificate",
        _ => kind,
    };

    /// <summary>The code of a refusal about a letter: its kind, how it was sent, or that one is owed.</summary>
    public const string LetterCode = "court-order.letter";

    // ---- What the order says of evidence (1.11, D28; PR 10e-1) ----

    /// <summary>It says nothing of evidence: what is in custody stays as it is, with its record.</summary>
    public const string EvidenceNotDirected = "NotDirected";
    /// <summary>
    /// It says to keep evidence, and nothing else of any: nothing has to be done before the order is carried out. Apart from <see cref="EvidenceNotDirected"/>, because another order
    /// does not take an item away from an order that says to keep it (<see cref="Entities.CourtOrder.LeavesEvidence(Guid)"/>).
    /// </summary>
    public const string EvidenceToKeep = "ToKeep";
    /// <summary>It says what becomes of evidence, to return an item, destroy it or hand it over, and that is not done yet: the order waits.</summary>
    public const string EvidenceToDo = "ToDo";
    /// <summary>It says what becomes of evidence, and somebody says that it is done.</summary>
    public const string EvidenceDone = "Done";

    public static readonly IReadOnlyList<string> EvidenceAnswers = [EvidenceNotDirected, EvidenceToKeep, EvidenceToDo, EvidenceDone];

    /// <summary>The code of a refusal of an answer that is none of <see cref="EvidenceAnswers"/>, or that leaves an item to another order which the order's page does not show.</summary>
    public const string EvidenceAnswerCode = "court-order.evidence-answer";

    // ---- The end of an order (D27, D28) ----

    /// <summary>The code of every refusal to change an order the register has reduced.</summary>
    public const string ReducedCode = "court-order.reduced";

    // ---- What a later order did to the person on a record of an earlier one that stays (PR 10c). ----

    /// <summary>The person is not on the line's record any more.</summary>
    public const string PersonIsOut = "Out";

    /// <summary>Somebody was taken out of the line's record who may be the person: somebody has to say.</summary>
    public const string PersonInDoubt = "InDoubt";

    /// <summary>What is asked about the person on a line's record cannot be answered as it stands.</summary>
    public const string PersonCode = "court-order.person";

    /// <summary>The details of an order that a restored backup had lost cannot be entered: not on this order, or not as they were typed. Which of the two the trail does not say.</summary>
    public const string DetailsCode = "court-order.details";

    /// <summary>The system is carrying the order out again after a restored backup.</summary>
    public const string WaitsForRestore = "Restore";
    /// <summary>A file of a removed record is not deleted yet.</summary>
    public const string WaitsForFiles = "Files";
    /// <summary>A record in the scope was not dealt with.</summary>
    public const string WaitsForLines = "Lines";
    /// <summary>The search finds records nobody decided since a sealing order was carried out.</summary>
    public const string WaitsForCandidates = "Candidates";
    /// <summary>An owed letter is not recorded as sent.</summary>
    public const string WaitsForLetters = "Letters";

    /// <summary>What an order that was carried out can still wait for before it is verified, in the order it is dealt with.</summary>
    public static readonly IReadOnlyList<string> VerificationWaits =
        [WaitsForRestore, WaitsForFiles, WaitsForLines, WaitsForCandidates, WaitsForLetters];

    /// <summary>The effects of an order whose person the register forgets once it ended with no records.</summary>
    public static readonly IReadOnlyList<string> ForgottenWithNoRecords = [Remove, ReIdentify, Seal];

    /// <summary>
    /// Whether the register forgets the person of an order with this effect once it ended in this status (D28). One that restricted or sealed records goes on
    /// keeping them so, and is read for whom; one that could not be matched, or was withdrawn, says why nothing was done.
    /// </summary>
    public static bool ForgetsPerson(string effect, string status) => status switch
    {
        Verified => effect is Remove or ReIdentify,
        NoRecords => ForgottenWithNoRecords.Contains(effect),
        _ => false,
    };

    // ---- Holds (D7) ----

    public const string AppealPending = "AppealPending";
    public const string LitigationHold = "LitigationHold";
    public const string AdviserReview = "AdviserReview";
    public const string OtherHold = "Other";

    public static readonly IReadOnlyList<string> HoldReasons = [AppealPending, LitigationHold, AdviserReview, OtherHold];

    // ---- Candidates set aside (D8): a record the search proposed that a person decided the order does not cover ----

    /// <summary>The record is someone else's: another person with the same name or date of birth.</summary>
    public const string DifferentPerson = "DifferentPerson";
    /// <summary>The record is the person's, but not one the order reaches (another arrest, another matter).</summary>
    public const string NotCoveredByOrder = "NotCoveredByOrder";
    public const string OtherSetAside = "Other";
    /// <summary>
    /// One of the person's other records (<see cref="OtherRecordTypes"/>) that the order reaches but no scope line can carry:
    /// the agency deals with it outside the register, and the note says how and by whom. The certificate lists it as not
    /// covered (PR 10). Refused for any other record, which the order covers through a scope line (<see cref="IsOtherRecord"/>).
    /// </summary>
    public const string HandledByHand = "HandledByHand";

    public static readonly IReadOnlyList<string> SetAsideReasons = [DifferentPerson, NotCoveredByOrder, OtherSetAside, HandledByHand];

    /// <summary>A set-aside needs a note unless the record is plainly someone else's (D8).</summary>
    public static bool SetAsideNeedsNote(string reason) => reason is NotCoveredByOrder or OtherSetAside or HandledByHand;

    // ---- Why the search proposed a candidate (D8) ----

    /// <summary>The record's person is a name record the name index matches to the order's subject.</summary>
    public const string MatchedName = "Name";
    /// <summary>The person as recorded on the arrest or citation at the time matches the order's subject.</summary>
    public const string MatchedRecordedName = "RecordedName";
    /// <summary>The record's person, as indexed or as recorded, has the subject's date of birth.</summary>
    public const string MatchedDateOfBirth = "DateOfBirth";
    /// <summary>The arrest or citation is dated on a day the order lists for a matter.</summary>
    public const string MatchedMatterDate = "MatterDate";
    /// <summary>An incident or case linked to a candidate arrest or citation, or a case on a candidate incident.</summary>
    public const string MatchedLinked = "Linked";
    /// <summary>
    /// A matched person is on the record in some role: one of the person's other records (a report, an arrest or citation
    /// they are involved in, a warrant on them, a protection order naming them).
    /// </summary>
    public const string MatchedPersonInvolved = "PersonInvolved";
    /// <summary>
    /// The report's crime data names a matched person as an offender or a victim. Those rows point at a name record of their own, which can be on the
    /// report in no other way: its list of people then does not show the person.
    /// </summary>
    public const string MatchedCrimeData = "CrimeData";
    /// <summary>
    /// A vehicle on the report or the arrest names a matched person as who drove it or who owned it. As with the crime data, its list of people need not have them.
    /// </summary>
    public const string MatchedVehicle = "Vehicle";
    /// <summary>An item on the record names a matched person as its owner.</summary>
    public const string MatchedProperty = "Property";

    public static readonly IReadOnlyList<string> MatchReasons =
        [MatchedName, MatchedRecordedName, MatchedDateOfBirth, MatchedMatterDate, MatchedLinked, MatchedPersonInvolved, MatchedCrimeData, MatchedVehicle, MatchedProperty];

    // ---- The second-person setting (D32) ----

    /// <summary>The user who confirms a scope may not be the user who declared it complete.</summary>
    public const string AnotherUser = "AnotherUser";
    /// <summary>For a records unit of one.</summary>
    public const string SameUserMayConfirm = "SameUserMayConfirm";

    public static readonly IReadOnlyList<string> Confirmations = [AnotherUser, SameUserMayConfirm];

    /// <summary>The refusal of a line whose entries to take off a report are missing or not the person's.</summary>
    public const string InvolvementCode = "court-order.involvement";

    /// <summary>A report with a victim whose name is kept from the caller (1.27) is not theirs to decide on.</summary>
    public const string PseudonymCode = "court-order.pseudonym";

    /// <summary>
    /// The refusal of a line that restricts or seals a case whose report the order does not: a case has no mark of its own, and carries its report's.
    /// </summary>
    public const string CaseAloneCode = "court-order.case-alone";

    /// <summary>The refusal of a step that a custodian of records takes, by somebody who is not one (D8, D18).</summary>
    public const string CustodianCode = "court-order.custodian";

    /// <summary>The refusal of a step that a custodian of records takes, in an agency that has none (D18).</summary>
    public const string NoCustodianCode = "court-order.no-custodian";

    /// <summary>The refusal of what was typed as the authority for a lift (D20).</summary>
    public const string LiftAuthorityCode = "court-order.lift.authority";

    // ---- A record retained and closed inside an order to destroy, and how its line ends (D16, B3) ----

    /// <summary>The condition came about: the seal comes off, and the record lives on in ordinary use.</summary>
    public const string EndedAsLifted = "Lifted";

    /// <summary>
    /// The record is gone: another order removed it, which ends a line that seals, restricts, exempts or lists it as well (B11 (4)). Nobody ends a line so by hand: a
    /// retained record goes by an order of its own (<c>CourtOrder.OfRetainedLineId</c>).
    /// </summary>
    public const string EndedAsRemoved = "Removed";

    /// <summary>The two recorded endings of a retained line (D16).</summary>
    public static readonly IReadOnlyList<string> RetainedLineEndings = [EndedAsLifted, EndedAsRemoved];

    /// <summary>The refusal of what was said of a record retained and closed: what lifts it, its day to look again, or its ending.</summary>
    public const string RetainedLineCode = "court-order.retained-line";

    /// <summary>The refusal of what was typed as the authority for the end of a retained line (D16).</summary>
    public const string RetainedLineAuthorityCode = "court-order.retained-line.authority";

    /// <summary>What lifts a retention, as typed (D16).</summary>
    public const int LiftConditionMaxLength = 300;

    // ---- What a name that stays visible keeps of a sealed record (B7) ----

    public const string NameFbiNumber = "FbiNumber";
    public const string NameLocalNumber = "LocalNumber";
    public const string NameFingerprintClassification = "FingerprintClassification";
    public const string NameModusOperandi = "ModusOperandi";

    /// <summary>
    /// The fields of a name record itself that say, with no record beside them, that the person was booked or investigated (B7): they have no source to go
    /// back to, so before a record is sealed a custodian of records clears or keeps each on every name on it.
    /// </summary>
    public static readonly IReadOnlyList<string> NameFields = [NameFbiNumber, NameLocalNumber, NameFingerprintClassification, NameModusOperandi];

    public static string NameFieldLabel(string field) => field switch
    {
        NameFbiNumber => "FBI number",
        NameLocalNumber => "Local number",
        NameFingerprintClassification => "Fingerprint classification",
        NameModusOperandi => "Method of operation",
        _ => field,
    };

    /// <summary>The refusal of a decision about such a field, and of a step that waits for one.</summary>
    public const string NameFieldsCode = "court-order.name-fields";

    // ---- The inspection order (D19, B12) ----

    /// <summary>The refusal of a step on an inspection order that it does not take, and of what is missing or wrong in whom it names.</summary>
    public const string InspectionCode = "court-order.inspection";

    /// <summary>The refusal of a print after the last day the order allows.</summary>
    public const string InspectionEndedCode = "court-order.inspection.ended";

    /// <summary>The refusal of a line, and of a print, where the record is not sealed: no inspection order is needed to see it, and none reaches it.</summary>
    public const string InspectionNotSealedCode = "court-order.inspection.not-sealed";

    /// <summary>
    /// The refusal of a copy for somebody who is not a criminal justice agency (B12) while nobody has said whose record a line's is, or where it is not
    /// theirs: who on it is another juvenile is then not known.
    /// </summary>
    public const string InspectionPersonCode = "court-order.inspection.person";

    /// <summary>The refusal of such a copy where the system cannot tell whom the law keeps out of it.</summary>
    public const string InspectionProtectedCode = "court-order.inspection.protected";

    /// <summary>The refusal of such a copy while a typed text of the record is waiting for an answer: nobody has read it, or it changed since.</summary>
    public const string InspectionTextsCode = "court-order.inspection.texts";

    /// <summary>What an inspection order's close says when the system closed it: the seal on every record it lists was lifted (B12).</summary>
    public const string InspectionSealLiftedNote = "Closed by the system: the seal on every record this order lists was lifted.";

    public const int InspectorKindMaxLength = 40;
    public const int InspectorNameMaxLength = 300;
    public const int InspectionPurposeMaxLength = 500;

    // ---- Lengths ----

    public const int KindCodeMaxLength = 40;
    public const int AuthorityMaxLength = 200;
    public const int CourtMaxLength = 200;
    public const int CauseNumberMaxLength = 100;
    public const int CountyMaxLength = 100;
    public const int SubjectNameMaxLength = 300;
    public const int MatterDescriptionMaxLength = 300;
    public const int ArrestingAgencyMaxLength = 200;
    public const int TrackingNumberMaxLength = 50;
    public const int NoteMaxLength = 500;
    /// <summary>The adviser's instruction on a scope line (D12, D14).</summary>
    public const int InstructionMaxLength = 500;
    /// <summary>The later order that lifts this one (D20).</summary>
    public const int LiftAuthorityMaxLength = 300;
    public const int DueBasisMaxLength = 200;
    public const int MaxMatters = 50;
    public const int MaxScopeLines = 500;
    /// <summary>One person's entries on one report that a line can take out: a role each, and those added again.</summary>
    public const int MaxLineInvolvements = 100;
    /// <summary>
    /// Candidates set aside on one order: a matter's date matches every arrest and citation of that day, with their
    /// reports, so an order listing many conduct dates in a busy agency sets aside thousands (D8).
    /// </summary>
    public const int MaxSetAsides = 10000;
    /// <summary>Candidates one request may set aside together, with one reason.</summary>
    public const int MaxSetAsidesPerRequest = 500;
    /// <summary>Decisions about details learned from its record that one line can hold.</summary>
    public const int MaxLineRows = 10000;
    /// <summary>Details learned from a record that one request decides together.</summary>
    public const int MaxLineRowsPerRequest = 500;
    /// <summary>Decisions about a name's own fields that one line can hold (B7).</summary>
    public const int MaxLineNameFields = 2000;
    /// <summary>Such fields that one request decides together.</summary>
    public const int MaxLineNameFieldsPerRequest = 500;
    /// <summary>A digest that says which content was read (<see cref="CourtOrderTexts.Digest"/>).</summary>
    public const int DigestLength = 64;

    /// <summary>The label of a date no law sets (D9): never "deadline".</summary>
    public const string AgencyTargetBasis = "Agency target";

    /// <summary>The label of the date an opened inspection order is worked to (D19): it is closed after it.</summary>
    public const string InspectionEndBasis = "Last day of the inspection";

    // ---- Copies that left the agency (D30): the ways a record in the scope reached someone ----

    /// <summary>A print of the record, or of the case a report belongs to.</summary>
    public const string PrintedCopy = "Print";
    /// <summary>A printed list that names the record: what was sent to other systems (roadmap 1G.0 PR 14b).</summary>
    public const string PrintedListCopy = "PrintedList";
    /// <summary>A list or a report's records exported as a file with the record in it.</summary>
    public const string ExportedCopy = "Export";
    /// <summary>A file kept on the record, downloaded as it was stored.</summary>
    public const string DownloadedFileCopy = "File";
    /// <summary>A filing sent to the prosecutor, with its packet.</summary>
    public const string ProsecutorFilingCopy = "ProsecutorFiling";
    /// <summary>A later disclosure to the prosecutor on a filing already sent.</summary>
    public const string ProsecutorDisclosureCopy = "ProsecutorDisclosure";
    /// <summary>A filing packet taken out of the system, a draft's preview included.</summary>
    public const string FilingPacketCopy = "FilingPacket";
    /// <summary>A copy released under a public information request.</summary>
    public const string ReleasedCopy = "ReleaseCopy";
    /// <summary>A media blotter issued with the record on it.</summary>
    public const string MediaBlotterCopy = "MediaBlotter";
    /// <summary>A report to the state's crime reporting program.</summary>
    public const string StateReportCopy = "StateReport";
    /// <summary>A message the interface engine sent to another system (roadmap 1G.0, D38).</summary>
    public const string InterfaceMessageCopy = "InterfaceMessage";
    /// <summary>
    /// The sealed record printed for the person an inspection order names (D19). It says that the record was sealed, so only a custodian of records is shown one.
    /// </summary>
    public const string InspectionPrintCopy = "InspectionPrint";

    public static readonly IReadOnlyList<string> CopyKinds =
        [PrintedCopy, PrintedListCopy, ExportedCopy, DownloadedFileCopy, ProsecutorFilingCopy, ProsecutorDisclosureCopy, FilingPacketCopy,
         ReleasedCopy, MediaBlotterCopy, StateReportCopy, InterfaceMessageCopy, InspectionPrintCopy];

    public static string CopyKindLabel(string kind) => kind switch
    {
        PrintedCopy => "Print",
        PrintedListCopy => "Printed list of what was sent to other systems",
        ExportedCopy => "Exported list",
        DownloadedFileCopy => "Attached file downloaded",
        ProsecutorFilingCopy => "Filed with the prosecutor",
        ProsecutorDisclosureCopy => "Disclosed to the prosecutor",
        FilingPacketCopy => "Filing packet downloaded",
        ReleasedCopy => "Public information release",
        MediaBlotterCopy => "Media blotter",
        StateReportCopy => "State crime report",
        InterfaceMessageCopy => "Sent to another system",
        InspectionPrintCopy => "Printed for an inspection of sealed records",
        _ => kind,
    };

    /// <summary>
    /// The dispositions a scope line may take, by the order's effect and the record's type (the table after D20). An arrest or a
    /// citation under a Remove order is deleted or retained, never obliterated: removing one is practicable (D13). An
    /// incident or a case is the report of the offense and names other people, so the person is taken out of it, unless
    /// the order is return-only (D14). A name record is only ever removed, as its own line. A record is exempt only from
    /// sealing, the one effect the law on file exempts records from (D16; Texas: Family Code sec. 58.252); a matched
    /// record another order does not cover is left out of the scope, never kept in it untouched. A field contact is sealed or
    /// exempt as a report is (B4), and no other effect reaches one. An inspection order lists an arrest, a citation, a report or a case, each to inspect (D19).
    /// </summary>
    public static IReadOnlyList<string> AllowedDispositions(string effect, string recordType, bool returnOnly)
    {
        var isReport = recordType is IncidentRecord or CaseRecord;
        var isEvent = recordType is ArrestRecord or CitationRecord;
        if (recordType == FieldContactRecord)
            return effect == Seal ? [Seal, Exempt] : [];
        if (!isReport && !isEvent && recordType != NameRecord)
            return [];

        if (recordType == NameRecord)
            return effect is Remove or ReIdentify ? [Remove] : [];

        return effect switch
        {
            Remove when isEvent => [Remove, Retain],
            Remove when returnOnly => [Remove, Retain],
            Remove => [Obliterate, Remove, Retain],
            ReIdentify => [ReIdentify],
            Restrict => [Restrict],
            Seal => [Seal, Exempt],
            // Whether the record is sealed now, which a line to inspect needs (B12), is the application's to ask: the aggregate does not hold it.
            Inspect => [Inspect],
            _ => [],
        };
    }

    /// <summary>
    /// True when a line with <paramref name="disposition"/> on <paramref name="recordType"/> must name the person it
    /// concerns: a record that stays and holds other people (D14, D15, D17).
    /// </summary>
    public static bool NeedsPerson(string disposition, string recordType) =>
        disposition is Obliterate or ReIdentify
        || (disposition == Restrict && recordType is IncidentRecord or CaseRecord);

    /// <summary>Whether the disposition deletes something for good.</summary>
    public static bool TakesAway(string disposition) => disposition is Remove || TakesPersonOut(disposition);

    /// <summary>Whether the record stays and one person is taken out of it (D14, D17), so that the line names the person.</summary>
    public static bool TakesPersonOut(string disposition) => disposition is Obliterate or ReIdentify;

    /// <summary>
    /// Whether a line names the entries it takes off the report (D14, D17): the person can also be on it as a victim or a witness, and stays
    /// that unless somebody says otherwise. A case lists nobody itself: the people on it are its report's.
    /// </summary>
    public static bool NeedsInvolvements(string disposition, string recordType) =>
        disposition is Obliterate or ReIdentify && recordType == IncidentRecord;

    /// <summary>
    /// D14: why removing a whole report that concerns someone else needs the adviser's instruction on the line. Cites no
    /// statute: whether a shared report is "subject to the order" is a legal question for the adviser, in every state.
    /// </summary>
    public const string SharedReportNote =
        "This report concerns someone else as well: another person on it, a victim, or another arrest or citation. Removing "
        + "it whole removes their report too. Type the adviser's instruction, or take the person out of it instead.";

    /// <summary>
    /// Why sealing a report that carries somebody else's criminal matter needs the adviser's instruction (B5): a report is sealed whole
    /// (D18), so their matter is closed to everybody who works it. Cites no statute, as <see cref="SharedReportNote"/>.
    /// </summary>
    public const string OthersMatterNote =
        "This report also carries somebody else's criminal matter: another person on it as a suspect or an offender, another person's "
        + "arrest or citation, or a case filed against another person. Sealing it closes that too, to everybody but a custodian of "
        + "records. Type the adviser's instruction.";

    /// <summary>
    /// Why removing an arrest, a citation or a name record that is not the person's needs the adviser's instruction: the
    /// one arrested, cited or named is not a name record the index matches to the order's subject, so removing it would
    /// destroy someone else's record unless the order is about them under another name. Cites no statute.
    /// </summary>
    public const string OtherPersonsRecordNote =
        "The person arrested, cited or named on this record is not one the name index matches to the order's subject. "
        + "Removing it destroys their record. Type the adviser's instruction.";

    /// <summary>
    /// Why taking someone out of a report needs the adviser's instruction: the person named on the line is not a name record the index
    /// matches to the order's subject, and what is taken out is gone for good. Cites no statute.
    /// </summary>
    public const string OtherPersonTakenOutNote =
        "The person this line takes out of the report is not one the name index matches to the order's subject. "
        + "Taking them out destroys what the report holds about them. Type the adviser's instruction.";

    /// <summary>
    /// The same for a record that stays without the person (D17): the one the line takes off it is not a name record the index matches to
    /// the order's subject. Cites no statute.
    /// </summary>
    public const string OtherPersonReplacedNote =
        "The person this line takes off the record is not one the name index matches to the order's subject. "
        + "Taking them off destroys what the record holds about them. Type the adviser's instruction.";

    /// <summary>
    /// True when the disposition must carry a note: the order's retention clause, why the record is exempt (D16), or why
    /// removing the record is impracticable, which is what the notice to the court says (D14). The adviser's instruction a
    /// line may also need (D12, D14) is a field of its own, so a note never stands for it.
    /// </summary>
    public static bool NeedsNote(string disposition) => disposition is Retain or Exempt or Obliterate;

    /// <summary>
    /// True when the court must be named: always, except where the state's repository sent the order on, which may be
    /// the relevant information without the order itself (D4; Texas: Gov't Code 411.075(b)).
    /// </summary>
    public static bool NeedsCourt(string? receivedFrom) => receivedFrom != FromStateRepository;
}
