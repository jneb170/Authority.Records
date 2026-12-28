using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An agency's narrative template (roadmap 2.4): a name, an optional list of offense codes and the text a writer starts
/// a new narrative from. With no codes it is offered for every report; with codes, for a report that has one of them.
/// The text is typed by an administrator and holds headings or prompts the writer replaces, never facts of a record. It
/// is shown as plain text and never as markup. Templates are never deleted: switched off, one is no longer offered. What a
/// region, a role and a person have beside these is <see cref="LayerNarrativeTemplate"/> (roadmap 3.11, D32).
/// </summary>
public sealed class NarrativeTemplate : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>The offense codes, upper-cased, sorted and space-separated; empty for a template offered for every report.</summary>
    public string Codes { get; private set; } = string.Empty;

    public string Text { get; private set; } = string.Empty;

    /// <summary>
    /// The kind of narrative it starts (post-MVP item 12): the <c>Value</c> of an item of the <see cref="PicklistTypes.NarrativeKind"/>
    /// list, never its id; null for none. Using the template fills an empty kind with the agency's active item of that value, and
    /// does nothing where the agency has none.
    /// </summary>
    public string? KindValue { get; private set; }

    public bool IsActive { get; private set; }

    private NarrativeTemplate() { } // EF Core materialization: must not raise events.

    public IReadOnlyList<string> CodeList => NarrativeTemplateContent.CodesOf(Codes);

    public static NarrativeTemplate Create(
        Guid jurisdictionId, Guid agencyId, string name, IEnumerable<string>? codes, string text, string? kind = null)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A narrative template belongs to an agency.");
        var template = new NarrativeTemplate
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            IsActive = true,
        };
        template.Apply(name, codes, text, kind);
        template.AddDomainEvent(new NarrativeTemplateSavedDomainEvent(
            template.Id, agencyId, template.Name, template.CodeList.Count, Created: true, TextChanged: true));
        return template;
    }

    /// <summary>Changes the name, codes, text and kind. A save that changes nothing records nothing.</summary>
    public void Update(string name, IEnumerable<string>? codes, string text, string? kind = null)
    {
        var before = (Name, Codes, Text, KindValue);
        Apply(name, codes, text, kind);
        if (before == (Name, Codes, Text, KindValue))
            return;
        AddDomainEvent(new NarrativeTemplateSavedDomainEvent(
            Id, AgencyId, Name, CodeList.Count, Created: false, TextChanged: before.Text != Text, KindChanged: before.KindValue != KindValue));
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive)
            return;
        IsActive = isActive;
        AddDomainEvent(new NarrativeTemplateActiveChangedDomainEvent(Id, AgencyId, Name, isActive));
    }

    private void Apply(string name, IEnumerable<string>? codes, string text, string? kind) =>
        (Name, Codes, Text, KindValue) = NarrativeTemplateContent.Of(name, codes, text, kind);
}
