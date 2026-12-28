using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Fees;

/// <summary>One line of a cost statement as it was worked out. Amounts are whole cents; the texts are as they print.</summary>
/// <param name="Rule">Why the state's law changed the line, in words; null when it did not.</param>
public sealed record ReleaseFeeLineDto(
    string Kind, string Label, string? Purpose, long Quantity, string QuantityText, long? RateCents, string RateText, long AmountCents,
    long? CostCents, string? Rule, string? Note);

/// <summary>What can be done with a statement now, so the page never offers a step the server refuses.</summary>
/// <param name="DepositRefused">Why no deposit may be asked for on this estimate, where the page should say so; null when one may, or when the question does not arise.</param>
public sealed record ReleaseFeeAllowedDto(
    bool Edit, bool Tell, bool StartLetter, bool Answer, bool AskDeposit, bool RecordDeposit, bool Waive, bool Discard, bool LogChangedRequest,
    string? DepositRefused);

/// <summary>
/// An estimate, a final charge or a deposit asked for earlier unpaid amounts on a records request (roadmap 3.4,
/// <c>Documents/specs/3.4-letters-and-fees.md</c>, part "Fees").
/// </summary>
/// <param name="Itemized">It went out as the law's written itemized statement, so it has a last day for the written answer.</param>
/// <param name="NeedsLetter">A draft estimate over the law's amount: it goes out only as a statement letter.</param>
/// <param name="UnansweredSince">The day from which the request counts as withdrawn for want of a written answer; the application closes nothing.</param>
/// <param name="DepositUnpaidSince">The day from which the request counts as withdrawn because the deposit was not made.</param>
/// <param name="ReplacesNumber">For an estimate, the statement it updates; for a final charge that was told, the charge whose place it took.</param>
/// <param name="Replaced">The requester was told a later estimate, or a later final charge in this one's place: this one counts no more.</param>
/// <param name="DepositMostCents">The most a deposit on this estimate may be, where one may be asked for.</param>
public sealed record ReleaseFeeStatementDto(
    Guid Id,
    string Number,
    string Kind,
    string Status,
    long TotalCents,
    long DueCents,
    bool SeparateBuildingsOrRemoteStorage,
    string? LessCostlyWay,
    IReadOnlyList<Guid> CombinedRequestIds,
    string? Reason,
    string? ReplacesNumber,
    Guid? LetterId,
    DateOnly? SentOn,
    string? SentMethod,
    bool Itemized,
    bool NeedsLetter,
    DateOnly? AnswerDueOn,
    string? Answer,
    string? AnswerLabel,
    DateOnly? AnsweredOn,
    DateOnly? ProduceByOn,
    DateOnly? UnansweredSince,
    long? DepositCents,
    DateOnly? DepositAskedOn,
    DateOnly? DepositDueBefore,
    DateOnly? DepositReceivedOn,
    DateOnly? DepositUnpaidSince,
    DateOnly? PayByOn,
    string? WaiverGround,
    long WaivedCents,
    string? WaiverReason,
    DateTime CreatedAtUtc,
    string? CreatedByName,
    IReadOnlyList<ReleaseFeeLineDto> Lines,
    ReleaseFeeAllowedDto Allowed,
    string Version,
    bool Replaced,
    long? DepositMostCents);

/// <summary>Money written down on a request: a payment, a deposit or a refund. No card or account number is kept.</summary>
public sealed record ReleasePaymentDto(
    Guid Id, int Sequence, string Kind, Guid? StatementId, long AmountCents, DateOnly PaidOn, string Method, string MethodLabel,
    string? ReceiptNumber, string? PayerName, string? Note, DateTime CreatedAtUtc, string? ByName, bool Reversed, string? ReversalReason);

/// <summary>One of the agency's confirmed rates, in cents (the overhead in percent).</summary>
public sealed record ReleaseFeeRateDto(string Code, string Label, string Unit, long Cents);

/// <summary>Another request the same requester made the same day, which may be counted with this one.</summary>
public sealed record ReleaseCombinableRequestDto(Guid Id, string Number);

/// <summary>A date the state's law attaches to the money, in words, with its citation. The application acts on none of them.</summary>
/// <param name="Kind">
/// <c>Withdrawn</c>: the request counts as withdrawn since the date; <c>Late</c>: the answer or the deposit came that day, after its last day;
/// <c>ProduceBy</c>: the information is produced by it, or a later date certified.
/// </param>
public sealed record ReleaseFeeNoticeDto(string Kind, DateOnly Date, string Text);

/// <summary>
/// What a request costs: its statements, what was paid, the balance, and what the state's law allows now. Carried by the
/// request's read.
/// </summary>
/// <param name="RatesConfirmed">False until an administrator confirmed the agency's rates: no estimate can be made before.</param>
/// <param name="HasRules">The state's rules about charges are on file (Texas). Elsewhere: lines and payments only.</param>
/// <param name="LargeStaff">More than 15 full-time employees; null until the agency says, and no deposit can be asked for before.</param>
/// <param name="FinalChargeMaxCents">The most a final charge may be after the statements sent; null where no law is on file.</param>
/// <param name="ChargeTold">A final charge was told: until then what was received is held, and nothing is due or to be given back.</param>
/// <param name="ChargedCents">The final charge that stands, less what was waived. A later one takes the place of the one before.</param>
/// <param name="ReceivedCents">What was received for this request: payments and deposits on its estimates, less refunds.</param>
/// <param name="ReceivedForEarlierCents">Deposits received for amounts unpaid on earlier requests: they pay nothing of this one.</param>
public sealed record ReleaseFeesDto(
    bool RatesConfirmed,
    IReadOnlyList<ReleaseFeeRateDto> Rates,
    bool HasRules,
    long? StatementOverCents,
    string? StatementCitation,
    int? PagesWithoutLabor,
    bool? LargeStaff,
    long? DepositOverCents,
    long? FinalChargeMaxCents,
    string? FinalChargeLimit,
    IReadOnlyList<ReleaseFeeStatementDto> Statements,
    IReadOnlyList<ReleasePaymentDto> Payments,
    long ChargedCents,
    long ReceivedCents,
    long ReceivedForEarlierCents,
    long BalanceCents,
    bool ChargeTold,
    IReadOnlyList<ReleaseFeeNoticeDto> Notices,
    IReadOnlyList<ReleaseCombinableRequestDto> Combinable,
    IReadOnlyList<string> Reminders);

/// <summary>Reads what a request costs, for the request's own read and for the answers of the fee commands.</summary>
internal static class ReleaseFeeLists
{
    public static ReleaseFeeLineDto Line(ReleaseFeeLine line) => new(
        line.Kind, ReleaseFees.LineText(line.Kind, line.Purpose), line.Purpose, line.Quantity, ReleaseFees.QuantityText(line.Kind, line.Quantity),
        line.RateCents, ReleaseFees.RateText(line.Kind, line.RateCents), line.AmountCents,
        line.CostCents, line.Rule, line.Note);

    public static ReleaseFeeStatementDto Statement(
        ReleaseFeeStatement s, ReleaseRequest request, IReadOnlyList<ReleaseFeeStatement> ofRequest, ReleaseSettings settings, DateOnly today,
        IReadOnlyDictionary<Guid, string> names)
    {
        var rules = settings.State.ReleaseFeeRules;
        var open = !request.IsClosed;
        var hasLines = s.Lines.Count > 0;
        var estimate = s.Kind == ReleaseFeeStatements.Estimate;
        var needsLetter = estimate && s.IsDraft && ReleaseFees.NeedsStatement(s.TotalCents, rules);
        var replaced = s.IsReplacedIn(ofRequest);
        // A draft updates whichever estimate the requester has when it goes into its letter, or is told: that one now.
        var before = estimate && s.IsDraft && s.LetterId is null
            ? replaced ? null : ReleaseFeeStatement.LastEstimateSent(ofRequest)
            : ofRequest.FirstOrDefault(o => o.Id == s.ReplacesStatementId);

        string? depositRefused = null;
        var askDeposit = false;
        if (estimate && s.IsItemizedStatement && !replaced && s.DepositAskedOn is null && open && rules is not null)
        {
            if (settings.LargeStaff is not { } large)
                depositRefused = $"Say in the records release settings whether the agency has more than 15 full-time employees: the amount over which a deposit may be asked for depends on it ({rules.DepositCitation}).";
            else if (!ReleaseFees.DepositAllowed(s.TotalCents, large, rules))
                depositRefused = $"A deposit may be asked for only when the estimate is over {ReleaseFees.Money(rules.DepositOver(large))} ({rules.DepositCitation}).";
            else if (s.DepositMostIn(ofRequest) == 0)
                depositRefused = "The deposits already made cover the estimate.";
            else
                askDeposit = true;
        }

        return new ReleaseFeeStatementDto(
            s.Id, ReleaseFeeStatements.FormatNumber(request.DisplayNumber, s.Sequence), s.Kind, s.Status, s.TotalCents, s.DueCents,
            s.SeparateBuildingsOrRemoteStorage, s.LessCostlyWay, s.CombinedWith, s.Reason,
            before is null ? null : ReleaseFeeStatements.FormatNumber(request.DisplayNumber, before.Sequence),
            s.LetterId, s.SentOn, s.SentMethod, s.IsItemizedStatement, needsLetter,
            s.AnswerDueOn, s.Answer, s.Answer is null ? null : ReleaseFeeStatements.AnswerLabel(s.Answer), s.AnsweredOn, s.ProduceByOn,
            s.UnansweredSince(today, replaced),
            s.DepositCents, s.DepositAskedOn, s.DepositDueBefore, s.DepositReceivedOn,
            estimate ? s.DepositUnpaidSince(today, replaced) : null,
            s.PayByOn, s.WaiverGround, s.WaivedCents, s.WaiverReason, s.CreatedAtUtc, names.GetValueOrDefault(s.CreatedByUserId),
            s.Lines.OrderBy(l => l.Position).Select(Line).ToList(),
            new ReleaseFeeAllowedDto(
                Edit: s.IsDraft && s.LetterId is null && !s.IsReduced && !replaced && open,
                Tell: s.IsDraft && s.LetterId is null && hasLines && !needsLetter && !replaced && open,
                StartLetter: needsLetter && s.LetterId is null && hasLines && !replaced && open,
                Answer: s.IsItemizedStatement && s.Answer is null && open,
                AskDeposit: askDeposit,
                RecordDeposit: s.DepositAskedOn is not null && s.DepositReceivedOn is null && open,
                Waive: s.Kind == ReleaseFeeStatements.FinalCharge && s.Status != ReleaseFeeStatements.Discarded && !replaced && hasLines && s.DueCents > 0,
                Discard: s.IsDraft && s.LetterId is null,
                LogChangedRequest: s.DepositAskedOn is not null && s.DepositReceivedOn is null && open && rules is not null && !request.WasChangedIntoNewRequest,
                DepositRefused: depositRefused),
            s.ContentVersion.ToString(), replaced, askDeposit ? s.DepositMostIn(ofRequest) : null);
    }

    /// <summary>
    /// What was received for this request, and what for amounts unpaid on earlier ones (Texas: 552.263(c)): a deposit of the
    /// second kind settles those, so it pays nothing of this request's charge.
    /// </summary>
    public static (long Own, long Earlier) Received(IEnumerable<ReleaseFeeStatement> statements, IEnumerable<ReleasePayment> payments)
    {
        var earlier = statements.Where(s => s.Kind == ReleaseFeeStatements.EarlierUnpaid).Select(s => (Guid?)s.Id).ToHashSet();
        var byUse = payments.ToLookup(p => p.StatementId is not null && earlier.Contains(p.StatementId), p => p.SignedCents);
        return (byUse[false].Sum(), byUse[true].Sum());
    }

    /// <summary>What is still due on the request's final charge; null when none was told, or it is paid.</summary>
    public static async Task<long?> StillDueAsync(IApplicationDbContext db, Guid requestId, CancellationToken cancellationToken)
    {
        var statements = await FeeRules.Statements(db).AsNoTracking().Where(s => s.RequestId == requestId).ToListAsync(cancellationToken);
        if (ReleaseFeeStatement.StandingCharge(statements) is not { DueCents: > 0 } charge)
            return null;
        var payments = await FeeRules.Payments(db).AsNoTracking().Where(p => p.RequestId == requestId).ToListAsync(cancellationToken);
        var due = charge.DueCents - Received(statements, payments).Own;
        return due > 0 ? due : null;
    }

    public static async Task<ReleaseFeesDto> OfRequestAsync(
        IApplicationDbContext db, IUserLookupService users, Guid jurisdictionId, ReleaseRequest request, ReleaseSettings settings, DateOnly today,
        CancellationToken cancellationToken)
    {
        var statements = await FeeRules.Statements(db).AsNoTracking().Include(s => s.Lines)
            .Where(s => s.RequestId == request.Id).OrderBy(s => s.Sequence).ToListAsync(cancellationToken);
        var payments = await FeeRules.Payments(db).AsNoTracking()
            .Where(p => p.RequestId == request.Id).OrderBy(p => p.Sequence).ToListAsync(cancellationToken);
        var userIds = statements.Select(s => s.CreatedByUserId).Concat(payments.Select(p => p.CreatedByUserId)).Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(userIds, jurisdictionId, cancellationToken);

        var rules = settings.State.ReleaseFeeRules;
        var limit = FeeRules.Limit(statements, rules);
        var standing = ReleaseFeeStatement.StandingCharge(statements);
        var charged = standing?.DueCents ?? 0;
        var (received, receivedForEarlier) = Received(statements, payments);
        var shown = statements.Where(s => s.Status != ReleaseFeeStatements.Discarded)
            .Select(s => Statement(s, request, statements, settings, today, names)).ToList();

        var notices = new List<ReleaseFeeNoticeDto>();
        if (rules is not null && !request.IsClosed)
        {
            foreach (var s in shown)
            {
                if (s.UnansweredSince is { } unanswered)
                    notices.Add(new("Withdrawn", unanswered,
                        $"Counted as withdrawn since {unanswered:MM/dd/yyyy}: no written answer to statement {s.Number} came by {s.AnswerDueOn:MM/dd/yyyy} ({rules.AnswerCitation}). Close the request as withdrawn if that is so."));
                if (s.DepositUnpaidSince is { } unpaid)
                    notices.Add(new("Withdrawn", unpaid,
                        $"Counted as withdrawn since {unpaid:MM/dd/yyyy}: the deposit asked for on {s.Number} was not made before that day ({rules.DepositUnpaidCitation}). Close the request as withdrawn if that is so."));
                if (s.Answer is not null && s.AnsweredOn is { } answered && s.AnswerDueOn is { } answerDue && answered > answerDue && !s.Replaced)
                    notices.Add(new("Late", answered,
                        $"The written answer to {s.Number} was sent on {answered:MM/dd/yyyy}, after its last day, {answerDue:MM/dd/yyyy}: by then the request counted as withdrawn ({rules.AnswerCitation}). Whether to go on with it is the office's to decide."));
                if (s.Kind == ReleaseFeeStatements.Estimate && s.DepositReceivedOn is { } made && s.DepositDueBefore is { } madeBefore && made >= madeBefore && !s.Replaced)
                    notices.Add(new("Late", made,
                        $"The deposit on {s.Number} came on {made:MM/dd/yyyy} and was due before {madeBefore:MM/dd/yyyy}: by then the request counted as withdrawn ({rules.DepositUnpaidCitation}). Whether to go on with it is the office's to decide."));
                if (s.Id == standing?.Id && s.PayByOn is { } payBy && charged > received && today > payBy)
                    notices.Add(new("Withdrawn", payBy.AddDays(1),
                        $"Counted as withdrawn since {payBy.AddDays(1):MM/dd/yyyy}: the charges of {s.Number} were not paid by {payBy:MM/dd/yyyy} ({rules.UnpaidWithdrawalCitation}). Close the request as withdrawn if that is so."));
                if (s.ProduceByOn is { } produce)
                    notices.Add(new("ProduceBy", produce,
                        $"After the written answer to {s.Number}: produce the information by {produce:MM/dd/yyyy}, or certify a later date and hour with the \"more time\" letter ({rules.ProductionAfterAnswerCitation}). An earlier production date stays."));
            }
        }

        var combinable = await FeeRules.CombinableAsync(db, request, cancellationToken);
        var numbers = combinable.Count == 0
            ? []
            : (await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access).Where(r => combinable.Contains(r.Id))
                .OrderBy(r => r.Year).ThenBy(r => r.Number).Select(r => new { r.Id, r.Year, r.Number }).ToListAsync(cancellationToken))
                .Select(r => new ReleaseCombinableRequestDto(r.Id, ReleaseRequests.FormatNumber(r.Year, r.Number))).ToList();

        var reminders = new List<string>();
        if (rules is not null)
        {
            reminders.Add("Crash reports, body-worn camera recordings and other records whose fee another law sets are outside these rates: add them as a line \"Charge set by another law\" with its citation.");
            reminders.Add($"A requester who asks gets a signed statement of the labor time, free ({rules.LaborStatementCitation}).");
        }

        var rates = settings.FeeRates;
        return new ReleaseFeesDto(
            rates is not null,
            rates is null ? [] : ReleaseFees.Rated.Select(r => new ReleaseFeeRateDto(r.Code, r.Label, r.Unit, rates[r.Code])).ToList(),
            rules is not null, rules?.StatementOverCents, rules?.StatementCitation, rules?.PagesWithoutLabor, settings.LargeStaff,
            rules is not null && settings.LargeStaff is { } large ? rules.DepositOver(large) : null,
            limit?.MaxCents, limit?.Why,
            shown, payments.Select(p => new ReleasePaymentDto(
                p.Id, p.Sequence, p.Kind, p.StatementId, p.AmountCents, p.PaidOn, p.Method, ReleasePayments.MethodLabel(p.Method), p.ReceiptNumber,
                p.PayerName, p.Note, p.CreatedAtUtc, names.GetValueOrDefault(p.CreatedByUserId), p.IsReversed, p.ReversalReason)).ToList(),
            charged, received, receivedForEarlier, charged - received, standing is not null, notices, numbers, reminders);
    }
}

/// <summary>What the fee commands share: which statements and payments a caller reaches, the limit of a final charge, and who may be counted together.</summary>
internal static class FeeRules
{
    public const string NotFound = "Cost statement record not found.";
    public const string PaymentNotFound = "Payment record not found.";

    /// <summary>The caller's agency's cost statements, for users who can read the request log.</summary>
    public static IQueryable<ReleaseFeeStatement> Statements(IApplicationDbContext db)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        return access.CanReadRelease && agencyId != Guid.Empty
            ? db.ReleaseFeeStatements.Where(s => s.AgencyId == agencyId)
            : db.ReleaseFeeStatements.Where(_ => false);
    }

    public static IQueryable<ReleasePayment> Payments(IApplicationDbContext db)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        return access.CanReadRelease && agencyId != Guid.Empty
            ? db.ReleasePayments.Where(p => p.AgencyId == agencyId)
            : db.ReleasePayments.Where(_ => false);
    }

    /// <summary>Every statement of the request with its lines, tracked: one is changed and the others set its limits.</summary>
    public static Task<List<ReleaseFeeStatement>> OfRequestAsync(IApplicationDbContext db, Guid requestId, CancellationToken cancellationToken) =>
        Statements(db).Include(s => s.Lines).Where(s => s.RequestId == requestId).OrderBy(s => s.Sequence).ToListAsync(cancellationToken);

    /// <summary>A statement of the request among those read; one of another request is not found.</summary>
    public static ReleaseFeeStatement Find(IEnumerable<ReleaseFeeStatement> ofRequest, Guid id) =>
        ofRequest.FirstOrDefault(s => s.Id == id) ?? throw new InvalidOperationException(NotFound);

    /// <summary>Saves a statement just added: two started under one request at once take the same number (the unique request and sequence).</summary>
    public static async Task SaveStartedAsync(IApplicationDbContext db, ReleaseFeeStatement statement, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            var (requestId, sequence, id) = (statement.RequestId, statement.Sequence, statement.Id);
            if (await db.ReleaseFeeStatements.AsNoTracking().AnyAsync(s => s.RequestId == requestId && s.Sequence == sequence && s.Id != id, cancellationToken))
                throw new DbUpdateConcurrencyException("Another cost statement was started under this request at the same time. Try again.", ex);
            throw;
        }
    }

    /// <summary>The most a final charge may be after the statements sent, and which sets it; null where no law is on file.</summary>
    public static (long MaxCents, string Why)? Limit(IEnumerable<ReleaseFeeStatement> ofRequest, ReleaseFeeRules? rules)
    {
        var (first, updated) = ReleaseFeeStatement.LimitingStatements(ofRequest);
        return ReleaseFees.FinalChargeLimit(first, updated, rules);
    }

    /// <summary>
    /// The other requests that may be counted with this one: received the same day from a requester of the same name, in
    /// the same agency (Texas: Gov't Code 552.261(e); never those of separate people). The name is compared without case.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> CombinableAsync(IApplicationDbContext db, ReleaseRequest request, CancellationToken cancellationToken)
    {
        var name = request.RequesterName.Trim().ToLowerInvariant();
        var day = request.ReceivedOn;
        return await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(r => r.Id != request.Id && r.AgencyId == request.AgencyId && r.ReceivedOn == day && r.RequesterName.ToLower() == name)
            .Select(r => r.Id).ToListAsync(cancellationToken);
    }
}
