namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// One property entry of an incident as the NIBRS check and the projection read it (roadmap 1.10N, D11): a property
/// involvement on the incident in an official role, reduced to codes and values. The application layer builds the list
/// (<c>IncidentNibrsContext</c>, 1.10N PR 3) and passes it in <see cref="NibrsCheckContext.Property"/>, as it passes the
/// arrestees, so the check and the projection stay pure.
/// </summary>
/// <param name="InvolvementId">The property involvement, which a finding points at (D18).</param>
/// <param name="ItemNumber">The item's number on the report, which messages name.</param>
/// <param name="LossType">DE 14: the role's official value, 2 to 7 (<see cref="PropertyInvolvementRoles.LossTypeOf"/>).</param>
/// <param name="DescriptionCode">DE 15 as the report's copy of the item holds it (<c>ReportPropertySnapshot</c>, 1.10 D12).</param>
/// <param name="ItemDescriptionCode">The live item's DE 15, for the check's warning that the report's copy is out of date (RMS-012).</param>
/// <param name="Value">The value recorded on the report, in whole dollars, or null when none was recorded or it is unknown.</param>
/// <param name="IsValueUnknown">The officer recorded the value as unknown.</param>
/// <param name="InvolvedOn">The date of the loss, seizure or find, in the agency's zone; for a recovery, the date recovered (DE 17).</param>
/// <param name="DrugLines">The entry's drug lines, as codes (1.10N PR 2b reads them).</param>
public sealed record NibrsPropertyEntry(
    Guid InvolvementId,
    int ItemNumber,
    string LossType,
    string DescriptionCode,
    string? ItemDescriptionCode,
    long? Value,
    bool IsValueUnknown,
    DateOnly? InvolvedOn,
    IReadOnlyList<NibrsPropertyDrugLine>? DrugLines = null)
{
    public IReadOnlyList<NibrsPropertyDrugLine> DrugLineList => DrugLines ?? [];
}

/// <summary>A drug line of a property entry (DE 20 to 22 as recorded): the drug type, the quantity and the measurement.</summary>
/// <param name="Quantity">The quantity with up to three decimals; null for XX = Not Reported.</param>
public sealed record NibrsPropertyDrugLine(string DrugType, decimal? Quantity, string Measurement);

/// <summary>
/// A property entry of the incident in a local role (Evidence, Found, an agency's own), which NIBRS never reports (D1). The
/// check names it in a finding's message when an offense lacks the property it needs (074, 078), since an item held as
/// Evidence on a drug or gambling incident is the usual cause (D18). Nothing reported is read from it.
/// </summary>
/// <param name="InvolvementId">The property involvement.</param>
/// <param name="ItemNumber">The item's number on the report.</param>
/// <param name="Role">The role's label in the agency's picklist, as the report shows it.</param>
public sealed record NibrsLocalPropertyEntry(Guid InvolvementId, int ItemNumber, string Role);
