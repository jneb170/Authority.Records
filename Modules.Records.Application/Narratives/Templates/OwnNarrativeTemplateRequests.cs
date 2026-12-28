using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>A narrative template on the signed-in person's own page (roadmap 3.11, D32): their own, or one they are offered.</summary>
/// <param name="From">Whose it is; <c>User</c> is their own, the only ones they may change.</param>
/// <param name="Edition">Named by a change of their own, so that one made from an older copy is refused; null for any other.</param>
/// <param name="RoleName">The name of the role it is for; null where <paramref name="From"/> is not <c>Role</c>.</param>
/// <param name="Hidden">They took it off their own list.</param>
public sealed record MyNarrativeTemplateDto(
    Guid Id, string Name, IReadOnlyList<string> OffenseCodes, string Text, DateTime LastChangedUtc, long? Edition, NarrativeTemplateLayer From, string? RoleName, bool Hidden)
{
    /// <inheritdoc cref="NarrativeTemplateDto.Kind"/>
    public string? Kind { get; init; }
}

/// <param name="OwnAllowed">Whether the agency lets people keep their own. Where it does not, theirs are listed, for reading and deleting, and offered to nobody.</param>
/// <param name="CanSave">False for the demo account that visitors share, which keeps nothing of its own (D27).</param>
public sealed record MyNarrativeTemplatesDto(bool OwnAllowed, bool CanSave, IReadOnlyList<MyNarrativeTemplateDto> Templates);

/// <summary>
/// The signed-in person's own templates and every other they have in the agency they work in, the ones they hid included. Asked by
/// whoever may write a narrative; it takes no user, so nobody reads another's. The others are listed only for somebody who also holds
/// <c>picklist.read</c>, as the writer's own list is.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Reference)]
[ScopeCheckedInHandler("Names no record: it lists the templates the user is offered, and those of their own.")]
public sealed record GetMyNarrativeTemplatesQuery : IRequest<MyNarrativeTemplatesDto>;

/// <summary>
/// Adds a template of the person's own (no <paramref name="Id"/>), kept once for every agency they work in, or changes one. Nobody
/// else is offered it or can read it. The text never reaches an audit row.
/// </summary>
/// <param name="Edition">The <see cref="MyNarrativeTemplateDto.Edition"/> a change was made from: refused when the template has moved on. Null for a new one.</param>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
[ScopeCheckedInHandler("Names no record: the handler reaches the user's own templates alone.")]
public sealed record SaveMyNarrativeTemplateCommand(
    Guid? Id,
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditKeep] IReadOnlyList<string> OffenseCodes,
    [property: AuditRedact(AuditMask.Omit)] string Text,
    long? Edition = null,
    [property: AuditKeep] string? Kind = null) : IRequest<MyNarrativeTemplateDto>;

public sealed class SaveMyNarrativeTemplateValidator : AbstractValidator<SaveMyNarrativeTemplateCommand>
{
    public SaveMyNarrativeTemplateValidator()
    {
        RuleFor(c => c.Id).NotEqual(Guid.Empty).When(c => c.Id is not null);
        RuleFor(c => c.Name).IsATemplatesName();
        RuleFor(c => c.Text).IsATemplatesText();
        RuleFor(c => c.OffenseCodes).AreATemplatesCodes();
        RuleFor(c => c.Edition).IsTheEditionChanged(c => c.Id);
        RuleFor(c => c.Kind).IsATemplatesKind();
    }
}

/// <summary>Deletes a template of the person's own for good, whether or not the agency still lets people keep them.</summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
[ScopeCheckedInHandler("Names no record: the handler reaches the user's own templates alone.")]
public sealed record DeleteMyNarrativeTemplateCommand(Guid Id) : IRequest;

/// <summary>Takes a template of the region's, the agency's or a role's off the person's own list, or puts it back. Everybody else keeps it.</summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
[ScopeCheckedInHandler("Names no record: it changes which templates the user alone is offered.")]
public sealed record HideNarrativeTemplateFromMeCommand(Guid Id, bool Hidden) : IRequest;

/// <summary>What the person's own template requests share.</summary>
internal static class OwnTemplates
{
    public const string NotAllowedCode = "narrative-template.own-not-allowed";

    /// <summary>Refuses a new or changed template of somebody's own where the agency lets nobody keep them.</summary>
    public static async Task EnsureAllowedAsync(IApplicationDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        if (!await TemplateLayers.OwnAllowedAsync(db, tenant.GetAgencyId(), cancellationToken))
            throw new DomainException(NotAllowedCode, "Your agency does not let people keep narrative templates of their own.");
    }

    public static async Task<LayerNarrativeTemplate> LoadAsync(IApplicationDbContext db, ITenantProvider tenant, Guid id, CancellationToken cancellationToken) =>
        await TemplateLayers.Of(db, NarrativeTemplateOwner.User(tenant.GetUserId())).FirstOrDefaultAsync(t => t.Id == id, cancellationToken)
        ?? throw TemplateLayers.NotFound();

    /// <summary>
    /// What the layers above give the person, those they hid included. Nothing without <c>picklist.read</c>: the writer's list asks
    /// for it, and these are the same templates.
    /// </summary>
    public static async Task<IReadOnlyList<AvailableTemplate>> FromAboveAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, CancellationToken cancellationToken) =>
        currentUser.HasPermission(Permissions.PicklistRead)
            ? [.. (await TemplateLayers.ReadMineAsync(db, tenant, currentUser, roles, cancellationToken)).Where(t => t.From != NarrativeTemplateLayer.User)]
            : [];

    public static MyNarrativeTemplateDto ToDto(LayerNarrativeTemplate t) =>
        new(t.Id, t.Name, t.CodeList, t.Text, t.UpdatedAtUtc, t.Edition, NarrativeTemplateLayer.User, null, Hidden: false) { Kind = t.KindValue };
}

public sealed class GetMyNarrativeTemplatesHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles)
    : IRequestHandler<GetMyNarrativeTemplatesQuery, MyNarrativeTemplatesDto>
{
    public async Task<MyNarrativeTemplatesDto> Handle(GetMyNarrativeTemplatesQuery request, CancellationToken cancellationToken)
    {
        var own = await TemplateLayers.Of(db, NarrativeTemplateOwner.User(tenant.GetUserId())).AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var fromAbove = await OwnTemplates.FromAboveAsync(db, tenant, currentUser, roles, cancellationToken);
        return new MyNarrativeTemplatesDto(
            await TemplateLayers.OwnAllowedAsync(db, tenant.GetAgencyId(), cancellationToken),
            CanSave: !currentUser.IsSharedDemoAccount,
            [
                .. own.Select(OwnTemplates.ToDto),
                .. fromAbove.Select(t => new MyNarrativeTemplateDto(t.Id, t.Name, t.Codes, t.Text, t.ChangedUtc, null, t.From, t.RoleName, t.HiddenByMe) { Kind = t.Kind }),
            ]);
    }
}

public sealed class SaveMyNarrativeTemplateHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<SaveMyNarrativeTemplateCommand, MyNarrativeTemplateDto>
{
    public async Task<MyNarrativeTemplateDto> Handle(SaveMyNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        SharedDemoAccount.RefuseOwnSettings(currentUser);
        await OwnTemplates.EnsureAllowedAsync(db, tenant, cancellationToken);
        var content = NarrativeTemplateContent.Of(request.Name, request.OffenseCodes, request.Text, request.Kind);
        var changes = new TemplateChangeRows(tenant, roles, tokenizer);
        LayerNarrativeTemplate template;
        if (request.Id is { } id)
        {
            template = await OwnTemplates.LoadAsync(db, tenant, id, cancellationToken);
            TemplateLayers.EnsureEdition(template.Edition, request.Edition);
            var (text, kind) = (template.Text, template.KindValue);
            if (template.Update(content, DateTime.UtcNow))
                db.AuditLogReadModels.Add(changes.Saved(template, created: false, text != template.Text, kind != template.KindValue));
        }
        else
        {
            var me = NarrativeTemplateOwner.User(tenant.GetUserId());
            await TemplateLayers.EnsureRoomAsync(db, me, NarrativeTemplates.MaxPerPerson,
                $"You can keep at most {NarrativeTemplates.MaxPerPerson} narrative templates of your own; change or delete one of them.", cancellationToken);
            template = new LayerNarrativeTemplate(RegionSettingWrites.RegionOf(tenant), me, content, DateTime.UtcNow);
            db.LayerNarrativeTemplates.Add(template);
            db.AuditLogReadModels.Add(changes.Saved(template, created: true, textChanged: true));
        }
        await TemplateLayers.SaveAsync(db, cancellationToken);
        return OwnTemplates.ToDto(template);
    }
}

public sealed class DeleteMyNarrativeTemplateHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<DeleteMyNarrativeTemplateCommand>
{
    public async Task Handle(DeleteMyNarrativeTemplateCommand request, CancellationToken cancellationToken)
    {
        SharedDemoAccount.RefuseOwnSettings(currentUser);
        var template = await OwnTemplates.LoadAsync(db, tenant, request.Id, cancellationToken);
        db.LayerNarrativeTemplates.Remove(template);
        db.AuditLogReadModels.Add(new TemplateChangeRows(tenant, roles, tokenizer).Deleted(template));
        await TemplateLayers.SaveAsync(db, cancellationToken);
    }
}

public sealed class HideNarrativeTemplateFromMeHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
    : IRequestHandler<HideNarrativeTemplateFromMeCommand>
{
    public async Task Handle(HideNarrativeTemplateFromMeCommand request, CancellationToken cancellationToken)
    {
        SharedDemoAccount.RefuseOwnSettings(currentUser);
        // One they have, from a layer above: another role's or agency's is not found, and their own is deleted, not hidden.
        var template = (await OwnTemplates.FromAboveAsync(db, tenant, currentUser, roles, cancellationToken))
            .FirstOrDefault(t => t.Id == request.Id) ?? throw TemplateLayers.NotFound();
        await TemplateLayers.SetHiddenAsync(db, RegionSettingWrites.RegionOf(tenant), template.Id, NarrativeTemplateOwner.User(tenant.GetUserId()), request.Hidden,
            () => new TemplateChangeRows(tenant, roles, tokenizer).HiddenChanged(
                template.Id, template.Name, template.From, NarrativeTemplateOwner.User(tenant.GetUserId()), request.Hidden), cancellationToken);
    }
}
