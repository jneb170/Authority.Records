namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when an incident's number is corrected (the owner's ruling of 14 December 2026, "Correct incident number" in
/// <c>Documents/rulings/web-incidents.md</c>). Carries the number before and after and the reason, so the audit trail
/// alone shows what the report was known as and why it changed.
/// </summary>
public sealed record IncidentNumberCorrectedDomainEvent(
    Guid IncidentId,
    Guid UserId,
    string PreviousNumber,
    string NewNumber,
    string Reason)
    : DomainEvent;
