namespace Modules.Records.Application.DTOs;

/// <param name="CannotBeSwitchedOff">An item the agency may relabel but never switch off (<c>PicklistItem.CannotBeSwitchedOff</c>:
/// the NIBRS types of loss, the NCIC protection order conditions and warrant cautions, the person roles on a field contact); a
/// switch-off is refused with
/// <c>picklist.locked</c>.</param>
public sealed record PicklistItemDto(
    Guid   Id,
    Guid   JurisdictionId,
    Guid   AgencyId,
    string PicklistType,
    string Value,
    string Label,
    int    SortOrder,
    bool   IsActive,
    bool   IsSystemDefault,
    bool   CannotBeSwitchedOff = false);
