namespace Modules.Records.Domain.Common;

/// <summary>
/// The vocabulary of the public records request log (roadmap 1.19, <c>Documents/specs/1.19-records-release.md</c>).
/// Each value is stored as written, so a log row reads the same after the code changes.
/// </summary>
public static class ReleaseRequests
{
    // ---- Status (D7) ----

    public const string Open = "Open";

    /// <summary>The agency asked the requester to clarify or narrow the request (Texas: Gov't Code 552.222(b)).</summary>
    public const string AwaitingClarification = "AwaitingClarification";

    /// <summary>The agency asked for a ruling on what it wishes to withhold (Texas: the Attorney General, 552.301).</summary>
    public const string RulingRequested = "RulingRequested";

    public const string Closed = "Closed";

    public static readonly IReadOnlyList<string> Statuses = [Open, AwaitingClarification, RulingRequested, Closed];

    public static string StatusLabel(string status, StateProfile state) => status switch
    {
        Open => "Open",
        AwaitingClarification => "Awaiting clarification",
        RulingRequested => state.HasPublicInformationAct ? "Attorney General decision requested" : "Ruling requested",
        Closed => "Closed",
        _ => status,
    };

    // ---- Disposition, on closing ----

    public const string ReleasedInFull = "ReleasedInFull";
    public const string ReleasedInPart = "ReleasedInPart";
    public const string Withheld = "Withheld";
    public const string NoResponsiveRecords = "NoResponsiveRecords";
    public const string Withdrawn = "Withdrawn";
    public const string OtherDisposition = "Other";

    public static readonly IReadOnlyList<string> Dispositions =
        [ReleasedInFull, ReleasedInPart, Withheld, NoResponsiveRecords, Withdrawn, OtherDisposition];

    public static string DispositionLabel(string? disposition) => disposition switch
    {
        ReleasedInFull => "Released in full",
        ReleasedInPart => "Released in part",
        Withheld => "Withheld",
        NoResponsiveRecords => "No responsive records",
        Withdrawn => "Withdrawn",
        OtherDisposition => "Other",
        null => "",
        _ => disposition,
    };

    // ---- How it arrived ----

    public const string Email = "Email";
    public const string Mail = "Mail";
    public const string InPerson = "InPerson";
    public const string Fax = "Fax";
    public const string Portal = "Portal";
    public const string OtherMethod = "Other";

    public static readonly IReadOnlyList<string> ReceivedVia = [Email, Mail, InPerson, Fax, Portal, OtherMethod];

    // ---- Requester kind (D3: the agency's own reporting; it changes nothing about what is released) ----

    public const string PublicRequester = "Public";
    public const string Media = "Media";
    public const string Attorney = "Attorney";
    public const string Insurer = "Insurer";
    public const string PartyToRecord = "PartyToRecord";
    public const string OtherAgency = "OtherAgency";
    public const string OtherRequester = "Other";

    public static readonly IReadOnlyList<string> RequesterKinds =
        [PublicRequester, Media, Attorney, Insurer, PartyToRecord, OtherAgency, OtherRequester];

    // ---- Entries: the dated steps the law asks for and the clerk took (D7) ----

    /// <summary>A written request for clarification or narrowing was sent (Texas: 552.222(b); the note says how).</summary>
    public const string ClarificationSent = "ClarificationSent";

    /// <summary>The requester's written answer arrived; the request is open again.</summary>
    public const string ClarificationAnswered = "ClarificationAnswered";

    /// <summary>A ruling was requested (Texas: from the Attorney General, 552.301(b)).</summary>
    public const string RulingRequestedEntry = "RulingRequested";

    /// <summary>The requester was told in writing that the agency wishes to withhold and asked for a ruling (Texas: 552.301(d)).</summary>
    public const string RequesterNotified = "RequesterNotified";

    /// <summary>The comments and the information went to the ruling authority (Texas: 552.301(e)).</summary>
    public const string RulingSubmitted = "RulingSubmitted";

    /// <summary>The requester was told in writing when the information will be available (Texas: 552.221(d)).</summary>
    public const string ProductionDateCertified = "ProductionDateCertified";

    /// <summary>The requester was told in writing that there is no responsive information (Texas: 552.221(f)).</summary>
    public const string NoRecordsNotice = "NoRecordsNotice";

    /// <summary>The requester was told in writing that the information is withheld under a previous determination, named in the note (Texas: 552.221(g)).</summary>
    public const string PreviousDetermination = "PreviousDetermination";

    /// <summary>A release copy was issued under the request (written by the application).</summary>
    public const string CopyIssued = "CopyIssued";

    // ---- Costs (roadmap 3.4): each written by the command that makes it ----

    /// <summary>A cost statement, or the notice of a charge under the statement threshold, went to the requester (Texas: 552.2615).</summary>
    public const string FeeStatementSent = "FeeStatementSent";

    /// <summary>The requester's written answer to a cost statement arrived (Texas: 552.2615(b)).</summary>
    public const string FeeStatementAnswered = "FeeStatementAnswered";

    /// <summary>A deposit was asked for (Texas: 552.263(a) or (c)).</summary>
    public const string DepositRequested = "DepositRequested";

    /// <summary>The deposit arrived (Texas: the request then counts as received that day, 552.263(e)).</summary>
    public const string DepositReceived = "DepositReceived";

    /// <summary>A deposit's arrival, entered by mistake, was taken back: the request's dates are worked out without it.</summary>
    public const string DepositReversed = "DepositReversed";

    /// <summary>The requester was told the final charge.</summary>
    public const string ChargeTold = "ChargeTold";

    /// <summary>The charge was waived or reduced (Texas: 552.267).</summary>
    public const string ChargeWaived = "ChargeWaived";

    public const string PaymentRecorded = "PaymentRecorded";
    public const string PaymentReversed = "PaymentReversed";

    /// <summary>The requester changed the request in answer to a deposit: a separate request, named in the note (Texas: 552.263(e-1)).</summary>
    public const string ChangedIntoNewRequest = "ChangedIntoNewRequest";

    /// <summary>The cost entries; those about money already taken or given back are also written on a closed request.</summary>
    public static readonly IReadOnlyList<string> FeeEntryKinds =
    [
        FeeStatementSent, FeeStatementAnswered, DepositRequested, DepositReceived, DepositReversed, ChargeTold, ChargeWaived,
        PaymentRecorded, PaymentReversed, ChangedIntoNewRequest,
    ];

    public static readonly IReadOnlyList<string> FeeEntryKindsOnClosed = [PaymentRecorded, PaymentReversed, ChargeWaived];

    public const string Note = "Note";
    public const string ClosedEntry = "Closed";
    public const string Reopened = "Reopened";
    public const string Corrected = "Corrected";

    /// <summary>Entries a clerk records by hand; the others are written by the commands that make them.</summary>
    public static readonly IReadOnlyList<string> ClerkEntryKinds =
        [RequesterNotified, RulingSubmitted, ProductionDateCertified, NoRecordsNotice, PreviousDetermination, Note];

    public static string EntryLabel(string kind, StateProfile state) => kind switch
    {
        ClarificationSent => "Clarification requested",
        ClarificationAnswered => "Clarification received",
        RulingRequestedEntry => state.HasPublicInformationAct ? "Attorney General decision requested" : "Ruling requested",
        RequesterNotified => state.HasPublicInformationAct ? "Requester notified of the ruling request (Gov't Code 552.301(d))" : "Requester notified of the ruling request",
        RulingSubmitted => state.HasPublicInformationAct ? "Comments and information sent to the Attorney General (Gov't Code 552.301(e))" : "Information sent for the ruling",
        ProductionDateCertified => state.HasPublicInformationAct ? "Production date certified (Gov't Code 552.221(d))" : "Production date set",
        NoRecordsNotice => state.HasPublicInformationAct ? "No responsive information notice (Gov't Code 552.221(f))" : "No responsive information notice",
        PreviousDetermination => state.HasPublicInformationAct ? "Withheld under a previous determination (Gov't Code 552.221(g))" : "Withheld under a previous determination",
        CopyIssued => "Release copy issued",
        FeeStatementSent => "Cost statement sent",
        FeeStatementAnswered => "Cost statement answered",
        DepositRequested => "Deposit asked for",
        DepositReceived => "Deposit received",
        DepositReversed => "Deposit entry reversed",
        ChargeTold => "Requester told the charge",
        ChargeWaived => "Charge waived or reduced",
        PaymentRecorded => "Payment recorded",
        PaymentReversed => "Payment entry reversed",
        ChangedIntoNewRequest => "Changed into a new request",
        Note => "Note",
        ClosedEntry => "Closed",
        Reopened => "Reopened",
        Corrected => "Details corrected",
        _ => kind,
    };

    // ---- How a clarification request was sent (decision D6) ----

    /// <summary>By certified mail to the physical or mailing address the requester gave (Texas: 552.222(f)).</summary>
    public const string CertifiedMailToRequester = "CertifiedMail";

    /// <summary>
    /// By e-mail to the address the request came from or another the requester gave (Texas: 552.222(g), which counts it
    /// toward withdrawal only when the request itself was sent by e-mail).
    /// </summary>
    public const string EmailToRequester = "Email";

    public const string OtherClarificationMethod = "Other";

    public static readonly IReadOnlyList<string> ClarificationMethods = [CertifiedMailToRequester, EmailToRequester, OtherClarificationMethod];

    // ---- Limits ----

    public const int RequesterNameMaxLength = 200;
    public const int RequesterOrganizationMaxLength = 200;
    public const int RequesterContactMaxLength = 500;
    public const int DescriptionMaxLength = 4000;
    public const int SummaryMaxLength = 2000;
    public const int EntryNoteMaxLength = 1000;
    public const int ReasonMaxLength = 500;
    public const int MaxRecordLinks = 50;

    /// <summary>How far ahead a certified production date may be set (Texas: "a reasonable time", 552.221(d)).</summary>
    public const int MaxProductionPromiseDays = 366;

    /// <summary>How far a received instant may be ahead of the server's clock (a client's clock running fast).</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>The counter key request numbers are drawn from, per agency and year.</summary>
    public const string SequenceKey = "ReleaseRequest";

    /// <summary>The number the clerk and the requester quote, e.g. <c>R-2026-000012</c>.</summary>
    public static string FormatNumber(int year, long number) => $"R-{year:D4}-{number:D6}";

    // ---- Response day kinds (ConfigurationKeys.ReleaseResponseDayKind) ----

    public const string BusinessDays = "BusinessDays";
    public const string CalendarDays = "CalendarDays";

    public static readonly IReadOnlyList<string> DayKinds = [BusinessDays, CalendarDays];

    // ---- Separation (ConfigurationKeys.ReleaseIssueSeparation) ----

    /// <summary>Nobody who decided an element of a copy may issue it (the default).</summary>
    public const string AnotherUser = "AnotherUser";

    public const string PreparerMayIssue = "PreparerMayIssue";

    public static readonly IReadOnlyList<string> Separations = [AnotherUser, PreparerMayIssue];
}

/// <summary>What closing a request must know about its issued copies and the state's law (D8).</summary>
/// <param name="CopiesWithholdUnderRuling">An issued copy withholds under a code that needs a ruling.</param>
/// <param name="CopiesWithholdAnything">An issued copy withholds anything at all.</param>
/// <param name="RulingRequiredToWithhold">The state's law requires a ruling, or a previous determination, to withhold (Texas: 552.301(a)).</param>
public readonly record struct ReleaseClosingFacts(bool CopiesWithholdUnderRuling, bool CopiesWithholdAnything, bool RulingRequiredToWithhold);
