namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>One allowed value of a NIBRS data element: the code that is stored and the FBI's meaning.</summary>
public sealed record NibrsCode(string Code, string Meaning);

/// <summary>
/// The allowed values of one NIBRS data element, in the order the FBI lists them. The stored value
/// is always the code; the meaning is for display.
/// </summary>
public sealed class NibrsCodeList
{
    private readonly Dictionary<string, NibrsCode> _byCode;

    public NibrsCodeList(string dataElement, string name, IReadOnlyList<NibrsCode> codes, params string[] mutuallyExclusive)
    {
        DataElement = dataElement;
        Name = name;
        Codes = codes;
        MutuallyExclusive = mutuallyExclusive;
        _byCode = codes.ToDictionary(c => c.Code, StringComparer.Ordinal);
    }

    /// <summary>The data element number, e.g. "DE 13".</summary>
    public string DataElement { get; }

    /// <summary>The data element name, e.g. "Type Weapon/Force Involved".</summary>
    public string Name { get; }

    public IReadOnlyList<NibrsCode> Codes { get; }

    /// <summary>Values that cannot be entered together with any other value of this element (error 207 and its kin).</summary>
    public IReadOnlyList<string> MutuallyExclusive { get; }

    public string Label => $"{DataElement} {Name}";

    public bool Contains(string? code) => code is not null && _byCode.ContainsKey(code);

    public string? MeaningOf(string? code) =>
        code is not null && _byCode.TryGetValue(code, out var entry) ? entry.Meaning : null;

    public string Describe(string? code) =>
        MeaningOf(code) is { } meaning ? $"{code} = {meaning}" : code ?? string.Empty;
}
