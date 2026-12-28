using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>The vocabulary of a request's cost statements and payments (roadmap 3.4). Each value is stored as written.</summary>
public static class ReleaseFeeStatements
{
    // ---- Kind ----

    /// <summary>What the copies are expected to cost: the first statement, or an updated one that names the one before.</summary>
    public const string Estimate = "Estimate";

    /// <summary>What the copies did cost, from the actual lines.</summary>
    public const string FinalCharge = "FinalCharge";

    /// <summary>A deposit asked for amounts the requester left unpaid on earlier requests (Texas: 552.263(c)): no lines, an amount and its reason.</summary>
    public const string EarlierUnpaid = "EarlierUnpaid";

    public static readonly IReadOnlyList<string> Kinds = [Estimate, FinalCharge, EarlierUnpaid];

    // ---- Status ----

    public const string Draft = "Draft";

    /// <summary>The requester was sent the statement, or told the charge.</summary>
    public const string Sent = "Sent";
    public const string Discarded = "Discarded";

    // ---- What the requester answered (Texas: 552.2615(b)(1) to (3)) ----

    public const string Accepted = "Accepted";
    public const string Modified = "Modified";
    public const string Complained = "Complained";

    public static readonly IReadOnlyList<string> Answers = [Accepted, Modified, Complained];

    public static string AnswerLabel(string? answer) => answer switch
    {
        Accepted => "Accepted the estimated charges",
        Modified => "Changed the request",
        Complained => "Sent a complaint of overcharging to the Attorney General",
        _ => "",
    };

    // ---- Why a charge is waived or reduced (Texas: 552.267(a), (b)) ----

    public const string PublicInterest = "PublicInterest";
    public const string CollectionCostsMore = "CollectionCostsMore";

    public static readonly IReadOnlyList<string> WaiverGrounds = [PublicInterest, CollectionCostsMore];

    public static string WaiverGroundLabel(string? ground) => ground switch
    {
        PublicInterest => "In the public interest: the copy primarily benefits the general public",
        CollectionCostsMore => "Collecting the charge would cost more than the charge",
        _ => "",
    };

    // ---- How the requester was told of a charge that needs no letter ----

    public static readonly IReadOnlyList<string> ToldMethods = ReleaseLetters.SentMethods;

    public const int MaxPerRequest = 30;
    public const int MaxCombined = 10;
    public const int TextMaxLength = 500;

    /// <summary>The number a clerk quotes, e.g. <c>R-2026-000012-C2</c>.</summary>
    public static string FormatNumber(string requestNumber, int sequence) => $"{requestNumber}-C{sequence}";
}

/// <summary>One line of a statement, as it was worked out and as it prints.</summary>
public sealed class ReleaseFeeLine
{
    public Guid Id { get; private set; }
    public Guid StatementId { get; private set; }
    public int Position { get; private set; }

    /// <summary>One of <see cref="ReleaseFees.LineKinds"/>, or <see cref="ReleaseFees.Overhead"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>For labor, what it was for (<see cref="ReleaseFees.LaborPurposes"/>).</summary>
    public string? Purpose { get; private set; }
    public long Quantity { get; private set; }

    /// <summary>The rate applied, in cents (the overhead in percent); null at cost.</summary>
    public long? RateCents { get; private set; }
    public long AmountCents { get; private set; }

    /// <summary>Why the law changed the line, in the application's words; null when it did not.</summary>
    public string? Rule { get; private set; }

    /// <summary>The clerk's words about the line: what the supplies are, the citation of another law.</summary>
    public string? Note { get; private set; }

    /// <summary>For a line at cost: what the clerk typed, kept also where the law charges nothing for it.</summary>
    public long? CostCents { get; private set; }

    private ReleaseFeeLine() { } // EF Core materialization

    internal ReleaseFeeLine(Guid statementId, int position, ReleaseFeeLineResult line)
    {
        Id = Guid.NewGuid();
        StatementId = statementId;
        Position = position;
        Kind = line.Kind;
        Purpose = line.Purpose;
        Quantity = line.Quantity;
        RateCents = line.RateCents;
        AmountCents = line.AmountCents;
        Rule = line.Rule;
        Note = line.Note;
        CostCents = line.CostCents;
    }

    /// <summary>The line as the clerk gave it, to fill the form again.</summary>
    public ReleaseFeeLineInput AsInput() => new(Kind, Quantity, CostCents, Purpose, Note);
}

/// <summary>What the clerk gives for an estimate or a final charge.</summary>
/// <param name="SeparateBuildingsOrRemoteStorage">The pages are in two or more buildings that are not connected, or in a remote storage facility.</param>
/// <param name="LessCostlyWay">A cheaper way to see the records, in the clerk's words; null when there is none.</param>
/// <param name="CombinedRequestIds">Other requests of the same requester and day counted with this one (Texas: 552.261(e)).</param>
public sealed record ReleaseFeeEdit(
    IReadOnlyList<ReleaseFeeLineInput> Lines,
    bool SeparateBuildingsOrRemoteStorage,
    string? LessCostlyWay,
    IReadOnlyList<Guid> CombinedRequestIds);

/// <summary>
/// A statement of what a public records request costs (roadmap 3.4, post-MVP 17 PR 2): an estimate, an updated estimate,
/// the final charge, or a deposit asked for earlier unpaid amounts. It keeps the rates and the state's rules it was made
/// with, so a later change of either never changes what the requester was told. The system takes no money: what was
/// paid is written down in <see cref="ReleasePayment"/>. Nothing here closes a request or moves a date but the arrival of
/// a deposit (<see cref="ReleaseRequest.RecordDepositReceived"/>).
/// </summary>
public sealed class ReleaseFeeStatement : IMultiTenant, IAgencyOwned, IContentVersioned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid RequestId { get; private set; }

    /// <summary>The statement's place among its request's, from 1.</summary>
    public int Sequence { get; private set; }
    public string Kind { get; private set; } = ReleaseFeeStatements.Estimate;
    public string Status { get; private set; } = ReleaseFeeStatements.Draft;

    /// <summary>The agency's rates when the lines were last worked out, as <see cref="ReleaseFeeRates"/> writes them.</summary>
    public string Rates { get; private set; } = string.Empty;

    /// <summary>The state whose rules were applied; empty where none is on file.</summary>
    public string RulesOfState { get; private set; } = string.Empty;
    public bool SeparateBuildingsOrRemoteStorage { get; private set; }
    public string? LessCostlyWay { get; private set; }

    /// <summary>The other requests counted with this one, as ids separated by commas.</summary>
    public string? CombinedRequestIds { get; private set; }

    /// <summary>For earlier unpaid amounts: which requests and what was left unpaid, in the clerk's words.</summary>
    public string? Reason { get; private set; }

    /// <summary>For earlier unpaid amounts: the clerk confirmed that the statements for them were sent and accepted (1 TAC 70.7(f)(1)).</summary>
    public bool EarlierStatementsAccepted { get; private set; }
    public long TotalCents { get; private set; }

    /// <summary>
    /// For an estimate: the estimate this one updates (<see cref="LastEstimateSent"/>), set when it goes into its letter,
    /// which names it, or when it is told without one. For a final charge: the charge told before it, whose place it takes,
    /// set when it is told. Null on a draft: which one it will update is not settled before.
    /// </summary>
    public Guid? ReplacesStatementId { get; private set; }

    /// <summary>The letter that carries it, while one is being written or once it went out (over the statement threshold).</summary>
    public Guid? LetterId { get; private set; }
    public DateOnly? SentOn { get; private set; }
    public string? SentMethod { get; private set; }

    /// <summary>The last day for the requester's written answer, where the statement was the law's itemized statement.</summary>
    public DateOnly? AnswerDueOn { get; private set; }
    public string? Answer { get; private set; }
    public DateOnly? AnsweredOn { get; private set; }

    /// <summary>The day by which the information is produced after the answer, or a later date certified (Texas: 1 TAC 70.7(h)).</summary>
    public DateOnly? ProduceByOn { get; private set; }
    public long? DepositCents { get; private set; }
    public DateOnly? DepositAskedOn { get; private set; }

    /// <summary>The business day before which a deposit on an estimate is made, or the request counts as withdrawn (Texas: 552.263(f)).</summary>
    public DateOnly? DepositDueBefore { get; private set; }
    public DateOnly? DepositReceivedOn { get; private set; }

    /// <summary>The day the request's clock counted from before the deposit arrived, when the arrival moved it.</summary>
    public DateOnly? ClockMovedFrom { get; private set; }

    /// <summary>The last day to pay a final charge before the request counts as withdrawn (Texas: the 60th day, 552.221(e)).</summary>
    public DateOnly? PayByOn { get; private set; }
    public string? WaiverGround { get; private set; }
    public long WaivedCents { get; private set; }
    public string? WaiverReason { get; private set; }
    public Guid? WaivedByUserId { get; private set; }
    public DateTime? WaivedAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime? DiscardedAtUtc { get; private set; }
    public Guid? DiscardedByUserId { get; private set; }
    public Guid ContentVersion { get; private set; }

    private readonly List<ReleaseFeeLine> _lines = [];
    public IReadOnlyList<ReleaseFeeLine> Lines => _lines.AsReadOnly();

    public bool IsDraft => Status == ReleaseFeeStatements.Draft;
    public bool IsSent => Status == ReleaseFeeStatements.Sent;

    /// <summary>What is owed on a final charge after a waiver or reduction.</summary>
    public long DueCents => TotalCents - WaivedCents;

    public bool IsReduced => WaivedCents > 0;

    /// <summary>True for an estimate that went out as the law's itemized statement: it has a last day for the answer.</summary>
    public bool IsItemizedStatement => Kind == ReleaseFeeStatements.Estimate && IsSent && AnswerDueOn is not null;

    public IReadOnlyList<Guid> CombinedWith =>
        (CombinedRequestIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    private ReleaseFeeStatement() { } // EF Core materialization

    /// <summary>Starts a draft estimate or final charge under an open request, with no lines yet.</summary>
    public static ReleaseFeeStatement Start(ReleaseRequest request, int sequence, string kind, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureOpen(request);
        if (kind is not (ReleaseFeeStatements.Estimate or ReleaseFeeStatements.FinalCharge))
            throw new DomainException("release.fees.statement-kind", $"'{kind}' is not a statement a clerk starts.");
        return New(request, sequence, kind, byUserId, nowUtc, _ => { });
    }

    /// <summary>
    /// Asks for a deposit for amounts left unpaid on earlier requests, before a copy is prepared for this one. Allowed only
    /// where the state's law has it, with the clerk's confirmation that the statements for those amounts were sent and
    /// accepted, and over the law's amount (Texas: over $100, 552.263(c) and 1 TAC 70.7(f)). The law sets no day by which it
    /// is paid: nothing counts as withdrawn for it.
    /// </summary>
    public static ReleaseFeeStatement AskForEarlierUnpaid(
        ReleaseRequest request, int sequence, long unpaidCents, string? reason, bool statementsAccepted, StateProfile state,
        DateOnly askedOn, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureOpen(request);
        if (state.ReleaseFeeRules is not { } rules)
            throw new DomainException("release.deposit.not-allowed", "No law on file lets the agency ask for a deposit here.");
        var why = Trim(reason) ?? throw new DomainException("release.deposit.reason", "Say which earlier requests the amount is from.");
        EnsureNoCardNumber(why);
        if (!statementsAccepted)
            throw new DomainException("release.deposit.not-allowed",
                $"A deposit for earlier unpaid amounts needs the statements for them to have been sent and accepted ({rules.EarlierUnpaidCitation}).");
        if (!ReleaseFees.EarlierUnpaidDepositAllowed(unpaidCents, statementsAccepted, rules) || unpaidCents > ReleaseFees.MaxCostCents)
            throw new DomainException("release.deposit.not-allowed",
                $"A deposit for earlier unpaid amounts may be asked for only when they are over {ReleaseFees.Money(rules.EarlierUnpaidOverCents)} ({rules.EarlierUnpaidCitation}).");

        var statement = New(request, sequence, ReleaseFeeStatements.EarlierUnpaid, byUserId, nowUtc, s =>
        {
            s.Status = ReleaseFeeStatements.Sent;
            s.RulesOfState = state.Code;
            s.Reason = why;
            s.EarlierStatementsAccepted = true;
            s.TotalCents = unpaidCents;
            s.SentOn = askedOn;
            s.DepositCents = unpaidCents;
            s.DepositAskedOn = askedOn;
        });
        request.RecordFeeStep(ReleaseRequests.DepositRequested, askedOn,
            $"{ReleaseFees.Money(unpaidCents)} for amounts unpaid on earlier requests ({rules.EarlierUnpaidCitation}).",
            statement.Audited(ReleaseFees.Money(unpaidCents)), today, byUserId, nowUtc);
        return statement;
    }

    /// <summary>
    /// Works the lines out at the agency's rates and keeps them, with the rates. A final charge above what the law allows
    /// after the statements sent is refused, saying which statement sets the limit.
    /// </summary>
    /// <param name="limit">For a final charge: <see cref="ReleaseFees.FinalChargeLimit"/> of the request's statements; null where no law is on file.</param>
    /// <param name="combinable">The requests of the same requester received the same day, which alone may be counted together.</param>
    public void SetLines(
        ReleaseRequest request, ReleaseFeeEdit edit, ReleaseFeeRates rates, StateProfile state, (long MaxCents, string Why)? limit,
        IReadOnlyCollection<Guid> combinable, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(rates);
        EnsureOf(request);
        EnsureOpen(request);
        EnsureDraftWithoutLetter();
        if (Kind == ReleaseFeeStatements.EarlierUnpaid)
            throw new DomainException("release.fees.statement-kind", "A deposit for earlier unpaid amounts has no lines.");
        // The waiver was somebody else's to grant, on the amount as it stood: other lines would undo it without a word.
        if (IsReduced)
            throw new DomainException("release.fees.waived", "This charge was waived or reduced. Throw it away and start another to change its lines.");
        var rules = state.ReleaseFeeRules;
        if (rates.Over(rules) is { Count: > 0 } over)
            throw new DomainException("release.fees.rates", over[0]);
        var combined = edit.CombinedRequestIds.Distinct().Where(id => id != request.Id).ToList();
        if (combined.Count > ReleaseFeeStatements.MaxCombined)
            throw new DomainException("release.fees.combined", $"At most {ReleaseFeeStatements.MaxCombined} requests are counted together.");
        if (combined.Any(id => !combinable.Contains(id)))
            throw new DomainException("release.fees.combined",
                "Only requests the same requester made on the same day are counted together, never those of separate people.");
        var cheaper = Trim(edit.LessCostlyWay);
        EnsureNoCardNumber(cheaper);
        foreach (var line in edit.Lines)
            EnsureNoCardNumber(line.Note);

        var result = ReleaseFees.Calculate(edit.Lines, rates, rules, edit.SeparateBuildingsOrRemoteStorage);
        if (result.Lines.Count == 0)
            throw new DomainException("release.fees.lines", "Add at least one line.");
        if (Kind == ReleaseFeeStatements.FinalCharge && limit is { } most && result.TotalCents > most.MaxCents)
            throw new DomainException("release.fees.over-limit", most.Why);

        _lines.Clear();
        _lines.AddRange(result.Lines.Select((line, index) => new ReleaseFeeLine(Id, index + 1, line)));
        TotalCents = result.TotalCents;
        Rates = rates.ToString();
        RulesOfState = rules is null ? string.Empty : state.Code;
        SeparateBuildingsOrRemoteStorage = edit.SeparateBuildingsOrRemoteStorage;
        LessCostlyWay = cheaper;
        CombinedRequestIds = combined.Count == 0 ? null : string.Join(",", combined.Select(id => id.ToString("D")));
        MarkContentChanged();
    }

    /// <summary>
    /// The draft goes out in a letter that is being written: it does not change until that letter is thrown away. Only an
    /// estimate over the law's amount: the letter says that the request is withdrawn without a written answer, which the
    /// law says of no smaller charge (Texas: 552.2615(b), "a request described by Subsection (a)"). The letter names the
    /// estimate sent last, which this one updates.
    /// </summary>
    /// <param name="ofRequest">Every cost statement of the request.</param>
    public void AttachLetter(Guid letterId, ReleaseFeeRules? rules, IReadOnlyCollection<ReleaseFeeStatement> ofRequest)
    {
        ArgumentNullException.ThrowIfNull(ofRequest);
        EnsureDraftWithoutLetter();
        if (Kind != ReleaseFeeStatements.Estimate || _lines.Count == 0)
            throw new DomainException("release.fees.letter", "Only an estimate with its lines goes out as a statement letter.");
        if (rules is not null && !ReleaseFees.NeedsStatement(TotalCents, rules))
            throw new DomainException("release.fees.letter",
                $"An estimate of {ReleaseFees.Money(rules.StatementOverCents)} or less needs no statement letter ({rules.StatementCitation}). Record how the requester was told.");
        EnsureNotOvertaken(ofRequest);
        LetterId = letterId;
        ReplacesStatementId = LastEstimateSent(ofRequest)?.Id;
        MarkContentChanged();
    }

    /// <summary>The letter was thrown away before it went out: the draft can change again.</summary>
    public void DetachLetter(Guid letterId)
    {
        if (LetterId != letterId || !IsDraft)
            return;
        LetterId = null;
        ReplacesStatementId = null;
        MarkContentChanged();
    }

    /// <summary>
    /// Why the letter that carries this estimate is no longer true: another estimate went out after the letter was started, so
    /// what it says it updates, and the most it lets the charge be, are not so. Null when it is. Asked before the letter is
    /// made final and before it is marked sent.
    /// </summary>
    /// <param name="ofRequest">Every cost statement of the request.</param>
    public ReleaseLetterGap? WhyLetterOld(ReleaseRequest request, IReadOnlyCollection<ReleaseFeeStatement> ofRequest)
    {
        ArgumentNullException.ThrowIfNull(ofRequest);
        EnsureOf(request);
        if (IsReplacedIn(ofRequest))
            return new("release.fees.replaced", $"{Replaced} Throw this letter away, and start a new estimate.");
        return LastEstimateSent(ofRequest) is { } last && last.Id != ReplacesStatementId
            ? new("release.fees.letter-old",
                $"Estimate {ReleaseFeeStatements.FormatNumber(request.DisplayNumber, last.Sequence)} was sent after this letter was started, and the letter does not say that it updates that one. Throw this letter away and write it again.")
            : null;
    }

    private const string Replaced = "The requester was sent a later estimate, which took this one's place.";

    /// <summary>A later estimate that went out took this draft's place: sent now, it would undo the later one.</summary>
    private void EnsureNotOvertaken(IReadOnlyCollection<ReleaseFeeStatement> ofRequest)
    {
        if (IsReplacedIn(ofRequest))
            throw new DomainException("release.fees.replaced", $"{Replaced} Start a new one.");
    }

    /// <summary>
    /// The requester was sent the statement or told the charge. An estimate over the law's amount goes out only as the
    /// letter that carries the required statements, and then has a last day for the answer; a final charge gets the last
    /// day to pay, and takes the place of the charge told before it: a request has one charge, never a sum of them, so the
    /// law's limit holds for all that is asked. Writes the request's entry.
    /// </summary>
    /// <param name="letterNumber">The letter that carried it and was marked sent just now; null for a plain notice.</param>
    /// <param name="ofRequest">Every cost statement of the request: what was told before it is among them.</param>
    public void MarkSent(
        ReleaseRequest request, ReleaseDeadlinePolicy policy, DateOnly sentOn, string method, string? letterNumber,
        (long MaxCents, string Why)? limit, IReadOnlyCollection<ReleaseFeeStatement> ofRequest, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(ofRequest);
        EnsureOf(request);
        if (!IsDraft)
            throw new DomainException("release.fees.not-draft", IsSent ? "The requester was already told." : "The statement was thrown away.");
        if (_lines.Count == 0)
            throw new DomainException("release.fees.lines", "Add at least one line.");
        if (!ReleaseFeeStatements.ToldMethods.Contains(method))
            throw new DomainException("release.letter.method", $"'{method}' is not a way a requester is told.");
        request.EnsureFeeDay(sentOn, today);
        var rules = policy.State.ReleaseFeeRules;
        if (RulesOfState != (rules is null ? string.Empty : policy.State.Code))
            throw new DomainException("release.fees.state",
                "The agency's state changed after this statement was worked out. Save it again so the state's rules are applied.");
        var number = ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Sequence);
        var by = letterNumber is null ? ReleaseLetters.SentMethodLabel(method) : $"letter {letterNumber}";
        // Each takes the place of the one told before it, so the days follow the order they were told in.
        if (ofRequest.Where(s => s.Id != Id && s.Kind == Kind && s.IsSent).MaxBy(s => s.SentOn) is { } earlier && sentOn < earlier.SentOn)
            throw new DomainException("release.fees.before-earlier",
                $"{ReleaseFeeStatements.FormatNumber(request.DisplayNumber, earlier.Sequence)} was sent or told on {earlier.SentOn:MM/dd/yyyy}. This one takes its place, so its day cannot be before that.");

        if (Kind == ReleaseFeeStatements.Estimate)
        {
            var itemized = ReleaseFees.NeedsStatement(TotalCents, rules);
            if (itemized && (letterNumber is null || LetterId is null))
                throw new DomainException("release.fees.letter",
                    $"An estimate over {ReleaseFees.Money(rules!.StatementOverCents)} goes out as a statement letter, which carries what the law requires ({rules.StatementCitation}).");
            if (!itemized && LetterId is not null && letterNumber is null)
                throw new DomainException("release.fees.letter", "This estimate is in a letter. Mark the letter sent, or throw it away.");
            if (LetterId is not null && WhyLetterOld(request, ofRequest) is { } old)
                throw new DomainException(old.Code, old.Message);
            EnsureNotOvertaken(ofRequest);
            ReplacesStatementId = LastEstimateSent(ofRequest)?.Id;
            if (itemized)
                AnswerDueOn = policy.Calendar.AddBusinessDays(sentOn, rules!.AnswerBusinessDays);
            request.RecordFeeStep(ReleaseRequests.FeeStatementSent, sentOn,
                $"{(ReplacesStatementId is null ? "Estimate" : "Updated estimate")} {number}, {ReleaseFees.Money(TotalCents)}, sent by {by}." +
                (AnswerDueOn is { } due ? $" A written answer is due by {due:MM/dd/yyyy} ({rules!.AnswerCitation})." : ""),
                Audited(ReleaseFees.Money(TotalCents)), today, byUserId, nowUtc);
        }
        else
        {
            // What is asked of the requester, after a waiver, is the charge the law limits.
            if (limit is { } most && DueCents > most.MaxCents)
                throw new DomainException("release.fees.over-limit", most.Why);
            var chargeBefore = StandingCharge(ofRequest);
            ReplacesStatementId = chargeBefore?.Id;
            if (rules is not null && DueCents > 0)
                PayByOn = sentOn.AddDays(rules.UnpaidWithdrawalDays);
            request.RecordFeeStep(ReleaseRequests.ChargeTold, sentOn,
                $"Final charge {number}, {ReleaseFees.Money(DueCents)}, told by {by}." +
                (chargeBefore is null ? "" : $" It takes the place of {ReleaseFeeStatements.FormatNumber(request.DisplayNumber, chargeBefore.Sequence)}, " +
                    $"{ReleaseFees.Money(chargeBefore.DueCents)}{(chargeBefore.IsReduced ? " after a waiver or reduction" : "")}.") +
                (PayByOn is { } payBy ? $" To be paid by {payBy:MM/dd/yyyy} ({rules!.UnpaidWithdrawalCitation})." : ""),
                Audited(ReleaseFees.Money(DueCents)), today, byUserId, nowUtc);
        }
        Status = ReleaseFeeStatements.Sent;
        SentOn = sentOn;
        SentMethod = method;
        MarkContentChanged();
    }

    /// <summary>
    /// The requester's written answer to the itemized statement arrived. It also gives the day by which the information is
    /// produced, or a later date certified (Texas: 10 business days after the answer is received, 1 TAC 70.7(h)). An answer
    /// that arrives after the last day is still written down: whether the request is withdrawn is the clerk's to decide.
    /// </summary>
    public void RecordAnswer(
        ReleaseRequest request, string answer, DateOnly answeredOn, ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureOf(request);
        if (!IsItemizedStatement)
            throw new DomainException("release.fees.no-statement", "Only a statement letter that was sent is answered.");
        if (Answer is not null)
            throw new DomainException("release.fees.answered", "The answer to this statement is already recorded.");
        if (!ReleaseFeeStatements.Answers.Contains(answer))
            throw new DomainException("release.fees.answer", $"'{answer}' is not an answer to a statement.");
        request.EnsureFeeDay(answeredOn, today);
        if (answeredOn < SentOn)
            throw new DomainException("release.fees.answer-before", "The answer cannot arrive before the statement was sent.");

        Answer = answer;
        AnsweredOn = answeredOn;
        if (policy.State.ReleaseFeeRules is { } rules)
            ProduceByOn = policy.Calendar.AddBusinessDays(answeredOn, rules.ProductionAfterAnswerBusinessDays);
        request.RecordFeeStep(ReleaseRequests.FeeStatementAnswered, answeredOn,
            $"{ReleaseFeeStatements.AnswerLabel(answer)} ({ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Sequence)}).",
            Audited(ReleaseFeeStatements.AnswerLabel(answer).ToLowerInvariant()), today, byUserId, nowUtc);
        MarkContentChanged();
    }

    /// <summary>
    /// Asks for a deposit on the estimate: only after its statement letter was sent, and only where the estimate is over the
    /// law's amount for the agency's size (Texas: 552.263(a)). Not paid before the 10th business day after, the request
    /// counts as withdrawn (552.263(f)). Not on an estimate a later one took the place of, and never more, with the deposits
    /// that arrived on earlier estimates, than the estimate.
    /// </summary>
    /// <param name="ofRequest">Every cost statement of the request.</param>
    public void AskForDeposit(
        ReleaseRequest request, long cents, DateOnly askedOn, bool largeStaff, ReleaseDeadlinePolicy policy,
        IReadOnlyCollection<ReleaseFeeStatement> ofRequest, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(ofRequest);
        ArgumentNullException.ThrowIfNull(policy);
        EnsureOf(request);
        EnsureOpen(request);
        if (policy.State.ReleaseFeeRules is not { } rules)
            throw new DomainException("release.deposit.not-allowed", "No law on file lets the agency ask for a deposit here.");
        if (!IsItemizedStatement)
            throw new DomainException("release.deposit.not-allowed",
                $"A deposit may be asked for only after the itemized statement was sent ({rules.DepositCitation}(1)).");
        if (IsReplacedIn(ofRequest))
            throw new DomainException("release.deposit.not-allowed", "The requester was sent a later estimate. Ask for the deposit on that one.");
        if (!ReleaseFees.DepositAllowed(TotalCents, largeStaff, rules))
            throw new DomainException("release.deposit.not-allowed",
                $"A deposit may be asked for only when the estimate is over {ReleaseFees.Money(rules.DepositOver(largeStaff))} ({rules.DepositCitation}(2)).");
        if (DepositAskedOn is not null)
            throw new DomainException("release.deposit.asked", "A deposit was already asked for on this statement.");
        var most = DepositMostIn(ofRequest);
        if (cents <= 0 || cents > most)
            throw new DomainException("release.deposit.amount", most == TotalCents
                ? $"The deposit is above nothing and at most the estimate, {ReleaseFees.Money(TotalCents)}."
                : $"The deposit is above nothing and at most {ReleaseFees.Money(most)}: the estimate of {ReleaseFees.Money(TotalCents)} less the deposits already made.");
        request.EnsureFeeDay(askedOn, today);
        if (askedOn < SentOn)
            throw new DomainException("release.deposit.before-statement", "A deposit cannot be asked for before the statement was sent.");

        DepositCents = cents;
        DepositAskedOn = askedOn;
        DepositDueBefore = policy.Calendar.AddBusinessDays(askedOn, rules.DepositBusinessDays);
        request.RecordFeeStep(ReleaseRequests.DepositRequested, askedOn,
            $"{ReleaseFees.Money(cents)} on estimate {ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Sequence)} ({rules.DepositCitation}). " +
            $"To be paid before {DepositDueBefore:MM/dd/yyyy} ({rules.DepositUnpaidCitation}).",
            Audited(ReleaseFees.Money(cents)), today, byUserId, nowUtc);
        MarkContentChanged();
    }

    /// <summary>
    /// The deposit arrived, all of it: the request's clock restarts as <see cref="ReleaseRequest.RecordDepositReceived"/> says.
    /// Less than was asked for is a payment, and restarts nothing.
    /// </summary>
    public void RecordDepositReceived(
        ReleaseRequest request, long receivedCents, DateOnly receivedOn, ReleaseDeadlinePolicy policy, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        EnsureOf(request);
        if (DepositAskedOn is not { } asked || DepositCents is not { } cents)
            throw new DomainException("release.deposit.none", "No deposit was asked for on this statement.");
        if (DepositReceivedOn is not null)
            throw new DomainException("release.deposit.received", "The deposit's arrival is already recorded.");
        if (receivedCents < cents)
            throw new DomainException("release.deposit.amount",
                $"The deposit asked for is {ReleaseFees.Money(cents)}. Write a smaller amount down as a payment: the deposit has arrived once all of it has.");
        if (receivedOn < asked)
            throw new DomainException("release.deposit.before-asked", "The deposit cannot arrive before it was asked for.");

        ClockMovedFrom = request.RecordDepositReceived(receivedOn,
            $"{ReleaseFees.Money(receivedCents)} ({ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Sequence)}).",
            Audited(ReleaseFees.Money(receivedCents)), policy, today, byUserId, nowUtc);
        DepositReceivedOn = receivedOn;
        MarkContentChanged();
    }

    /// <summary>
    /// The deposit's arrival was entered by mistake: it is taken back, and the request's clock with it. Another deposit that
    /// still stands keeps its day: the clock counts from it, or counts back past this one when that one is reversed too.
    /// </summary>
    /// <param name="ofRequest">Every cost statement of the request.</param>
    public void ReverseDepositReceived(
        ReleaseRequest request, long receivedCents, string reason, ReleaseDeadlinePolicy policy, IReadOnlyCollection<ReleaseFeeStatement> ofRequest,
        Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(ofRequest);
        EnsureOf(request);
        if (DepositReceivedOn is not { } received)
            throw new DomainException("release.deposit.none", "No deposit's arrival is recorded on this statement.");
        DateOnly? backTo = null;
        if (ClockMovedFrom is { } moved)
        {
            var standing = ofRequest.Where(s => s.Id != Id && s.DepositReceivedOn is not null).ToList();
            // The day it counted from may have been the day of receipt, corrected since the deposit came.
            var before = standing.Any(s => s.DepositReceivedOn == moved) ? moved : request.ClockDayBefore(moved);
            // One that arrived on this day or before moved nothing, because this one did: now it does.
            var next = standing.Where(s => s.DepositReceivedOn > before && s.DepositReceivedOn <= received).MaxBy(s => s.DepositReceivedOn);
            backTo = next?.DepositReceivedOn ?? before;
            foreach (var later in standing.Where(s => s.ClockMovedFrom == received))
                later.ClockMovedBackTo(backTo.Value);
            next?.ClockMovedBackTo(before);
        }
        request.ReverseDepositReceived(received, backTo == received ? null : backTo, reason, Audited(ReleaseFees.Money(receivedCents)), policy, byUserId, nowUtc);
        DepositReceivedOn = null;
        ClockMovedFrom = null;
        MarkContentChanged();
    }

    private void ClockMovedBackTo(DateOnly day)
    {
        ClockMovedFrom = day;
        MarkContentChanged();
    }

    /// <summary>
    /// Waives a final charge or reduces it to <paramref name="toCents"/>, on one of the law's two grounds (Texas: 552.267),
    /// with the reason. Also on a closed request, since the money may be settled after it.
    /// </summary>
    /// <param name="ofRequest">Every cost statement of the request.</param>
    public void Waive(
        ReleaseRequest request, string ground, long toCents, string? reason, IReadOnlyCollection<ReleaseFeeStatement> ofRequest, DateOnly today,
        Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(ofRequest);
        EnsureOf(request);
        if (Kind != ReleaseFeeStatements.FinalCharge || Status == ReleaseFeeStatements.Discarded || _lines.Count == 0)
            throw new DomainException("release.fees.waive", "Only a final charge is waived or reduced.");
        if (IsReplacedIn(ofRequest))
            throw new DomainException("release.fees.waive", "The requester was told a later charge, which took this one's place. Waive or reduce that one.");
        if (!ReleaseFeeStatements.WaiverGrounds.Contains(ground))
            throw new DomainException("release.fees.waiver-ground", $"'{ground}' is not a ground to waive or reduce a charge.");
        // Down only: what was once waived is not asked for again.
        var from = DueCents;
        if (toCents < 0 || toCents >= from)
            throw new DomainException("release.fees.waiver-amount", from == 0
                ? "Nothing is due on this charge: it was waived."
                : $"Reduce the charge to less than {ReleaseFees.Money(from)}, or to nothing.");
        var why = Trim(reason) ?? throw new DomainException("release.fees.reason", "Say why the charge is waived or reduced.");
        EnsureNoCardNumber(why);

        WaiverGround = ground;
        WaivedCents = TotalCents - toCents;
        WaiverReason = why;
        WaivedByUserId = byUserId;
        WaivedAtUtc = nowUtc;
        if (toCents == 0)
            PayByOn = null;
        request.RecordFeeStep(ReleaseRequests.ChargeWaived, null,
            $"{ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Sequence)}: {(toCents == 0 ? "waived" : $"reduced to {ReleaseFees.Money(toCents)}")} " +
            $"from {ReleaseFees.Money(from)}. {ReleaseFeeStatements.WaiverGroundLabel(ground)}.",
            Audited($"{ReleaseFees.Money(from)} to {ReleaseFees.Money(toCents)}"), today, byUserId, nowUtc);
        MarkContentChanged();
    }

    /// <summary>Throws away a draft nobody was told of. The row stays.</summary>
    public void Discard(ReleaseRequest request, Guid byUserId, DateTime nowUtc)
    {
        EnsureOf(request);
        EnsureDraftWithoutLetter();
        Status = ReleaseFeeStatements.Discarded;
        DiscardedAtUtc = nowUtc;
        DiscardedByUserId = byUserId;
        MarkContentChanged();
    }

    /// <summary>
    /// The day from which the request counts as withdrawn because this itemized statement got no written answer: the day
    /// after the last day (Texas: 552.2615(b)). Null while the answer can still come, once it came, or when a later
    /// statement replaced this one. The system never closes the request: the clerk does.
    /// </summary>
    public DateOnly? UnansweredSince(DateOnly today, bool replacedByASentStatement) =>
        IsItemizedStatement && Answer is null && !replacedByASentStatement && AnswerDueOn is { } due && today > due ? due.AddDays(1) : null;

    /// <summary>
    /// The day from which the request counts as withdrawn because the deposit on this estimate was not made before it
    /// (Texas: the 10th business day, 552.263(f)). Never for a deposit for earlier unpaid amounts, which (f) does not name, nor
    /// once a later estimate went out, on which a deposit may be asked for anew.
    /// </summary>
    public DateOnly? DepositUnpaidSince(DateOnly today, bool replacedByASentStatement) =>
        DepositReceivedOn is null && !replacedByASentStatement && DepositDueBefore is { } before && today >= before ? before : null;

    /// <summary>
    /// True when the requester was told another in its place: for an estimate, also a draft, a later one that went out; for a
    /// final charge, the one told after it. Estimates go out in the order they were started (<see cref="MarkSent"/>).
    /// </summary>
    public bool IsReplacedIn(IEnumerable<ReleaseFeeStatement> ofRequest) => Status != ReleaseFeeStatements.Discarded
        && ofRequest.Any(o => o.Id != Id && o.IsSent && o.Kind == Kind && Kind switch
        {
            ReleaseFeeStatements.Estimate => o.Sequence > Sequence,
            ReleaseFeeStatements.FinalCharge => o.ReplacesStatementId == Id,
            _ => false,
        });

    /// <summary>
    /// The estimate that one sent now updates: the last the requester has, from the first itemized statement on, whether it
    /// went out as a letter or, at the law's amount or less, without one. Null when no itemized statement was sent.
    /// </summary>
    public static ReleaseFeeStatement? LastEstimateSent(IEnumerable<ReleaseFeeStatement> ofRequest) =>
        FromFirstStatement(ofRequest).LastOrDefault();

    private static List<ReleaseFeeStatement> FromFirstStatement(IEnumerable<ReleaseFeeStatement> ofRequest) =>
        ofRequest.Where(s => s.Kind == ReleaseFeeStatements.Estimate && s.IsSent).OrderBy(s => s.Sequence).SkipWhile(s => !s.IsItemizedStatement).ToList();

    /// <summary>The one final charge that stands: told, with none told in its place since. Null when none was told.</summary>
    public static ReleaseFeeStatement? StandingCharge(IReadOnlyCollection<ReleaseFeeStatement> ofRequest) =>
        ofRequest.Where(s => s.Kind == ReleaseFeeStatements.FinalCharge && s.IsSent).OrderBy(s => s.Sequence).LastOrDefault(s => !s.IsReplacedIn(ofRequest));

    /// <summary>The most a deposit on this estimate may be: the estimate, less the deposits that arrived on others of the request.</summary>
    public long DepositMostIn(IEnumerable<ReleaseFeeStatement> ofRequest) =>
        Math.Max(0, TotalCents - ofRequest.Where(s => s.Id != Id && s.Kind == ReleaseFeeStatements.Estimate && s.DepositReceivedOn is not null).Sum(s => s.DepositCents ?? 0));

    public void EnsureVersion(Guid? expected)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException("statement");
    }

    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    public bool IsSavedSeparately(string column) => false;

    /// <summary>
    /// The estimates that set the most a final charge may be: the first itemized statement sent, and the last one that updated
    /// it (<see cref="ReleaseFees.FinalChargeLimit"/>). A plain notice with no itemized statement before it is neither. One that
    /// updates such a statement counts, also at the threshold or less: the requester was told a lower price, and the stricter
    /// reading of the law's "updated itemized statement" is kept.
    /// </summary>
    public static (long? FirstCents, long? UpdatedCents) LimitingStatements(IEnumerable<ReleaseFeeStatement> ofRequest)
    {
        var sent = FromFirstStatement(ofRequest);
        return (sent.FirstOrDefault()?.TotalCents, sent.Count > 1 ? sent[^1].TotalCents : null);
    }

    private static ReleaseFeeStatement New(ReleaseRequest request, int sequence, string kind, Guid byUserId, DateTime nowUtc, Action<ReleaseFeeStatement> fill)
    {
        if (sequence < 1 || sequence > ReleaseFeeStatements.MaxPerRequest)
            throw new DomainException("release.fees.too-many", $"A request holds at most {ReleaseFeeStatements.MaxPerRequest} cost statements.");
        var statement = new ReleaseFeeStatement
        {
            Id = Guid.NewGuid(),
            JurisdictionId = request.JurisdictionId,
            AgencyId = request.AgencyId,
            RequestId = request.Id,
            Sequence = sequence,
            Kind = kind,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = byUserId,
            ContentVersion = Guid.NewGuid(),
        };
        fill(statement);
        return statement;
    }

    /// <summary>What the audit trail says of a step on this statement: the amount, or the answer, and the statement's place.</summary>
    private string Audited(string what) => $"{what}, statement C{Sequence}";

    private void EnsureOf(ReleaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id != RequestId)
            throw new ArgumentException("The statement is of another request.", nameof(request));
    }

    private void EnsureDraftWithoutLetter()
    {
        if (!IsDraft)
            throw new DomainException("release.fees.not-draft", IsSent ? "The requester was already told: start a new statement." : "The statement was thrown away.");
        if (LetterId is not null)
            throw new DomainException("release.fees.in-letter", "This estimate is in a letter. Throw the letter away to change it.");
    }

    private static void EnsureOpen(ReleaseRequest request)
    {
        if (request.IsClosed)
            throw new DomainException("release.closed", "The request is closed. Reopen it first.");
    }

    internal static void EnsureNoCardNumber(string? text)
    {
        if (ReleaseFees.LooksLikeCardNumber(text))
            throw new DomainException("release.payment.card-number",
                "That looks like a card or account number. The system keeps none: take it out, and give the receipt number only.");
    }

    internal static string? Trim(string? value)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: > ReleaseFeeStatements.TextMaxLength })
            throw new DomainException("release.too-long", $"At most {ReleaseFeeStatements.TextMaxLength} characters.");
        return trimmed;
    }
}

/// <summary>The vocabulary of what was paid on a request.</summary>
public static class ReleasePayments
{
    public const string Payment = "Payment";
    public const string Deposit = "Deposit";

    /// <summary>Money given back: a line of its own, never a change of the payment.</summary>
    public const string Refund = "Refund";

    public static readonly IReadOnlyList<string> Kinds = [Payment, Deposit, Refund];

    public const string Cash = "Cash";
    public const string Check = "Check";
    public const string MoneyOrder = "MoneyOrder";

    /// <summary>A card taken at the counter on the agency's own terminal: the system sees no number.</summary>
    public const string CardAtCounter = "CardAtCounter";

    public static readonly IReadOnlyList<string> Methods = [Cash, Check, MoneyOrder, CardAtCounter];

    public static string MethodLabel(string method) => method switch
    {
        Cash => "Cash",
        Check => "Check",
        MoneyOrder => "Money order",
        CardAtCounter => "Card at the counter",
        _ => method,
    };

    public const int MaxPerRequest = 100;
    public const int ReceiptMaxLength = 40;
    public const int PayerMaxLength = 200;
}

/// <summary>
/// Money written down on a request (roadmap 3.4): a payment, a deposit or a refund. The system takes none, and neither
/// asks for nor keeps a card or account number: a text that looks like one is refused. A mistake is reversed with a
/// reason and stays a row.
/// </summary>
public sealed class ReleasePayment : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid RequestId { get; private set; }
    public int Sequence { get; private set; }
    public string Kind { get; private set; } = ReleasePayments.Payment;

    /// <summary>The estimate a deposit was asked on.</summary>
    public Guid? StatementId { get; private set; }
    public long AmountCents { get; private set; }
    public DateOnly PaidOn { get; private set; }
    public string Method { get; private set; } = ReleasePayments.Cash;
    public string? ReceiptNumber { get; private set; }

    /// <summary>Who paid, when it was not the requester. A person's name: redacted in the audit.</summary>
    public string? PayerName { get; private set; }
    public string? Note { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime? ReversedAtUtc { get; private set; }
    public Guid? ReversedByUserId { get; private set; }
    public string? ReversalReason { get; private set; }

    public bool IsReversed => ReversedAtUtc is not null;

    /// <summary>What the row adds to the money received: nothing once reversed, and a refund takes away.</summary>
    public long SignedCents => IsReversed ? 0 : Kind == ReleasePayments.Refund ? -AmountCents : AmountCents;

    private ReleasePayment() { } // EF Core materialization

    public static ReleasePayment Record(
        ReleaseRequest request, int sequence, string kind, Guid? statementId, long amountCents, DateOnly paidOn, string method,
        string? receiptNumber, string? payerName, string? note, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (sequence < 1 || sequence > ReleasePayments.MaxPerRequest)
            throw new DomainException("release.payment.too-many", $"A request holds at most {ReleasePayments.MaxPerRequest} payment entries.");
        if (!ReleasePayments.Kinds.Contains(kind))
            throw new DomainException("release.payment.kind", $"'{kind}' is not a kind of payment entry.");
        if ((kind == ReleasePayments.Deposit) != (statementId is not null))
            throw new DomainException("release.payment.kind", "A deposit names the statement it was asked on, and nothing else does.");
        if (!ReleasePayments.Methods.Contains(method))
            throw new DomainException("release.payment.method", $"'{method}' is not a way a payment is made.");
        if (amountCents <= 0 || amountCents > ReleaseFees.MaxCostCents)
            throw new DomainException("release.payment.amount", "Give the amount, above nothing.");
        if (paidOn > today)
            throw new DomainException("release.date.future", "A payment cannot be made on a day that has not come yet.");
        if (paidOn < request.EarliestReceipt)
            throw new DomainException("release.fees.before-received", "That day is before the request was received.");
        var receipt = Bounded(receiptNumber, ReleasePayments.ReceiptMaxLength);
        var payer = Bounded(payerName, ReleasePayments.PayerMaxLength);
        var words = ReleaseFeeStatement.Trim(note);
        foreach (var text in new[] { receipt, payer, words })
            ReleaseFeeStatement.EnsureNoCardNumber(text);

        var payment = new ReleasePayment
        {
            Id = Guid.NewGuid(),
            JurisdictionId = request.JurisdictionId,
            AgencyId = request.AgencyId,
            RequestId = request.Id,
            Sequence = sequence,
            Kind = kind,
            StatementId = statementId,
            AmountCents = amountCents,
            PaidOn = paidOn,
            Method = method,
            ReceiptNumber = receipt,
            PayerName = payer,
            Note = words,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = byUserId,
        };
        // A deposit's own entry is written by the statement, with what it did to the dates.
        if (kind != ReleasePayments.Deposit)
            request.RecordFeeStep(ReleaseRequests.PaymentRecorded, paidOn,
                $"{(kind == ReleasePayments.Refund ? "Refund of " : "")}{ReleaseFees.Money(amountCents)}, {ReleasePayments.MethodLabel(method).ToLowerInvariant()}" +
                $"{(receipt is null ? "" : $", receipt {receipt}")}.", payment.Audited, today, byUserId, nowUtc);
        return payment;
    }

    /// <summary>Reverses an entry made by mistake. A deposit's arrival is taken back by its statement, which calls this.</summary>
    public void Reverse(ReleaseRequest request, string reason, DateOnly today, Guid byUserId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id != RequestId)
            throw new ArgumentException("The payment is of another request.", nameof(request));
        if (IsReversed)
            throw new DomainException("release.payment.reversed", "This entry was already reversed.");
        var why = ReleaseFeeStatement.Trim(reason) ?? throw new DomainException("release.fees.reason", "Say why the entry is reversed.");
        ReleaseFeeStatement.EnsureNoCardNumber(why);

        ReversedAtUtc = nowUtc;
        ReversedByUserId = byUserId;
        ReversalReason = why;
        if (Kind != ReleasePayments.Deposit)
            request.RecordFeeStep(ReleaseRequests.PaymentReversed, PaidOn,
                $"{(Kind == ReleasePayments.Refund ? "Refund" : "Payment")} of {ReleaseFees.Money(AmountCents)} entered by mistake. {why}",
                Audited, today, byUserId, nowUtc);
    }

    /// <summary>What the audit trail says of the entry: the amount and how it was paid, never the receipt or who paid.</summary>
    private string Audited =>
        $"{(Kind == ReleasePayments.Refund ? "refund of " : "")}{ReleaseFees.Money(AmountCents)}, {ReleasePayments.MethodLabel(Method).ToLowerInvariant()}";

    private static string? Bounded(string? value, int max)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is { Length: var length } && length > max)
            throw new DomainException("release.too-long", $"At most {max} characters.");
        return trimmed;
    }
}
