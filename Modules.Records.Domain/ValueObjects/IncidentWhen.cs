namespace Modules.Records.Domain.ValueObjects;

/// <summary>
/// The times an incident keeps beside its occurrence start (<c>Incident.OccurredOn</c>), as UTC instants (post-MVP item 2,
/// "When it happened"): the end of the time it occurred over, and when it was reported. A save that carries one replaces
/// both; null in either clears it.
/// </summary>
public sealed record IncidentWhen(DateTime? OccurredTo, DateTime? ReportedOn);
