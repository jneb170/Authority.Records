namespace Modules.Records.Domain.Common;

/// <summary>What an administrator chose for a field the agency added (roadmap 4.11, D2), its name and help apart.</summary>
/// <param name="AboutRole">The code of the role on a report whose people it is about; null for the event itself.</param>
/// <param name="IsLocked">Only people allowed to change locked fields change its answer.</param>
/// <param name="IsRestricted">Only people allowed to see restricted fields see it.</param>
/// <param name="IsRequired">It must be filled in, on reports created from when that was chosen.</param>
/// <param name="Prints">It is printed on the report.</param>
public sealed record AddedFieldRules(
    AddedFieldKind Kind, string? AboutRole = null, bool IsLocked = false, bool IsRestricted = false, bool IsRequired = false, bool Prints = true);
