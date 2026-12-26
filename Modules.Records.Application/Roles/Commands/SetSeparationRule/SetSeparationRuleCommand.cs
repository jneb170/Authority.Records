using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles.Commands.SetSeparationRule;

/// <summary>
/// Sets the mode of one of the agency's separation rules (roadmap 1.3 PR 7c, D27; <c>PUT /api/v1/separation-rules/{id}</c>):
/// a rule of the catalogue an agency sets (<c>author-approver</c> and <c>closure-requester-approver</c> On or Off,
/// <c>user-admin-restricted</c> Off, Warn or Enforce), by writing the setting that holds it, or one of the agency's pairs by
/// its id. <c>no-self-assignment</c> is fixed (400). A rule listed over a setting is changed as that setting is: the setting's
/// own permission is needed too (<c>admin.config</c> for the two approval rules), and its change row is the setting's.
/// Switching a rule to Enforce while roles or users are in conflict is allowed: they stay as they are, listed, and only a
/// save that adds to a conflict is refused from then on.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SetSeparationRuleCommand([property: AuditKeep] string Id, [property: AuditKeep] string Mode)
    : IRequest<SeparationRuleModeDto>;

/// <summary>The rule and the mode it now has.</summary>
public sealed record SeparationRuleModeDto(string Id, string Mode);

public sealed class SetSeparationRuleCommandValidator : AbstractValidator<SetSeparationRuleCommand>
{
    public SetSeparationRuleCommandValidator()
    {
        RuleFor(c => c.Id)
            .Must(id => SeparationRules.Find(id) is { Kind: not SeparationRuleKind.Fixed } || Guid.TryParse(id, out _))
            .WithMessage(c => SeparationRules.Find(c.Id) is { Kind: SeparationRuleKind.Fixed }
                ? $"{c.Id} always applies; no agency changes it."
                : $"\"{c.Id}\" is not a separation rule: use one of {string.Join(", ", SeparationRules.Named.Where(r => r.Kind != SeparationRuleKind.Fixed).Select(r => r.Id))} or the id of one of the agency's pairs.");
        RuleFor(c => c.Mode)
            .Must((c, mode) => (SeparationRules.Find(c.Id)?.Modes ?? SeparationModes.All).Contains(mode?.Trim()))
            .WithMessage(c => $"The mode of {c.Id} is one of {string.Join(", ", SeparationRules.Find(c.Id)?.Modes ?? SeparationModes.All)}.");
    }
}

public sealed class SetSeparationRuleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser) : IRequestHandler<SetSeparationRuleCommand, SeparationRuleModeDto>
{
    /// <summary>The answer for a pair the agency does not have (404).</summary>
    public const string NotFound = "Separation rule not found.";

    public async Task<SeparationRuleModeDto> Handle(SetSeparationRuleCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var mode = request.Mode.Trim();

        if (SeparationRules.Find(request.Id) is { } rule)
        {
            var setting = SettingsCatalog.Get(rule.SettingKey!);
            if (!currentUser.HasPermission(setting.Permission))
                throw new UnauthorizedAccessException($"Changing {setting.Title} needs the {setting.Permission} permission as well.");
            var value = setting.Canonical(SeparationRules.SettingValueFor(rule, mode));
            if (setting.Check?.Invoke(value) is { } error)
                throw new ValidationException([new ValidationFailure(nameof(SetSeparationRuleCommand.Mode), error)]);
            await SetAgencyConfigurationHandler.StoreAsync(
                db, tenant.GetJurisdictionId(), agencyId, tenant.GetUserId(), setting.Key, value, cancellationToken);
            return new SeparationRuleModeDto(rule.Id, mode);
        }

        var id = Guid.Parse(request.Id.Trim());
        var pair = await db.PermissionConflicts.FirstOrDefaultAsync(c => c.Id == id && c.AgencyId == agencyId, cancellationToken)
                   ?? throw new InvalidOperationException(NotFound);
        pair.SetMode(mode);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException("Someone else changed this rule at the same time. Reload the rules and try again.", ex);
        }
        return new SeparationRuleModeDto(pair.Id.ToString("D"), pair.Mode);
    }
}
