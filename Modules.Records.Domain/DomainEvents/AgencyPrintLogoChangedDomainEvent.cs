namespace Modules.Records.Domain.DomainEvents;

/// <summary>The image printed at the top of the agency's reports was uploaded, replaced or removed (1.7).</summary>
public sealed record AgencyPrintLogoChangedDomainEvent(
    Guid AgencyId,
    bool Removed,
    string? ContentType,
    long? SizeBytes,
    Guid ChangedByUserId)
    : DomainEvent;
