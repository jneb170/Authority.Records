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
/// number formats, checked against the chosen state's rules, then everything <see cref="AgencyDefaults"/> applies, the names of its
/// default roles, those it starts with retired and its units (roadmap 1.3R PR 9, <see cref="AgencySetupStructure"/>), and the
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
/// <param name="Roles">What to change about the default roles; null, or a role left out, keeps the code's.</param>
/// <param name="Units">
/// The units it starts with; null or empty for none, as an agency that does not organise access by unit needs none. The request's audit row says
/// only that some were given, and of a role not its name: each has a row of its own once made, and a row too long for its criteria would lose
/// the first administrator's e-mail token, which is the trace of asking whether an address has an account.
/// </param>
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
    FirstAdministrator? Administrator = null,
    IReadOnlyList<SetupRole>? Roles = null,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<SetupUnit>? Units = null)
    : IRequest<AgencySetUpResult>
{
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 20;

    [System.Text.Json.Serialization.JsonIgnore]
    public AgencySetupChoices Choices => new(State, TimeZoneId, TimeDisplayFormat, IncidentFormat, ArrestFormat, CitationFormat);
}

/// <summary>The agency set up, and what setup wrote for it.</summary>
/// <param name="Structure">The default roles it renamed and retired, and the units it created (roadmap 1.3R PR 9).</param>
/// <param name="Administrator">
/// The first administrator's account and its temporary password, answered here only (roadmap 1.5, D14); null when the request
/// named none, or when the account could not be made.
/// </param>
/// <param name="AdministratorNotCreated">What to tell the user when the request named an administrator and there is no account they can sign in to; else null.</param>
public sealed record AgencySetUpResult(
    Guid AgencyId, string Name, string Code, AgencyDefaultsResult Defaults, AgencyStructureSetUp Structure,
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
        SetupStructureRules.Apply(this);
        RuleFor(c => c.Administrator!).SetValidator(new FirstAdministratorValidator()).When(c => c.Administrator is not null);
    }
}

public sealed class SetUpAgencyHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IAgencyDirectory agencies,
    IAgencyRolePermissions agencyRoles,
    IUserOrganization organization,
    FirstAdministratorAccount firstAdministrator,
    TimeProvider? time = null) : IRequestHandler<SetUpAgencyCommand, AgencySetUpResult>
{
    public async Task<AgencySetUpResult> Handle(SetUpAgencyCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = Guid.NewGuid();
        var name = request.Name.Trim();
        var code = request.Code.Trim().ToUpperInvariant();

        await using var serialized = request.Administrator is null ? null : await firstAdministrator.EnterAsync(agencyId, cancellationToken);

        var failures = AgencyDefaults.Check(request.Choices, agencyId, agencyRoles);
        // A setting's value follows the state, so only once the state is one.
        if (!failures.Any(f => f.PropertyName == nameof(SetUpAgencyCommand.State)))
            failures.AddRange(await AgencySetupStructure.RefusalsAsync(
                dbContext, jurisdictionId, AgencyDefaults.StateOf(request.Choices), request.Roles, cancellationToken));
        if (await agencies.IsCodeInUseAsync(jurisdictionId, code, cancellationToken))
            failures.Add(new ValidationFailure(nameof(SetUpAgencyCommand.Code), $"Another agency of the jurisdiction already uses the code {code}."));
        // Only once nothing else is wrong: a setup refused anyway must not say whether an address has an account, since asking
        // that way would make nothing that shows it was asked.
        if (failures.Count == 0 && request.Administrator is not null)
            failures.AddRange(await firstAdministrator.CheckAsync(agencyId, request.Administrator, cancellationToken));
        if (failures.Count > 0)
            throw new ValidationException(failures);

        // Saved with the defaults, so there is never an agency with some of what it was set up with.
        var structure = AgencySetupStructure.Add(
            dbContext, jurisdictionId, agencyId, request.Roles, request.Units, (time ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        var defaults = await AgencyDefaults.ApplyAsync(
            dbContext, jurisdictionId, agencyId, request.Choices, newAgency: true, cancellationToken, name, code, structure);
        // The checks above read the agency while it had nothing: its roles, and its time zone and units, are read again from here on.
        agencyRoles.Invalidate(agencyId);
        organization.Invalidate(agencyId);
        await agencies.CreateAsync(agencyId, jurisdictionId, name, code, tenantProvider.GetUserId().ToString(), cancellationToken);
        if (request.Administrator is null)
            return new AgencySetUpResult(agencyId, name, code, defaults, structure);

        var (account, notCreated) = await firstAdministrator.OpenAsync(agencyId, request.Administrator);
        return new AgencySetUpResult(agencyId, name, code, defaults, structure, account, notCreated);
    }
}
