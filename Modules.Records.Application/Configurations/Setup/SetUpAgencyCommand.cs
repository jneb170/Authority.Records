using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// Sets up a new agency in the caller's jurisdiction from the defaults (roadmap 1.26): its state, time zone, clock and
/// number formats, checked against the chosen state's rules, then everything <see cref="AgencyDefaults"/> applies. Held
/// by a jurisdiction admin only (<see cref="Permissions.AgencySetUp"/>).
/// </summary>
/// <remarks>
/// The defaults are written in the records database first, under the new agency's id, and the agency is created afterwards in
/// the identity store, active, with the caller as a member (so they can add its first administrator on the Users page).
/// A failure part way therefore leaves no agency, never one without its defaults; rows written for an agency that was
/// never created are read by nothing.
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
    string? CitationFormat = null)
    : IRequest<AgencySetUpResult>
{
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 20;

    [System.Text.Json.Serialization.JsonIgnore]
    public AgencySetupChoices Choices => new(State, TimeZoneId, TimeDisplayFormat, IncidentFormat, ArrestFormat, CitationFormat);
}

/// <summary>The agency set up, and what setup wrote for it.</summary>
public sealed record AgencySetUpResult(Guid AgencyId, string Name, string Code, AgencyDefaultsResult Defaults);

public sealed class SetUpAgencyCommandValidator : AbstractValidator<SetUpAgencyCommand>
{
    public SetUpAgencyCommandValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithMessage("Give the agency a name.")
            .MaximumLength(SetUpAgencyCommand.MaxNameLength);
        RuleFor(c => c.Code).NotEmpty().WithMessage("Give the agency a short code, for example MPD.")
            .MaximumLength(SetUpAgencyCommand.MaxCodeLength)
            .Matches("^[A-Za-z0-9-]*$").WithMessage("The agency code holds letters, digits and hyphens only.");
    }
}

public sealed class SetUpAgencyHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IAgencyDirectory agencies,
    IAgencyRolePermissions agencyRoles) : IRequestHandler<SetUpAgencyCommand, AgencySetUpResult>
{
    public async Task<AgencySetUpResult> Handle(SetUpAgencyCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = Guid.NewGuid();
        var name = request.Name.Trim();
        var code = request.Code.Trim().ToUpperInvariant();

        var failures = AgencyDefaults.Check(request.Choices, agencyId, agencyRoles);
        if (await agencies.IsCodeInUseAsync(jurisdictionId, code, cancellationToken))
            failures.Add(new ValidationFailure(nameof(SetUpAgencyCommand.Code), $"Another agency of the jurisdiction already uses the code {code}."));
        if (failures.Count > 0)
            throw new ValidationException(failures);

        var defaults = await AgencyDefaults.ApplyAsync(dbContext, jurisdictionId, agencyId, request.Choices, newAgency: true, cancellationToken, name, code);
        await agencies.CreateAsync(agencyId, jurisdictionId, name, code, tenantProvider.GetUserId().ToString(), cancellationToken);
        return new AgencySetUpResult(agencyId, name, code, defaults);
    }
}
