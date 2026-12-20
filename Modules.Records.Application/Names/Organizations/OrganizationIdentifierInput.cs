using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Names.Organizations;

/// <summary>
/// An organization's identifier sent with its create or its search before create (roadmap 1.13, D8, D9): a type from the
/// agency's identifier type picklist, the number and who issued it (the state or licensing body). A federal employer
/// identification number or state taxpayer number at the same premises, or the same name there, is a strong match. Never a
/// Social Security number (A5). The number reaches the audit trail only as its token.
/// </summary>
public sealed record OrganizationIdentifierInput(
    Guid? IdentifierTypeId,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.OrganizationIdentifier)] string? Value,
    [property: AuditRedact(AuditMask.FreeText)] string? IssuingAuthority = null)
{
    /// <summary>The most identifiers one request carries.</summary>
    public const int MaxCount = 10;

    /// <summary>Never prints the number, so the input is safe in a log or exception message.</summary>
    public override string ToString() => $"{nameof(OrganizationIdentifierInput)} {{ IdentifierTypeId = {IdentifierTypeId} }}";
}
