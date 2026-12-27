using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// The first administrator an agency is set up with (roadmap 1.5 PR 9): their name, their e-mail address, which they sign in
/// with, and the roles they are given besides <see cref="RoleNames.Admin"/>, which they always are.
/// </summary>
/// <param name="Roles">Default agency roles; none given is Admin alone, and Admin is among those given.</param>
public sealed record FirstAdministrator(
    [property: AuditRedact(AuditMask.Omit)] string FirstName,
    [property: AuditRedact(AuditMask.Omit)] string LastName,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Email)] string Email,
    [property: AuditKeep] IReadOnlyList<string>? Roles = null);

public sealed class FirstAdministratorValidator : AbstractValidator<FirstAdministrator>
{
    public const string NeedsAdmin =
        "The first administrator needs the Admin role. Without it nobody could add the agency's other users.";

    public FirstAdministratorValidator()
    {
        this.AddPersonRules(x => x.FirstName, x => x.LastName, x => x.Email);
        RuleFor(x => x.Roles)
            .Must(roles => FirstAdministratorAccount.RolesOf(roles).Contains(RoleNames.Admin, StringComparer.Ordinal)).WithMessage(NeedsAdmin);
    }
}

/// <summary>
/// Opens the account of an agency's first administrator while the agency is set up (roadmap 1.5 PR 9), as the Users page opens
/// one (<see cref="UserAccountOpening"/>): a generated temporary password shown once (D14), no role whose permissions the
/// caller does not hold in the agency (D37), the agency's separation rules, and the account's own audit rows.
/// </summary>
/// <remarks>
/// What can be refused is refused by <see cref="CheckAsync"/>, before anything of the agency is written. The account itself can
/// only be made once the agency exists (its creator reaches it as a member), so a failure there leaves an agency that works and
/// has no administrator yet: <see cref="OpenAsync"/> says so instead of failing the setup, and the Users page adds one.
/// </remarks>
public sealed class FirstAdministratorAccount(
    IUserAccountAdministration users,
    UserAccountOpening accounts,
    UserRoleAssignment assignment,
    LastAdministratorRule administrators,
    ITenantProvider tenantProvider,
    IAuditWriter auditWriter,
    IAuditIdentifierTokenizer tokenizer,
    ILogger<FirstAdministratorAccount> logger)
{
    /// <summary>The audit row of a first administrator who could not be made: the account action it attempted, with how it ended.</summary>
    public const string AuditAction = "AccountCreated";

    public const string AuditEvent = "FirstAdministratorNotCreated";

    /// <summary>The result's text when the agency was set up and the account could not be made.</summary>
    public const string NotCreated =
        "The agency is set up, but the account of its first administrator could not be made. Add them on the Users page.";

    /// <summary>The same when an account was made that has no role and could not be removed again.</summary>
    public const string LeftWithoutRoles =
        "The agency is set up, but the account of its first administrator was left with no role. On the Users page, give it the "
        + "Admin role and reset its password, or delete it and add them again.";

    /// <summary>The roles to give for those the request names: Admin when it names none.</summary>
    internal static IReadOnlyList<string> RolesOf(IReadOnlyList<string>? roles) =>
        UserAccountInputRules.Roles(roles) is { Count: > 0 } given ? given : [RoleNames.Admin];

    /// <summary>
    /// The turn to change who holds what in the agency (<see cref="LastAdministratorRule.EnterAsync(Guid, CancellationToken)"/>), taken
    /// before anything is written, so that not getting it refuses the setup with nothing done.
    /// </summary>
    public Task<IAsyncDisposable> EnterAsync(Guid agencyId, CancellationToken cancellationToken) =>
        administrators.EnterAsync(agencyId, cancellationToken);

    /// <summary>
    /// What <paramref name="administrator"/> cannot be made for, on the request's fields: an e-mail address taken or no user name, a
    /// role that is not one of an agency's. Throws the refusal of a role the caller may not give (403). Writes nothing.
    /// </summary>
    /// <param name="agencyId">The id of the agency being set up, which none has yet.</param>
    public async Task<IReadOnlyList<ValidationFailure>> CheckAsync(
        Guid agencyId, FirstAdministrator administrator, CancellationToken cancellationToken)
    {
        try
        {
            await assignment.CheckForNewAgencyAsync(agencyId, RolesOf(administrator.Roles), cancellationToken);
            UserAccountRefusals.ThrowIfAny(
                await users.GetNewAccountRefusalsAsync(
                    administrator.FirstName.Trim(), administrator.LastName.Trim(), administrator.Email.Trim()),
                UserAccountRefusals.OutsideAgency.IsTheBodys);
            return [];
        }
        catch (ValidationException invalid)
        {
            // On this request's fields, which hold the administrator's one level down.
            return invalid.Errors
                .Select(e => new ValidationFailure($"{nameof(SetUpAgencyCommand.Administrator)}.{e.PropertyName}", e.ErrorMessage) { ErrorCode = e.ErrorCode })
                .ToList();
        }
    }

    /// <summary>
    /// Makes the account in the agency just set up, whose turn the caller holds (<see cref="EnterAsync"/>). The account and its temporary
    /// password, or why there is none: the agency is there either way, so this does not throw.
    /// </summary>
    public async Task<(CreatedUserAccount? Account, string? NotCreated)> OpenAsync(Guid agencyId, FirstAdministrator administrator)
    {
        try
        {
            // Not the request's token: the agency exists, and somebody who leaves now must not leave it half done.
            return (await accounts.OpenAsync(
                new NewUserAccount(
                    administrator.FirstName.Trim(),
                    administrator.LastName.Trim(),
                    administrator.Email.Trim(),
                    tenantProvider.GetJurisdictionId(),
                    agencyId,
                    []),
                RolesOf(administrator.Roles), CancellationToken.None), null);
        }
        catch (Exception failure)
        {
            // An account is there, with no role and a password nobody has: that is a failure, whatever refused its roles.
            var left = failure as AccountLeftWithoutRolesException;
            var outcome = left is not null ? AuditOutcomes.Failed : RequestExceptionClassifier.Classify(failure);
            // A refusal's own text may quote the e-mail address, so only a failure is logged whole.
            logger.LogError(outcome == AuditOutcomes.Failed ? failure : null,
                "Agency {AgencyId} was set up without its first administrator ({Outcome}, {Failure}; an account with no role was left: {Left}).",
                agencyId, outcome, failure.GetType().Name, left is not null);
            await RecordAsync(agencyId, administrator, failure, outcome, left);
            return (null, left is not null ? LeftWithoutRoles : NotCreated);
        }
    }

    /// <summary>
    /// The attempt's own row (CJIS AU-2 c): the setup succeeds, so no row of the request says that the account it asked for was
    /// refused or failed. Under the new agency, as the account's rows would have been, and naming the account where one was left.
    /// </summary>
    private async Task RecordAsync(
        Guid agencyId, FirstAdministrator administrator, Exception failure, string outcome, AccountLeftWithoutRolesException? left)
    {
        var caller = AccountAuditContext.Current;
        try
        {
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await auditWriter.WriteAsync(new AuditAccessEntry
            {
                Category = AuditCategories.Account,
                ActionType = AuditAction,
                EventType = AuditEvent,
                RequestName = nameof(SetUpAgencyCommand),
                Outcome = outcome,
                Severity = "Warning",
                OccurredOnUtc = DateTime.UtcNow,
                JurisdictionId = tenantProvider.GetJurisdictionId(),
                AgencyId = agencyId,
                UserId = tenantProvider.GetUserId(),
                Source = caller?.Source ?? AuditSources.System,
                ClientAddress = caller?.ClientAddress,
                SessionId = caller?.SessionId,
                CorrelationId = caller?.CorrelationId,
                Subjects = left is null ? [] : [AuditSubject.ById(AuditSubjects.User, left.UserId)],
                Message = left is not null
                    ? "The agency was set up, but the account made for its first administrator could not be given its roles or removed."
                    : "The agency was set up, but the account of its first administrator could not be made.",
                Payload = System.Text.Json.JsonSerializer.Serialize(new
                {
                    // Where an account was left, what refused its roles.
                    Failure = RequestExceptionClassifier.Describe(left?.InnerException ?? failure),
                    Criteria = System.Text.Json.Nodes.JsonNode.Parse(AuditCriteria.Serialize(administrator, tokenizer)),
                }),
            }, timeout.Token);
        }
        catch (Exception unrecorded)
        {
            logger.LogCritical(unrecorded,
                "Audit logging failed for the first administrator of agency {AgencyId} ({Outcome}); correlation {CorrelationId}. CJIS AU-5 requires audit staff to be alerted.",
                agencyId, outcome, caller?.CorrelationId);
        }
    }
}
