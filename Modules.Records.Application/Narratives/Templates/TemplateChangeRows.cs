using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>
/// The change rows of the templates that raise no event (roadmap 3.11, D16 and D28), written in the same save: a region's with no
/// agency, so that every agency of the region sees it; a role's, and what an agency or a role hides, in the agency's trail; a
/// person's own as a change of their preferences. Each names the template, scrubbed as typed text, and what kind of change it was,
/// never its text.
/// </summary>
internal sealed class TemplateChangeRows(ITenantProvider tenant, IAgencyRolePermissions roles, IAuditIdentifierTokenizer tokenizer)
{
    private const string RecordType = "NarrativeTemplate";

    /// <summary>A person's own preference, as their settings are (<c>OwnSettings.RecordType</c>).</summary>
    private const string OwnRecordType = "UserPreference";

    public AuditLogReadModel Saved(LayerNarrativeTemplate template, bool created, bool textChanged, bool kindChanged = false)
    {
        var owner = OwnerOf(template);
        return Row(owner, template.Id, created ? "Created" : "Updated",
            $"{Named(owner, template.Name)} {(created ? "added" : "changed")}{(created ? For(owner) : Of(owner))} "
            + $"({template.CodeList.Count} offense codes{(!created && textChanged ? ", text changed" : "")}{(!created && kindChanged ? ", kind changed" : "")}).",
            new { Name = Kept(template.Name), OffenseCodes = template.CodeList, Created = created, TextChanged = textChanged, KindChanged = kindChanged });
    }

    public AuditLogReadModel ActiveChanged(LayerNarrativeTemplate template)
    {
        var owner = OwnerOf(template);
        return Row(owner, template.Id, template.IsActive ? "Activated" : "Deactivated",
            $"{Named(owner, template.Name)} switched {(template.IsActive ? "on" : "off")}{Of(owner)}.",
            new { Name = Kept(template.Name), template.IsActive });
    }

    public AuditLogReadModel Deleted(LayerNarrativeTemplate template) =>
        Row(OwnerOf(template), template.Id, "Deleted", $"{Named(OwnerOf(template), template.Name)} deleted.", new { Name = Kept(template.Name) });

    /// <summary>
    /// Everything somebody kept for themselves, deleted by an administrator once they had left, or with their account: how many, and
    /// none of the names, which the administrator was not shown. It says neither which: an account may still write reports until it
    /// is deleted, and its delete comes after this one.
    /// </summary>
    public AuditLogReadModel DeletedUnread(Guid userId, int count) =>
        Row(NarrativeTemplateOwner.User(userId), userId, "Deleted",
            $"{count} own narrative template{(count == 1 ? "" : "s")} deleted unread by user administration.", new { Count = count });

    /// <param name="from">The layer the hidden template is from.</param>
    public AuditLogReadModel HiddenChanged(Guid templateId, string name, NarrativeTemplateLayer from, NarrativeTemplateOwner by, bool hidden)
    {
        var whose = by.Layer switch
        {
            NarrativeTemplateLayer.Agency => "the agency's writers",
            NarrativeTemplateLayer.Role => $"the role {RoleName(by)}",
            _ => "their own list",
        };
        return Row(by, templateId, hidden ? "Hidden" : "Shown",
            $"{(from == NarrativeTemplateLayer.Region ? "Region narrative" : "Narrative")} template \"{Kept(name)}\" "
            + (hidden ? $"hidden from {whose}." : $"shown again {(by.Layer == NarrativeTemplateLayer.User ? "in" : "to")} {whose}."),
            new { Name = Kept(name), From = from.ToString(), Hidden = hidden });
    }

    private static NarrativeTemplateOwner OwnerOf(LayerNarrativeTemplate template) => template.Layer switch
    {
        NarrativeTemplateLayer.Region => NarrativeTemplateOwner.Region,
        NarrativeTemplateLayer.Role => NarrativeTemplateOwner.Role(template.AgencyId, template.RoleName),
        _ => NarrativeTemplateOwner.User(template.UserId),
    };

    private string Named(NarrativeTemplateOwner owner, string name) =>
        $"{owner.Layer switch
        {
            NarrativeTemplateLayer.Region => "Region narrative",
            NarrativeTemplateLayer.User => "Own narrative",
            _ => "Narrative",
        }} template \"{Kept(name)}\"";

    private string For(NarrativeTemplateOwner owner) => owner.Layer switch
    {
        NarrativeTemplateLayer.Region => " for the region's agencies",
        NarrativeTemplateLayer.Role => $" for the role {RoleName(owner)}",
        _ => "",
    };

    private string Of(NarrativeTemplateOwner owner) => owner.Layer == NarrativeTemplateLayer.Role ? For(owner) : "";

    private string RoleName(NarrativeTemplateOwner owner) => Kept(roles.NameOf(owner.AgencyId, owner.RoleName));

    private string Kept(string text) => AuditCriteria.ScrubFreeText(text, tokenizer);

    private AuditLogReadModel Row(NarrativeTemplateOwner owner, Guid templateId, string action, string message, object payload)
    {
        var (actorsJurisdiction, actorsAgency, userId) = AuditActor.Of(tenant);
        var own = owner.Layer == NarrativeTemplateLayer.User;
        return AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: "LayerNarrativeTemplateChanged",
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            // A person working in no agency gives their row neither, so no agency of the region is shown it as one of its own.
            jurisdictionId: own ? actorsJurisdiction : tenant.GetJurisdictionId(),
            aggregateId: templateId,
            aggregateVersion: 0,
            recordType: own ? OwnRecordType : RecordType,
            actionType: action,
            userId: userId,
            message: message,
            payload: JsonSerializer.Serialize(new { Layer = owner.Layer.ToString(), Role = owner.RoleName.Length > 0 ? owner.RoleName : null, Change = payload }),
            agencyId: own ? actorsAgency : owner.AgencyId == Guid.Empty ? null : owner.AgencyId);
    }
}
