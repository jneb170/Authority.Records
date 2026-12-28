using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Records.Domain.Common;

/// <summary>What a letter states as fact, beside the request it answers (<see cref="ReleaseLetters.Statements"/>).</summary>
/// <param name="AvailableOn">More time, in use or in storage: the day the information will be available.</param>
/// <param name="AvailableAt">The hour of that day, on the agency's clock.</param>
/// <param name="Unavailability">In use or in storage: which (<see cref="ReleaseLetters.Unavailabilities"/>).</param>
/// <param name="Determination">Previous determination: the determination relied on, as the clerk names it.</param>
/// <param name="EnclosureConfirmed">Asking for a ruling: the clerk confirmed that the copy of the letter to the ruling authority is enclosed.</param>
/// <param name="RulingRequested">Asking for a ruling: the ruling request is recorded on the request.</param>
/// <param name="Question">Clarification: what the agency asks, in the clerk's words.</param>
/// <param name="AwaitingAnswer">Clarification: an earlier clarification request still waits for its answer.</param>
/// <param name="Fees">Statement of estimated charges: the estimate the letter carries.</param>
public sealed record ReleaseLetterFacts(
    DateOnly? AvailableOn = null,
    TimeOnly? AvailableAt = null,
    string? Unavailability = null,
    string? Determination = null,
    bool EnclosureConfirmed = false,
    bool RulingRequested = false,
    string? Question = null,
    bool AwaitingAnswer = false,
    ReleaseFeeStatementFacts? Fees = null);

/// <summary>One paragraph of a letter's body.</summary>
/// <param name="Fixed">
/// Printed from code with its facts filled in (the statements the law requires, and the sentence that gives a date): shown on the
/// screen, never edited. False for the agency's opening and closing and for what the clerk typed.
/// </param>
public sealed record ReleaseLetterParagraph(string Text, bool Fixed);

/// <summary>A fact a letter needs before it can be made final.</summary>
/// <param name="Code">Stable, for the screen to put the message on its field.</param>
public sealed record ReleaseLetterGap(string Code, string Message);

/// <summary>A statement the state's law has a letter carry, by the provision it rests on and words it must hold.</summary>
public sealed record ReleaseLetterRequirement(string Kind, string Statute, string Phrase);

/// <summary>
/// The letters an agency sends a requester about a public records request (roadmap 3.4, post-MVP item 17,
/// <c>Documents/specs/3.4-letters-and-fees.md</c>): the six kinds, the wording supplied with the system, and the statements a
/// state's law requires, which are printed from here and cannot be edited. Texas text follows Government Code sections
/// 552.221, 552.222 and 552.301 as read on tcss.legis.texas.gov on 27 December 2026. The Attorney General publishes no form for any
/// of the six (the office's site and its Public Information Act Handbook 2026 were read the same day: its form letters are for
/// information withheld without a ruling and for notice to a third party), so nothing here is, or claims to be, one. Where no public records law is on file the letters use neutral words and cite nothing. Each value
/// is stored as written, so a letter reads the same after the code changes.
/// </summary>
public static class ReleaseLetters
{
    // ---- Kinds ----

    /// <summary>The requester is told that the agency wishes to withhold and has asked for a ruling (Texas: 552.301(d)).</summary>
    public const string RulingNotice = "RulingNotice";

    /// <summary>The information cannot be produced in time; a date and hour are set (Texas: 552.221(d)).</summary>
    public const string MoreTime = "MoreTime";

    /// <summary>The information is in active use or in storage; a date and hour are set (Texas: 552.221(c)).</summary>
    public const string InUseOrStorage = "InUseOrStorage";

    /// <summary>There is no responsive information (Texas: 552.221(f)).</summary>
    public const string NoRecords = "NoRecords";

    /// <summary>The information is withheld under a previous determination, which is named (Texas: 552.221(g)).</summary>
    public const string PreviousDetermination = "PreviousDetermination";

    /// <summary>The requester is asked to clarify or narrow the request (Texas: 552.222(b)).</summary>
    public const string Clarification = "Clarification";

    public static readonly IReadOnlyList<string> Kinds =
        [Clarification, MoreTime, InUseOrStorage, NoRecords, PreviousDetermination, RulingNotice];

    /// <summary>
    /// The kinds an agency in the state is offered. The ruling notice and the previous determination letter exist only where
    /// the state's law has those steps and their wording is on file.
    /// </summary>
    public static IReadOnlyList<string> KindsFor(StateProfile state) =>
        state.HasPublicInformationAct ? Kinds : [Clarification, MoreTime, InUseOrStorage, NoRecords];

    /// <summary>
    /// The written itemized statement of estimated charges (Texas: Gov't Code 552.2615). Not one of <see cref="Kinds"/>: a
    /// clerk does not pick it from the list, it is started from an estimate and carries that estimate's lines, and an agency
    /// has no wording of its own for it. Offered only where the state's rules about charges are on file.
    /// </summary>
    public const string CostStatement = "CostStatement";

    /// <summary>True when a letter of this kind may be written, made final and marked sent in the agency's state.</summary>
    public static bool IsOffered(string kind, StateProfile state) =>
        kind == CostStatement ? state.ReleaseFeeRules is not null : KindsFor(state).Contains(kind);

    public static string Label(string kind) => kind switch
    {
        RulingNotice => "Notice of a ruling request",
        MoreTime => "More time needed",
        InUseOrStorage => "In use or in storage",
        NoRecords => "Nothing found",
        PreviousDetermination => "Withheld under a previous determination",
        Clarification => "Clarification",
        CostStatement => "Statement of estimated charges",
        _ => kind,
    };

    /// <summary>The provision a kind rests on, as the screen cites it; null where no law is on file.</summary>
    public static string? Citation(string kind, StateProfile state) => !state.HasPublicInformationAct ? null : kind switch
    {
        CostStatement => state.ReleaseFeeRules?.StatementCitation,
        RulingNotice => "Gov't Code 552.301(d)",
        MoreTime => "Gov't Code 552.221(d)",
        InUseOrStorage => "Gov't Code 552.221(c)",
        NoRecords => "Gov't Code 552.221(f)",
        PreviousDetermination => "Gov't Code 552.221(g)",
        Clarification => "Gov't Code 552.222",
        _ => null,
    };

    /// <summary>The entry a sent letter writes on its request (<see cref="ReleaseRequests"/>): the one a clerk records by hand for the same step.</summary>
    public static string EntryKind(string kind) => kind switch
    {
        RulingNotice => ReleaseRequests.RequesterNotified,
        MoreTime or InUseOrStorage => ReleaseRequests.ProductionDateCertified,
        NoRecords => ReleaseRequests.NoRecordsNotice,
        PreviousDetermination => ReleaseRequests.PreviousDetermination,
        Clarification => ReleaseRequests.ClarificationSent,
        CostStatement => ReleaseRequests.FeeStatementSent,
        _ => throw new ArgumentException($"'{kind}' is not a kind of letter.", nameof(kind)),
    };

    // ---- Status ----

    public const string Draft = "Draft";

    /// <summary>Drawn, stored and numbered; it never changes again. Not yet sent.</summary>
    public const string Final = "Final";

    public const string Sent = "Sent";

    /// <summary>Thrown away with a reason, as a draft or as a final letter that was never sent. The row stays.</summary>
    public const string Discarded = "Discarded";

    public static readonly IReadOnlyList<string> Statuses = [Draft, Final, Sent, Discarded];

    // ---- How a letter was sent ----

    public const string FirstClassMail = "FirstClassMail";
    public const string CertifiedMail = "CertifiedMail";
    public const string Email = "Email";
    public const string InPerson = "InPerson";
    public const string Fax = "Fax";

    public static readonly IReadOnlyList<string> SentMethods = [FirstClassMail, CertifiedMail, Email, InPerson, Fax];

    public static string SentMethodLabel(string method) => method switch
    {
        FirstClassMail => "first-class mail",
        CertifiedMail => "certified mail",
        Email => "e-mail",
        InPerson => "in person",
        Fax => "fax",
        _ => method,
    };

    /// <summary>How a sent clarification letter counts under the withdrawal rules (<see cref="ReleaseRequests.ClarificationMethods"/>).</summary>
    public static string ClarificationMethod(string sentMethod) => sentMethod switch
    {
        CertifiedMail => ReleaseRequests.CertifiedMailToRequester,
        Email => ReleaseRequests.EmailToRequester,
        _ => ReleaseRequests.OtherClarificationMethod,
    };

    // ---- In use or in storage ----

    public const string InActiveUse = "InActiveUse";
    public const string InStorage = "InStorage";

    public static readonly IReadOnlyList<string> Unavailabilities = [InActiveUse, InStorage];

    // ---- Limits ----

    /// <summary>How many letters one request holds, thrown away ones included: every read of the request lists them.</summary>
    public const int MaxPerRequest = 50;

    public const int RecipientMaxLength = 200;
    public const int AddressMaxLength = 500;
    public const int AboutMaxLength = 300;
    public const int BodyMaxLength = 4000;
    public const int DeterminationMaxLength = 300;
    public const int WordingMaxLength = 2000;
    public const int SignerMaxLength = 200;
    public const int CertifiedNumberMaxLength = 40;
    public const int ReasonMaxLength = 500;

    /// <summary>The number a letter is quoted by: its request's and its place among that request's letters, e.g. <c>R-2026-000012-L2</c>.</summary>
    public static string FormatNumber(string requestNumber, int sequence) => $"{requestNumber}-L{sequence}";

    // ---- Wording ----

    /// <summary>The opening and closing supplied with the system, which an agency may replace with its own.</summary>
    public static (string Opening, string Closing) Supplied(string kind, StateProfile state)
    {
        const string closing = "If you have questions about this letter, contact this office and give the request number above.";
        if (state.HasPublicInformationAct)
        {
            return kind switch
            {
                Clarification => ("This letter is about your request for public information, described above.",
                    "Send your written response to this office and give the request number above."),
                _ => ("This letter is about your request for public information, described above.", closing),
            };
        }
        return kind switch
        {
            Clarification => ("We need more information to answer your request for records, described above. Please answer the following in writing.",
                "Send your written response to this office and give the request number above."),
            MoreTime => ("We need more time to answer your request for records, described above.", closing),
            InUseOrStorage => ("The records you asked for, described above, are in use or in storage and are not available now.", closing),
            NoRecords => ("We searched our records and found none that answer your request, described above.", closing),
            _ => ("This letter is about your request for records, described above.", closing),
        };
    }

    /// <summary>
    /// The body of a letter between the agency's opening and closing: the statements the state's law requires, printed from here
    /// with their facts filled in, and what the clerk typed. A fact that is missing leaves its sentence out; <see cref="Gaps"/>
    /// says which, and such a letter is not made final.
    /// </summary>
    /// <param name="typed">What the clerk added in their own words, printed after the statements; for a clarification it is <see cref="ReleaseLetterFacts.Question"/> instead.</param>
    public static IReadOnlyList<ReleaseLetterParagraph> Statements(string kind, StateProfile state, ReleaseLetterFacts facts, string? typed)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var body = new List<ReleaseLetterParagraph>();
        void Fixed(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                body.Add(new ReleaseLetterParagraph(text, Fixed: true));
        }
        void Typed(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                body.Add(new ReleaseLetterParagraph(text.Trim(), Fixed: false));
        }

        var texas = state.HasPublicInformationAct;
        var available = facts.AvailableOn is { } day
            ? texas
                ? facts.AvailableAt is { } hour
                    ? $"The information will be available for inspection or duplication on {Day(day)} at {Hour(hour)}."
                    : null
                : $"The records will be available on {Day(day)}{(facts.AvailableAt is { } at ? $" at {Hour(at)}" : "")}."
            : null;

        switch (kind)
        {
            case CostStatement:
                // The statements the law has an itemized statement carry, after the lines (ReleaseFees.StatementParagraphs).
                if (facts.Fees is { } fees && state.ReleaseFeeRules is { } feeRules)
                    foreach (var paragraph in ReleaseFees.StatementParagraphs(feeRules, fees))
                        Fixed(paragraph);
                Typed(typed);
                break;
            case RulingNotice when texas:
                Fixed("This office wishes to withhold the requested information and has asked for a decision from the Attorney General " +
                      "about whether the information is within an exception to public disclosure (Government Code section 552.301(d)(1)).");
                Fixed("A copy of this office's written communication to the Attorney General asking for the decision is enclosed. If that " +
                      "communication discloses the requested information, the enclosed copy is redacted (Government Code section 552.301(d)(2)).");
                Typed(typed);
                break;
            case MoreTime:
                if (texas)
                    Fixed($"This office certifies that it cannot produce the requested information for inspection or duplication within " +
                          $"{state.PublicRecordsProductionBusinessDays} business days after the date the information was requested " +
                          "(Government Code section 552.221(d)).");
                Fixed(available);
                Typed(typed);
                break;
            case InUseOrStorage:
                if (texas && facts.Unavailability is InActiveUse or InStorage)
                    Fixed($"This office certifies that the requested information is unavailable at this time because it is " +
                          $"{(facts.Unavailability == InActiveUse ? "in active use" : "in storage")} (Government Code section 552.221(c)).");
                Fixed(available);
                Typed(typed);
                break;
            case NoRecords:
                if (texas)
                    Fixed("This office has determined that it has no information responsive to your request (Government Code section 552.221(f)).");
                Typed(typed);
                break;
            case PreviousDetermination when texas:
                Fixed("The requested information is being withheld. This office has determined that the information is subject to a previous " +
                      "determination that permits or requires it to withhold the information (Government Code section 552.221(g)).");
                if (DeterminationName(facts.Determination).Length > 0)
                    Fixed($"The previous determination this office is relying on is: {DeterminationName(facts.Determination)}.");
                Typed(typed);
                break;
            case Clarification:
                if (texas)
                    Fixed("This office asks you to clarify your request, or to discuss how the scope of the request might be narrowed, as follows " +
                          "(Government Code section 552.222(b)).");
                Typed(facts.Question);
                if (texas)
                    Fixed($"If this office does not receive a written response from you by the {Ordinal(state.ClarificationWithdrawalDays ?? 61)} day " +
                          "after the date this letter is sent, your request for public information is considered to have been withdrawn, " +
                          "provided this letter was sent to you as the law requires (Government Code section 552.222(d), (f) and (g)).");
                break;
        }
        return body;
    }

    /// <summary>What a letter still needs before it can be made final: the facts its statements are built from.</summary>
    public static IReadOnlyList<ReleaseLetterGap> Gaps(string kind, StateProfile state, ReleaseLetterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var gaps = new List<ReleaseLetterGap>();
        var texas = state.HasPublicInformationAct;
        switch (kind)
        {
            case RulingNotice:
                if (!facts.RulingRequested)
                    gaps.Add(new("ruling", "Record the ruling request on the request first: the letter says a decision has been asked for."));
                if (!facts.EnclosureConfirmed)
                    gaps.Add(new("enclosure", "Confirm that a copy of the letter to the Attorney General is enclosed, redacted if it discloses the information."));
                break;
            case MoreTime or InUseOrStorage:
                if (kind == InUseOrStorage && texas && facts.Unavailability is not (InActiveUse or InStorage))
                    gaps.Add(new("unavailability", "Say whether the information is in active use or in storage."));
                if (facts.AvailableOn is null)
                    gaps.Add(new("availableOn", "Give the day the information will be available."));
                if (texas && facts.AvailableAt is null)
                    gaps.Add(new("availableAt", "Give the hour the information will be available: the law asks for a date and hour."));
                break;
            case PreviousDetermination:
                if (DeterminationName(facts.Determination).Length == 0)
                    gaps.Add(new("determination", "Name the previous determination relied on."));
                break;
            case Clarification:
                if (string.IsNullOrWhiteSpace(facts.Question))
                    gaps.Add(new("question", "Write what you are asking the requester."));
                // A second one could be made final and never marked sent: the request holds one open question at a time.
                if (facts.AwaitingAnswer)
                    gaps.Add(new("pending", "A clarification request is already waiting for an answer. Record the answer on the request first."));
                break;
            case CostStatement:
                if (facts.Fees is null)
                    gaps.Add(new("estimate", "The estimate this letter carries is no longer a draft. Throw the letter away."));
                break;
        }
        return gaps;
    }

    /// <summary>
    /// What each Texas letter must say, as the provision and words of it that the printed statement holds. A test checks every
    /// one against <see cref="Statements"/> for any agency wording, so a change of the wording here fails until the law is read again.
    /// </summary>
    public static readonly IReadOnlyList<ReleaseLetterRequirement> TexasRequirements =
    [
        new(RulingNotice, "552.301(d)(1)", "wishes to withhold the requested information"),
        new(RulingNotice, "552.301(d)(1)", "has asked for a decision from the Attorney General"),
        new(RulingNotice, "552.301(d)(1)", "within an exception to public disclosure"),
        new(RulingNotice, "552.301(d)(2)", "A copy of this office's written communication to the Attorney General asking for the decision is enclosed"),
        new(RulingNotice, "552.301(d)(2)", "the enclosed copy is redacted"),
        new(MoreTime, "552.221(d)", "certifies that it cannot produce the requested information for inspection or duplication within 10 business days"),
        new(MoreTime, "552.221(d)", "will be available for inspection or duplication on"),
        new(MoreTime, "552.221(d)", " at "),
        new(InUseOrStorage, "552.221(c)", "certifies that the requested information is unavailable at this time because it is in"),
        new(InUseOrStorage, "552.221(c)", "will be available for inspection or duplication on"),
        new(InUseOrStorage, "552.221(c)", " at "),
        new(NoRecords, "552.221(f)", "has no information responsive to your request"),
        new(PreviousDetermination, "552.221(g)(1)", "The requested information is being withheld"),
        new(PreviousDetermination, "552.221(g)(2)", "The previous determination this office is relying on is:"),
        new(Clarification, "552.222(b)", "clarify your request"),
        new(Clarification, "552.222(e)", "by the 61st day after the date this letter is sent"),
        new(Clarification, "552.222(e)", "considered to have been withdrawn"),
        new(Clarification, "552.222(f)", "provided this letter was sent to you as the law requires"),
    ];

    /// <summary>
    /// How a letter has to go out for what it says to hold, for whoever sends it; null where no way is set. Only a clarification has one
    /// (Texas: 552.222(f) and (g), as <see cref="ReleaseDeadlinePolicy.ClarificationWithdrawalOn"/> applies them): certified mail to the
    /// address the request gave or, where the request itself came by e-mail, e-mail to the address it came from or another the requester gave.
    /// </summary>
    /// <param name="receivedVia">How the request arrived (<see cref="ReleaseRequests.ReceivedVia"/>).</param>
    public static string? Delivery(string kind, StateProfile state, string receivedVia) =>
        !state.HasPublicInformationAct ? null
        : kind == CostStatement
            ? "Hand it over or mail it, or send it by e-mail or fax where the requester agreed to receive it that way (section 552.2615(e))."
        : kind != Clarification ? null
        : receivedVia == ReleaseRequests.Email
            ? "The request came by e-mail: send this letter by e-mail to the address it came from, or to another the requester gave, or by " +
              "certified mail to the mailing address the request gave. Sent another way, no answer does not withdraw the request (section 552.222(f) and (g))."
            : "Send this letter by certified mail to the address the request gave. A request that gave a physical or mailing address is not withdrawn by " +
              "no answer to a letter sent another way (section 552.222(f)), and the request then shows no withdrawal date.";

    /// <summary>The determination as a sentence takes it: a full stop typed after it is the sentence's own.</summary>
    public static string DeterminationName(string? determination) => (determination ?? "").Trim().TrimEnd('.');

    /// <summary>
    /// What an attorney's review of a kind's wording covers: the opening, the closing and every sentence the system prints
    /// between them, with the facts left open. The review stands only while this stays the same, so a change of the agency's
    /// text, of the supplied text or of a required statement ends it.
    /// </summary>
    public static string WordingFingerprint(string kind, StateProfile state, string opening, string closing)
    {
        var text = new StringBuilder().Append(kind).Append('\n').Append(opening.Trim()).Append('\n');
        var every = new ReleaseLetterFacts(new DateOnly(2000, 1, 1), new TimeOnly(0, 0), InActiveUse, "{determination}", true, true, "{question}");
        foreach (var paragraph in Statements(kind, state, every, null))
            text.Append(paragraph.Text).Append('\n');
        // Both ways the in-use letter can read.
        if (kind == InUseOrStorage)
            foreach (var paragraph in Statements(kind, state, every with { Unavailability = InStorage }, null))
                text.Append(paragraph.Text).Append('\n');
        text.Append(closing.Trim());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>A day as a letter writes it: December 27, 2026.</summary>
    public static string Day(DateOnly day) => day.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);

    /// <summary>An hour as a letter writes it, on the agency's clock: 2:00 PM.</summary>
    public static string Hour(TimeOnly hour) => hour.ToString("h:mm tt", CultureInfo.InvariantCulture);

    private static string Ordinal(int number) => (number % 100) is 11 or 12 or 13
        ? $"{number}th"
        : (number % 10) switch { 1 => $"{number}st", 2 => $"{number}nd", 3 => $"{number}rd", _ => $"{number}th" };
}
