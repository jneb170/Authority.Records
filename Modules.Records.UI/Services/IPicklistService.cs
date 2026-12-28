using Modules.Records.Application.DTOs;

namespace Modules.Records.UI.Services;

/// <summary>
/// The picklists as the Texas citation PDF's model builder and the demo seeder read and add to them. Their administration is the React
/// Picklists screen's, over <c>/api/v1/admin/picklists</c> (classic retirement B5).
/// </summary>
public interface IPicklistService
{
    /// <summary>Returns active picklist items for the given type (seeds defaults on first use).</summary>
    Task<IReadOnlyList<PicklistItemDto>> GetItemsAsync(string picklistType, bool activeOnly = true);

    /// <summary>Returns an Id → Label dictionary for a set of known IDs (for bulk list label resolution).</summary>
    Task<Dictionary<Guid, string>> GetItemsByIdsAsync(IReadOnlyList<Guid> ids);
    /// <summary>The items' codes (not their labels), by id.</summary>
    Task<Dictionary<Guid, string>> GetItemCodesByIdsAsync(IReadOnlyList<Guid> ids);

    Task<Guid> CreateItemAsync(string picklistType, string value, string label, int sortOrder);
}
