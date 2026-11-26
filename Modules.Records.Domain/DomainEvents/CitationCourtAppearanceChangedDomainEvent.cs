namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A citation's court appearance time, or the defendant's demand for an earlier hearing, changed (#219, roadmap 1.4).
/// Both live on <see cref="Entities.CitationOffenseDetails"/>, which raises no events of its own, so the citation
/// raises this one for the audit trail. The appearance times are the agency's wall-clock times as entered, not UTC
/// (see <see cref="Entities.CitationOffenseDetails.CourtAppearanceDateTime"/>).
/// </summary>
public sealed record CitationCourtAppearanceChangedDomainEvent(
    Guid CitationId,
    DateTime? PreviousAppearance,
    DateTime? Appearance,
    bool PreviousDemandedEarlierHearing,
    bool DemandedEarlierHearing) : DomainEvent;
