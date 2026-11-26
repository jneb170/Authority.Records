namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A citation's court appearance time, or the defendant's demand for an earlier hearing, changed (#219, roadmap 1.4).
/// Both live on <see cref="Entities.CitationOffenseDetails"/>, which raises no events of its own, so the citation
/// raises this one for the audit trail. The appearance times are wall-clock times as entered, not UTC (see
/// <see cref="Entities.CitationOffenseDetails.CourtAppearanceDateTime"/>). <see cref="Appearance"/> is read in
/// <see cref="CourtAppearanceTimeZoneId"/>, the citation's court appearance zone after the change (or its own zone when
/// it has none); <see cref="PreviousAppearance"/> in <see cref="PreviousCourtAppearanceTimeZoneId"/>, the zone before it,
/// which differs when the save moved the zone and is null when the old zone is not known. Payloads written before a zone
/// was carried read both as null.
/// </summary>
public sealed record CitationCourtAppearanceChangedDomainEvent(
    Guid CitationId,
    DateTime? PreviousAppearance,
    DateTime? Appearance,
    bool PreviousDemandedEarlierHearing,
    bool DemandedEarlierHearing,
    string? CourtAppearanceTimeZoneId = null,
    string? PreviousCourtAppearanceTimeZoneId = null) : DomainEvent;
