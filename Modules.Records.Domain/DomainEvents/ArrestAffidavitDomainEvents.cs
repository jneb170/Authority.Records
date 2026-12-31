namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An arrest's probable cause affidavit was marked as sworn (post-MVP item 12, PR 2): which one, with which closing words and how it
/// was signed. Not before whom: a name typed for the oath is kept on the affidavit, not in the outbox. The audit entry has it among the
/// old and new values it keeps, which only a reader who may open the arrest is shown (roadmap 1.4, "Old and new values").
/// </summary>
/// <param name="Form">One of <see cref="Common.AffidavitForms"/>.</param>
/// <param name="SignedHow">One of <see cref="Common.AffidavitSignings"/>.</param>
public sealed record ArrestAffidavitSwornDomainEvent(
    Guid AffidavitId, Guid ArrestId, Guid JurisdictionId, Guid AgencyId, int Number, string Form, string SignedHow, Guid UserId) : DomainEvent;

/// <summary>
/// The marking of a sworn affidavit was corrected (a wrong date typed): which parts, never what they say, since one is a person's name.
/// The reason is typed text and stays on the affidavit. The signed paper and its file do not change.
/// </summary>
/// <param name="ChangedParts">Of "the date and time", "who gave the oath", "their title" and "the county".</param>
public sealed record ArrestAffidavitMarkingCorrectedDomainEvent(
    Guid AffidavitId, Guid ArrestId, Guid JurisdictionId, Guid AgencyId, int Number, IReadOnlyList<string> ChangedParts, Guid UserId) : DomainEvent;
