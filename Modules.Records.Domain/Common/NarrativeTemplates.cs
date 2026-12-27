using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The limits of narrative templates (roadmap 2.4): fixed in code because they are column sizes. A template is text somebody
/// types to start narratives from; it holds headings or prompts for the writer to replace, never facts of a record.
/// </summary>
public static class NarrativeTemplates
{
    public const int NameMaxLength = 100;
    public const int TextMaxLength = 20_000;

    /// <summary>The most offense codes one template lists.</summary>
    public const int MaxCodes = 20;

    /// <summary>The longest code: a NIBRS offense code is three characters.</summary>
    public const int CodeMaxLength = 10;

    /// <summary>The codes, space-separated, as stored.</summary>
    public const int CodesMaxLength = MaxCodes * (CodeMaxLength + 1);

    /// <summary>The most templates an agency keeps, active or not: a template picker is a short list.</summary>
    public const int MaxPerAgency = 200;

    /// <summary>The most a region gives its agencies, active or not (roadmap 3.11, D32).</summary>
    public const int MaxPerRegion = 100;

    /// <summary>The most an agency gives one of its roles, active or not.</summary>
    public const int MaxPerRole = 50;

    /// <summary>The most a person keeps for themselves.</summary>
    public const int MaxPerPerson = 50;
}

/// <summary>
/// What a template says, checked and in the form it is stored, whoever it belongs to: a trimmed name, the offense codes
/// upper-cased, sorted and space-separated (empty: for every report), the text as typed, and the kind of narrative it starts
/// (post-MVP item 12): the <c>Value</c> of an item of the <see cref="PicklistTypes.NarrativeKind"/> list, never its id, since a
/// region's template serves agencies that each have items of their own; null for none.
/// </summary>
public readonly record struct NarrativeTemplateContent(string Name, string Codes, string Text, string? Kind = null)
{
    public static NarrativeTemplateContent Of(string? name, IEnumerable<string?>? codes, string? text, string? kind = null)
    {
        var kindValue = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim();
        if (kindValue is { Length: > NarrativeKinds.ValueMaxLength })
            throw new DomainException("narrative-template.kind", $"A kind of narrative is named by its code, of at most {NarrativeKinds.ValueMaxLength} characters.");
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
        return new NarrativeTemplateContent(trimmed, string.Join(' ', distinct), text, kindValue);
    }

    /// <summary>The codes as they are stored, one by one.</summary>
    public static IReadOnlyList<string> CodesOf(string stored) => stored.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
