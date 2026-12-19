namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// The officers of record of an incident or an arrest changed (post-MVP item 1): <see cref="ChangeNotes"/> says who was named and who
/// was taken off, by name and part, for the audit trail. It holds what a writer typed for an officer of another agency
/// (name, agency, badge), so its name marks it as typed text, which the audit row scrubs.
/// </summary>
public sealed record OfficersOfRecordChangedDomainEvent(
    string RecordType,
    Guid RecordId,
    Guid JurisdictionId,
    Guid AgencyId,
    string ChangeNotes)
    : DomainEvent;
