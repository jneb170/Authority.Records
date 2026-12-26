using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;

/// <summary>
/// Acknowledges an open alert on the agency's own access log with a reason (roadmap 1.4 PR 5e; spec, "Acknowledgement"; D20;
/// CJIS AU-5 and AU-9(4)). An alert on a break records the break as a known exception: the verifier keeps checking every
/// entry before and after it and reports it as acknowledged, and retention may remove the entries after it once they are
/// past the cutoff; the break's record and its <c>BreakDetected</c> row stay (the owner's ruling of 8 December 2026). Needs
/// <see cref="Permissions.AuditManage"/>, which Command does not hold, so someone whose use of the system is looked into
/// cannot silence the alert. Alerts on the logs the agency shares are Super's (<see cref="AcknowledgeSuperAuditAlertCommand"/>).
/// </summary>
/// <remarks>
/// The acknowledgement is recorded first, as an <c>AlertAcknowledged</c> row in the never-purged change log with its reason,
/// so nothing is acknowledged unrecorded (AU-2 c (5)). The reason is typed text: an identifier typed into it is kept only as
/// its token, as in a search's criteria.
/// </remarks>
[RequiresPermission(Permissions.AuditManage)]
[PrivilegedFunction]
[Audited(AuditKind.AuditRead)]
public sealed record AcknowledgeAuditAlertCommand(
    Guid AlertId,
    [property: AuditRedact(AuditMask.FreeText)] string Reason) : IRequest<AuditAlertAcknowledged>;

/// <summary>Acknowledges an open alert on a shared log (a jurisdiction's change log, the system's logs, the audit trail as a whole), for Super (D20).</summary>
[RequiresPermission(Permissions.SuperAuditManage)]
[PrivilegedFunction]
[Audited(AuditKind.AuditRead)]
public sealed record AcknowledgeSuperAuditAlertCommand(
    Guid AlertId,
    [property: AuditRedact(AuditMask.FreeText)] string Reason) : IRequest<AuditAlertAcknowledged>;

public sealed record AuditAlertAcknowledged(Guid AlertId, string Kind, Guid? BreakId, DateTime AcknowledgedUtc);

/// <summary>The reason's bounds (spec, "Acknowledgement").</summary>
public static class AuditAcknowledgementRules
{
    public const int MinimumReason = 10;
    public const int MaximumReason = 500;

    internal static void Apply<T>(AbstractValidator<T> validator, Func<T, Guid> alertId, Func<T, string> reason)
    {
        validator.RuleFor(x => alertId(x)).NotEmpty().OverridePropertyName("AlertId").WithMessage("Choose the alert to acknowledge.");
        validator.RuleFor(x => (reason(x) ?? string.Empty).Trim())
            .Length(MinimumReason, MaximumReason)
            .OverridePropertyName("Reason")
            .WithMessage($"Give the reason for acknowledging it, in {MinimumReason} to {MaximumReason} characters.");
    }

    /// <summary>
    /// Acknowledges through the host, as <paramref name="scope"/> may, with the reason trimmed and any identifier typed into it
    /// kept only as its token; throws as the pipeline classifies a refusal: not found, or rejected.
    /// </summary>
    internal static async Task<AuditAlertAcknowledged> AcknowledgeAsync(
        IAuditIntegrity integrity, IAuditIdentifierTokenizer tokenizer, AuditIntegrityScope scope, Guid alertId, string reason,
        Guid? userId, CancellationToken cancellationToken)
    {
        var kept = AuditCriteria.ScrubFreeText(reason.Trim(), tokenizer);
        if (kept.Length > MaximumReason)
            kept = kept[..MaximumReason];
        var result = await integrity.AcknowledgeAsync(scope, alertId, kept, userId, cancellationToken);
        return result.Outcome switch
        {
            AuditAcknowledgementOutcome.Acknowledged when result.Alert is { AcknowledgedUtc: { } at } alert =>
                new AuditAlertAcknowledged(alert.Id, alert.Kind, alert.BreakId, at),
            AuditAcknowledgementOutcome.AlreadyAcknowledged => throw Rejected("AlreadyAcknowledged", "This audit alert is already acknowledged."),
            AuditAcknowledgementOutcome.BreakRecordAltered => throw Rejected("BreakRecordAltered",
                "The record of this break in the accounts database does not match its MAC, so it cannot be acknowledged. The next verification records the break again."),
            _ => throw new InvalidOperationException("Alert not found."),
        };
    }

    private static ValidationException Rejected(string code, string message) =>
        new([new ValidationFailure("AlertId", message) { ErrorCode = code }]);

    internal static Guid? UserOf(ITenantProvider tenant)
    {
        try
        {
            var id = tenant.GetUserId();
            return id == Guid.Empty ? null : id;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public sealed class AcknowledgeAuditAlertCommandValidator : AbstractValidator<AcknowledgeAuditAlertCommand>
{
    public AcknowledgeAuditAlertCommandValidator() => AuditAcknowledgementRules.Apply(this, x => x.AlertId, x => x.Reason);
}

public sealed class AcknowledgeSuperAuditAlertCommandValidator : AbstractValidator<AcknowledgeSuperAuditAlertCommand>
{
    public AcknowledgeSuperAuditAlertCommandValidator() => AuditAcknowledgementRules.Apply(this, x => x.AlertId, x => x.Reason);
}

public sealed class AcknowledgeAuditAlertHandler(IAuditIntegrity integrity, IAuditIdentifierTokenizer tokenizer, ITenantProvider tenant)
    : IRequestHandler<AcknowledgeAuditAlertCommand, AuditAlertAcknowledged>
{
    public Task<AuditAlertAcknowledged> Handle(AcknowledgeAuditAlertCommand request, CancellationToken cancellationToken) =>
        AuditAcknowledgementRules.AcknowledgeAsync(
            integrity, tokenizer, AuditIntegrityScope.Agency(tenant.GetJurisdictionId(), tenant.GetAgencyId()), request.AlertId,
            request.Reason, AuditAcknowledgementRules.UserOf(tenant), cancellationToken);
}

public sealed class AcknowledgeSuperAuditAlertHandler(IAuditIntegrity integrity, IAuditIdentifierTokenizer tokenizer, ITenantProvider tenant)
    : IRequestHandler<AcknowledgeSuperAuditAlertCommand, AuditAlertAcknowledged>
{
    public Task<AuditAlertAcknowledged> Handle(AcknowledgeSuperAuditAlertCommand request, CancellationToken cancellationToken) =>
        AuditAcknowledgementRules.AcknowledgeAsync(
            integrity, tokenizer, AuditIntegrityScope.Everything, request.AlertId, request.Reason,
            AuditAcknowledgementRules.UserOf(tenant), cancellationToken);
}
