using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Fees;

/// <summary>One line of an estimate or a final charge as the clerk gives it.</summary>
/// <param name="Kind">One of <see cref="ReleaseFees.LineKinds"/>.</param>
/// <param name="Quantity">Pages or items; quarter hours of labor or programming; seconds of computer time. Not used at cost.</param>
/// <param name="CostCents">The amount of a line charged at cost or set by another law, in cents.</param>
/// <param name="Purpose">For labor, one of <see cref="ReleaseFees.LaborPurposes"/>.</param>
/// <param name="Note">The clerk's words: what the supplies are, the citation of the other law.</param>
public sealed record ReleaseFeeLineEntry(
    string Kind, long Quantity, long? CostCents = null, string? Purpose = null, [property: AuditRedact(AuditMask.Omit)] string? Note = null);

/// <summary>
/// Starts a draft estimate or final charge under an open request and works its lines out at the agency's confirmed rates
/// (roadmap 3.4, post-MVP 17 PR 2, <c>Documents/specs/3.4-letters-and-fees.md</c>, part "Fees"). An estimate started after
/// an itemized statement went out is an updated statement and names that one. Nobody is told anything yet.
/// </summary>
/// <param name="Kind"><see cref="ReleaseFeeStatements.Estimate"/> or <see cref="ReleaseFeeStatements.FinalCharge"/>.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record StartReleaseFeeStatementCommand(
    Guid RequestId,
    string Kind,
    IReadOnlyList<ReleaseFeeLineEntry> Lines,
    bool SeparateBuildingsOrRemoteStorage = false,
    [property: AuditRedact(AuditMask.Omit)] string? LessCostlyWay = null,
    IReadOnlyList<Guid>? CombinedRequestIds = null) : IRequest<ReleaseFeeStatementDto>, IRateLimitedCommand;

/// <summary>Saves a draft's lines again and works them out. Refused once the requester was told, or while a letter carries it.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record SaveReleaseFeeStatementCommand(
    Guid RequestId,
    Guid Id,
    Guid? ExpectedVersion,
    IReadOnlyList<ReleaseFeeLineEntry> Lines,
    bool SeparateBuildingsOrRemoteStorage = false,
    [property: AuditRedact(AuditMask.Omit)] string? LessCostlyWay = null,
    IReadOnlyList<Guid>? CombinedRequestIds = null) : IRequest<ReleaseFeeStatementDto>;

/// <summary>Throws away a draft nobody was told of. The row stays.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record DiscardReleaseFeeStatementCommand(Guid RequestId, Guid Id, Guid? ExpectedVersion) : IRequest;

/// <summary>
/// Records that the requester was told a charge that needs no letter: an estimate of the law's amount or less, or a final
/// charge. An estimate over that amount goes out only as its statement letter (<see cref="StartReleaseFeeLetterCommand"/>).
/// </summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record TellReleaseFeeCommand(Guid RequestId, Guid Id, Guid? ExpectedVersion, DateOnly SentOn, string Method) : IRequest<string>;

/// <summary>
/// Starts the letter that carries a draft estimate as the written itemized statement (Texas: Gov't Code 552.2615). The
/// estimate does not change while the letter is written; the letter is made final and marked sent as any other, and that
/// marks the estimate sent with its last day for the answer.
/// </summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record StartReleaseFeeLetterCommand(Guid RequestId, Guid Id, Guid? ExpectedVersion) : IRequest<Guid>, IRateLimitedCommand;

/// <summary>Records the requester's written answer to an itemized statement, and the day it arrived.</summary>
/// <param name="Answer">One of <see cref="ReleaseFeeStatements.Answers"/>.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record RecordReleaseFeeAnswerCommand(Guid RequestId, Guid Id, Guid? ExpectedVersion, string Answer, DateOnly AnsweredOn) : IRequest<string>;

/// <summary>Asks for a deposit on an estimate whose statement letter was sent, where the state's law allows one for the agency's size.</summary>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record AskReleaseDepositCommand(Guid RequestId, Guid Id, Guid? ExpectedVersion, long AmountCents, DateOnly AskedOn) : IRequest<string>;

/// <summary>
/// Asks for a deposit for amounts the requester left unpaid on earlier requests (Texas: Gov't Code 552.263(c)), with the
/// clerk's confirmation that the statements for them were sent and accepted.
/// </summary>
/// <param name="ExpectedVersion">The request's version as read: the same step sent twice is refused, not written down twice.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record AskReleaseEarlierUnpaidDepositCommand(
    Guid RequestId, long AmountCents, [property: AuditRedact(AuditMask.Omit)] string Reason, bool StatementsAccepted, DateOnly AskedOn,
    Guid? ExpectedVersion)
    : IRequest<Guid>, IRateLimitedCommand;

/// <summary>
/// Writes down money on a request: a payment, a refund, or the arrival of a deposit that was asked for (which restarts the
/// request's clock as the state's law says). The system takes no money, and a text that looks like a card or account
/// number is refused. The payer's name is a person's, so the audit trail omits it.
/// </summary>
/// <param name="Kind">One of <see cref="ReleasePayments.Kinds"/>.</param>
/// <param name="StatementId">For a deposit: the statement it was asked on.</param>
/// <param name="ExpectedVersion">The request's version as read: the same payment sent twice is refused, not written down twice.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record RecordReleasePaymentCommand(
    Guid RequestId,
    string Kind,
    Guid? StatementId,
    long AmountCents,
    DateOnly PaidOn,
    string Method,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] string? ReceiptNumber = null,
    [property: AuditRedact(AuditMask.Omit)] string? PayerName = null,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest<Guid>, IRateLimitedCommand;

/// <summary>Reverses a payment entry made by mistake, with the reason. A deposit's arrival taken back moves the request's clock back.</summary>
[RequiresPermission(Permissions.ReleaseIssue)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record ReverseReleasePaymentCommand(Guid RequestId, Guid Id, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest;

/// <summary>Waives a final charge or reduces it, on one of the grounds the state's law gives (Texas: Gov't Code 552.267).</summary>
/// <param name="ToCents">What is still owed: 0 waives the charge.</param>
[RequiresPermission(Permissions.ReleaseIssue)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record WaiveReleaseFeeCommand(
    Guid RequestId, Guid Id, Guid? ExpectedVersion, string Ground, long ToCents, [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest<string>;

/// <summary>
/// The requester changed the request in answer to a deposit request: the change is a separate request, received the day the
/// written change arrived (Texas: Gov't Code 552.263(e-1)). Logs it with the same requester and the incidents the first one
/// names, and notes each on the other. The first request stays open: the clerk closes it as withdrawn.
/// </summary>
/// <param name="Id">The estimate the deposit was asked on.</param>
/// <param name="ReceivedAtUtc">When the written change arrived; now when left out.</param>
/// <param name="ExpectedVersion">The request's version as read.</param>
[RequiresPermission(Permissions.ReleaseWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ReleaseRequest, SubjectKey = nameof(RequestId))]
public sealed record LogChangedReleaseRequestCommand(
    Guid RequestId, Guid Id, [property: AuditRedact(AuditMask.Omit)] string Description, string ReceivedVia, Guid? ExpectedVersion, DateTime? ReceivedAtUtc = null)
    : IRequest<LoggedReleaseRequest>, IRateLimitedCommand;

internal static class FeeValidation
{
    public static void Lines<T>(AbstractValidator<T> v, System.Linq.Expressions.Expression<Func<T, IEnumerable<ReleaseFeeLineEntry>>> lines)
    {
        v.RuleFor(lines).NotNull().Must(l => l is null || l.Count() is > 0 and <= ReleaseFees.MaxLines)
            .WithMessage($"Add at least one line, and at most {ReleaseFees.MaxLines}.");
        v.RuleForEach(lines).NotNull().ChildRules(line =>
        {
            line.RuleFor(l => l.Kind).Must(k => ReleaseFees.LineKinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", ReleaseFees.LineKinds)}.");
            line.RuleFor(l => l.Quantity).InclusiveBetween(0, ReleaseFees.MaxQuantity);
            line.RuleFor(l => l.CostCents).InclusiveBetween(1, ReleaseFees.MaxCostCents).When(l => l.CostCents is not null);
            line.RuleFor(l => l.Purpose).Must(p => p is null || ReleaseFees.LaborPurposes.Contains(p))
                .WithMessage($"Use one of: {string.Join(", ", ReleaseFees.LaborPurposes)}.");
            line.RuleFor(l => l.Note).MaximumLength(ReleaseFees.NoteMaxLength);
        });
    }

    public static ReleaseFeeEdit Edit(IReadOnlyList<ReleaseFeeLineEntry> lines, bool separate, string? cheaper, IReadOnlyList<Guid>? combined) => new(
        lines.Select(l => new ReleaseFeeLineInput(l.Kind, l.Quantity, l.CostCents, l.Purpose, l.Note)).ToList(), separate, cheaper, combined ?? []);
}

public sealed class StartReleaseFeeStatementValidator : AbstractValidator<StartReleaseFeeStatementCommand>
{
    public StartReleaseFeeStatementValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Kind).Must(k => k is ReleaseFeeStatements.Estimate or ReleaseFeeStatements.FinalCharge)
            .WithMessage($"Use {ReleaseFeeStatements.Estimate} or {ReleaseFeeStatements.FinalCharge}.");
        FeeValidation.Lines(this, x => x.Lines);
        RuleFor(x => x.LessCostlyWay).MaximumLength(ReleaseFeeStatements.TextMaxLength);
    }
}

public sealed class SaveReleaseFeeStatementValidator : AbstractValidator<SaveReleaseFeeStatementCommand>
{
    public SaveReleaseFeeStatementValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
        FeeValidation.Lines(this, x => x.Lines);
        RuleFor(x => x.LessCostlyWay).MaximumLength(ReleaseFeeStatements.TextMaxLength);
    }
}

public sealed class TellReleaseFeeValidator : AbstractValidator<TellReleaseFeeCommand>
{
    public TellReleaseFeeValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
        RuleFor(x => x.Method).Must(m => ReleaseFeeStatements.ToldMethods.Contains(m))
            .WithMessage($"Say how the requester was told: {string.Join(", ", ReleaseFeeStatements.ToldMethods)}.");
    }
}

public sealed class DiscardReleaseFeeStatementValidator : AbstractValidator<DiscardReleaseFeeStatementCommand>
{
    public DiscardReleaseFeeStatementValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
    }
}

public sealed class StartReleaseFeeLetterValidator : AbstractValidator<StartReleaseFeeLetterCommand>
{
    public StartReleaseFeeLetterValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
    }
}

public sealed class RecordReleaseFeeAnswerValidator : AbstractValidator<RecordReleaseFeeAnswerCommand>
{
    public RecordReleaseFeeAnswerValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
        RuleFor(x => x.Answer).Must(a => ReleaseFeeStatements.Answers.Contains(a))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseFeeStatements.Answers)}.");
    }
}

public sealed class AskReleaseDepositValidator : AbstractValidator<AskReleaseDepositCommand>
{
    public AskReleaseDepositValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
        RuleFor(x => x.AmountCents).InclusiveBetween(1, ReleaseFees.MaxCostCents);
    }
}

public sealed class AskReleaseEarlierUnpaidDepositValidator : AbstractValidator<AskReleaseEarlierUnpaidDepositCommand>
{
    public AskReleaseEarlierUnpaidDepositValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the request's version as you read it.");
        RuleFor(x => x.AmountCents).InclusiveBetween(1, ReleaseFees.MaxCostCents);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReleaseFeeStatements.TextMaxLength);
    }
}

public sealed class RecordReleasePaymentValidator : AbstractValidator<RecordReleasePaymentCommand>
{
    public RecordReleasePaymentValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the request's version as you read it.");
        RuleFor(x => x.Kind).Must(k => ReleasePayments.Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", ReleasePayments.Kinds)}.");
        RuleFor(x => x.Method).Must(m => ReleasePayments.Methods.Contains(m)).WithMessage($"Use one of: {string.Join(", ", ReleasePayments.Methods)}.");
        RuleFor(x => x.AmountCents).InclusiveBetween(1, ReleaseFees.MaxCostCents);
        RuleFor(x => x.StatementId).NotEmpty().When(x => x.Kind == ReleasePayments.Deposit).WithMessage("Name the statement the deposit was asked on.");
        RuleFor(x => x.ReceiptNumber).MaximumLength(ReleasePayments.ReceiptMaxLength);
        RuleFor(x => x.PayerName).MaximumLength(ReleasePayments.PayerMaxLength);
        RuleFor(x => x.Note).MaximumLength(ReleaseFeeStatements.TextMaxLength);
    }
}

public sealed class ReverseReleasePaymentValidator : AbstractValidator<ReverseReleasePaymentCommand>
{
    public ReverseReleasePaymentValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReleaseFeeStatements.TextMaxLength);
    }
}

public sealed class WaiveReleaseFeeValidator : AbstractValidator<WaiveReleaseFeeCommand>
{
    public WaiveReleaseFeeValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the statement's version as you read it.");
        RuleFor(x => x.Ground).Must(g => ReleaseFeeStatements.WaiverGrounds.Contains(g))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseFeeStatements.WaiverGrounds)}.");
        RuleFor(x => x.ToCents).InclusiveBetween(0, ReleaseFees.MaxCostCents);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(ReleaseFeeStatements.TextMaxLength);
    }
}

public sealed class LogChangedReleaseRequestValidator : AbstractValidator<LogChangedReleaseRequestCommand>
{
    public LogChangedReleaseRequestValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the request's version as you read it.");
        RuleFor(x => x.Description).NotEmpty().MaximumLength(ReleaseRequests.DescriptionMaxLength);
        RuleFor(x => x.ReceivedVia).Must(v => ReleaseRequests.ReceivedVia.Contains(v))
            .WithMessage($"Use one of: {string.Join(", ", ReleaseRequests.ReceivedVia)}.");
    }
}

/// <summary>What every fee command reads first: the request, the agency's settings, the request's statements, and now.</summary>
internal sealed record FeeContext(
    Guid AgencyId, ReleaseRequest Request, ReleaseSettings Settings, List<ReleaseFeeStatement> Statements, DateTime NowUtc, DateOnly Today, Guid UserId)
{
    public StateProfile State => Settings.State;
    public ReleaseFeeRules? Rules => Settings.State.ReleaseFeeRules;
    public (long MaxCents, string Why)? Limit => FeeRules.Limit(Statements, Rules);

    public static async Task<FeeContext> ReadAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, Guid requestId, CancellationToken cancellationToken)
    {
        var agencyId = RequestRules.RequireAgency(tenant);
        var found = await RequestRules.FindAsync(db, requestId, cancellationToken);
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, cancellationToken);
        var statements = await FeeRules.OfRequestAsync(db, found.Id, cancellationToken);
        var now = DateTime.UtcNow;
        return new FeeContext(agencyId, found, settings, statements, now, RequestRules.Today(zones, agencyId, now), tenant.GetUserId());
    }

    /// <summary>The agency's rates; no estimate is made until an administrator confirmed them.</summary>
    public ReleaseFeeRates ConfirmedRates() => Settings.FeeRates
        ?? throw new DomainException("release.fees.rates-unconfirmed",
            "The agency has not confirmed its rates for copies yet. An administrator confirms them in the records release settings.");

    public ReleaseFeeStatementDto Dto(ReleaseFeeStatement statement) =>
        ReleaseFeeLists.Statement(statement, Request, Statements, Settings, Today, new Dictionary<Guid, string>());
}

public sealed class StartReleaseFeeStatementHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<StartReleaseFeeStatementCommand, ReleaseFeeStatementDto>
{
    public async Task<ReleaseFeeStatementDto> Handle(StartReleaseFeeStatementCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var rates = c.ConfirmedRates();
        var sequence = (c.Statements.Count == 0 ? 0 : c.Statements.Max(s => s.Sequence)) + 1;
        // An estimate made after an itemized statement went out updates it, and its letter names that one.
        var replaces = request.Kind == ReleaseFeeStatements.Estimate
            ? c.Statements.Where(s => s.IsItemizedStatement).OrderBy(s => s.SentOn).ThenBy(s => s.Sequence).LastOrDefault()?.Id
            : null;
        var statement = ReleaseFeeStatement.Start(c.Request, sequence, request.Kind, replaces, c.UserId, c.NowUtc);
        statement.SetLines(c.Request,
            FeeValidation.Edit(request.Lines, request.SeparateBuildingsOrRemoteStorage, request.LessCostlyWay, request.CombinedRequestIds),
            rates, c.State, c.Limit, await FeeRules.CombinableAsync(db, c.Request, cancellationToken), c.NowUtc);
        db.ReleaseFeeStatements.Add(statement);
        c.Statements.Add(statement);
        await FeeRules.SaveStartedAsync(db, statement, cancellationToken);
        return c.Dto(statement);
    }
}

public sealed class SaveReleaseFeeStatementHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<SaveReleaseFeeStatementCommand, ReleaseFeeStatementDto>
{
    public async Task<ReleaseFeeStatementDto> Handle(SaveReleaseFeeStatementCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);
        statement.SetLines(c.Request,
            FeeValidation.Edit(request.Lines, request.SeparateBuildingsOrRemoteStorage, request.LessCostlyWay, request.CombinedRequestIds),
            c.ConfirmedRates(), c.State, c.Limit, await FeeRules.CombinableAsync(db, c.Request, cancellationToken), c.NowUtc);
        await db.SaveChangesAsync(cancellationToken);
        return c.Dto(statement);
    }
}

public sealed class DiscardReleaseFeeStatementHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<DiscardReleaseFeeStatementCommand>
{
    public async Task Handle(DiscardReleaseFeeStatementCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);
        statement.Discard(c.Request, c.UserId, c.NowUtc);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class TellReleaseFeeHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<TellReleaseFeeCommand, string>
{
    public async Task<string> Handle(TellReleaseFeeCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);
        statement.MarkSent(c.Request, c.Settings.Policy, request.SentOn, request.Method, null, c.Limit, c.Today, c.UserId, c.NowUtc,
            statement.Kind == ReleaseFeeStatements.FinalCharge ? ReleaseFeeStatement.StandingCharge(c.Statements) : null);
        await db.SaveChangesAsync(cancellationToken);
        return statement.ContentVersion.ToString();
    }
}

public sealed class StartReleaseFeeLetterHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserDirectory users)
    : IRequestHandler<StartReleaseFeeLetterCommand, Guid>
{
    public async Task<Guid> Handle(StartReleaseFeeLetterCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);

        var sequence = (await db.ReleaseLetters.Where(l => l.RequestId == c.Request.Id).MaxAsync(l => (int?)l.Sequence, cancellationToken) ?? 0) + 1;
        if (sequence > ReleaseLetters.MaxPerRequest)
            throw new DomainException("release.letter.limit", $"A request holds at most {ReleaseLetters.MaxPerRequest} letters, thrown away ones included.");
        var signs = (await users.GetAgencyUsersAsync(c.AgencyId, cancellationToken)).Any(u => u.UserId == c.UserId && u.IsActive && u.HasName);
        var letter = ReleaseLetter.StartCostStatement(c.Request, sequence, statement, c.State, c.UserId, c.NowUtc, signs);
        db.ReleaseLetters.Add(letter);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Two letters started under one request at once took the same number, or the same estimate (each unique).
            if (await db.ReleaseLetters.AsNoTracking().AnyAsync(l => l.RequestId == c.Request.Id && l.Id != letter.Id
                    && (l.Sequence == sequence || l.FeeStatementId == statement.Id), cancellationToken))
                throw new DbUpdateConcurrencyException("Another letter was started under this request at the same time. Try again.", ex);
            throw;
        }
        return letter.Id;
    }
}

public sealed class RecordReleaseFeeAnswerHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<RecordReleaseFeeAnswerCommand, string>
{
    public async Task<string> Handle(RecordReleaseFeeAnswerCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);
        statement.RecordAnswer(c.Request, request.Answer, request.AnsweredOn, c.Settings.Policy, c.Today, c.UserId, c.NowUtc);
        await db.SaveChangesAsync(cancellationToken);
        return statement.ContentVersion.ToString();
    }
}

public sealed class AskReleaseDepositHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<AskReleaseDepositCommand, string>
{
    public async Task<string> Handle(AskReleaseDepositCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);
        // The amount over which a deposit may be asked for depends on the agency's size, which nobody guesses.
        if (c.Rules is { } rules && c.Settings.LargeStaff is null)
            throw new DomainException("release.deposit.staff",
                $"Say first, in the records release settings, whether the agency has more than 15 full-time employees: the amount over which a deposit may be asked for depends on it ({rules.DepositCitation}).");
        statement.AskForDeposit(c.Request, request.AmountCents, request.AskedOn, c.Settings.LargeStaff ?? false, c.Settings.Policy, c.Statements,
            c.Today, c.UserId, c.NowUtc);
        await db.SaveChangesAsync(cancellationToken);
        return statement.ContentVersion.ToString();
    }
}

public sealed class AskReleaseEarlierUnpaidDepositHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<AskReleaseEarlierUnpaidDepositCommand, Guid>
{
    public async Task<Guid> Handle(AskReleaseEarlierUnpaidDepositCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        c.Request.EnsureVersion(request.ExpectedVersion);
        var sequence = (c.Statements.Count == 0 ? 0 : c.Statements.Max(s => s.Sequence)) + 1;
        var statement = ReleaseFeeStatement.AskForEarlierUnpaid(
            c.Request, sequence, request.AmountCents, request.Reason, request.StatementsAccepted, c.State, request.AskedOn, c.Today, c.UserId, c.NowUtc);
        db.ReleaseFeeStatements.Add(statement);
        await FeeRules.SaveStartedAsync(db, statement, cancellationToken);
        return statement.Id;
    }
}

public sealed class RecordReleasePaymentHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<RecordReleasePaymentCommand, Guid>
{
    public async Task<Guid> Handle(RecordReleasePaymentCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        c.Request.EnsureVersion(request.ExpectedVersion);
        var payments = await FeeRules.Payments(db).Where(p => p.RequestId == c.Request.Id).ToListAsync(cancellationToken);
        var sequence = (payments.Count == 0 ? 0 : payments.Max(p => p.Sequence)) + 1;

        ReleaseFeeStatement? askedOn = null;
        if (request.Kind == ReleasePayments.Deposit)
        {
            askedOn = FeeRules.Find(c.Statements, request.StatementId ?? Guid.Empty);
        }
        else if (request.Kind == ReleasePayments.Refund && request.AmountCents > ReleaseFeeLists.Received(c.Statements, payments).Own)
        {
            throw new DomainException("release.payment.refund", "A refund cannot be more than what was received on this request.");
        }

        var payment = ReleasePayment.Record(
            c.Request, sequence, request.Kind, request.Kind == ReleasePayments.Deposit ? askedOn!.Id : null, request.AmountCents, request.PaidOn,
            request.Method, request.ReceiptNumber, request.PayerName, request.Note, c.Today, c.UserId, c.NowUtc);
        // The deposit's arrival restarts the request's clock where the state's law says so, and writes the request's entry.
        askedOn?.RecordDepositReceived(c.Request, request.AmountCents, request.PaidOn, c.Settings.Policy, c.Today, c.UserId, c.NowUtc);
        db.ReleasePayments.Add(payment);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            if (await db.ReleasePayments.AsNoTracking().AnyAsync(p => p.RequestId == c.Request.Id && p.Sequence == sequence && p.Id != payment.Id, cancellationToken))
                throw new DbUpdateConcurrencyException("Another payment was written down on this request at the same time. Try again.", ex);
            throw;
        }
        return payment.Id;
    }
}

public sealed class ReverseReleasePaymentHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<ReverseReleasePaymentCommand>
{
    public async Task Handle(ReverseReleasePaymentCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var payments = await FeeRules.Payments(db).Where(p => p.RequestId == c.Request.Id).ToListAsync(cancellationToken);
        var payment = payments.FirstOrDefault(p => p.Id == request.Id) ?? throw new InvalidOperationException(FeeRules.PaymentNotFound);
        payment.Reverse(c.Request, request.Reason, c.Today, c.UserId, c.NowUtc);
        if (ReleaseFeeLists.Received(c.Statements, payments).Own < 0)
            throw new DomainException("release.payment.refunded", "Money was given back against this entry. Reverse the refund first.");
        if (payment.Kind == ReleasePayments.Deposit && c.Statements.FirstOrDefault(s => s.Id == payment.StatementId) is { DepositReceivedOn: not null } statement)
            statement.ReverseDepositReceived(c.Request, payment.AmountCents, request.Reason, c.Settings.Policy, c.Statements, c.UserId, c.NowUtc);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class WaiveReleaseFeeHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<WaiveReleaseFeeCommand, string>
{
    public async Task<string> Handle(WaiveReleaseFeeCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        statement.EnsureVersion(request.ExpectedVersion);
        statement.Waive(c.Request, request.Ground, request.ToCents, request.Reason, c.Statements, c.Today, c.UserId, c.NowUtc);
        await db.SaveChangesAsync(cancellationToken);
        return statement.ContentVersion.ToString();
    }
}

public sealed class LogChangedReleaseRequestHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones)
    : IRequestHandler<LogChangedReleaseRequestCommand, LoggedReleaseRequest>
{
    public async Task<LoggedReleaseRequest> Handle(LogChangedReleaseRequestCommand request, CancellationToken cancellationToken)
    {
        var c = await FeeContext.ReadAsync(db, tenant, zones, request.RequestId, cancellationToken);
        var statement = FeeRules.Find(c.Statements, request.Id);
        if (c.Rules is not { } rules || statement.Kind != ReleaseFeeStatements.Estimate || statement.DepositAskedOn is not { } asked
            || statement.DepositReceivedOn is not null)
            throw new DomainException("release.fees.changed-request",
                "Only a change the requester makes in answer to a deposit request that is still unpaid is logged as a new request. A change in answer to the statement stays this request: write an updated estimate.");
        c.Request.EnsureVersion(request.ExpectedVersion);
        if (c.Request.IsClosed)
            throw new DomainException("release.closed", "The request is closed. Reopen it first.");
        if (c.Request.WasChangedIntoNewRequest)
            throw new DomainException("release.fees.changed-request", "The change was already logged as a new request: this one's steps name it.");

        var receivedAt = request.ReceivedAtUtc is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : c.NowUtc;
        var receivedOn = RequestRules.LocalDate(zones, c.AgencyId, receivedAt);
        if (receivedOn < asked)
            throw new DomainException("release.fees.changed-request", "The change cannot arrive before the deposit was asked for.");

        // The incidents the first request names, of those the clerk can read: a write that links a record needs its read.
        var linked = c.Request.RecordLinks.Where(l => l.RecordType == ReleaseCopies.IncidentRecord).Select(l => l.RecordId).ToList();
        var readable = linked.Count == 0 || !db.Access.CanReadIncidents
            ? []
            : await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).Where(i => linked.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken);
        var links = await RequestRules.IncidentLinksAsync(db, readable, cancellationToken);

        // Numbered like outputs (1.7): reserved in its own save. Nothing tracked has changed yet.
        var (year, number) = await AgencyNumbers.ReserveAsync(db, tenant, zones, ReleaseRequests.SequenceKey, c.NowUtc, cancellationToken);
        var first = c.Request;
        var logged = ReleaseRequest.Log(
            tenant.GetJurisdictionId(), c.AgencyId, year, number,
            RequestRules.Requester(first.RequesterName, first.RequesterOrganization, first.RequesterContact, first.RequesterKind),
            new ReleaseReceipt(receivedAt, receivedOn, request.ReceivedVia, null),
            request.Description, links, null, c.Settings.Policy, c.Today, c.UserId, c.NowUtc);
        logged.RecordStep(ReleaseRequests.Note, null,
            $"The requester changed request {first.DisplayNumber} in answer to a deposit request; the change is a separate request, received on the day it arrived ({rules.ChangedAfterDepositCitation}).",
            c.Today, c.UserId, c.NowUtc);
        first.RecordFeeStep(ReleaseRequests.ChangedIntoNewRequest, receivedOn,
            $"Logged as {logged.DisplayNumber} ({rules.ChangedAfterDepositCitation}). Close this request as withdrawn, with that number in the summary.",
            logged.DisplayNumber, c.Today, c.UserId, c.NowUtc);
        db.ReleaseRequests.Add(logged);
        await db.SaveChangesAsync(cancellationToken);
        return new LoggedReleaseRequest(logged.Id, logged.DisplayNumber, logged.DueOn);
    }
}
