namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>How a redacted request property appears in the audit row's criteria.</summary>
public enum AuditMask
{
    /// <summary>Only that a value was given: <c>"provided"</c>. For passwords, codes, keys and anything else never kept.</summary>
    Omit,

    /// <summary>
    /// A keyed token of the normalized value, so an investigator can ask "who searched this number?" by tokenizing the
    /// number they hold, while the number itself is never stored (CJIS AU-3(3)). Falls back to <see cref="Omit"/> when
    /// the host has no identifier key.
    /// </summary>
    Token,
}

/// <summary>Which identifier a tokenized value is, so the same number of two kinds never shares a token.</summary>
public enum AuditIdentifier
{
    None,
    SocialSecurityNumber,
    DriversLicenseNumber,
    FbiNumber,
    StateIdNumber,
    PlateNumber,

    /// <summary>A property item's serial number or owner-applied number, or a fragment of one.</summary>
    SerialNumber,
}

/// <summary>
/// Keeps a request property's value out of the audit row's criteria (roadmap 1.4, D11). Put it on every property that
/// holds an identifier, a password, a code or a secret: <c>RequestAuditCoverageTests</c> fails for such a property
/// without it. On a positional record, target the property: <c>[property: AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class AuditRedactAttribute(AuditMask mask, AuditIdentifier identifier = AuditIdentifier.None) : Attribute
{
    public AuditMask Mask { get; } = mask;

    public AuditIdentifier Identifier { get; } = identifier;
}
