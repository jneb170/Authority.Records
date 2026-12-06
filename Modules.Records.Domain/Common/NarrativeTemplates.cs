namespace Modules.Records.Domain.Common;

/// <summary>
/// The limits of an agency's narrative templates (roadmap 2.4): fixed in code because they are column sizes. A template
/// is text an administrator types; it holds headings or prompts for the writer to replace, never facts of a record.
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
}
