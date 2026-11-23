namespace Modules.Records.Domain.Common;

/// <summary>
/// The kinds of record that point at a Master Name Index entry and can be moved to another name
/// by a relink (one record) or a merge (all of them).
/// </summary>
public static class NameLinkRecordTypes
{
    /// <summary>The arrested person on an arrest.</summary>
    public const string Arrest = "Arrest";

    /// <summary>The defendant on a citation.</summary>
    public const string Citation = "Citation";

    /// <summary>The defendant on a prosecutor filing.</summary>
    public const string CaseFiling = "CaseFiling";

    /// <summary>A person or business involved in a report in a role (victim, witness ...).</summary>
    public const string Involvement = "Involvement";

    /// <summary>A victim on an incident's NIBRS victim segment (DE 25 type I or L).</summary>
    public const string IncidentVictim = "IncidentVictim";

    /// <summary>An offender on an incident's NIBRS offender segment.</summary>
    public const string IncidentOffender = "IncidentOffender";

    /// <summary>A photo of the name. Moved by a merge only.</summary>
    public const string Mugshot = "Mugshot";

    /// <summary>A name's employer row naming a business in the index. Moved by a merge only.</summary>
    public const string Employer = "Employer";

    /// <summary>The records a reviewer can relink one at a time.</summary>
    public static readonly IReadOnlyList<string> Relinkable = [Arrest, Citation, CaseFiling, Involvement, IncidentVictim, IncidentOffender];

    public static bool IsRelinkable(string? recordType) => recordType is not null && Relinkable.Contains(recordType);

    public static string Describe(string recordType) => recordType switch
    {
        Arrest => "arrest",
        Citation => "citation",
        CaseFiling => "prosecutor filing",
        Involvement => "report involvement",
        IncidentVictim => "NIBRS victim",
        IncidentOffender => "NIBRS offender",
        Mugshot => "photo",
        Employer => "employer entry",
        _ => "record"
    };
}
