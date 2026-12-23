namespace Modules.Records.Domain.Common;

/// <summary>
/// Who, inside the agency, may see a record under an order of nondisclosure (the <c>NondisclosureAccess</c> setting, roadmap
/// 1.20; 3.3 D15). The order closes what leaves the agency either way.
/// </summary>
public static class NondisclosureAccesses
{
    /// <summary>Whoever could read the record still can: the default, as the agency is itself a criminal justice agency.</summary>
    public const string AllReaders = "AllReaders";

    /// <summary>Only holders of <c>restricted.nondisclosure</c>, whatever part anybody else took in the record.</summary>
    public const string PermissionOnly = "PermissionOnly";

    public static readonly IReadOnlyList<string> All = [AllReaders, PermissionOnly];

    /// <summary>
    /// The stored value. Unset is the default; a value that is neither (typed into the database, or a later version's) reads
    /// as the narrower one, so it never opens a record.
    /// </summary>
    public static string FromConfigValue(string? value)
        => string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), AllReaders, StringComparison.Ordinal) ? AllReaders : PermissionOnly;
}

/// <summary>
/// How a release copy cites what it withholds about a person under an order of nondisclosure (the
/// <c>NondisclosureReleaseCitation</c> setting, roadmap 1.20; 3.3 D26).
/// </summary>
public static class NondisclosureReleaseCitations
{
    /// <summary>In the one confidential-by-law line every protected person shares, so the copy does not point at the order: the default.</summary>
    public const string Shared = "Shared";

    /// <summary>Under the nondisclosure law's own citation, where the agency's adviser wants it named.</summary>
    public const string Specific = "Specific";

    public static readonly IReadOnlyList<string> All = [Shared, Specific];

    /// <summary>The stored value, or the default for an unset or unknown one, which tells a requester less.</summary>
    public static string FromConfigValue(string? value)
        => string.Equals(value?.Trim(), Specific, StringComparison.Ordinal) ? Specific : Shared;
}
