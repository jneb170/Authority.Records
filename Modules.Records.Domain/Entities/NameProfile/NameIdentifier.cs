using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// An identifying number other than the ones the name record holds in its own fields: a state
/// identification number, a second driver licence, a passport, a military serial number.
/// The type is a <see cref="PicklistTypes.NameIdentifierType"/> item (NCIC OLN, SID, FBI or an
/// MNU prefix). Social Security Numbers never go here: they stay in the name's own protected
/// field, which is masked, audited and kept out of events and logs.
/// </summary>
public sealed class NameIdentifier : NameProfileItem
{
    public Guid IdentifierTypeId { get; private set; }

    /// <summary>The number as entered, trimmed.</summary>
    public string Value { get; private set; } = string.Empty;

    /// <summary>Who issued it: a state or country code, or an agency name.</summary>
    public string? IssuingAuthority { get; private set; }

    public override string Kind => NameProfileItemKinds.Identifier;

    private NameIdentifier() { } // EF Core materialization

    internal NameIdentifier(
        Guid nameId, Guid jurisdictionId, Guid recordedByUserId, SourceReport? source,
        Guid identifierTypeId, string value, string? issuingAuthority)
        : base(nameId, jurisdictionId, recordedByUserId, source)
    {
        Set(identifierTypeId, value, issuingAuthority);
    }

    internal void Update(Guid identifierTypeId, string value, string? issuingAuthority, SourceReport? source)
    {
        Set(identifierTypeId, value, issuingAuthority);
        TakeSource(source);
    }

    internal bool IsSameAs(Guid identifierTypeId, string value, string? issuingAuthority) =>
        IdentifierTypeId == identifierTypeId
        && string.Equals(Normalize(Value), Normalize(value), StringComparison.Ordinal)
        && string.Equals(IssuingAuthority ?? string.Empty, issuingAuthority?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    /// <summary>Upper case with spaces and punctuation removed, for comparing numbers.</summary>
    public static string Normalize(string? value) =>
        new((value ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private void Set(Guid identifierTypeId, string value, string? issuingAuthority)
    {
        if (identifierTypeId == Guid.Empty)
            throw new Common.Exceptions.DomainException("name.profile.required", "Identifier type is required.");

        IdentifierTypeId = identifierTypeId;
        Value = Required(value, "Identifier number");
        IssuingAuthority = Optional(issuingAuthority);
    }
}
