using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Users.Commands.CreateUserAccount;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// Sets up a new agency in the caller's jurisdiction from the defaults (roadmap 1.26): its state, time zone, clock and
/// number formats, checked against the chosen state's rules, then everything <see cref="AgencyDefaults"/> applies, and the
/// account of its first administrator when the request names one (roadmap 1.5 PR 9, <see cref="FirstAdministratorAccount"/>). Held
/// by a jurisdiction admin only (<see cref="Permissions.AgencySetUp"/>).
/// </summary>
/// <remarks>
/// The defaults are written in the records database first, under the new agency's id, and the agency is created afterwards in
/// the identity store, active, with the caller as a member (so they can add its people on the Users page).
/// A failure part way therefore leaves no agency, never one without its defaults; rows written for an agency that was
/// never created are read by nothing. The first administrator comes last. What can refuse them is checked before the first
/// write, so a refusal leaves nothing half made; an account that fails all the same leaves the agency, and the result says so.
/// </remarks>
[RequiresPermission(Permissions.AgencySetUp)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SetUpAgencyCommand(
    string Name,
    string Code,
    string State,
    string TimeZoneId,
    string? TimeDisplayFormat = null,
    string? IncidentFormat = null,
    string? ArrestFormat = null,
    string? CitationFormat = null,
    FirstAdministrator? Administrator = null)
    : IRequest<AgencySetUpResult>
{
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 20;

    [System.Text.Json.Serialization.JsonIgnore]
    public AgencySetupChoices Choices => new(State, TimeZoneId, TimeDisplayFormat, IncidentFormat, ArrestFormat, CitationFormat);
}

/// <summary>The agency set up, and what setup wrote for it.</summary>
/// <param name="Administrator">
/// The first administrator's account and its temporary password, answered here only (roadmap 1.5, D14); null when the request
/// named none, or when the account could not be made.
/// </param>
/// <param name="AdministratorNotCreated">What to tell the user when the request named an administrator and there is no account they can sign in to; else null.</param>
public sealed record AgencySetUpResult(
    Guid AgencyId, string Name, string Code, AgencyDefaultsResult Defaults,
    CreatedUserAccount? Administrator = null, string? AdministratorNotCreated = null) : IAuditSubjects
{
    /// <summary>The account made, so setup's row names it as a create's does; none, and no such row, without one.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Administrator?.GetAuditSubjects() ?? [];
}

public sealed class SetUpAgencyCommandValidator : AbstractValidator<SetUpAgencyCommand>
{
    public SetUpAgencyCommandValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithMessage("Give the agency a name.")
            .MaximumLength(SetUpAgencyCommand.MaxNameLength);
        RuleFor(c => c.Code).NotEmpty().WithMessage("Give the agency a short code, for example MPD.")
            .MaximumLength(SetUpAgencyCommand.MaxCodeLength)
            .Matches("^[A-Za-z0-9-]*$").WithMessage("The agency code holds letters, digits and hyphens only.");
        RuleFor(c => c.Administrator!).SetValidator(new FirstAdministratorValidator()).When(c => c.Administrator is not null);
    }
}

public sealed class SetUpAgencyHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IAgencyDirectory agencies,
    IAgencyRolePermissions agencyRoles,
    FirstAdministratorAccount firstAdministrator) : IRequestHandler<SetUpAgencyCommand, AgencySetUpResult>
{
    public async Task<AgencySetUpResult> Handle(SetUpAgencyCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = Guid.NewGuid();
        var name = request.Name.Trim();
        var code = request.Code.Trim().ToUpperInvariant();

        await using var serialized = request.Administrator is null ? null : await firstAdministrator.EnterAsync(agencyId, cancellationToken);

        var failures = AgencyDefaults.Check(request.Choices, agencyId, agencyRoles);
        if (await agencies.IsCodeInUseAsync(jurisdictionId, code, cancellationToken))
            failures.Add(new ValidationFailure(nameof(SetUpAgencyCommand.Code), $"Another agency of the jurisdiction already uses the code {code}."));
        // Only once nothing else is wrong: a setup refused anyway must not say whether an address has an account, since asking
        // that way would make nothing that shows it was asked.
        if (failures.Count == 0 && request.Administrator is not null)
            failures.AddRange(await firstAdministrator.CheckAsync(agencyId, request.Administrator, cancellationToken));
        if (failures.Count > 0)
            throw new ValidationException(failures);

        var defaults = await AgencyDefaults.ApplyAsync(dbContext, jurisdictionId, agencyId, request.Choices, newAgency: true, cancellationToken, name, code);
        await agencies.CreateAsync(agencyId, jurisdictionId, name, code, tenantProvider.GetUserId().ToString(), cancellationToken);
        if (request.Administrator is null)
            return new AgencySetUpResult(agencyId, name, code, defaults);

        var (account, notCreated) = await firstAdministrator.OpenAsync(agencyId, request.Administrator);
        return new AgencySetUpResult(agencyId, name, code, defaults, account, notCreated);
    }
}
