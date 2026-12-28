using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>
/// A narrative template as the agency's administrators see it (roadmap 2.4): the agency's own, one of its roles', or one it has
/// from its region (roadmap 3.11, D32). <c>Text</c> is plain text somebody typed: a client shows it as text, never as markup.
/// </summary>
/// <param name="Edition">Named by a change, so that one made from an older copy is refused.</param>
/// <param name="From">Whose it is: <c>Region</c>, <c>Agency</c> or <c>Role</c>. The region's are the region's to change.</param>
/// <param name="Role">The key of the role it is for, and <paramref name="RoleName"/> what people read for it; null for any other.</param>
/// <param name="RoleRetired">The role is retired: the template is kept, offered to nobody and not changed until the role is reinstated.</param>
/// <param name="Hidden">The agency hides it from its writers: only of a region's.</param>
/// <param name="HiddenForRoles">The keys of the agency's active roles that hide it: of a region's or the agency's. A retired role hides nothing.</param>
public sealed record NarrativeTemplateDto(
    Guid Id, string Name, IReadOnlyList<string> OffenseCodes, string Text, bool IsActive, DateTime LastChangedUtc, long Edition,
    NarrativeTemplateLayer From, string? Role, string? RoleName, bool RoleRetired, bool Hidden, IReadOnlyList<string> HiddenForRoles)
{
    /// <summary>
    /// The kind of narrative it starts (post-MVP item 12): the <c>Value</c> of an item of the Narrative Kind list, never its id,
    /// since a region's template serves agencies that each have items of their own. Null for none. Using the template fills an
    /// empty kind with the agency's active item of that value, never replaces one, and does nothing where the agency has none.
    /// </summary>
    public string? Kind { get; init; }
}

/// <summary>A template as a writer is offered it: active only, with the codes it matched on and whose it is.</summary>
/// <param name="From"><c>User</c> is the writer's own.</param>
/// <param name="RoleName">The name of the role it is for; null where <paramref name="From"/> is not <c>Role</c>.</param>
public sealed record NarrativeTemplateChoiceDto(
    Guid Id, string Name, IReadOnlyList<string> OffenseCodes, string Text, NarrativeTemplateLayer From, string? RoleName)
{
    /// <inheritdoc cref="NarrativeTemplateDto.Kind"/>
    public string? Kind { get; init; }
}

/// <summary>
/// Adds a template (no <paramref name="Id"/>) for everybody in the agency or for the people of one <paramref name="Role"/>, or
/// changes either. The agency is the caller's own, so a template of another agency is not found, and neither is the region's. The
/// text is typed by an administrator and never written to an audit row (AuditMask.Omit): the trail keeps the name, scrubbed as typed text, and the kind of change.
/// </summary>
/// <param name="Role">The key of the role a new template is for (roadmap 3.11, D32); null for everybody. Whose a template is never changes.</param>
/// <param name="Edition">The <see cref="NarrativeTemplateDto.Edition"/> a change was made from: refused when the template has moved on. Null for a new one.</param>
/// <param name="Kind">The kind of narrative it starts, by the <c>Value</c> of an item of the Narrative Kind list (<see cref="NarrativeTemplateDto.Kind"/>); left out, none.</param>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SaveNarrativeTemplateCommand(
    Guid? Id,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditKeep] IReadOnlyList<string> OffenseCodes,
    [property: AuditRedact(AuditMask.Omit)] string Text,
    [property: AuditKeep] string? Role = null,
    long? Edition = null,
    [property: AuditKeep] string? Kind = null) : IRequest<NarrativeTemplateDto>;

public sealed class SaveNarrativeTemplateCommandValidator : AbstractValidator<SaveNarrativeTemplateCommand>
{
    public SaveNarrativeTemplateCommandValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.Name).IsATemplatesName();
        RuleFor(c => c.Text).IsATemplatesText();
        RuleFor(c => c.OffenseCodes).AreATemplatesCodes();
        RuleFor(c => c.Role).NotEmpty().When(c => c.Role is not null).WithMessage("Name the role, or leave it out for everybody.");
        RuleFor(c => c.Role).Null().When(c => c.Id is not null)
            .WithMessage("Who a template is for can't be changed. Add one for the role and switch this one off.");
        RuleFor(c => c.Edition).IsTheEditionChanged(c => c.Id);
        RuleFor(c => c.Kind).IsATemplatesKind();
    }
}

/// <summary>What a template says, checked the same whoever it belongs to.</summary>
internal static class NarrativeTemplateRules
{
    private static readonly HashSet<string> IncidentCodes =
        Modules.Records.Domain.Common.Nibrs.NibrsOffenseFields.IncidentOffenses.Select(o => o.Code).ToHashSet(StringComparer.Ordinal);

    public static void IsATemplatesName<T>(this IRuleBuilder<T, string> rule) => rule.NotEmpty().MaximumLength(NarrativeTemplates.NameMaxLength);

    public static void IsATemplatesText<T>(this IRuleBuilder<T, string> rule) => rule.NotEmpty().MaximumLength(NarrativeTemplates.TextMaxLength);

    /// <summary>
    /// A kind by its code, as a picklist item's is written. It is not checked against a list: a region's template serves agencies whose
    /// lists differ, and one that names a kind an agency does not have starts no kind there.
    /// </summary>
    public static void IsATemplatesKind<T>(this IRuleBuilder<T, string?> rule) => rule.MaximumLength(NarrativeKinds.ValueMaxLength)
        .WithMessage($"Name the kind by its code, of at most {NarrativeKinds.ValueMaxLength} characters.");

    /// <summary>A change names the edition it was made from; a new template has none.</summary>
    public static void IsTheEditionChanged<T>(this IRuleBuilderInitial<T, long?> rule, Func<T, Guid?> id) =>
        rule.NotNull().When(request => id(request) is not null).WithMessage("Say which edition of the template was changed.");

    public static void AreATemplatesCodes<T>(this IRuleBuilder<T, IReadOnlyList<string>> rule) =>
        rule.NotNull()
            .Must(c => c is null || c.Count <= NarrativeTemplates.MaxCodes)
            .WithMessage($"List at most {NarrativeTemplates.MaxCodes} offense codes.")
            .Custom((codes, context) =>
            {
                if (codes is null)
                    return;
                // The codes an incident report can carry (Group A, not federal-only): a template keyed to any other is never offered.
                var bad = codes.Where(c => string.IsNullOrWhiteSpace(c) || !IncidentCodes.Contains(c.Trim().ToUpperInvariant())).ToList();
                if (bad.Count > 0)
                    context.AddFailure($"Not NIBRS offense codes of an incident report: {string.Join(", ", bad)}.");
            });
}

/// <summary>Switches a template of the agency or of one of its roles off (no longer offered to writers) or on again. Neither is deleted.</summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SetNarrativeTemplateActiveCommand(Guid Id, bool IsActive) : IRequest<NarrativeTemplateDto>;

public sealed class SetNarrativeTemplateActiveCommandValidator : AbstractValidator<SetNarrativeTemplateActiveCommand>
{
    public SetNarrativeTemplateActiveCommandValidator() => RuleFor(c => c.Id).NotEmpty();
}

/// <summary>
/// Hides a template from the agency's writers, or from the people of one <paramref name="Role"/>, or shows it to them again
/// (roadmap 3.11, D32). The agency may hide what it has from its region; a role, that and the agency's own. The template stays as it
/// is for everybody else, and what a role gives its own people is switched off, not hidden.
/// </summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Admin)]
public sealed record SetNarrativeTemplateHiddenCommand(Guid Id, bool Hidden, [property: AuditKeep] string? Role = null) : IRequest;

public sealed class SetNarrativeTemplateHiddenCommandValidator : AbstractValidator<SetNarrativeTemplateHiddenCommand>
{
    public SetNarrativeTemplateHiddenCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty();
        RuleFor(c => c.Role).NotEmpty().When(c => c.Role is not null).WithMessage("Name the role, or leave it out for the whole agency.");
    }
}

/// <summary>
/// Every template of the agency and of its roles, off ones too, and those its region offers, for its administrators. A reference
/// read: it holds no record.
/// </summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Reference)]
public sealed record GetNarrativeTemplatesQuery : IRequest<IReadOnlyList<NarrativeTemplateDto>>;

/// <summary>A role a template can be for or be hidden from: its key, and what people read for it.</summary>
public sealed record NarrativeTemplateRoleDto(string Role, string Name);

/// <summary>
/// The agency's active roles by key and name, for choosing whom a template is for: whoever manages templates need not hold
/// <c>admin.roles</c>, which reads what each role grants. A retired role is not among them, since nothing is given to one.
/// </summary>
[RequiresPermission(Permissions.AdminPicklists)]
[Audited(AuditKind.Reference)]
public sealed record GetNarrativeTemplateRolesQuery : IRequest<IReadOnlyList<NarrativeTemplateRoleDto>>;

/// <summary>
/// The templates a writer is offered for a report whose offense codes are <paramref name="OffenseCodes"/>: of the active ones they
/// have (their own, their roles', the agency's and the region's, less what is hidden: <see cref="TemplateLayers.ReadMineAsync"/>), those for none in
/// particular and those that list one of the codes. Matched against the codes sent, so the answer names no record.
/// </summary>
[RequiresPermission(Permissions.PicklistRead)]
[Audited(AuditKind.Reference)]
public sealed record GetNarrativeTemplatesForReportQuery(
    [property: AuditKeep] IReadOnlyList<string> OffenseCodes) : IRequest<IReadOnlyList<NarrativeTemplateChoiceDto>>;

public sealed class GetNarrativeTemplatesForReportQueryValidator : AbstractValidator<GetNarrativeTemplatesForReportQuery>
{
    public GetNarrativeTemplatesForReportQueryValidator()
    {
        RuleFor(q => q.OffenseCodes).NotNull().Must(c => c is null || c.Count <= 50).WithMessage("Send at most 50 offense codes.");
        RuleForEach(q => q.OffenseCodes).NotEmpty().MaximumLength(NarrativeTemplates.CodeMaxLength);
    }
}

internal static class NarrativeTemplateMapping
{
    public static NarrativeTemplateDto ToDto(NarrativeTemplate t, IReadOnlyList<string> hiddenForRoles) =>
        new(t.Id, t.Name, t.CodeList, t.Text, t.IsActive, t.ModifiedAt ?? t.CreatedAt, t.Version, NarrativeTemplateLayer.Agency, null, null, false, false, hiddenForRoles)
        {
            Kind = t.KindValue,
        };

    /// <summary>A role's or the region's, as the agency's administrators see it.</summary>
    public static NarrativeTemplateDto ToDto(
        LayerNarrativeTemplate t, IAgencyRolePermissions roles, bool hidden = false, IReadOnlyList<string>? hiddenForRoles = null) =>
        (t.Layer == NarrativeTemplateLayer.Role
            ? new NarrativeTemplateDto(t.Id, t.Name, t.CodeList, t.Text, t.IsActive, t.UpdatedAtUtc, t.Edition, t.Layer, t.RoleName, roles.NameOf(t.AgencyId, t.RoleName),
                !roles.ActiveRoles(t.AgencyId).Contains(t.RoleName), false, [])
            : new NarrativeTemplateDto(t.Id, t.Name, t.CodeList, t.Text, t.IsActive, t.UpdatedAtUtc, t.Edition, t.Layer, null, null, false, hidden, hiddenForRoles ?? []))
        with { Kind = t.KindValue };
}

public sealed class SaveNarrativeTemplateHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SaveNarrativeTemplateCommand, NarrativeTemplateDto>
{
    public async Task<NarrativeTemplateDto> Handle(SaveNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        if (request.Role is { } role)
            return await AddForRoleAsync(role, request, cancellationToken);

        NarrativeTemplate? template;
        if (request.Id is { } id)
        {
            // The agency's query filter: another agency's template is not found, not refused.
            template = await db.NarrativeTemplates.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
            if (template is null)
                return await UpdateOfRoleAsync(id, request, cancellationToken);
            TemplateLayers.EnsureEdition(template.Version, request.Edition);
            template.Update(request.Name, request.OffenseCodes, request.Text, request.Kind);
        }
        else
        {
            if (await db.NarrativeTemplates.CountAsync(cancellationToken) >= NarrativeTemplates.MaxPerAgency)
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(SaveNarrativeTemplateCommand.Name),
                    $"An agency keeps at most {NarrativeTemplates.MaxPerAgency} narrative templates; change one of them.")]);
            template = NarrativeTemplate.Create(tenant.GetJurisdictionId(), tenant.GetAgencyId(), request.Name, request.OffenseCodes, request.Text, request.Kind);
            db.NarrativeTemplates.Add(template);
        }
        await db.SaveChangesAsync(cancellationToken);
        return NarrativeTemplateMapping.ToDto(template, await TemplateLayers.RolesHidingAsync(db, roles, template.AgencyId, template.Id, cancellationToken));
    }

    private async Task<NarrativeTemplateDto> AddForRoleAsync(string role, SaveNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        var agencyId = TemplateLayers.AgencyOf(tenant);
        // One of the agency's roles, and not a retired one: its templates are kept as they were and offered to nobody.
        await AgencyRoleWriter.FindAsync(db, agencyId, role, expectedVersion: null, cancellationToken, refuseRetired: true);
        var owner = NarrativeTemplateOwner.Role(agencyId, role);
        await TemplateLayers.EnsureRoomAsync(db, owner, NarrativeTemplates.MaxPerRole,
            $"A role keeps at most {NarrativeTemplates.MaxPerRole} narrative templates; change one of them.", cancellationToken);
        var template = new LayerNarrativeTemplate(
            tenant.GetJurisdictionId(), owner, NarrativeTemplateContent.Of(request.Name, request.OffenseCodes, request.Text, request.Kind), DateTime.UtcNow);
        db.LayerNarrativeTemplates.Add(template);
        db.AuditLogReadModels.Add(new TemplateChangeRows(tenant, roles, tokenizer).Saved(template, created: true, textChanged: true));
        await TemplateLayers.SaveAsync(db, cancellationToken);
        return NarrativeTemplateMapping.ToDto(template, roles);
    }

    private async Task<NarrativeTemplateDto> UpdateOfRoleAsync(Guid id, SaveNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        var template = await RoleTemplates.LoadAsync(db, tenant, id, cancellationToken);
        TemplateLayers.EnsureEdition(template.Edition, request.Edition);
        var (text, kind) = (template.Text, template.KindValue);
        if (template.Update(NarrativeTemplateContent.Of(request.Name, request.OffenseCodes, request.Text, request.Kind), DateTime.UtcNow))
        {
            db.AuditLogReadModels.Add(new TemplateChangeRows(tenant, roles, tokenizer).Saved(template, created: false, text != template.Text, kind != template.KindValue));
            await TemplateLayers.SaveAsync(db, cancellationToken);
        }
        return NarrativeTemplateMapping.ToDto(template, roles);
    }
}

/// <summary>A role's template to change, by its id.</summary>
internal static class RoleTemplates
{
    /// <summary>One of a role of the agency the request works in; any other is not found, and a retired role's is refused as its settings are.</summary>
    public static async Task<LayerNarrativeTemplate> LoadAsync(IApplicationDbContext db, ITenantProvider tenant, Guid id, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var template = await TemplateLayers.OfRoles(db, agencyId).FirstOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw TemplateLayers.NotFound();
        await AgencyRoleWriter.FindAsync(db, agencyId, template.RoleName, expectedVersion: null, cancellationToken, refuseRetired: true);
        return template;
    }
}

public sealed class SetNarrativeTemplateActiveHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SetNarrativeTemplateActiveCommand, NarrativeTemplateDto>
{
    public async Task<NarrativeTemplateDto> Handle(SetNarrativeTemplateActiveCommand request, CancellationToken cancellationToken)
    {
        if (await db.NarrativeTemplates.FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken) is { } template)
        {
            template.SetActive(request.IsActive);
            await db.SaveChangesAsync(cancellationToken);
            return NarrativeTemplateMapping.ToDto(template, await TemplateLayers.RolesHidingAsync(db, roles, template.AgencyId, template.Id, cancellationToken));
        }

        var ofRole = await RoleTemplates.LoadAsync(db, tenant, request.Id, cancellationToken);
        if (ofRole.SetActive(request.IsActive, DateTime.UtcNow))
        {
            db.AuditLogReadModels.Add(new TemplateChangeRows(tenant, roles, tokenizer).ActiveChanged(ofRole));
            await TemplateLayers.SaveAsync(db, cancellationToken);
        }
        return NarrativeTemplateMapping.ToDto(ofRole, roles);
    }
}

public sealed class SetNarrativeTemplateHiddenHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SetNarrativeTemplateHiddenCommand>
{
    public async Task Handle(SetNarrativeTemplateHiddenCommand request, CancellationToken cancellationToken)
    {
        var agencyId = TemplateLayers.AgencyOf(tenant);
        if (request.Role is { } role)
            await AgencyRoleWriter.FindAsync(db, agencyId, role, expectedVersion: null, cancellationToken, refuseRetired: true);
        var by = request.Role is { } key ? NarrativeTemplateOwner.Role(agencyId, key) : NarrativeTemplateOwner.Agency(agencyId);

        var from = NarrativeTemplateLayer.Region;
        var name = await TemplateLayers.Of(db, NarrativeTemplateOwner.Region).Where(t => t.Id == request.Id).Select(t => t.Name).FirstOrDefaultAsync(cancellationToken);
        if (name is null)
        {
            from = NarrativeTemplateLayer.Agency;
            name = await db.NarrativeTemplates.Where(t => t.Id == request.Id && t.AgencyId == agencyId).Select(t => t.Name).FirstOrDefaultAsync(cancellationToken)
                ?? throw TemplateLayers.NotFound();
            if (request.Role is null)
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(SetNarrativeTemplateHiddenCommand.Id),
                    "This template is the agency's own. Switch it off instead of hiding it.")]);
        }
        await TemplateLayers.SetHiddenAsync(db, tenant.GetJurisdictionId(), request.Id, by, request.Hidden,
            () => new TemplateChangeRows(tenant, roles, tokenizer).HiddenChanged(request.Id, name, from, by, request.Hidden), cancellationToken);
    }
}

public sealed class GetNarrativeTemplatesHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles)
    : IRequestHandler<GetNarrativeTemplatesQuery, IReadOnlyList<NarrativeTemplateDto>>
{
    public async Task<IReadOnlyList<NarrativeTemplateDto>> Handle(GetNarrativeTemplatesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var agencys = await db.NarrativeTemplates.AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        // One the region has switched off is offered to nobody, so the agency is not shown it.
        var regions = await TemplateLayers.Of(db, NarrativeTemplateOwner.Region).AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var ofRoles = await TemplateLayers.OfRoles(db, agencyId).AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var hidden = await TemplateLayers.HiddenIn(db, agencyId).AsNoTracking().ToListAsync(cancellationToken);
        var byAgency = hidden.Where(h => h.Layer == NarrativeTemplateLayer.Agency).Select(h => h.TemplateId).ToHashSet();
        // A retired role hides nothing, though what it hid is kept for its return.
        var active = roles.ActiveRoles(agencyId);
        var byRole = hidden.Where(h => h.Layer == NarrativeTemplateLayer.Role && active.Contains(h.RoleName)).ToLookup(h => h.TemplateId, h => h.RoleName);
        return
        [
            .. agencys.Select(t => NarrativeTemplateMapping.ToDto(t, RolesHiding(t.Id))),
            .. ofRoles.Select(t => NarrativeTemplateMapping.ToDto(t, roles)),
            .. regions.Select(t => NarrativeTemplateMapping.ToDto(t, roles, byAgency.Contains(t.Id), RolesHiding(t.Id))),
        ];

        IReadOnlyList<string> RolesHiding(Guid id) => [.. byRole[id].Order(StringComparer.Ordinal)];
    }
}

public sealed class GetNarrativeTemplateRolesHandler(ITenantProvider tenant, IAgencyRolePermissions roles)
    : IRequestHandler<GetNarrativeTemplateRolesQuery, IReadOnlyList<NarrativeTemplateRoleDto>>
{
    public Task<IReadOnlyList<NarrativeTemplateRoleDto>> Handle(GetNarrativeTemplateRolesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = TemplateLayers.AgencyOf(tenant);
        return Task.FromResult<IReadOnlyList<NarrativeTemplateRoleDto>>(
            [.. roles.ActiveRoles(agencyId).Select(role => new NarrativeTemplateRoleDto(role, roles.NameOf(agencyId, role)))]);
    }
}

public sealed class GetNarrativeTemplatesForReportHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles)
    : IRequestHandler<GetNarrativeTemplatesForReportQuery, IReadOnlyList<NarrativeTemplateChoiceDto>>
{
    public async Task<IReadOnlyList<NarrativeTemplateChoiceDto>> Handle(GetNarrativeTemplatesForReportQuery request, CancellationToken cancellationToken)
    {
        var codes = request.OffenseCodes.Select(c => c.Trim().ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        // Matched in memory: each layer keeps a short list (NarrativeTemplates), and the codes are a stored word list.
        return (await TemplateLayers.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken))
            .Where(t => !t.HiddenByMe && (t.Codes.Count == 0 || t.Codes.Any(codes.Contains)))
            .Select(t => new NarrativeTemplateChoiceDto(t.Id, t.Name, t.Codes, t.Text, t.From, t.RoleName) { Kind = t.Kind })
            .ToList();
    }
}
