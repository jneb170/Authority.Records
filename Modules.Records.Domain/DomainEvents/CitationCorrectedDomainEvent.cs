namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A change was saved to an issued citation (<see cref="Entities.CitationCorrection"/>). The reason is the one free text
/// a correction carries: its audit row keeps it readable, scrubbed of SSN- and phone-shaped runs as a void's or an
/// amendment's reason is. Null when the agency lets a correction go without one and none was given.
/// </summary>
public sealed record CitationCorrectedDomainEvent(
    Guid CitationId,
    Guid CorrectionId,
    Guid UserId,
    string? Reason) : DomainEvent;
