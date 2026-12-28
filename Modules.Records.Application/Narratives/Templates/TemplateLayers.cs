using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>A template somebody has from one of the layers, and whether they hid it from themselves.</summary>
internal sealed record AvailableTemplate(
    Guid Id, string Name, IReadOnlyList<string> Codes, string Text, NarrativeTemplateLayer From, string? RoleName, DateTime ChangedUtc, bool HiddenByMe)
{
    /// <summary>The kind of narrative it starts, by the list item's <c>Value</c>; null for none (post-MVP item 12).</summary>
    public string? Kind { get; init; }
}

/// <summary>
/// The one reader of narrative templates across the layers (roadmap 3.11, D32): the region's, the agency's, those of each role a
/// person holds and their own, less what the agency, their roles and they themselves hide. The two tables beside the agency's are
/// filtered by jurisdiction alone, so every read of them asks here for one holder's.
/// <para>
/// A person's roles add up, as their permissions do: they have the templates of every active role they hold, and a role hides one
/// from them only when each of those roles does. Nothing here says what anybody may do (D24).
/// </para>
/// </summary>
internal static class TemplateLayers
{
    /// <summary>The templates of one holder, the switched-off ones included.</summary>
    public static IQueryable<LayerNarrativeTemplate> Of(IApplicationDbContext db, NarrativeTemplateOwner owner) =>
        db.LayerNarrativeTemplates.Where(t =>
            t.Layer == owner.Layer && t.AgencyId == owner.AgencyId && t.UserId == owner.UserId && t.RoleName == owner.RoleName);

    /// <summary>What each of these people keeps for themselves.</summary>
    public static IQueryable<LayerNarrativeTemplate> OfPeople(IApplicationDbContext db, IReadOnlyCollection<Guid> userIds) =>
        db.LayerNarrativeTemplates.Where(t => t.Layer == NarrativeTemplateLayer.User && userIds.Contains(t.UserId));

    /// <summary>The templates of every role of one agency, retired roles' included.</summary>
    public static IQueryable<LayerNarrativeTemplate> OfRoles(IApplicationDbContext db, Guid agencyId) =>
        db.LayerNarrativeTemplates.Where(t => t.Layer == NarrativeTemplateLayer.Role && t.AgencyId == agencyId);

    /// <summary>What one holder hides.</summary>
    public static IQueryable<HiddenNarrativeTemplate> HiddenBy(IApplicationDbContext db, NarrativeTemplateOwner owner) =>
        db.HiddenNarrativeTemplates.Where(h =>
            h.Layer == owner.Layer && h.AgencyId == owner.AgencyId && h.UserId == owner.UserId && h.RoleName == owner.RoleName);

    /// <summary>What one agency and its roles hide.</summary>
    public static IQueryable<HiddenNarrativeTemplate> HiddenIn(IApplicationDbContext db, Guid agencyId) =>
        db.HiddenNarrativeTemplates.Where(h =>
            h.AgencyId == agencyId && (h.Layer == NarrativeTemplateLayer.Agency || h.Layer == NarrativeTemplateLayer.Role));

    /// <summary>
    /// The keys of the agency's active roles that hide one template, in order. A retired role hides nothing, though what it hid is
    /// kept for its return.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RolesHidingAsync(
        IApplicationDbContext db, IAgencyRolePermissions roles, Guid agencyId, Guid templateId, CancellationToken cancellationToken)
    {
        var hiding = await HiddenIn(db, agencyId).Where(h => h.Layer == NarrativeTemplateLayer.Role && h.TemplateId == templateId)
            .Select(h => h.RoleName).ToListAsync(cancellationToken);
        return [.. hiding.Where(roles.ActiveRoles(agencyId).Contains).Order(StringComparer.Ordinal)];
    }

    /// <summary>Which agencies hide each of the region's templates, by template.</summary>
    public static async Task<ILookup<Guid, Guid>> HiddenByAgenciesAsync(IApplicationDbContext db, CancellationToken cancellationToken) =>
        (await db.HiddenNarrativeTemplates.AsNoTracking().Where(h => h.Layer == NarrativeTemplateLayer.Agency)
            .Select(h => new { h.TemplateId, h.AgencyId }).ToListAsync(cancellationToken))
        .ToLookup(h => h.TemplateId, h => h.AgencyId);

    /// <summary>
    /// The active templates the signed-in person has in the agency they work in, those they hid themselves marked: their own first,
    /// then their roles', the agency's and the region's, each by name. With nothing at the other layers it is the agency's list.
    /// Their own are among them only while the agency lets people keep their own.
    /// </summary>
    public static async Task<IReadOnlyList<AvailableTemplate>> ReadMineAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyRolePermissions roles, CancellationToken cancellationToken)
    {
        var (agencyId, me) = (tenant.GetAgencyId(), tenant.GetUserId());
        var held = agencyId == Guid.Empty ? [] : roles.ActiveRoles(agencyId).Where(currentUser.IsInRole).ToList();
        var layered = await db.LayerNarrativeTemplates.AsNoTracking()
            .Where(t => t.IsActive
                && (t.Layer == NarrativeTemplateLayer.Region
                    || (t.Layer == NarrativeTemplateLayer.Role && t.AgencyId == agencyId && held.Contains(t.RoleName))
                    || (t.Layer == NarrativeTemplateLayer.User && t.UserId == me)))
            .OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var agencys = await db.NarrativeTemplates.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync(cancellationToken);
        var hidden = await db.HiddenNarrativeTemplates.AsNoTracking()
            .Where(h => (h.Layer == NarrativeTemplateLayer.Agency && h.AgencyId == agencyId)
                || (h.Layer == NarrativeTemplateLayer.Role && h.AgencyId == agencyId && held.Contains(h.RoleName))
                || (h.Layer == NarrativeTemplateLayer.User && h.UserId == me))
            .ToListAsync(cancellationToken);
        var ownAllowed = layered.Any(t => t.Layer == NarrativeTemplateLayer.User) && await OwnAllowedAsync(db, agencyId, cancellationToken);

        var byAgency = hidden.Where(h => h.Layer == NarrativeTemplateLayer.Agency).Select(h => h.TemplateId).ToHashSet();
        var byRole = hidden.Where(h => h.Layer == NarrativeTemplateLayer.Role).ToLookup(h => h.TemplateId, h => h.RoleName);
        var byMe = hidden.Where(h => h.Layer == NarrativeTemplateLayer.User).Select(h => h.TemplateId).ToHashSet();
        bool RolesHide(Guid id) => held.Count > 0 && held.TrueForAll(byRole[id].Contains);

        return
        [
            .. Layered(NarrativeTemplateLayer.User).Where(_ => ownAllowed),
            .. Layered(NarrativeTemplateLayer.Role),
            .. agencys.Where(t => !RolesHide(t.Id)).Select(t => new AvailableTemplate(
                t.Id, t.Name, t.CodeList, t.Text, NarrativeTemplateLayer.Agency, null, t.ModifiedAt ?? t.CreatedAt, byMe.Contains(t.Id)) { Kind = t.KindValue }),
            .. Layered(NarrativeTemplateLayer.Region).Where(t => !byAgency.Contains(t.Id) && !RolesHide(t.Id)),
        ];

        IEnumerable<AvailableTemplate> Layered(NarrativeTemplateLayer layer) => layered.Where(t => t.Layer == layer).Select(t => new AvailableTemplate(
            t.Id, t.Name, t.CodeList, t.Text, layer, layer == NarrativeTemplateLayer.Role ? roles.NameOf(agencyId, t.RoleName) : null,
            t.UpdatedAtUtc, byMe.Contains(t.Id)) { Kind = t.KindValue });
    }

    /// <summary>
    /// Whether people may keep templates of their own (<see cref="ConfigurationKeys.OwnNarrativeTemplates"/>): the agency's rule,
    /// the same for everyone in it.
    /// </summary>
    public static async Task<bool> OwnAllowedAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.OwnNarrativeTemplates) != AttachmentSettingValues.Off;

    /// <summary>The agency the request works in; refused when it works in none, since a role and a hidden template are one agency's.</summary>
    public static Guid AgencyOf(ITenantProvider tenant) =>
        tenant.GetAgencyId() is var id && id != Guid.Empty ? id : throw new InvalidOperationException("Choose an agency first.");

    /// <summary>The one refusal of a template that is not there, or is not the caller's to see: the API answers 404 for both.</summary>
    public static InvalidOperationException NotFound() => new("Narrative template not found.");

    /// <summary>
    /// Hides a template from a holder's list, or shows it again, with the change row that says so; asked for what is so already, it
    /// does nothing. The caller has checked that the holder has the template from above.
    /// </summary>
    public static async Task SetHiddenAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid templateId, NarrativeTemplateOwner by, bool hidden, Func<AuditLogReadModel> changeRow,
        CancellationToken cancellationToken)
    {
        var row = await HiddenBy(db, by).FirstOrDefaultAsync(h => h.TemplateId == templateId, cancellationToken);
        if (hidden == row is not null)
            return;
        if (row is null)
            db.HiddenNarrativeTemplates.Add(new HiddenNarrativeTemplate(jurisdictionId, templateId, by, DateTime.UtcNow));
        else
            db.HiddenNarrativeTemplates.Remove(row);
        db.AuditLogReadModels.Add(changeRow());
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The same asked twice at one moment (the unique index, or a row already gone): the first one did it and said so.
            if (hidden != await HiddenBy(db, by).AsNoTracking().AnyAsync(h => h.TemplateId == templateId, cancellationToken))
                throw;
        }
    }

    /// <summary>Refuses one more template than a holder keeps.</summary>
    public static async Task EnsureRoomAsync(IApplicationDbContext db, NarrativeTemplateOwner owner, int most, string refusal, CancellationToken cancellationToken)
    {
        if (await Of(db, owner).CountAsync(cancellationToken) >= most)
            throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure("Name", refusal)]);
    }

    /// <summary>
    /// Refuses a change made from an older copy of a template than the one stored, whoever it belongs to, so nobody writes over what
    /// somebody else saved while they had it open.
    /// </summary>
    public static void EnsureEdition(long stored, long? madeFrom)
    {
        if (stored != madeFrom)
            throw Conflict();
    }

    private static RecordVersionConflictException Conflict(string? message = null) => new("narrative template", message);

    /// <summary>
    /// Saves a change of the two tables. One that meets another's of the same row is refused, and nothing of it is kept, so that its
    /// change row never says it replaced what somebody else had already replaced.
    /// </summary>
    /// <param name="conflict">What to say when it is refused, in place of asking the person to reload the template they changed.</param>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken, string? conflict = null)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Conflict(conflict);
        }
    }
}
