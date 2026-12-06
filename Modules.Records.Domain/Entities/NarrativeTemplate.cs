using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An agency's narrative template (roadmap 2.4): a name, an optional list of offense codes and the text a writer starts
/// a new narrative from. With no codes it is offered for every report; with codes, for a report that has one of them.
/// The text is typed by an administrator and holds headings or prompts the writer replaces, never facts of a record. It
/// is shown as plain text and never as markup. Templates are never deleted: switched off, one is no longer offered.
/// </summary>
public sealed class NarrativeTemplate : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>The offense codes, upper-cased, sorted and space-separated; empty for a template offered for every report.</summary>
    public string Codes { get; private set; } = string.Empty;

    public string Text { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }

    private NarrativeTemplate() { } // EF Core materialization: must not raise events.

    public IReadOnlyList<string> CodeList => Codes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static NarrativeTemplate Create(
        Guid jurisdictionId, Guid agencyId, string name, IEnumerable<string>? codes, string text)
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
        template.Apply(name, codes, text);
        template.AddDomainEvent(new NarrativeTemplateSavedDomainEvent(
            template.Id, agencyId, template.Name, template.CodeList.Count, Created: true, TextChanged: true));
        return template;
    }

    /// <summary>Changes the name, codes and text. A save that changes nothing records nothing.</summary>
    public void Update(string name, IEnumerable<string>? codes, string text)
    {
        var before = (Name, Codes, Text);
        Apply(name, codes, text);
        if (before == (Name, Codes, Text))
            return;
        AddDomainEvent(new NarrativeTemplateSavedDomainEvent(
            Id, AgencyId, Name, CodeList.Count, Created: false, TextChanged: before.Text != Text));
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive)
            return;
        IsActive = isActive;
        AddDomainEvent(new NarrativeTemplateActiveChangedDomainEvent(Id, AgencyId, Name, isActive));
    }

    private void Apply(string name, IEnumerable<string>? codes, string text)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > NarrativeTemplates.NameMaxLength)
            throw new DomainException("narrative-template.name", $"Give the template a name of 1 to {NarrativeTemplates.NameMaxLength} characters.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > NarrativeTemplates.TextMaxLength)
            throw new DomainException("narrative-template.text", $"The template's text is 1 to {NarrativeTemplates.TextMaxLength:N0} characters.");
        var list = (codes ?? []).Select(c => c?.Trim().ToUpperInvariant()).ToList();
        if (list.Any(c => string.IsNullOrEmpty(c) || c.Length > NarrativeTemplates.CodeMaxLength || c.Contains(' ')))
            throw new DomainException("narrative-template.codes", $"Each offense code is 1 to {NarrativeTemplates.CodeMaxLength} characters, with no spaces.");
        var distinct = list.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (distinct.Count > NarrativeTemplates.MaxCodes)
            throw new DomainException("narrative-template.codes", $"A template lists at most {NarrativeTemplates.MaxCodes} offense codes.");

        Name = trimmed;
        Codes = string.Join(' ', distinct);
        Text = text;
    }
}
