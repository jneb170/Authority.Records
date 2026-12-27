using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>A narrative template of the region, as its administrator sees it (roadmap 3.11, D32).</summary>
/// <param name="Edition">Named by a change, so that one made from an older copy is refused.</param>
/// <param name="HiddenBy">The names of the active agencies that hide it from their writers. What their roles and people hide is not said.</param>
public sealed record RegionNarrativeTemplateDto(
    Guid Id, string Name, IReadOnlyList<string> OffenseCodes, string Text, bool IsActive, DateTime LastChangedUtc, long Edition, IReadOnlyList<string> HiddenBy)
{
    /// <inheritdoc cref="NarrativeTemplateDto.Kind"/>
    public string? Kind { get; init; }
}

/// <summary>Every template of the region, off ones too, and which agencies hide each. It holds no record of any agency.</summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Reference)]
public sealed record GetRegionNarrativeTemplatesQuery : IRequest<IReadOnlyList<RegionNarrativeTemplateDto>>;

/// <summary>
/// Adds a template (no <paramref name="Id"/>) that every agency of the region offers its writers until it hides it, or changes one.
/// A change reaches every agency at once; narratives already written from it stay as they are.
/// </summary>
/// <param name="Edition">The <see cref="RegionNarrativeTemplateDto.Edition"/> a change was made from: refused when the template has moved on. Null for a new one.</param>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record SaveRegionNarrativeTemplateCommand(
    Guid? Id,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditKeep] IReadOnlyList<string> OffenseCodes,
    [property: AuditRedact(AuditMask.Omit)] string Text,
    long? Edition = null,
    [property: AuditKeep] string? Kind = null) : IRequest<RegionNarrativeTemplateDto>;

public sealed class SaveRegionNarrativeTemplateValidator : AbstractValidator<SaveRegionNarrativeTemplateCommand>
{
    public SaveRegionNarrativeTemplateValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.Name).IsATemplatesName();
        RuleFor(c => c.Text).IsATemplatesText();
        RuleFor(c => c.OffenseCodes).AreATemplatesCodes();
        RuleFor(c => c.Edition).IsTheEditionChanged(c => c.Id);
        RuleFor(c => c.Kind).IsATemplatesKind();
    }
}

/// <summary>Switches a region's template off (no agency offers it any more) or on again. It is not deleted.</summary>
[RequiresPermission(Permissions.JurisdictionSettings)]
[Audited(AuditKind.Admin)]
public sealed record SetRegionNarrativeTemplateActiveCommand(Guid Id, bool IsActive) : IRequest<RegionNarrativeTemplateDto>;

public sealed class SetRegionNarrativeTemplateActiveValidator : AbstractValidator<SetRegionNarrativeTemplateActiveCommand>
{
    public SetRegionNarrativeTemplateActiveValidator() => RuleFor(c => c.Id).NotEmpty();
}

/// <summary>What the region's template requests share.</summary>
internal static class RegionTemplates
{
    public static async Task<LayerNarrativeTemplate> LoadAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken) =>
        await TemplateLayers.Of(db, NarrativeTemplateOwner.Region).FirstOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw TemplateLayers.NotFound();

    /// <summary>The templates with the names of the active agencies that hide each.</summary>
    public static async Task<IReadOnlyList<RegionNarrativeTemplateDto>> DescribeAsync(
        IApplicationDbContext db, IAgencyDirectory directory, Guid jurisdictionId, IReadOnlyList<LayerNarrativeTemplate> templates, CancellationToken cancellationToken)
    {
        var agencies = await directory.ListActiveAsync(jurisdictionId, cancellationToken);
        var hidden = await TemplateLayers.HiddenByAgenciesAsync(db, cancellationToken);
        return
        [
            .. templates.Select(t => new RegionNarrativeTemplateDto(
                t.Id, t.Name, t.CodeList, t.Text, t.IsActive, t.UpdatedAtUtc, t.Edition, [.. agencies.Where(a => hidden[t.Id].Contains(a.Id)).Select(a => a.Name)]) { Kind = t.KindValue }),
        ];
    }
}

public sealed class GetRegionNarrativeTemplatesHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory)
    : IRequestHandler<GetRegionNarrativeTemplatesQuery, IReadOnlyList<RegionNarrativeTemplateDto>>
{
    public async Task<IReadOnlyList<RegionNarrativeTemplateDto>> Handle(GetRegionNarrativeTemplatesQuery request, CancellationToken cancellationToken)
    {
        var templates = await TemplateLayers.Of(db, NarrativeTemplateOwner.Region).AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        return await RegionTemplates.DescribeAsync(db, directory, RegionSettingWrites.RegionOf(tenant), templates, cancellationToken);
    }
}

public sealed class SaveRegionNarrativeTemplateHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SaveRegionNarrativeTemplateCommand, RegionNarrativeTemplateDto>
{
    public async Task<RegionNarrativeTemplateDto> Handle(SaveRegionNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var content = NarrativeTemplateContent.Of(request.Name, request.OffenseCodes, request.Text, request.Kind);
        var changes = new TemplateChangeRows(tenant, roles, tokenizer);
        LayerNarrativeTemplate template;
        if (request.Id is { } id)
        {
            template = await RegionTemplates.LoadAsync(db, id, cancellationToken);
            TemplateLayers.EnsureEdition(template.Edition, request.Edition);
            var (text, kind) = (template.Text, template.KindValue);
            if (template.Update(content, DateTime.UtcNow))
                db.AuditLogReadModels.Add(changes.Saved(template, created: false, text != template.Text, kind != template.KindValue));
        }
        else
        {
            await TemplateLayers.EnsureRoomAsync(db, NarrativeTemplateOwner.Region, NarrativeTemplates.MaxPerRegion,
                $"A region keeps at most {NarrativeTemplates.MaxPerRegion} narrative templates; change one of them.", cancellationToken);
            template = new LayerNarrativeTemplate(jurisdictionId, NarrativeTemplateOwner.Region, content, DateTime.UtcNow);
            db.LayerNarrativeTemplates.Add(template);
            db.AuditLogReadModels.Add(changes.Saved(template, created: true, textChanged: true));
        }
        await TemplateLayers.SaveAsync(db, cancellationToken);
        return (await RegionTemplates.DescribeAsync(db, directory, jurisdictionId, [template], cancellationToken))[0];
    }
}

public sealed class SetRegionNarrativeTemplateActiveHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyDirectory directory, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SetRegionNarrativeTemplateActiveCommand, RegionNarrativeTemplateDto>
{
    public async Task<RegionNarrativeTemplateDto> Handle(SetRegionNarrativeTemplateActiveCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = RegionSettingWrites.RegionOf(tenant);
        var template = await RegionTemplates.LoadAsync(db, request.Id, cancellationToken);
        if (template.SetActive(request.IsActive, DateTime.UtcNow))
        {
            db.AuditLogReadModels.Add(new TemplateChangeRows(tenant, roles, tokenizer).ActiveChanged(template));
            await TemplateLayers.SaveAsync(db, cancellationToken);
        }
        return (await RegionTemplates.DescribeAsync(db, directory, jurisdictionId, [template], cancellationToken))[0];
    }
}
